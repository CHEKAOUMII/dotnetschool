using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Contracts;
using Pencil2.Domain.Grading;
using Pencil2.Contracts.Client;
using Pencil2.Server.Monitoring;
using Pencil2.Server.Reliability;
using Pencil2.Server.Tenancy;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Wave-4 batch 09 (owner 5): host-level evidence for T23 (login-code collision),
/// T25 (operational outputs stay free of planted synthetic data) and T29 (ops/support
/// roles cannot tamper with registry admin/audit records; denials are traced through
/// the authorized audit channel). All helpers carry the W4Audit prefix.
/// </summary>
public sealed partial class HostTests
{
    private static readonly JsonSerializerOptions W4AuditJsonOptions = new(JsonSerializerDefaults.Web);

    // ------------------------------------------------------------------
    // T23: two submitted spellings that normalize to one login code register
    // exactly one tenant (concurrently and sequentially), approved spellings
    // differing only by case/digits/spacing route to that same school, and
    // unapproved forms are rejected before any school connection is opened.
    // ------------------------------------------------------------------

    [PostgreSql19Fact]
    public async Task Wave4AuditT23CollidingLoginCodesRegisterOnceAndUnapprovedFormsFailBeforeSchoolOpen()
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        var credentials = new TestCredentials(db.SchoolA, db.SchoolB);
        var root = Directory.CreateTempSubdirectory("pencil2-synthetic-w4audit-t23-");
        WebApplication? host = null;
        try
        {
            // Ten invalid spellings and two valid requests share this test origin.
            host = await W4AuditStartHostAsync(db, credentials, root.FullName, sourceLimit: 12);
            using var http = host.GetTestClient();

            string[] unapproved =
            [
                "DEMO_A", "DEMO--A", "-DEMO", "DEMO-", "DEM O-A", "DEMO.A", "DEMO/A", "DEMO@A",
                "DEMO\u2013A", "DEM\u041E-A"
            ];
            foreach (string form in unapproved)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login");
                request.Headers.TryAddWithoutValidation(
                    Pencil2HttpHeaders.AppVersion, Pencil2HttpHeaders.SyntheticTenantVersion);
                request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, form);
                request.Content = JsonContent.Create(new LoginRequest("directeur", Password));
                using HttpResponseMessage response = await http.SendAsync(request);
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                ApiErrorResponse? error = await response.Content.ReadFromJsonAsync<ApiErrorResponse>();
                Assert.Equal("SCHOOL_CODE_INVALID", error?.Code);
            }

            // Rejection happens before routing resolves any school destination.
            Assert.Equal(0, credentials.Calls);
            Assert.Equal(0L, await SchoolSqlAsync(db.AdminA, "SELECT count(*) FROM server_sessions"));
            Assert.Equal(0L, await SchoolSqlAsync(db.AdminB, "SELECT count(*) FROM server_sessions"));

            async Task<bool> W4AuditTryRegisterAsync(Guid id, string input, string school, string reference)
            {
                try
                {
                    await RegisterAsync(db.RegistryAdmin, id, input, school, reference);
                    return true;
                }
                catch (PostgresException ex) when (ex.SqlState == "23505")
                {
                    return false;
                }
            }

            bool[] outcomes = await Task.WhenAll(
                W4AuditTryRegisterAsync(db.IdA, " demo-\u0661\u06F2 ", db.SchoolA, "ref-a"),
                W4AuditTryRegisterAsync(db.IdB, "DEMO-12", db.SchoolB, "ref-b"));
            Assert.Single(outcomes, success => success);
            Guid winnerId = outcomes[0] ? db.IdA : db.IdB;
            string winnerAdmin = outcomes[0] ? db.AdminA : db.AdminB;
            string loserAdmin = outcomes[0] ? db.AdminB : db.AdminA;
            Guid loserId = outcomes[0] ? db.IdB : db.IdA;
            string loserSchool = outcomes[0] ? db.SchoolB : db.SchoolA;
            string loserReference = outcomes[0] ? "ref-b" : "ref-a";

            Assert.Equal(1L, await SchoolSqlAsync(db.RegistryReader,
                "SELECT count(*) FROM registry.routing WHERE login_code_normalized = 'DEMO-12'"));
            Assert.Equal(winnerId, Assert.IsType<Guid>(await SchoolSqlAsync(db.RegistryReader,
                "SELECT tenant_id FROM registry.routing WHERE login_code_normalized = 'DEMO-12'")));

            // A sequential retry of the losing spelling loses to the stored form too.
            PostgresException sequential = await Assert.ThrowsAsync<PostgresException>(() =>
                RegisterAsync(db.RegistryAdmin, loserId, "demo-12", loserSchool, loserReference));
            Assert.Equal("23505", sequential.SqlState);
            Assert.Equal(1L, await SchoolSqlAsync(db.RegistryReader,
                "SELECT count(*) FROM registry.routing WHERE login_code_normalized = 'DEMO-12'"));

            string hash = host.Services.GetRequiredService<IPasswordHasher>().Hash(Password);
            await PrepareSchoolAsync(db.AdminA, NameA, "logo-a", hash);
            await PrepareSchoolAsync(db.AdminB, NameB, "logo-b", hash);

            // Approved spellings differing only by case, digit script and outer
            // spacing all reach the one registered school.
            using var foldedHttp = host.GetTestClient();
            var folded = await W4AuditLoginAsync(foldedHttp, "demo-\u0661\u06F2", winnerId);
            using var paddedHttp = host.GetTestClient();
            var padded = await W4AuditLoginAsync(paddedHttp, " DEMO-12 ", winnerId);
            Assert.NotEqual(folded.SessionToken, padded.SessionToken);

            Assert.Equal(0L, await SchoolSqlAsync(loserAdmin, "SELECT count(*) FROM server_sessions"));
            Assert.True(Convert.ToInt64(
                await SchoolSqlAsync(winnerAdmin, "SELECT count(*) FROM server_sessions"),
                CultureInfo.InvariantCulture) > 0);
        }
        finally
        {
            if (host is not null)
            {
                await host.DisposeAsync();
            }

            root.Delete(recursive: true);
        }
    }

    // ------------------------------------------------------------------
    // T25: distinctive synthetic names/codes planted in both schools (plus
    // real session tokens and the school password) must not appear in
    // operational logs, metrics snapshots, or API error reports.
    // ------------------------------------------------------------------

    [PostgreSql19Fact]
    public async Task Wave4AuditT25OperationalOutputsOmitPlantedNamesCodesTokensAndPasswords()
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        var credentials = new TestCredentials(db.SchoolA, db.SchoolB);
        var logs = new W4AuditLogSink();
        var root = Directory.CreateTempSubdirectory("pencil2-synthetic-w4audit-t25-");
        WebApplication? host = null;
        try
        {
            host = await W4AuditStartHostAsync(db, credentials, root.FullName, logs, monitoring: true);
            await RegisterAsync(db.RegistryAdmin, db.IdA, "DEMO-A", db.SchoolA, "ref-a");
            await RegisterAsync(db.RegistryAdmin, db.IdB, "DEMO-B", db.SchoolB, "ref-b");
            string hash = host.Services.GetRequiredService<IPasswordHasher>().Hash(Password);
            await PrepareSchoolAsync(db.AdminA, NameA, "logo-a", hash);
            await PrepareSchoolAsync(db.AdminB, NameB, "logo-b", hash);

            const string markerA = "W4AUDIT-ALPHA-7741";
            const string markerB = "W4AUDIT-BETA-7742";
            const string markerSchoolA = "W4AUDIT-SCHOOL-A-8801";
            const string markerSchoolB = "W4AUDIT-SCHOOL-B-8802";
            await W4AuditPlantStudentAsync(db.AdminA, 101, "W4A101", markerA, markerSchoolA);
            await W4AuditPlantStudentAsync(db.AdminB, 101, "W4B101", markerB, markerSchoolB);

            using var httpA = host.GetTestClient();
            using var httpB = host.GetTestClient();
            var pilotA = await LoginSchoolAsync(httpA, "DEMO-A", db.IdA);
            var pilotB = await LoginSchoolAsync(httpB, "DEMO-B", db.IdB);

            // Positive controls: the markers really are data of their own school.
            Assert.Equal(markerA,
                Assert.Single((await pilotA.SearchStudentsAsync(new(Year, "W4A101"))).Items).FullName);
            Assert.Equal(markerB,
                Assert.Single((await pilotB.SearchStudentsAsync(new(Year, "W4B101"))).Items).FullName);

            var checkedTexts = new List<string>
            {
                logs.Text
            };

            (HttpStatusCode wrongStatus, string wrongBody) =
                await W4AuditRawLoginAsync(httpA, "DEMO-A", "directeur", "W4AUDIT-WRONGPW-9911");
            Assert.Equal(HttpStatusCode.Unauthorized, wrongStatus);
            checkedTexts.Add(wrongBody);

            (HttpStatusCode unknownStatus, string unknownBody) =
                await W4AuditRawLoginAsync(httpA, "W4AUDIT-UNKNOWN-9911", "directeur", Password);
            Assert.Equal(HttpStatusCode.Unauthorized, unknownStatus);
            checkedTexts.Add(unknownBody);

            (HttpStatusCode invalidStatus, string invalidBody) =
                await W4AuditRawLoginAsync(httpA, "W4AUDIT_BAD-9911", "directeur", Password);
            Assert.Equal(HttpStatusCode.BadRequest, invalidStatus);
            checkedTexts.Add(invalidBody);

            using var foreignHttp = host.GetTestClient();
            var foreign = new Pencil2HttpPilotClient(foreignHttp)
            {
                AppVersion = Pencil2HttpHeaders.SyntheticTenantVersion,
                SchoolCode = "DEMO-B",
                SessionToken = pilotA.SessionToken
            };
            foreign.SetDestination(CycleCodes.Collegial, Year);
            var crossSchool = await Assert.ThrowsAsync<Pencil2ApiException>(
                () => foreign.ListStudentsAsync(new(Year)));
            checkedTexts.Add(crossSchool.ToString());

            // A handled error that the production exception handler also logs.
            var missingUser = await Assert.ThrowsAsync<Pencil2ApiException>(
                () => pilotA.SetUserRoleAsync(9999, new("censeur", 0), "w4audit-missing-user"));
            checkedTexts.Add(missingUser.ToString());

            foreach (string path in new[] { "/healthz", "/readyz" })
            {
                using HttpResponseMessage health = await httpA.GetAsync(path);
                Assert.Equal(HttpStatusCode.OK, health.StatusCode);
                checkedTexts.Add(await health.Content.ReadAsStringAsync());
            }

            IServiceProvider services = host.Services;
            checkedTexts.Add(JsonSerializer.Serialize(
                await services.GetRequiredService<MonitoringMetrics>().ReadAsync(), W4AuditJsonOptions));
            checkedTexts.Add(JsonSerializer.Serialize(
                services.GetRequiredService<OfficeMetrics>().Read(), W4AuditJsonOptions));
            checkedTexts.Add(JsonSerializer.Serialize(
                services.GetRequiredService<RequestDbMetrics>().Read(), W4AuditJsonOptions));
            checkedTexts.Add(JsonSerializer.Serialize(
                services.GetRequiredService<MonitoringPerformance>().Read(), W4AuditJsonOptions));
            checkedTexts.Add(JsonSerializer.Serialize(
                services.GetRequiredService<MonitoringJobsReader>().Read(), W4AuditJsonOptions));

            // The logged error path must actually have been exercised.
            Assert.True(logs.HasApiExceptionHandlerLine,
                "T25 must exercise the logged ApiExceptionHandler path.");

            string operational = string.Join("\n", checkedTexts) + "\n" + logs.Text;
            string?[] secrets =
            [
                markerA, markerB, markerSchoolA, markerSchoolB, "W4A101", "W4B101",
                "W4AUDIT-WRONGPW-9911", "W4AUDIT-UNKNOWN-9911", "W4AUDIT_BAD-9911",
                NameA, NameB, Password, pilotA.SessionToken, pilotB.SessionToken
            ];
            foreach (string? secret in secrets)
            {
                if (!string.IsNullOrEmpty(secret))
                {
                    Assert.DoesNotContain(secret, operational, StringComparison.Ordinal);
                }
            }
        }
        finally
        {
            if (host is not null)
            {
                await host.DisposeAsync();
            }

            root.Delete(recursive: true);
        }
    }

    // ------------------------------------------------------------------
    // T29: while the synthetic host serves both schools, the router, support
    // and appender registry roles are denied every audit/tenant mutation;
    // each denial is then recorded through the append-only audit role and
    // read back through the support role, with tenants untouched.
    // ------------------------------------------------------------------

    [PostgreSql19Fact]
    public Task Wave4AuditT29SupportAndRouterTamperingDeniedWhileHostServesAndDeniedAttemptsAreAudited() =>
        WithSchoolsAsync(async (db, host, _, _) =>
        {
            using var httpA = host.GetTestClient();
            var pilotA = await LoginSchoolAsync(httpA, "DEMO-A", db.IdA);
            Guid operationId = Guid.NewGuid();

            await W4AuditExecuteAsync(db.RegistryAppender, """
                INSERT INTO registry.audit_events
                    (operation_id, tenant_id, actor, action, reason, outcome, error_code)
                VALUES ($1, $2, $3, $4, $5, $6, $7)
                """,
                W4AuditUuidParameter(operationId), W4AuditUuidParameter(db.IdA),
                W4AuditTextParameter("w4audit-reviewer"), W4AuditTextParameter("W4Audit.probe"),
                W4AuditTextParameter("synthetic host-level T29 check"),
                W4AuditTextParameter("probe-outcome"),
                new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = DBNull.Value });

            long generationBefore = await W4AuditScalarLongAsync(db.RegistryAdmin,
                "SELECT access_generation FROM registry.tenants WHERE tenant_id = $1",
                W4AuditUuidParameter(db.IdA));

            await using var writer = NpgsqlDataSource.Create(db.RegistryAppender);
            var channel = new RegistryAuditChannel(writer);
            async Task W4AuditTamperAsync(string account, RegistryAuditChannel.Change action)
            {
                await using var connection = new NpgsqlConnection(account);
                await connection.OpenAsync();
                await using var transaction = await connection.BeginTransactionAsync();
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = action switch
                {
                    RegistryAuditChannel.Change.Update =>
                        "UPDATE registry.audit_events SET outcome = 'tampered' WHERE operation_id = $1",
                    RegistryAuditChannel.Change.Delete => "DELETE FROM registry.audit_events WHERE operation_id = $1",
                    RegistryAuditChannel.Change.Truncate => "TRUNCATE registry.audit_events",
                    _ => throw new ArgumentOutOfRangeException(nameof(action)),
                };
                if (action != RegistryAuditChannel.Change.Truncate)
                {
                    command.Parameters.Add(W4AuditUuidParameter(operationId));
                }
                await W4AuditDeniedAsync(() =>
                    channel.ExecuteAsync(command, operationId, db.IdA, action, CancellationToken.None));
                await transaction.RollbackAsync();
            }

            foreach (string account in new[] { db.RegistryReader, db.RegistrySupport, db.RegistryAppender })
            {
                foreach (var action in Enum.GetValues<RegistryAuditChannel.Change>())
                {
                    await W4AuditTamperAsync(account, action);
                }
            }

            await W4AuditDeniedAsync(() => W4AuditExecuteAsync(db.RegistryReader,
                "UPDATE registry.tenants SET status = 'Suspended' WHERE tenant_id = $1",
                W4AuditUuidParameter(db.IdA)));
            await W4AuditDeniedAsync(() => W4AuditExecuteAsync(db.RegistryReader,
                "DELETE FROM registry.tenants WHERE tenant_id = $1",
                W4AuditUuidParameter(db.IdA)));
            await W4AuditDeniedAsync(() => W4AuditExecuteAsync(
                db.RegistrySupport, "SELECT credential_ref FROM registry.routing"));
            await W4AuditDeniedAsync(() => W4AuditScalarLongAsync(
                db.RegistryAppender, "SELECT count(*) FROM registry.audit_events"));
            await W4AuditDeniedConnectAsync(W4AuditWithDatabase(db.SchoolA, db.RegistryDatabaseName));
            await W4AuditDeniedConnectAsync(W4AuditWithDatabase(db.SchoolB, db.RegistryDatabaseName));

            Assert.Equal("probe-outcome", await W4AuditScalarStringAsync(db.RegistrySupport,
                "SELECT outcome FROM registry.audit_events WHERE operation_id = $1 AND action = 'W4Audit.probe'",
                W4AuditUuidParameter(operationId)));
            Assert.Equal(1L, await W4AuditScalarLongAsync(db.RegistrySupport, """
                SELECT count(*) FROM registry.audit_events
                WHERE operation_id = $1 AND outcome = 'probe-outcome'
                """, W4AuditUuidParameter(operationId)));
            Assert.Equal(9L, await W4AuditScalarLongAsync(db.RegistrySupport, """
                SELECT count(DISTINCT (actor, action)) FROM registry.audit_events
                WHERE operation_id = $1 AND tenant_id = $2 AND reason = 'RegistryAccessDenied'
                  AND outcome = 'Denied' AND error_code = '42501' AND occurred_at_utc IS NOT NULL
                """, W4AuditUuidParameter(operationId), W4AuditUuidParameter(db.IdA)));

            Assert.Equal(generationBefore, await W4AuditScalarLongAsync(db.RegistryAdmin,
                "SELECT access_generation FROM registry.tenants WHERE tenant_id = $1",
                W4AuditUuidParameter(db.IdA)));
            Assert.Equal("Active", await W4AuditScalarStringAsync(db.RegistryAdmin,
                "SELECT status FROM registry.tenants WHERE tenant_id = $1",
                W4AuditUuidParameter(db.IdA)));
            Assert.Equal(db.IdA, (await pilotA.GetMeAsync()).School?.TenantId);

            using var httpB = host.GetTestClient();
            var pilotB = await LoginSchoolAsync(httpB, "DEMO-B", db.IdB);
            Assert.Equal(db.IdB, (await pilotB.GetMeAsync()).School?.TenantId);
        });

    // ------------------------------------------------------------------
    // W4Audit helpers
    // ------------------------------------------------------------------

    private static async Task<WebApplication> W4AuditStartHostAsync(
        MultiSchoolFixture db, TestCredentials credentials, string storageRoot,
        W4AuditLogSink? logs = null, bool monitoring = false, int? sourceLimit = null)
    {
        var builder = WebApplication.CreateSlimBuilder(
            new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        if (sourceLimit.HasValue)
        {
            builder.Configuration["Server:AuthRateLimitPermitLimit"] = sourceLimit.Value.ToString(CultureInfo.InvariantCulture);
        }
        builder.Configuration["InputProtection:DeploymentId"] = Guid.NewGuid().ToString();
        builder.Configuration["InputProtection:MasterKey"] = Convert.ToBase64String(
            System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        builder.Configuration["InputProtection:Enabled:students-movement"] = "true";
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Information);
        if (logs is not null)
        {
            builder.Logging.AddProvider(logs);
        }

        builder.Services.AddSingleton<TimeProvider>(new FixedClock());
        if (monitoring)
        {
            builder.Services.AddExceptionHandler<ApiExceptionHandler>();
            builder.Services.AddProblemDetails();
            builder.Services.AddMonitoringMetrics();
        }

        var host = SyntheticSchoolHost.Build(builder, db.RegistryReader, credentials, storageRoot);
        try
        {
            await host.StartAsync();
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private static async Task<Pencil2HttpPilotClient> W4AuditLoginAsync(
        HttpClient http, string code, Guid expectedTenant)
    {
        var pilot = new Pencil2HttpPilotClient(http)
        {
            AppVersion = Pencil2HttpHeaders.SyntheticTenantVersion,
            SchoolCode = code
        };
        var response = await pilot.LoginAsync(new("directeur", Password));
        Assert.Equal(expectedTenant, response.Session.School?.TenantId);
        Assert.Equal("DEMO-12", response.Session.School?.LoginCode);
        pilot.SetDestination(CycleCodes.Collegial, Year);
        Assert.Equal(expectedTenant, (await pilot.GetMeAsync()).School?.TenantId);
        return pilot;
    }

    private static async Task<(HttpStatusCode Status, string Body)> W4AuditRawLoginAsync(
        HttpClient http, string code, string userName, string password)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login");
        request.Headers.TryAddWithoutValidation(
            Pencil2HttpHeaders.AppVersion, Pencil2HttpHeaders.SyntheticTenantVersion);
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, code);
        request.Content = JsonContent.Create(new LoginRequest(userName, password));
        using HttpResponseMessage response = await http.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test-only helper; the single call site passes a fixed synthetic SQL string and values go through parameters.")]
    private static async Task W4AuditPlantStudentAsync(
        string admin, int id, string code, string fullName, string school)
    {
        await using var connection = new NpgsqlConnection(admin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            INSERT INTO students(id,code,full_name,birth_place,section,level,school_name,school_year,
                status,registration_type,cycle_code,created_at,updated_at)
            VALUES (@id,@code,@name,'','1APIC-1','1AC',@school,'2026/2027','active','new',
                'secondary_collegial','2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z')
            """, connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("code", code);
        command.Parameters.AddWithValue("name", fullName);
        command.Parameters.AddWithValue("school", school);
        await command.ExecuteNonQueryAsync();
    }

    private static NpgsqlParameter W4AuditUuidParameter(Guid value) =>
        new() { NpgsqlDbType = NpgsqlDbType.Uuid, Value = value };

    private static NpgsqlParameter W4AuditTextParameter(string value) =>
        new() { NpgsqlDbType = NpgsqlDbType.Text, Value = value };

    private static string W4AuditWithDatabase(string connectionString, string databaseName)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString) { Database = databaseName };
        return builder.ConnectionString;
    }

    private static async Task<PostgresException> W4AuditDeniedAsync(Func<Task> action)
    {
        PostgresException denied = await Assert.ThrowsAsync<PostgresException>(action);
        Assert.Equal("42501", denied.SqlState);
        return denied;
    }

    private static async Task W4AuditDeniedConnectAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        PostgresException denied =
            await Assert.ThrowsAsync<PostgresException>(() => connection.OpenAsync());
        Assert.Equal("42501", denied.SqlState);
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test-only helper; every call site passes a fixed synthetic SQL string and values go through parameters.")]
    private static async Task W4AuditExecuteAsync(
        string connectionString, string sql, params NpgsqlParameter[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (NpgsqlParameter parameter in parameters)
        {
            command.Parameters.Add(parameter);
        }

        await command.ExecuteNonQueryAsync();
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test-only helper; every call site passes a fixed synthetic SQL string and values go through parameters.")]
    private static async Task<object?> W4AuditScalarAsync(
        string connectionString, string sql, params NpgsqlParameter[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (NpgsqlParameter parameter in parameters)
        {
            command.Parameters.Add(parameter);
        }

        return await command.ExecuteScalarAsync();
    }

    private static async Task<long> W4AuditScalarLongAsync(
        string connectionString, string sql, params NpgsqlParameter[] parameters) =>
        Convert.ToInt64(
            await W4AuditScalarAsync(connectionString, sql, parameters),
            CultureInfo.InvariantCulture);

    private static async Task<string> W4AuditScalarStringAsync(
        string connectionString, string sql, params NpgsqlParameter[] parameters) =>
        Assert.IsType<string>(await W4AuditScalarAsync(connectionString, sql, parameters));

    private sealed class W4AuditLogSink : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _lines = new();

        internal string Text => string.Join("\n", _lines);

        internal bool HasApiExceptionHandlerLine =>
            _lines.Any(line => line.Contains("ApiExceptionHandler", StringComparison.Ordinal));

        public ILogger CreateLogger(string categoryName) =>
            new W4AuditLogger(categoryName, _lines);

        public void Dispose()
        {
        }

        private sealed class W4AuditLogger(
            string categoryName, ConcurrentQueue<string> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                string message;
                try
                {
                    message = formatter(state, exception);
                }
                catch
                {
                    message = state?.ToString() ?? string.Empty;
                }

                lines.Enqueue($"{categoryName} {logLevel} {message} {exception}");
            }
        }
    }
}
