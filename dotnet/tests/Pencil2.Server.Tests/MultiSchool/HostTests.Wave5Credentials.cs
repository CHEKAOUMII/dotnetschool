using Pencil2.Server.Security;
using System.Collections.Concurrent;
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
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Grading;
using Pencil2.Server.Monitoring;
using Pencil2.Server.Reliability;
using Pencil2.Server.Tenancy;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

// Wave-5 batch 10 (spec 3.2 step 6, acceptance T30): the temporary password
// expires after 72 hours, reissue revokes the previous secret and every
// password-change reference bound to it, two concurrent change attempts yield
// exactly one winner, and no secret reaches logs, error reports or stored
// operational rows. Synthetic host, registry and two school databases over
// HTTP, with a settable clock so the expiry boundary is exact.
public sealed partial class HostTests
{
    private const string W5CredCodeA = "DEMO-A";
    private const string W5CredCodeB = "DEMO-B";

    private static readonly DateTimeOffset W5CredT0 =
        new(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);

    private static readonly JsonSerializerOptions W5CredJsonOptions =
        new(JsonSerializerDefaults.Web);

    [PostgreSql19Fact]
    public Task Wave5T30TemporaryPasswordExpiresAt72HoursIndependentlyPerSchool() =>
        W5CredWithSchoolsAsync(async (db, host, clock, _, _) =>
        {
            using HttpClient http = host.GetTestClient();
            Pencil2HttpPilotClient pilotA = await LoginSchoolAsync(http, W5CredCodeA, db.IdA);
            using HttpClient httpB = host.GetTestClient();
            Pencil2HttpPilotClient pilotB = await LoginSchoolAsync(httpB, W5CredCodeB, db.IdB);

            const string tempA = "W5TempAlpha#901";
            const string tempB1 = "W5TempBeta#902";
            const string tempB2 = "W5TempBeta2#903";
            const string newB = "W5FinalBeta#905";

            long tempUserA = await W5CredCreateTempUserAsync(pilotA, "temp-user", tempA, "w5cred-create-a");
            long tempUserB = await W5CredCreateTempUserAsync(pilotB, "temp-user", tempB1, "w5cred-create-b");

            // Creation stamps the 72-hour deadline in each school's own database.
            Assert.Equal("2026-12-16T10:00:00.000Z", await W5CredColumnExpiryAsync(db.AdminA, tempUserA));
            Assert.Equal("2026-12-16T10:00:00.000Z", await W5CredColumnExpiryAsync(db.AdminB, tempUserB));
            string hashA = await W5CredHashAsync(db.AdminA, tempUserA);

            // Within validity the account demands the mandatory change.
            _ = await W5CredLoginReferenceAsync(http, W5CredCodeA, "temp-user", tempA);

            // Reissuing B's column credential at T0+1h moves only B's deadline.
            clock.Set(W5CredT0.AddHours(1));
            pilotB = await LoginSchoolAsync(httpB, W5CredCodeB, db.IdB);
            long revisionB = (await pilotB.GetUserByIdAsync(tempUserB))!.Revision;
            await pilotB.ResetUserPasswordAsync(
                tempUserB, new ResetUserPasswordRequest(tempB2, revisionB), "w5cred-reissue-b");
            Assert.Equal("2026-12-16T11:00:00.000Z", await W5CredColumnExpiryAsync(db.AdminB, tempUserB));
            Assert.Equal("2026-12-16T10:00:00.000Z", await W5CredColumnExpiryAsync(db.AdminA, tempUserA));

            // One minute before A's deadline the temporary password still works,
            clock.Set(W5CredT0.AddHours(72).AddMinutes(-1));
            string referenceA = await W5CredLoginReferenceAsync(http, W5CredCodeA, "temp-user", tempA);
            // At the deadline instant itself the credential is expired: sign-in
            // and change both refuse it, issue no reference, and store nothing new.
            clock.Set(W5CredT0.AddHours(72));
            (HttpStatusCode expiredStatus, string expiredBody) =
                await W5CredLoginAsync(http, W5CredCodeA, "temp-user", tempA);
            Assert.Equal(HttpStatusCode.Unauthorized, expiredStatus);
            ApiErrorResponse expiredError = W5CredError(expiredBody);
            Assert.Equal(LoginService.TemporaryPasswordExpiredCode, expiredError.Code);
            Assert.Null(expiredError.PasswordChangeReference);

            (HttpStatusCode changeStatus, string changeBody) = await W5CredChangeAsync(
                http, W5CredCodeA, "temp-user", tempA, "W5FinalAlpha#907", referenceA);
            Assert.Equal(HttpStatusCode.Unauthorized, changeStatus);
            Assert.Equal(
                LoginService.TemporaryPasswordExpiredCode, W5CredError(changeBody).Code);

            Assert.Equal(hashA, await W5CredHashAsync(db.AdminA, tempUserA));
            Assert.True((await W4AuthUserStateAsync(db.AdminA, tempUserA)).MustChangePassword);
            Assert.Equal("2026-12-16T10:00:00.000Z", await W5CredColumnExpiryAsync(db.AdminA, tempUserA));

            // B's reissued credential (deadline T0+73h) is unaffected at T0+72h.
            string referenceB = await W5CredLoginReferenceAsync(http, W5CredCodeB, "temp-user", tempB2);
            (HttpStatusCode bStatus, _) = await W5CredChangeAsync(
                http, W5CredCodeB, "temp-user", tempB2, newB, referenceB);
            Assert.Equal(HttpStatusCode.OK, bStatus);
            Assert.Null(await W5CredColumnExpiryAsync(db.AdminB, tempUserB));

            (HttpStatusCode oldBStatus, string oldBBody) =
                await W5CredLoginAsync(http, W5CredCodeB, "temp-user", tempB1);
            Assert.Equal(HttpStatusCode.Unauthorized, oldBStatus);
            Assert.Equal("INVALID_CREDENTIALS", W5CredError(oldBBody).Code);

            (HttpStatusCode aStatus, _) = await W5CredLoginAsync(http, W5CredCodeA, "directeur", Password);
            Assert.Equal(HttpStatusCode.OK, aStatus);
        });

