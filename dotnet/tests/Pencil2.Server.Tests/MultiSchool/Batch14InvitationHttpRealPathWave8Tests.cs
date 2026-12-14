using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Contracts;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Auth;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy.Invitations;
using Pencil2.Server.Tenancy.Routing;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Wave-8 real-path invitation tests (feature 14): HTTP invitation
/// endpoints wired to the live port adapter against PostgreSQL 19 (SCRAM
/// lab, synthetic DEMO-A/DEMO-B tenants only). Each test provisions a fresh
/// <see cref="MultiSchoolFixture"/> (empty registry tenants, two migrated
/// empty school databases), seeds AwaitingActivation tenants, applies the
/// coordinator invitations migration file, and inserts fingerprint-only
/// invitation rows exactly as the operator issuance path would. No
/// production data, no production connection, feature gate stays off in
/// production composition — the host here enables it only for the test
/// process.
/// </summary>
public sealed class Batch14InvitationHttpRealPathWave8Tests
{
    private const string PasswordSentinelA = "Wave8SyntheticPasswordA1!";
    private const string PasswordLoserMarker = "Wave8SyntheticLoserPassword2!";
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 8, 0, 0, TimeSpan.Zero);

    [MultiSchoolPostgreSqlFact]
    public async Task PreviewThenActivateHappyPathLeavesNoSecretsAndActivatesTenant()
    {
        await using Scenario scenario = await Scenario.CreateAsync();
        string token = await scenario.IssueTokenAsync(scenario.TenantA, scenario.Now);

        HttpResponseMessage previewResponse = await scenario.PostPreviewAsync("DEMO-A", token);
        string previewBody = await previewResponse.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, previewResponse.StatusCode);
        InvitationPreviewResponse preview =
            JsonSerializer.Deserialize<InvitationPreviewResponse>(previewBody, WebJson)!;
        Assert.Equal(scenario.TenantA, preview.TenantId);
        Assert.Equal("DEMO-A", preview.LoginCode);
        Assert.Equal("Demo A School", preview.SchoolDisplayName);
        Assert.DoesNotContain(token, previewBody, StringComparison.Ordinal);
        Assert.DoesNotContain("SessionToken", previewBody, StringComparison.OrdinalIgnoreCase);

        // Preview reserves/consumes nothing: still Issued, still awaiting.
        Assert.Equal("Issued", await scenario.InvitationStatusAsync(scenario.TenantA));
        Assert.Equal("AwaitingActivation", await scenario.TenantStatusAsync(scenario.TenantA));

        HttpResponseMessage activateResponse = await scenario.PostActivateAsync(
            "DEMO-A", token, "activate-op-happy", PasswordSentinelA);
        string activateBody = await activateResponse.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, activateResponse.StatusCode);
        InvitationActivationResponse receipt =
            JsonSerializer.Deserialize<InvitationActivationResponse>(activateBody, WebJson)!;
        Assert.Equal(InvitationTenantStatuses.Active, receipt.Status);
        Assert.Equal(scenario.TenantA, receipt.TenantId);
        Assert.Equal("directeur", receipt.UserName);
        Assert.True(receipt.UserId > 0);
        Assert.DoesNotContain(token, activateBody, StringComparison.Ordinal);
        Assert.DoesNotContain(PasswordSentinelA, activateBody, StringComparison.Ordinal);
        Assert.DoesNotContain("session", activateBody, StringComparison.OrdinalIgnoreCase);

        UserAccount directeur = Assert.Single(await Scenario.UsersAsync(scenario.FactoryA));
        Assert.Equal(receipt.UserId, directeur.Id);
        Assert.Equal("directeur", directeur.Role);
        Assert.False(directeur.MustChangePassword);
        Assert.True(scenario.Hasher.Verify(PasswordSentinelA, directeur.PasswordHash));
        Assert.Equal("Active", await scenario.TenantStatusAsync(scenario.TenantA));
        Assert.Equal("Consumed", await scenario.InvitationStatusAsync(scenario.TenantA));
        Assert.Equal("AwaitingActivation", await scenario.TenantStatusAsync(scenario.TenantB));

        // Fingerprint only at rest; secrets absent from registry+audit text and logs.
        string registryText = await scenario.RegistryTextAsync();
        Assert.DoesNotContain(token, registryText, StringComparison.Ordinal);
        Assert.DoesNotContain(PasswordSentinelA, registryText, StringComparison.Ordinal);
        string fingerprint = await scenario.FingerprintAsync(scenario.TenantA);
        Assert.Equal(64, fingerprint.Length);
        Assert.All(fingerprint, c => Assert.True(
            (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'),
            "Stored fingerprint must be lowercase hex."));
        string schoolAudit = await Scenario.SchoolAuditTextAsync(scenario.FactoryA);
        Assert.DoesNotContain(token, schoolAudit, StringComparison.Ordinal);
        Assert.DoesNotContain(PasswordSentinelA, schoolAudit, StringComparison.Ordinal);
        Assert.DoesNotContain(token, scenario.LogText, StringComparison.Ordinal);
        Assert.DoesNotContain(PasswordSentinelA, scenario.LogText, StringComparison.Ordinal);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task ConcurrentActivationsSixteenAttemptsHaveExactlyOneWinner()
    {
        await using Scenario scenario = await Scenario.CreateAsync();
        string token = await scenario.IssueTokenAsync(scenario.TenantA, scenario.Now);

        Task<(HttpStatusCode Status, string Body, string Password)>[] attempts =
            Enumerable.Range(0, 16).Select(index =>
            {
                string password = index == 0 ? PasswordSentinelA : $"{PasswordLoserMarker}{index}";
                return ActivateAttemptAsync(scenario, token, $"concurrent-op-{index}", password);
            }).ToArray();
        (HttpStatusCode Status, string Body, string Password)[] results =
            await Task.WhenAll(attempts);

        Assert.Equal(1, results.Count(r => r.Status == HttpStatusCode.OK));
        Assert.Equal(15, results.Count(r => r.Status == HttpStatusCode.Unauthorized));
        foreach ((_, string body, _) in results)
        {
            Assert.DoesNotContain(token, body, StringComparison.Ordinal);
        }

        // The winner is whichever operation reserved first — not necessarily
        // attempt zero. Its password stands; a loser's never lands.
        string winningPassword = results.Single(r => r.Status == HttpStatusCode.OK).Password;
        string losingPassword = results.First(r => r.Status == HttpStatusCode.Unauthorized).Password;
        UserAccount directeur = Assert.Single(await Scenario.UsersAsync(scenario.FactoryA));
        Assert.True(scenario.Hasher.Verify(winningPassword, directeur.PasswordHash));
        Assert.False(scenario.Hasher.Verify(losingPassword, directeur.PasswordHash));
        if (winningPassword != PasswordSentinelA)
        {
            Assert.False(scenario.Hasher.Verify(PasswordSentinelA, directeur.PasswordHash));
        }
        Assert.Equal("Active", await scenario.TenantStatusAsync(scenario.TenantA));
        Assert.Equal("Consumed", await scenario.InvitationStatusAsync(scenario.TenantA));
        Assert.Empty(await Scenario.UsersAsync(scenario.FactoryB));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task SameOperationResumeReturnsStableReceiptAndDifferentOperationIsRejected()
    {
        await using Scenario scenario = await Scenario.CreateAsync();
        string token = await scenario.IssueTokenAsync(scenario.TenantA, scenario.Now);

        HttpResponseMessage first = await scenario.PostActivateAsync(
            "DEMO-A", token, "resume-op-1", PasswordSentinelA);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        InvitationActivationResponse receipt1 = JsonSerializer.Deserialize<InvitationActivationResponse>(
            await first.Content.ReadAsStringAsync(), WebJson)!;
        string hashAfterFirst =
            Assert.Single(await Scenario.UsersAsync(scenario.FactoryA)).PasswordHash!;

        // Same operation id + same request resumes to the identical receipt.
        HttpResponseMessage resumed = await scenario.PostActivateAsync(
            "DEMO-A", token, "resume-op-1", PasswordSentinelA);
        Assert.Equal(HttpStatusCode.OK, resumed.StatusCode);
        InvitationActivationResponse receipt2 = JsonSerializer.Deserialize<InvitationActivationResponse>(
            await resumed.Content.ReadAsStringAsync(), WebJson)!;
        Assert.Equal(receipt1, receipt2);
        Assert.Equal(hashAfterFirst,
            Assert.Single(await Scenario.UsersAsync(scenario.FactoryA)).PasswordHash);

        // A different operation id (even with the winner's password) is uniformly refused.
        HttpResponseMessage intruder = await scenario.PostActivateAsync(
            "DEMO-A", token, "intruder-op-1", PasswordSentinelA);
        Assert.Equal(HttpStatusCode.Unauthorized, intruder.StatusCode);
        Assert.Equal(hashAfterFirst,
            Assert.Single(await Scenario.UsersAsync(scenario.FactoryA)).PasswordHash);
        Assert.Single(await Scenario.UsersAsync(scenario.FactoryA));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task CrossTenantAndInvalidTokensAreUniform401WithZeroEffects()
    {
        await using Scenario scenario = await Scenario.CreateAsync();
        string tokenA = await scenario.IssueTokenAsync(scenario.TenantA, scenario.Now);
        string tokenB = await scenario.IssueTokenAsync(scenario.TenantB, scenario.Now, "Demo B School");

        // Foreign presentations: A's token under B's code and vice versa.
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await scenario.PostPreviewAsync("DEMO-B", tokenA)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await scenario.PostActivateAsync("DEMO-B", tokenA, "cross-op-1", PasswordSentinelA)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await scenario.PostPreviewAsync("DEMO-A", tokenB)).StatusCode);

        Assert.Empty(await Scenario.UsersAsync(scenario.FactoryA));
        Assert.Empty(await Scenario.UsersAsync(scenario.FactoryB));
        Assert.Equal("AwaitingActivation", await scenario.TenantStatusAsync(scenario.TenantA));
        Assert.Equal("AwaitingActivation", await scenario.TenantStatusAsync(scenario.TenantB));
        // Owners' invitations untouched by foreign attempts (one audit failure each aside).
        Assert.Equal("Issued", await scenario.InvitationStatusAsync(scenario.TenantA));
        Assert.Equal("Issued", await scenario.InvitationStatusAsync(scenario.TenantB));

        // Unknown / expired / revoked / superseded all collapse to one 401 payload.
        // The clock advances so each inserted row is genuinely the current
        // invitation for A at preview time (expiry is exclusive).
        ApiErrorShape unknown = await scenario.PreviewErrorAsync("DEMO-A", Scenario.UnknownToken());
        // The partial unique index allows one outstanding invitation per
        // tenant: supersede the owner row before inserting the next case.
        await scenario.SupersedeOutstandingAsync(scenario.TenantA);
        string expiredToken = await scenario.IssueTokenAsync(
            scenario.TenantA, T0.AddHours(25), expiresAt: T0.AddHours(26));
        scenario.Clock.Now = T0.AddHours(27);
        ApiErrorShape expired = await scenario.PreviewErrorAsync("DEMO-A", expiredToken);
        await scenario.SupersedeOutstandingAsync(scenario.TenantA);
        ApiErrorShape revoked = await scenario.PreviewErrorAsync(
            "DEMO-A", await scenario.IssueTokenAsync(
                scenario.TenantA, T0.AddHours(28), status: "Revoked"));
        ApiErrorShape superseded = await scenario.PreviewErrorAsync(
            "DEMO-A", await scenario.IssueTokenAsync(
                scenario.TenantA, T0.AddHours(29), status: "Superseded"));
        Assert.Equal(unknown, expired);
        Assert.Equal(unknown, revoked);
        Assert.Equal(unknown, superseded);
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.Status);
        Assert.Equal(InvitationErrorCodes.InvalidInvitation, unknown.Code);

        // B still activates afterwards with a fresh token of its own.
        await scenario.SupersedeOutstandingAsync(scenario.TenantB);
        string freshTokenB = await scenario.IssueTokenAsync(
            scenario.TenantB, scenario.Clock.Now, "Demo B School");
        HttpResponseMessage activated = await scenario.PostActivateAsync(
            "DEMO-B", freshTokenB, "activate-b-op-1", PasswordSentinelA);
        Assert.Equal(HttpStatusCode.OK, activated.StatusCode);
        Assert.Single(await Scenario.UsersAsync(scenario.FactoryB));
        Assert.Empty(await Scenario.UsersAsync(scenario.FactoryA));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task LeastPrivilegeActivationRoleRunsTheFlowAndIsDeniedEverythingElse()
    {
        await using Scenario scenario = await Scenario.CreateAsync();
        string roleName = "p2w8act_" + Guid.NewGuid().ToString("N");
        string rolePassword = "SyntheticRole-" + Guid.NewGuid().ToString("N") + "!9a";
        try
        {
            string roleConnection = await scenario.CreateActivationRoleAsync(roleName, rolePassword);
            string token = await scenario.IssueTokenAsync(scenario.TenantA, scenario.Now);

            // Rebuild the host against the activation role for registry access.
            await scenario.RestartHostWithRegistryConnectionAsync(roleConnection);

            HttpResponseMessage preview = await scenario.PostPreviewAsync("DEMO-A", token);
            Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
            HttpResponseMessage activate = await scenario.PostActivateAsync(
                "DEMO-A", token, "role-op-1", PasswordSentinelA);
            Assert.Equal(HttpStatusCode.OK, activate.StatusCode);
            Assert.Single(await Scenario.UsersAsync(scenario.FactoryA));
            Assert.Equal("Active", await scenario.TenantStatusAsync(scenario.TenantA));

            // Denied: reroute a tenant, delete an invitation, read audit rows,
            // and connect to a school database with the registry-only role.
            await AssertDeniedAsync(roleConnection,
                "UPDATE registry.tenants SET database_name = 'pencil2_evil' WHERE tenant_id = '" + scenario.TenantA + "'");
            await AssertDeniedAsync(roleConnection, "DELETE FROM registry.invitations");
            await AssertDeniedAsync(roleConnection, "SELECT * FROM registry.audit_events LIMIT 1");

            string schoolConnection = WithDatabase(roleConnection, scenario.SchoolADatabaseName);
            await using (var school = new NpgsqlConnection(schoolConnection))
            {
                await Assert.ThrowsAnyAsync<NpgsqlException>(() => school.OpenAsync());
            }
        }
        finally
        {
            await scenario.DropRoleQuietlyAsync(roleName);
        }
    }

    private static async Task<(HttpStatusCode Status, string Body, string Password)> ActivateAttemptAsync(
        Scenario scenario, string token, string operationId, string password)
    {
        HttpResponseMessage response = await scenario.PostActivateAsync(
            "DEMO-A", token, operationId, password);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(), password);
    }

    private static string WithDatabase(string connectionString, string database)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString) { Database = database };
        return builder.ConnectionString;
    }

    private static async Task AssertDeniedAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        PostgresException ex = await Assert.ThrowsAsync<PostgresException>(
            () => command.ExecuteNonQueryAsync());
        Assert.Equal("42501", ex.SqlState);
    }

    private sealed record ApiErrorShape(HttpStatusCode Status, string Code, string Message, string FailureKind);

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class CapturingLogProvider(ConcurrentBag<string> lines) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, lines);

        public void Dispose()
        {
        }

        private sealed class CapturingLogger(string category, ConcurrentBag<string> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                string message = formatter(state, exception);
                lines.Add($"{category}|{logLevel}|{message}|{exception?.Message}");
            }
        }
    }

    private sealed class FakeCredentialResolver(IReadOnlyDictionary<string, string> byReference)
        : ITenantCredentialResolver
    {
        public Task<string> ResolveAsync(
            string clusterId, string credentialRef, long credentialVersion, CancellationToken ct) =>
            byReference.TryGetValue(credentialRef, out string? cs)
                ? Task.FromResult(cs)
                : throw new InvalidOperationException("Unknown synthetic credential reference.");
    }

    private sealed class Scenario : IAsyncDisposable
    {
        private Scenario(
            MultiSchoolFixture fixture,
            WebApplication app,
            MutableClock clock,
            ConcurrentBag<string> logLines)
        {
            Fixture = fixture;
            App = app;
            Clock = clock;
            LogLines = logLines;
            FactoryA = Pencil2DbContextFactory.CreatePostgreSql(fixture.AdminA);
            FactoryB = Pencil2DbContextFactory.CreatePostgreSql(fixture.AdminB);
            Hasher = new PasswordHasher();
        }

        public MultiSchoolFixture Fixture { get; }

        public WebApplication App { get; private set; }

        public MutableClock Clock { get; }

        public ConcurrentBag<string> LogLines { get; }

        public Pencil2DbContextFactory FactoryA { get; }

        public Pencil2DbContextFactory FactoryB { get; }

        public PasswordHasher Hasher { get; }

        public Guid TenantA => Fixture.IdA;

        public Guid TenantB => Fixture.IdB;

        public string SchoolADatabaseName => Fixture.SchoolADatabaseName;

        public DateTimeOffset Now => Clock.Now;

        public string LogText => string.Join("\n", LogLines);

        public static async Task<Scenario> CreateAsync()
        {
            MultiSchoolFixture fixture = await MultiSchoolFixture.CreateAsync();
            try
            {
                await SeedTenantAsync(fixture, fixture.IdA, "DEMO-A", "Demo A School",
                    fixture.SchoolADatabaseName, "wave8-ref-a");
                await SeedTenantAsync(fixture, fixture.IdB, "DEMO-B", "Demo B School",
                    fixture.SchoolBDatabaseName, "wave8-ref-b");
                await ApplyInvitationsMigrationAsync(fixture.RegistryAdmin);

                var clock = new MutableClock(T0);
                var logs = new ConcurrentBag<string>();
                var scenario = new Scenario(fixture, app: null!, clock, logs);
                scenario.App = await CreateHostAsync(
                    scenario, fixture.RegistryAdmin, logs);
                return scenario;
            }
            catch
            {
                await fixture.DisposeAsync();
                throw;
            }
        }

        public async Task RestartHostWithRegistryConnectionAsync(string registryConnection)
        {
            await App.DisposeAsync();
            App = await CreateHostAsync(this, registryConnection, LogLines);
        }

        public async ValueTask DisposeAsync()
        {
            await App.DisposeAsync();
            await Fixture.DisposeAsync();
        }

        public static string UnknownToken() => EncodeToken(RandomNumberGenerator.GetBytes(32));

        public async Task<string> IssueTokenAsync(
            Guid tenantId, DateTimeOffset issuedAtUtc,
            string displayName = "Demo A School",
            DateTimeOffset? expiresAt = null,
            string status = "Issued")
        {
            byte[] tokenBytes = RandomNumberGenerator.GetBytes(32);
            string token = EncodeToken(tokenBytes);
            string fingerprint = Convert.ToHexString(SHA256.HashData(tokenBytes)).ToLowerInvariant();
            string loginCode = tenantId == TenantA ? "DEMO-A" : "DEMO-B";
            await using var connection = new NpgsqlConnection(Fixture.RegistryAdmin);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO registry.invitations (
                    invitation_id, tenant_id, login_code_normalized, school_display_name,
                    delegator_reference, purpose, token_fingerprint_hex, status,
                    issued_at_utc, expires_at_utc)
                VALUES (@id, @tenant, @code, @name, 'wave8-delegator', 'first-director-activation',
                    @fp, @status, @issued, @expires)
                """;
            command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = Guid.NewGuid() });
            command.Parameters.Add(new NpgsqlParameter("tenant", NpgsqlDbType.Uuid) { Value = tenantId });
            command.Parameters.Add(new NpgsqlParameter("code", NpgsqlDbType.Text) { Value = loginCode });
            command.Parameters.Add(new NpgsqlParameter("name", NpgsqlDbType.Text) { Value = displayName });
            command.Parameters.Add(new NpgsqlParameter("fp", NpgsqlDbType.Text) { Value = fingerprint });
            command.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Text) { Value = status });
            command.Parameters.Add(new NpgsqlParameter("issued", NpgsqlDbType.TimestampTz) { Value = issuedAtUtc });
            command.Parameters.Add(new NpgsqlParameter("expires", NpgsqlDbType.TimestampTz)
            {
                Value = expiresAt ?? issuedAtUtc.AddHours(24),
            });
            await command.ExecuteNonQueryAsync();
            return token;
        }

        public async Task<HttpResponseMessage> PostPreviewAsync(string schoolCode, string token)
        {
            using HttpRequestMessage request = JsonRequest(
                "/api/v1/auth/invitations/preview", new InvitationPreviewRequest(token), schoolCode);
            return await App.GetTestServer().CreateClient().SendAsync(request);
        }

        public async Task<HttpResponseMessage> PostActivateAsync(
            string schoolCode, string token, string operationId, string password) =>
            await PostActivateAsync(schoolCode, new InvitationActivationRequest(
                token, operationId, "directeur", "Demo Director", null, password));

        public async Task<HttpResponseMessage> PostActivateAsync(
            string schoolCode, InvitationActivationRequest body)
        {
            using HttpRequestMessage request = JsonRequest(
                "/api/v1/auth/invitations/activate", body, schoolCode);
            return await App.GetTestServer().CreateClient().SendAsync(request);
        }

        public async Task<ApiErrorShape> PreviewErrorAsync(string schoolCode, string token)
        {
            HttpResponseMessage response = await PostPreviewAsync(schoolCode, token);
            string body = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain(token, body, StringComparison.Ordinal);
            ApiErrorResponse error = JsonSerializer.Deserialize<ApiErrorResponse>(body, WebJson)!;
            return new ApiErrorShape(
                response.StatusCode, error.Code, error.Message, error.FailureKind ?? string.Empty);
        }

        public static async Task<List<UserAccount>> UsersAsync(Pencil2DbContextFactory factory)
        {
            await using Pencil2DbContext db = factory.CreateDbContext();
            return await db.Users.AsNoTracking().ToListAsync();
        }

        public async Task SupersedeOutstandingAsync(Guid tenantId)
        {
            await using var connection = new NpgsqlConnection(Fixture.RegistryAdmin);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE registry.invitations SET status = 'Superseded'
                WHERE tenant_id = @tenant_id AND status IN ('Issued', 'Reserved')
                """;
            command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
            await command.ExecuteNonQueryAsync();
        }

        public async Task<string> TenantStatusAsync(Guid tenantId) =>
            await ScalarTextAsync(
                "SELECT status FROM registry.tenants WHERE tenant_id = @tenant_id",
                new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });

        public async Task<string> InvitationStatusAsync(Guid tenantId) =>
            await ScalarTextAsync("""
                SELECT status FROM registry.invitations
                WHERE tenant_id = @tenant_id ORDER BY issued_at_utc DESC LIMIT 1
                """, new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });

        public async Task<string> FingerprintAsync(Guid tenantId) =>
            await ScalarTextAsync("""
                SELECT token_fingerprint_hex FROM registry.invitations
                WHERE tenant_id = @tenant_id ORDER BY issued_at_utc DESC LIMIT 1
                """, new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });

        public async Task<string> RegistryTextAsync()
        {
            await using var connection = new NpgsqlConnection(Fixture.RegistryAdmin);
            await connection.OpenAsync();
            var parts = new List<string>();
            await using (var invitations = connection.CreateCommand())
            {
                invitations.CommandText = """
                    SELECT COALESCE(string_agg(
                        invitation_id::text || token_fingerprint_hex || status ||
                        COALESCE(reservation_operation_id, '') ||
                        COALESCE(consumed_operation_id, '') ||
                        COALESCE(account_creation_trace_id, ''), '|'), '')
                    FROM registry.invitations
                    """;
                parts.Add((string)(await invitations.ExecuteScalarAsync())!);
            }

            await using (var audit = connection.CreateCommand())
            {
                audit.CommandText = """
                    SELECT COALESCE(string_agg(
                        actor || action || reason || outcome || COALESCE(error_code, ''), '|'), '')
                    FROM registry.audit_events
                    """;
                parts.Add((string)(await audit.ExecuteScalarAsync())!);
            }

            return string.Join("\n", parts);
        }

        public static async Task<string> SchoolAuditTextAsync(Pencil2DbContextFactory factory)
        {
            await using Pencil2DbContext db = factory.CreateDbContext();
            List<string> rows = await db.AuditLog.AsNoTracking()
                .Select(a => (a.Reason ?? string.Empty) + "|" + (a.AfterJson ?? string.Empty)
                    + "|" + (a.BeforeJson ?? string.Empty))
                .ToListAsync();
            return string.Join("\n", rows);
        }

        public async Task<string> CreateActivationRoleAsync(string roleName, string password)
        {
            string quotedRole = QuoteIdentifier(roleName);
            string quotedPassword = "'" + password.Replace("'", "''", StringComparison.Ordinal) + "'";
            await using var connection = new NpgsqlConnection(Fixture.RegistryAdmin);
            await connection.OpenAsync();
            await using (var create = connection.CreateCommand())
            {
                create.CommandText = $"CREATE ROLE {quotedRole} LOGIN PASSWORD {quotedPassword}";
                await create.ExecuteNonQueryAsync();
            }

            await using (var grants = connection.CreateCommand())
            {
                grants.CommandText = $"""
                    GRANT CONNECT ON DATABASE {QuoteIdentifier(Fixture.RegistryDatabaseName)} TO {quotedRole};
                    GRANT USAGE ON SCHEMA registry TO {quotedRole};
                    GRANT SELECT ON registry.routing TO {quotedRole};
                    GRANT SELECT (tenant_id, login_code_normalized, display_name, status)
                        ON registry.tenants TO {quotedRole};
                    GRANT UPDATE (status) ON registry.tenants TO {quotedRole};
                    GRANT SELECT, INSERT, UPDATE ON registry.invitations TO {quotedRole};
                    GRANT INSERT ON registry.audit_events TO {quotedRole};
                    """;
                await grants.ExecuteNonQueryAsync();
            }

            var builder = new NpgsqlConnectionStringBuilder(Fixture.RegistryAdmin)
            {
                Username = roleName,
                Password = password,
                Database = Fixture.RegistryDatabaseName,
                Pooling = false,
            };
            return builder.ConnectionString;
        }

        public async Task DropRoleQuietlyAsync(string roleName)
        {
            try
            {
                await using var connection = new NpgsqlConnection(Fixture.RegistryAdmin);
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = $"DROP ROLE IF EXISTS {QuoteIdentifier(roleName)}";
                await command.ExecuteNonQueryAsync();
            }
            catch (Exception)
            {
                // Best-effort cleanup of a synthetic lab role; fixture disposal follows.
            }
        }

        private async Task<string> ScalarTextAsync(string sql, NpgsqlParameter parameter)
        {
            await using var connection = new NpgsqlConnection(Fixture.RegistryAdmin);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.Add(parameter);
            return (string)(await command.ExecuteScalarAsync())!;
        }

        private static async Task<WebApplication> CreateHostAsync(
            Scenario scenario, string registryConnection, ConcurrentBag<string> logs)
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Logging.AddProvider(new CapturingLogProvider(logs));
            builder.Configuration["Server:AuthRateLimitPermitLimit"] = "100000";
            builder.Configuration["Server:AuthRateLimitWindowSeconds"] = "60";
            AuthEndpointProtection.Add(builder);
            builder.Services.AddInvitationActivationServices(options => options.Enabled = true);
            var credentials = new FakeCredentialResolver(
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["wave8-ref-a"] = scenario.Fixture.AdminA,
                    ["wave8-ref-b"] = scenario.Fixture.AdminB,
                });
            builder.Services.AddSingleton<ITenantCredentialResolver>(credentials);
            var registrySource = NpgsqlDataSource.Create(WithPoolingOff(registryConnection));
            IInvitationTenantDestinationResolver resolver = new LimitedInvitationDestinationResolver(
                registrySource,
                credentials,
                // Arrangement attestation: the fixture provisions brand-new
                // empty school databases (asserted empty by arrangement).
                (_, _) => Task.FromResult(true));
            builder.Services.AddSingleton<IInvitationTenantDestinationResolver>(resolver);
            builder.Services.AddSingleton<IInvitationActivationPort>(
                new InvitationActivationPortAdapter(
                    resolver, registrySource, new PasswordHasher(), scenario.Clock));
            builder.Services.AddProblemDetails();
            WebApplication app = builder.Build();
            app.UseExceptionHandler();
            app.UseRateLimiter();
            app.MapInvitationEndpoints();
            await app.StartAsync();
            return app;
        }

        private static string WithPoolingOff(string connectionString)
        {
            var builder = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false };
            return builder.ConnectionString;
        }

        private static HttpRequestMessage JsonRequest(string path, object body, string? schoolCode)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, path)
            {
                Content = JsonContent.Create(body, options: WebJson),
            };
            if (schoolCode is not null)
            {
                request.Headers.TryAddWithoutValidation(
                    Pencil2.Contracts.Pencil2HttpHeaders.SchoolCode, schoolCode);
            }

            return request;
        }

        private static string EncodeToken(byte[] tokenBytes) =>
            Convert.ToBase64String(tokenBytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private static string QuoteIdentifier(string identifier) =>
            "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

        private static async Task SeedTenantAsync(
            MultiSchoolFixture fixture, Guid tenantId, string loginCode,
            string displayName, string databaseName, string credentialRef)
        {
            await using var connection = new NpgsqlConnection(fixture.RegistryAdmin);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO registry.tenants (
                    tenant_id, login_code_normalized, tenant_kind, display_name,
                    status, cluster_id, database_name, credential_ref, credential_version)
                VALUES (@tenant_id, @login_code, 'Demo', @display_name,
                    'AwaitingActivation', @cluster, @database_name, @ref, 1)
                """;
            command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
            command.Parameters.Add(new NpgsqlParameter("login_code", NpgsqlDbType.Text) { Value = loginCode });
            command.Parameters.Add(new NpgsqlParameter("display_name", NpgsqlDbType.Text) { Value = displayName });
            command.Parameters.Add(new NpgsqlParameter("cluster", NpgsqlDbType.Text)
            {
                Value = MultiSchoolFixture.SyntheticClusterId,
            });
            command.Parameters.Add(new NpgsqlParameter("database_name", NpgsqlDbType.Text)
            {
                Value = databaseName,
            });
            command.Parameters.Add(new NpgsqlParameter("ref", NpgsqlDbType.Text) { Value = credentialRef });
            await command.ExecuteNonQueryAsync();
        }

        private static async Task ApplyInvitationsMigrationAsync(string registryAdmin)
        {
            string sql = File.ReadAllText(FindInvitationsMigration());
            await using var connection = new NpgsqlConnection(registryAdmin);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        private static string FindInvitationsMigration()
        {
            // Explicit override for isolated --artifacts-path runs whose
            // output tree sits outside the repo (upward search cannot find it).
            string? overridePath = Environment.GetEnvironmentVariable("PENCIL2_INVITATIONS_MIGRATION_SQL");
            if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath))
            {
                return overridePath;
            }

            // Search upward from both the test output directory (normal repo
            // layout) and the process working directory.
            foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                DirectoryInfo? dir = new(start);
                while (dir is not null)
                {
                    string candidate = Path.Combine(
                        dir.FullName, "src", "Pencil2.Migrator", "Schools", "Invitations",
                        "registry-invitations-migration.sql.txt");
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }

                    string dotnetCandidate = Path.Combine(
                        dir.FullName, "dotnet", "src", "Pencil2.Migrator", "Schools", "Invitations",
                        "registry-invitations-migration.sql.txt");
                    if (File.Exists(dotnetCandidate))
                    {
                        return dotnetCandidate;
                    }

                    dir = dir.Parent;
                }
            }

            throw new InvalidOperationException("registry-invitations-migration.sql.txt was not found above the test output directory.");
        }
    }
}