    [PostgreSql19Fact]
    public Task Wave5T30ReissueRevokesPreviousSecretAndChangeReferences() =>
        W5CredWithSchoolsAsync(async (db, host, clock, _, _) =>
        {
            using HttpClient http = host.GetTestClient();
            Pencil2HttpPilotClient pilotA = await LoginSchoolAsync(http, W5CredCodeA, db.IdA);
            using HttpClient httpB = host.GetTestClient();
            Pencil2HttpPilotClient pilotB = await LoginSchoolAsync(httpB, W5CredCodeB, db.IdB);

            const string temp1 = "W5ReissueOne#911";
            const string temp2 = "W5ReissueTwo#912";
            const string finalPassword = "W5ReissuedFinal#913";
            const string tempB = "W5ReissueBeta#914";

            long userA = await W5CredCreateTempUserAsync(pilotA, "temp-user", temp1, "w5cred2-create-a");
            long userB = await W5CredCreateTempUserAsync(pilotB, "temp-user", tempB, "w5cred2-create-b");
            string hash1 = await W5CredHashAsync(db.AdminA, userA);
            string reference1 = await W5CredLoginReferenceAsync(http, W5CredCodeA, "temp-user", temp1);

            clock.Set(W5CredT0.AddMinutes(1));
            long revisionA = (await pilotA.GetUserByIdAsync(userA))!.Revision;
            await pilotA.ResetUserPasswordAsync(
                userA, new ResetUserPasswordRequest(temp2, revisionA), "w5cred2-reissue-a");

            // Reissue replaced the hash and restarted the 72-hour window in A only.
            string hash2 = await W5CredHashAsync(db.AdminA, userA);
            Assert.NotEqual(hash1, hash2);
            Assert.Equal("2026-12-16T10:01:00.000Z", await W5CredColumnExpiryAsync(db.AdminA, userA));
            Assert.Equal("2026-12-16T10:00:00.000Z", await W5CredColumnExpiryAsync(db.AdminB, userB));

            // The previous secret is refused uniformly and issues no reference.
            (HttpStatusCode oldStatus, string oldBody) =
                await W5CredLoginAsync(http, W5CredCodeA, "temp-user", temp1);
            Assert.Equal(HttpStatusCode.Unauthorized, oldStatus);
            ApiErrorResponse oldError = W5CredError(oldBody);
            Assert.Equal("INVALID_CREDENTIALS", oldError.Code);
            Assert.Null(oldError.PasswordChangeReference);

            // The reference issued for the previous secret no longer matches the
            // reissued credential, even when presented with the new secret.
            (HttpStatusCode staleStatus, string staleBody) = await W5CredChangeAsync(
                http, W5CredCodeA, "temp-user", temp2, finalPassword, reference1);
            Assert.Equal(HttpStatusCode.BadRequest, staleStatus);
            Assert.Equal("PASSWORD_CHANGE_REFERENCE_INVALID", W5CredError(staleBody).Code);
            Assert.Equal(hash2, await W5CredHashAsync(db.AdminA, userA));
            Assert.True((await W4AuthUserStateAsync(db.AdminA, userA)).MustChangePassword);

            string reference2 = await W5CredLoginReferenceAsync(http, W5CredCodeA, "temp-user", temp2);
            Assert.NotEqual(reference1, reference2);

            (HttpStatusCode staleAgainStatus, string staleAgainBody) = await W5CredChangeAsync(
                http, W5CredCodeA, "temp-user", temp2, finalPassword, reference1);
            Assert.Equal(HttpStatusCode.BadRequest, staleAgainStatus);
            Assert.Equal("PASSWORD_CHANGE_REFERENCE_INVALID", W5CredError(staleAgainBody).Code);

            (HttpStatusCode changedStatus, string changedBody) = await W5CredChangeAsync(
                http, W5CredCodeA, "temp-user", temp2, finalPassword, reference2);
            Assert.Equal(HttpStatusCode.OK, changedStatus);
            LoginResponse changed = Assert.IsType<LoginResponse>(
                JsonSerializer.Deserialize<LoginResponse>(changedBody, W5CredJsonOptions));
            Assert.Equal(db.IdA, changed.Session.School?.TenantId);
            Assert.Null(await W5CredColumnExpiryAsync(db.AdminA, userA));
            Assert.False((await W4AuthUserStateAsync(db.AdminA, userA)).MustChangePassword);

            (HttpStatusCode loginTemp1, _) = await W5CredLoginAsync(http, W5CredCodeA, "temp-user", temp1);
            (HttpStatusCode loginTemp2, _) = await W5CredLoginAsync(http, W5CredCodeA, "temp-user", temp2);
            (HttpStatusCode loginFinal, _) = await W5CredLoginAsync(http, W5CredCodeA, "temp-user", finalPassword);
            Assert.Equal(HttpStatusCode.Unauthorized, loginTemp1);
            Assert.Equal(HttpStatusCode.Unauthorized, loginTemp2);
            Assert.Equal(HttpStatusCode.OK, loginFinal);

            // B's temporary credential was not touched by A's reissue.
            _ = await W5CredLoginReferenceAsync(http, W5CredCodeB, "temp-user", tempB);
            Assert.Equal("2026-12-16T10:00:00.000Z", await W5CredColumnExpiryAsync(db.AdminB, userB));
        });

    [PostgreSql19Fact]
    public Task Wave5T30ConcurrentChangesOneWinnerAndNoSecretsInLogsOrReports() =>
        W5CredWithSchoolsAsync(async (db, host, _, logs, _) =>
        {
            var allBodies = new List<string>();
            var errorBodies = new List<string>();

            async Task<(HttpStatusCode Status, string Body)> SendAsync(
                HttpClient client, string code, string userName, string password)
            {
                (HttpStatusCode status, string body) =
                    await W5CredLoginAsync(client, code, userName, password);
                allBodies.Add(body);
                if (status >= HttpStatusCode.BadRequest)
                {
                    errorBodies.Add(body);
                }

                return (status, body);
            }

            async Task<(HttpStatusCode Status, string Body)> ChangeAsync(
                HttpClient client, string code, string userName,
                string currentPassword, string newPassword, string reference)
            {
                (HttpStatusCode status, string body) = await W5CredChangeAsync(
                    client, code, userName, currentPassword, newPassword, reference);
                allBodies.Add(body);
                if (status >= HttpStatusCode.BadRequest)
                {
                    errorBodies.Add(body);
                }

                return (status, body);
            }

            using HttpClient http = host.GetTestClient();
            Pencil2HttpPilotClient pilotA = await LoginSchoolAsync(http, W5CredCodeA, db.IdA);
            using HttpClient httpB = host.GetTestClient();
            _ = await LoginSchoolAsync(httpB, W5CredCodeB, db.IdB);

            const string tempRace = "W5RaceTemp#921";
            const string tempStale = "W5StaleTemp#922";
            const string winnerOne = "W5WinnerOne#923";
            const string winnerTwo = "W5WinnerTwo#924";
            const string staleNew = "W5StaleNew#925";
            const string freshNew = "W5FreshNew#926";

            long raceUser = await W5CredCreateTempUserAsync(pilotA, "race-user", tempRace, "w5cred3-create-race");
            long staleUser = await W5CredCreateTempUserAsync(pilotA, "stale-user", tempStale, "w5cred3-create-stale");
            Assert.Equal("2026-12-16T10:00:00.000Z", await W5CredColumnExpiryAsync(db.AdminA, raceUser));

            // Same-reference race: two concurrent changes, exactly one winner.
            string referenceSame = await W5CredLoginReferenceAsync(http, W5CredCodeA, "race-user", tempRace);
            using HttpClient httpRace1 = host.GetTestClient();
            using HttpClient httpRace2 = host.GetTestClient();
            Task<(HttpStatusCode Status, string Body)> race1 = ChangeAsync(
                httpRace1, W5CredCodeA, "race-user", tempRace, winnerOne, referenceSame);
            Task<(HttpStatusCode Status, string Body)> race2 = ChangeAsync(
                httpRace2, W5CredCodeA, "race-user", tempRace, winnerTwo, referenceSame);
            (HttpStatusCode Status, string Body)[] raceResults = await Task.WhenAll(race1, race2);
            Assert.Single(raceResults, result => result.Status == HttpStatusCode.OK);
            Assert.All(
                raceResults.Where(result => result.Status != HttpStatusCode.OK),
                result => Assert.True(
                    result.Status is HttpStatusCode.BadRequest
                        or HttpStatusCode.Unauthorized or HttpStatusCode.Conflict,
                    $"Losing concurrent change returned {result.Status}."));

            (HttpStatusCode loginWinnerOne, _) = await SendAsync(http, W5CredCodeA, "race-user", winnerOne);
            (HttpStatusCode loginWinnerTwo, _) = await SendAsync(http, W5CredCodeA, "race-user", winnerTwo);
            bool oneWorks = loginWinnerOne == HttpStatusCode.OK;
            bool twoWorks = loginWinnerTwo == HttpStatusCode.OK;
            Assert.True(oneWorks ^ twoWorks,
                $"Exactly one new password must work (one={loginWinnerOne}, two={loginWinnerTwo}).");
            (HttpStatusCode loginTempRace, _) = await SendAsync(http, W5CredCodeA, "race-user", tempRace);
            Assert.Equal(HttpStatusCode.Unauthorized, loginTempRace);

            // Distinct-reference race: the superseded reference loses to the fresh one.
            string referenceOld = await W5CredLoginReferenceAsync(http, W5CredCodeA, "stale-user", tempStale);
            string referenceNew = await W5CredLoginReferenceAsync(http, W5CredCodeA, "stale-user", tempStale);
            Assert.NotEqual(referenceOld, referenceNew);
            using HttpClient httpStale = host.GetTestClient();
            using HttpClient httpFresh = host.GetTestClient();
            Task<(HttpStatusCode Status, string Body)> staleAttempt = ChangeAsync(
                httpStale, W5CredCodeA, "stale-user", tempStale, staleNew, referenceOld);
            Task<(HttpStatusCode Status, string Body)> freshAttempt = ChangeAsync(
                httpFresh, W5CredCodeA, "stale-user", tempStale, freshNew, referenceNew);
            (HttpStatusCode Status, string Body)[] staleResults =
                await Task.WhenAll(staleAttempt, freshAttempt);
            Assert.Single(staleResults, result => result.Status == HttpStatusCode.OK);
            (HttpStatusCode freshStatus, _) = await freshAttempt;
            Assert.Equal(HttpStatusCode.OK, freshStatus);

            (HttpStatusCode loginStaleNew, _) = await SendAsync(http, W5CredCodeA, "stale-user", staleNew);
            (HttpStatusCode loginFreshNew, _) = await SendAsync(http, W5CredCodeA, "stale-user", freshNew);
            Assert.Equal(HttpStatusCode.Unauthorized, loginStaleNew);
            Assert.Equal(HttpStatusCode.OK, loginFreshNew);

            // Exercise the logged exception-handler path so the log sweep is real.
            Pencil2ApiException missingUser = await Assert.ThrowsAsync<Pencil2ApiException>(
                () => pilotA.SetUserRoleAsync(9999, new("censeur", 0), "w5cred-missing-user"));
            errorBodies.Add(missingUser.ToString());
            Assert.True(logs.HasApiExceptionHandlerLine,
                "T30 must exercise the logged ApiExceptionHandler path.");

            IServiceProvider services = host.Services;
            var reports = new List<string>
            {
                logs.Text,
                string.Join("\n", errorBodies),
                JsonSerializer.Serialize(
                    await services.GetRequiredService<MonitoringMetrics>().ReadAsync(), W5CredJsonOptions),
                JsonSerializer.Serialize(
                    services.GetRequiredService<OfficeMetrics>().Read(), W5CredJsonOptions),
                JsonSerializer.Serialize(
                    services.GetRequiredService<RequestDbMetrics>().Read(), W5CredJsonOptions),
                JsonSerializer.Serialize(
                    services.GetRequiredService<MonitoringPerformance>().Read(), W5CredJsonOptions),
                JsonSerializer.Serialize(
                    services.GetRequiredService<MonitoringJobsReader>().Read(), W5CredJsonOptions),
            };

            string auditText = Assert.IsType<string>(await SchoolSqlAsync(db.AdminA, """
                SELECT coalesce(string_agg(coalesce(before_json,'') || coalesce(after_json,''), ''), '')
                FROM audit_log WHERE entity_type = 'UserAccount'
                """)) ?? string.Empty;
            reports.Add(auditText);
            string operational = string.Join("\n", reports);
            string allBodyText = string.Join("\n", allBodies);

            string raceHash = await W5CredHashAsync(db.AdminA, raceUser);
            string staleHash = await W5CredHashAsync(db.AdminA, staleUser);
            string[] passwordSecrets =
            [
                tempRace, tempStale, winnerOne, winnerTwo, staleNew, freshNew, Password,
                raceHash, staleHash,
                referenceSame, referenceOld, referenceNew,
            ];
            foreach (string secret in passwordSecrets)
            {
                Assert.DoesNotContain(secret, allBodyText, StringComparison.Ordinal);
                Assert.DoesNotContain(secret, operational, StringComparison.Ordinal);
            }

            // Session tokens are delivered in successful login bodies by design;
            // they must still stay out of logs, error reports, metrics and audit.
            var tokens = new List<string?> { pilotA.SessionToken };
            foreach ((HttpStatusCode status, string body) in raceResults.Concat(staleResults))
            {
                if (status == HttpStatusCode.OK)
                {
                    tokens.Add(JsonSerializer.Deserialize<LoginResponse>(body, W5CredJsonOptions)?.SessionToken);
                }
            }

            foreach (string? token in tokens)
            {
                if (!string.IsNullOrEmpty(token))
                {
                    Assert.DoesNotContain(token, operational, StringComparison.Ordinal);
                }
            }

            // Stored references are digests only: the raw values appear nowhere,
            // and at least one winner actually consumed its reference.
            string referenceHashes = Assert.IsType<string>(await SchoolSqlAsync(db.AdminA, """
                SELECT coalesce(string_agg(reference_hash, ''), '') FROM server_password_change_references
                """)) ?? string.Empty;
            foreach (string rawReference in new[] { referenceSame, referenceOld, referenceNew })
            {
                Assert.DoesNotContain(rawReference, referenceHashes, StringComparison.Ordinal);
            }

            Assert.True(Assert.IsType<long>(await SchoolSqlAsync(db.AdminA, string.Create(
                CultureInfo.InvariantCulture,
                $"SELECT count(*) FROM server_password_change_references WHERE user_id = {raceUser} AND consumed_at_utc IS NOT NULL"))) >= 1L);
            Assert.Null(await W5CredColumnExpiryAsync(db.AdminA, raceUser));
            Assert.Null(await W5CredColumnExpiryAsync(db.AdminA, staleUser));
        });

    // ------------------------------------------------------------------
    // W5Cred helpers
    // ------------------------------------------------------------------

    private static async Task W5CredWithSchoolsAsync(
        Func<MultiSchoolFixture, WebApplication, W5CredMutableClock, W5CredLogSink, string, Task> check)
    {
        await using MultiSchoolFixture db = await MultiSchoolFixture.CreateAsync();
        var credentials = new TestCredentials(db.SchoolA, db.SchoolB);
        var clock = new W5CredMutableClock(W5CredT0);
        var logs = new W5CredLogSink();
        DirectoryInfo root = Directory.CreateTempSubdirectory("pencil2-synthetic-w5cred-");
        try
        {
            await using WebApplication host =
                await W5CredOpenHostAsync(db, credentials, root.FullName, clock, logs);
            await check(db, host, clock, logs, root.FullName);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static async Task<WebApplication> W5CredOpenHostAsync(
        MultiSchoolFixture db, TestCredentials credentials,
        string storageRoot, W5CredMutableClock clock, W5CredLogSink logs)
    {
        var builder = WebApplication.CreateSlimBuilder(
            new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Configuration["InputProtection:DeploymentId"] = Guid.NewGuid().ToString();
        builder.Configuration["InputProtection:MasterKey"] = Convert.ToBase64String(
            System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        builder.Configuration["InputProtection:Enabled:students-movement"] = "true";
        builder.Configuration["Server:AuthRateLimitPermitLimit"] = "10000";
        builder.Configuration["Server:AuthRateLimitWindowSeconds"] = "60";
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Information);
        builder.Logging.AddProvider(logs);
        builder.Services.AddSingleton<TimeProvider>(clock);
        builder.Services.Configure<ServerOptions>(options =>
        {
            options.TenantLoginLimit = 10000;
            options.TenantAccountLoginLimit = 10000;
        });
        builder.Services.AddExceptionHandler<ApiExceptionHandler>();
        builder.Services.AddProblemDetails();
        builder.Services.AddMonitoringMetrics();

        WebApplication host = SyntheticSchoolHost.Build(builder, db.RegistryReader, credentials, storageRoot);
        try
        {
            await host.StartAsync();
            await RegisterAsync(db.RegistryAdmin, db.IdA, W5CredCodeA, db.SchoolA, "ref-a");
            await RegisterAsync(db.RegistryAdmin, db.IdB, W5CredCodeB, db.SchoolB, "ref-b");
            string hash = host.Services.GetRequiredService<IPasswordHasher>().Hash(Password);
            await PrepareSchoolAsync(db.AdminA, NameA, "logo-a", hash);
            await PrepareSchoolAsync(db.AdminB, NameB, "logo-b", hash);
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private static async Task<(HttpStatusCode Status, string Body)> W5CredPostAsync(
        HttpClient http, string path, string code, object body)
    {
        using HttpRequestMessage request = W4AuthRequest(
            HttpMethod.Post, path, code, token: null, body: body, includeDestination: false);
        using HttpResponseMessage response = await http.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static Task<(HttpStatusCode Status, string Body)> W5CredLoginAsync(
        HttpClient http, string code, string userName, string password) =>
        W5CredPostAsync(http, "/api/v1/auth/login", code, new LoginRequest(userName, password));

    private static Task<(HttpStatusCode Status, string Body)> W5CredChangeAsync(
        HttpClient http, string code, string userName,
        string currentPassword, string newPassword, string reference) =>
        W5CredPostAsync(http, "/api/v1/auth/change-password", code,
            new ChangePasswordRequest(userName, currentPassword, newPassword)
            {
                PasswordChangeReference = reference,
            });

    private static ApiErrorResponse W5CredError(string body)
    {
        ApiErrorResponse? error = JsonSerializer.Deserialize<ApiErrorResponse>(body, W5CredJsonOptions);
        Assert.NotNull(error);
        return error!;
    }

    private static async Task<string> W5CredLoginReferenceAsync(
        HttpClient http, string code, string userName, string password)
    {
        (HttpStatusCode status, string body) = await W5CredLoginAsync(http, code, userName, password);
        Assert.Equal(HttpStatusCode.Forbidden, status);
        ApiErrorResponse error = W5CredError(body);
        Assert.Equal(LoginService.PasswordChangeRequiredCode, error.Code);
        string reference = Assert.IsType<string>(error.PasswordChangeReference);
        Assert.False(string.IsNullOrWhiteSpace(reference));
        return reference;
    }

    private static async Task<long> W5CredCreateTempUserAsync(
        Pencil2HttpPilotClient pilot, string userName, string temporaryPassword, string operationId)
    {
        AdminCreateUserResponse created = await pilot.CreateUserAsync(
            new CreateUserRequest("W5 Cred User", userName, Roles.Specialiste, temporaryPassword),
            operationId);
        return created.Id;
    }

    private static async Task<string?> W5CredColumnExpiryAsync(string admin, long userId)
    {
        object? value = await SchoolSqlAsync(admin, string.Create(
            CultureInfo.InvariantCulture,
            $"SELECT temporary_password_expires_at_utc FROM users WHERE id = {userId}"));
        return value as string;
    }

    private static async Task<string> W5CredHashAsync(string admin, long userId)
    {
        object? value = await SchoolSqlAsync(admin, string.Create(
            CultureInfo.InvariantCulture,
            $"SELECT password_hash FROM users WHERE id = {userId}"));
        return Assert.IsType<string>(value);
    }

    private sealed class W5CredMutableClock(DateTimeOffset start) : TimeProvider
    {
        private long _utcTicks = start.UtcTicks;

        internal void Set(DateTimeOffset value) =>
            Interlocked.Exchange(ref _utcTicks, value.UtcTicks);

        public override DateTimeOffset GetUtcNow() =>
            new(Interlocked.Read(ref _utcTicks), TimeSpan.Zero);
    }

    private sealed class W5CredLogSink : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _lines = new();

        internal string Text => string.Join("\n", _lines);

        internal bool HasApiExceptionHandlerLine =>
            _lines.Any(line => line.Contains("ApiExceptionHandler", StringComparison.Ordinal));

        public ILogger CreateLogger(string categoryName) =>
            new W5CredLogger(categoryName, _lines);

        public void Dispose()
        {
        }

        private sealed class W5CredLogger(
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
