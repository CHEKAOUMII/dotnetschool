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
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Auth;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy.Invitations;
using Pencil2.Server.Tenancy.Routing;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Wave-9 live tests for the first-setup progress server point (feature 14):
/// real HTTP endpoints over the live limited destination resolver and the
/// school-database progress store on PostgreSQL 19 (SCRAM loopback lab,
/// synthetic DEMO-A/DEMO-B only). Covers the empty GET, PUT-then-GET
/// round-trip with partial resume across a host restart, per-school pin
/// isolation under cross-tenant presentations, activation-proof permission
/// (before activation / forged operation ids / disabled directeur),
/// optimistic-concurrency conflicts plus serialized concurrent writers,
/// invalid-wire rejection, and the optional session-authorizer tier.
/// </summary>
public sealed class FirstSetupProgressPostgreSqlTests
{
    private const string PasswordSentinel = "Wave9SyntheticPasswordA1!";
    private const string SessionSentinel = "synthetic-session-token-marker";
    private const string ActivationOpA = "fs-op-activate-a";
    private const string ActivationOpB = "fs-op-activate-b";
    private const string ProgressPath = "/api/v1/auth/invitations/first-setup/progress";
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private static readonly string[] PossibleFinalSteps = ["Team", "Import", "FinalVerification"];
    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 8, 0, 0, TimeSpan.Zero);

    [MultiSchoolPostgreSqlFact]
    public async Task GetEmptyThenPutThenGetRoundTripsWithPartialResumeAcrossHostRestart()
    {
        await using Scenario scenario = await Scenario.CreateAsync();

        // Empty GET is 404 (no progress yet), also before activation.
        HttpResponseMessage empty = await scenario.GetProgressAsync("DEMO-A", scenario.TenantA);
        Assert.Equal(HttpStatusCode.NotFound, empty.StatusCode);

        await scenario.ActivateSchoolAsync("DEMO-A", ActivationOpA);

        FirstSetupProgressWire first = scenario.Wire(
            "DEMO-A", "DocumentIdentity", ["VerifyAndActivate"], [ActivationOpA]);
        HttpResponseMessage put1 = await scenario.PutProgressAsync("DEMO-A", first);
        Assert.Equal(HttpStatusCode.OK, put1.StatusCode);
        Assert.Equal("\"v1\"", put1.Headers.ETag?.Tag);

        using JsonDocument putBody = JsonDocument.Parse(await put1.Content.ReadAsStringAsync());
        Assert.Equal("DEMO-A", putBody.RootElement.GetProperty("loginCode").GetString());
        Assert.Equal(scenario.TenantA.ToString(), putBody.RootElement.GetProperty("tenantId").GetString());

        (HttpStatusCode getStatus, FirstSetupProgressWire? got, string? etag) =
            await scenario.GetWireAsync("DEMO-A", scenario.TenantA);
        Assert.Equal(HttpStatusCode.OK, getStatus);
        Assert.Equal("\"v1\"", etag);
        Assert.Equal("DocumentIdentity", got!.CurrentStep);
        Assert.Equal(["VerifyAndActivate"], got.CompletedSteps);
        Assert.Equal([ActivationOpA], got.RecordedOperationIds);

        // Partial progress: advance one more step with the optimistic token.
        FirstSetupProgressWire second = scenario.Wire(
            "DEMO-A", "CalendarAndCycles",
            ["VerifyAndActivate", "DocumentIdentity"], [ActivationOpA, "fs-op-doc-1"]);
        HttpResponseMessage put2 = await scenario.PutProgressAsync("DEMO-A", second, ifMatch: "\"v1\"");
        Assert.Equal(HttpStatusCode.OK, put2.StatusCode);
        Assert.Equal("\"v2\"", put2.Headers.ETag?.Tag);

        // A fresh host over the same databases resumes the partial progress.
        await scenario.RestartHostAsync();
        (HttpStatusCode resumedStatus, FirstSetupProgressWire? resumed, string? resumedEtag) =
            await scenario.GetWireAsync("DEMO-A", scenario.TenantA);
        Assert.Equal(HttpStatusCode.OK, resumedStatus);
        Assert.Equal("\"v2\"", resumedEtag);
        Assert.Equal("CalendarAndCycles", resumed!.CurrentStep);
        Assert.Equal([ActivationOpA, "fs-op-doc-1"], resumed.RecordedOperationIds);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task PutBeforeActivationAndWithForgedOperationIsForbiddenAndStoresNothing()
    {
        await using Scenario scenario = await Scenario.CreateAsync();
        FirstSetupProgressWire forged = scenario.Wire(
            "DEMO-A", "DocumentIdentity", ["VerifyAndActivate"], [ActivationOpA]);

        // No activation yet: the write has no permission, even with a
        // well-formed payload naming the future operation id.
        HttpResponseMessage early = await scenario.PutProgressAsync("DEMO-A", forged);
        Assert.Equal(HttpStatusCode.Forbidden, early.StatusCode);
        Assert.Equal(FirstSetupProgressErrorCodes.Forbidden, (await ReadErrorAsync(early)).Code);
        Assert.Equal(0, await Scenario.ProgressSettingsCountAsync(scenario.FactoryA));
        Assert.Equal(HttpStatusCode.NotFound,
            (await scenario.GetProgressAsync("DEMO-A", scenario.TenantA)).StatusCode);

        await scenario.ActivateSchoolAsync("DEMO-A", ActivationOpA);

        // After activation a payload that does not record the activation
        // operation is still not proof of the activated identity.
        FirstSetupProgressWire unproven = scenario.Wire(
            "DEMO-A", "DocumentIdentity", ["VerifyAndActivate"], ["fs-op-someone-else"]);
        HttpResponseMessage denied = await scenario.PutProgressAsync("DEMO-A", unproven);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(0, await Scenario.ProgressSettingsCountAsync(scenario.FactoryA));

        HttpResponseMessage allowed = await scenario.PutProgressAsync("DEMO-A", forged);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.Equal(3, await Scenario.ProgressSettingsCountAsync(scenario.FactoryA));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task CrossTenantPresentationsAre409MismatchAndSchoolsStayIsolated()
    {
        await using Scenario scenario = await Scenario.CreateAsync();
        await scenario.ActivateSchoolAsync("DEMO-A", ActivationOpA);
        await scenario.ActivateSchoolAsync("DEMO-B", ActivationOpB);

        FirstSetupProgressWire wireA = scenario.Wire(
            "DEMO-A", "DocumentIdentity", ["VerifyAndActivate"], [ActivationOpA],
            schoolName: "Progress School A");
        FirstSetupProgressWire wireB = scenario.Wire(
            "DEMO-B", "Team", ["VerifyAndActivate", "DocumentIdentity"], [ActivationOpB],
            schoolName: "Progress School B");
        Assert.Equal(HttpStatusCode.OK,
            (await scenario.PutProgressAsync("DEMO-A", wireA)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await scenario.PutProgressAsync("DEMO-B", wireB)).StatusCode);

        // Foreign tenant id under the other school's code: pin mismatch.
        HttpResponseMessage crossGet = await scenario.GetProgressAsync("DEMO-B", scenario.TenantA);
        Assert.Equal(HttpStatusCode.Conflict, crossGet.StatusCode);
        Assert.Equal(FirstSetupProgressErrorCodes.SchoolMismatch, (await ReadErrorAsync(crossGet)).Code);
        Assert.Equal(HttpStatusCode.Conflict,
            (await scenario.GetProgressAsync("DEMO-A", scenario.TenantB)).StatusCode);

        // Foreign body pin under this school's header: mismatch, stores nothing.
        FirstSetupProgressWire foreignBody = scenario.Wire(
            "DEMO-B", "Team", ["VerifyAndActivate"], [ActivationOpA], schoolName: "Progress School A");
        HttpResponseMessage crossPut = await scenario.PutProgressAsync("DEMO-A", foreignBody);
        Assert.Equal(HttpStatusCode.Conflict, crossPut.StatusCode);
        Assert.Equal(FirstSetupProgressErrorCodes.SchoolMismatch, (await ReadErrorAsync(crossPut)).Code);

        // Both stored rows stand exactly as written; no cross-contamination
        // at the database level either.
        (_, FirstSetupProgressWire? gotA, string? etagA) =
            await scenario.GetWireAsync("DEMO-A", scenario.TenantA);
        (_, FirstSetupProgressWire? gotB, string? etagB) =
            await scenario.GetWireAsync("DEMO-B", scenario.TenantB);
        Assert.Equal("\"v1\"", etagA);
        Assert.Equal("\"v1\"", etagB);
        Assert.Equal("Progress School A", gotA!.DocumentSchoolName);
        Assert.Equal("Progress School B", gotB!.DocumentSchoolName);

        string payloadA = await Scenario.ProgressPayloadAsync(scenario.FactoryA);
        string payloadB = await Scenario.ProgressPayloadAsync(scenario.FactoryB);
        Assert.Contains("Progress School A", payloadA, StringComparison.Ordinal);
        Assert.DoesNotContain("Progress School B", payloadA, StringComparison.Ordinal);
        Assert.DoesNotContain(scenario.TenantB.ToString(), payloadA, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Progress School B", payloadB, StringComparison.Ordinal);
        Assert.DoesNotContain("Progress School A", payloadB, StringComparison.Ordinal);
        Assert.DoesNotContain(scenario.TenantA.ToString(), payloadB, StringComparison.OrdinalIgnoreCase);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task StaleIfMatchConflictsAndConcurrentWritersSerializeToDistinctRevisions()
    {
        await using Scenario scenario = await Scenario.CreateAsync();
        await scenario.ActivateSchoolAsync("DEMO-A", ActivationOpA);

        HttpResponseMessage seed = await scenario.PutProgressAsync("DEMO-A", scenario.Wire(
            "DEMO-A", "DocumentIdentity", ["VerifyAndActivate"], [ActivationOpA]));
        Assert.Equal(HttpStatusCode.OK, seed.StatusCode);

        FirstSetupProgressWire writer1 = scenario.Wire(
            "DEMO-A", "Team", ["VerifyAndActivate", "DocumentIdentity"], [ActivationOpA, "fs-op-w1"]);
        HttpResponseMessage first = await scenario.PutProgressAsync("DEMO-A", writer1, ifMatch: "\"v1\"");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("\"v2\"", first.Headers.ETag?.Tag);

        // The same stale expectation now conflicts; the stored row stands.
        FirstSetupProgressWire writer2 = scenario.Wire(
            "DEMO-A", "Import", ["VerifyAndActivate", "DocumentIdentity"], [ActivationOpA, "fs-op-w2"]);
        HttpResponseMessage stale = await scenario.PutProgressAsync("DEMO-A", writer2, ifMatch: "\"v1\"");
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(FirstSetupProgressErrorCodes.ProgressConflict, (await ReadErrorAsync(stale)).Code);

        (_, FirstSetupProgressWire? afterStale, string? afterStaleEtag) =
            await scenario.GetWireAsync("DEMO-A", scenario.TenantA);
        Assert.Equal("\"v2\"", afterStaleEtag);
        Assert.Equal("Team", afterStale!.CurrentStep);

        // Eight concurrent writers without an expectation serialize under
        // the per-school lock: every save lands at its own revision.
        Task<(HttpStatusCode Status, string? ETag)>[] attempts = Enumerable.Range(0, 8)
            .Select(index => PutConcurrentAsync(scenario, index)).ToArray();
        (HttpStatusCode Status, string? ETag)[] results = await Task.WhenAll(attempts);

        Assert.All(results, r => Assert.Equal(HttpStatusCode.OK, r.Status));
        Assert.Equal(8, results.Select(r => r.ETag).Distinct(StringComparer.Ordinal).Count());
        string[] expectedTags = ["\"v3\"", "\"v4\"", "\"v5\"", "\"v6\"", "\"v7\"", "\"v8\"", "\"v9\"", "\"v10\""];
        string?[] actualTags = results.Select(r => r.ETag)
            .OrderBy(tag => int.Parse(tag!.Trim('"', 'v'), System.Globalization.CultureInfo.InvariantCulture))
            .ToArray();
        Assert.Equal(expectedTags, actualTags);

        (_, FirstSetupProgressWire? final, string? finalEtag) =
            await scenario.GetWireAsync("DEMO-A", scenario.TenantA);
        Assert.Equal("\"v10\"", finalEtag);
        Assert.Contains(final!.CurrentStep, PossibleFinalSteps);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task InvalidWireIs400AndDisabledDirecteurLosesProof()
    {
        await using Scenario scenario = await Scenario.CreateAsync();
        await scenario.ActivateSchoolAsync("DEMO-A", ActivationOpA);

        FirstSetupProgressWire unknownStep = scenario.Wire(
            "DEMO-A", "StepFromTheFuture", ["VerifyAndActivate"], [ActivationOpA]);
        HttpResponseMessage invalid = await scenario.PutProgressAsync("DEMO-A", unknownStep);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(FirstSetupProgressErrorCodes.InvalidProgress, (await ReadErrorAsync(invalid)).Code);
        Assert.Equal(0, await Scenario.ProgressSettingsCountAsync(scenario.FactoryA));

        HttpResponseMessage seeded = await scenario.PutProgressAsync("DEMO-A", scenario.Wire(
            "DEMO-A", "DocumentIdentity", ["VerifyAndActivate"], [ActivationOpA]));
        Assert.Equal(HttpStatusCode.OK, seeded.StatusCode);

        await Scenario.DisableDirecteurAsync(scenario.FactoryA);

        HttpResponseMessage deniedWrite = await scenario.PutProgressAsync("DEMO-A", scenario.Wire(
            "DEMO-A", "Team", ["VerifyAndActivate", "DocumentIdentity"], [ActivationOpA]));
        Assert.Equal(HttpStatusCode.Forbidden, deniedWrite.StatusCode);

        HttpResponseMessage deniedRead = await scenario.GetProgressAsync("DEMO-A", scenario.TenantA);
        Assert.Equal(HttpStatusCode.Forbidden, deniedRead.StatusCode);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task SessionAuthorizerTierRequiresAnApprovedEnabledDirecteurSession()
    {
        await using Scenario scenario = await Scenario.CreateAsync(authorizer: new FakeSessionAuthorizer());
        await scenario.ActivateSchoolAsync("DEMO-A", ActivationOpA);

        FirstSetupProgressWire wire = scenario.Wire(
            "DEMO-A", "DocumentIdentity", ["VerifyAndActivate"], ["fs-op-no-activation-proof"]);

        // Authorizer registered => a session token is required and must be
        // approved; the activation-marker tier no longer applies.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await scenario.PutProgressAsync("DEMO-A", wire)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await scenario.PutProgressAsync("DEMO-A", wire, sessionToken: "synthetic-wrong-token")).StatusCode);
        Assert.Equal(0, await Scenario.ProgressSettingsCountAsync(scenario.FactoryA));

        HttpResponseMessage allowed = await scenario.PutProgressAsync(
            "DEMO-A", wire, sessionToken: SessionSentinel);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.Equal("\"v1\"", allowed.Headers.ETag?.Tag);
        string body = await allowed.Content.ReadAsStringAsync();
        Assert.DoesNotContain(SessionSentinel, body, StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.Forbidden,
            (await scenario.GetProgressAsync("DEMO-A", scenario.TenantA)).StatusCode);
        (HttpStatusCode status, FirstSetupProgressWire? got, string? etag) =
            await scenario.GetWireAsync("DEMO-A", scenario.TenantA, sessionToken: SessionSentinel);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("\"v1\"", etag);
        Assert.Equal("DocumentIdentity", got!.CurrentStep);

        // The recorded owner is the session-approved directeur of this school.
        UserAccount directeur = Assert.Single(await Scenario.UsersAsync(scenario.FactoryA));
        Assert.Equal(
            directeur.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            await Scenario.ProgressSettingAsync(scenario.FactoryA, "first_setup.progress.owner_user_id"));
    }

    private static async Task<(HttpStatusCode Status, string? ETag)> PutConcurrentAsync(Scenario scenario, int index)
    {
        string step = index % 3 == 0 ? "Team" : index % 3 == 1 ? "Import" : "FinalVerification";
        FirstSetupProgressWire wire = scenario.Wire(
            "DEMO-A", step, ["VerifyAndActivate", "DocumentIdentity"],
            [ActivationOpA, $"fs-op-concurrent-{index}"]);
        HttpResponseMessage response = await scenario.PutProgressAsync("DEMO-A", wire);
        return (response.StatusCode, response.Headers.ETag?.Tag);
    }

    private static async Task<ApiErrorResponse> ReadErrorAsync(HttpResponseMessage response) =>
        JsonSerializer.Deserialize<ApiErrorResponse>(
            await response.Content.ReadAsStringAsync(), WebJson)!;

    private sealed class FakeSessionAuthorizer : IFirstSetupProgressAuthorizer
    {
        public async Task<FirstSetupProgressPrincipal?> AuthorizeAsync(
            FirstSetupProgressAuthorizationContext context, CancellationToken ct)
        {
            if (!string.Equals(context.SessionToken, SessionSentinel, StringComparison.Ordinal))
            {
                return null;
            }

            await using Pencil2DbContext db =
                await context.Destination.SchoolFactory.CreateDbContextAsync(ct);
            UserAccount? directeur = await db.Users.AsNoTracking()
                .FirstOrDefaultAsync(u => !u.Disabled, ct);
            return directeur is null
                ? null
                : new FirstSetupProgressPrincipal(directeur.Id, directeur.Name, directeur.Role);
        }
    }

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

    private sealed class Scenario(
        MultiSchoolFixture fixture, WebApplication app, MutableClock clock,
        ConcurrentBag<string> logLines, IFirstSetupProgressAuthorizer? authorizer) : IAsyncDisposable
    {
        public MultiSchoolFixture Fixture { get; } = fixture;

        public WebApplication App { get; private set; } = app;

        public MutableClock Clock { get; } = clock;

        public ConcurrentBag<string> LogLines { get; } = logLines;

        public IFirstSetupProgressAuthorizer? Authorizer { get; } = authorizer;

        public Pencil2DbContextFactory FactoryA { get; } =
            Pencil2DbContextFactory.CreatePostgreSql(fixture.AdminA);

        public Pencil2DbContextFactory FactoryB { get; } =
            Pencil2DbContextFactory.CreatePostgreSql(fixture.AdminB);

        public Guid TenantA => Fixture.IdA;

        public Guid TenantB => Fixture.IdB;

        public static async Task<Scenario> CreateAsync(IFirstSetupProgressAuthorizer? authorizer = null)
        {
            MultiSchoolFixture fixture = await MultiSchoolFixture.CreateAsync();
            try
            {
                await SeedTenantAsync(fixture, fixture.IdA, "DEMO-A", "Demo A School",
                    fixture.SchoolADatabaseName, "wave9-ref-a");
                await SeedTenantAsync(fixture, fixture.IdB, "DEMO-B", "Demo B School",
                    fixture.SchoolBDatabaseName, "wave9-ref-b");
                await ApplyInvitationsMigrationAsync(fixture.RegistryAdmin);

                var clock = new MutableClock(T0);
                var logs = new ConcurrentBag<string>();
                var scenario = new Scenario(fixture, app: null!, clock, logs, authorizer);
                scenario.App = await CreateHostAsync(scenario, fixture.RegistryAdmin, logs);
                return scenario;
            }
            catch
            {
                await fixture.DisposeAsync();
                throw;
            }
        }

        public async Task RestartHostAsync()
        {
            await App.DisposeAsync();
            App = await CreateHostAsync(this, Fixture.RegistryAdmin, LogLines);
        }

        public async ValueTask DisposeAsync()
        {
            await App.DisposeAsync();
            await Fixture.DisposeAsync();
        }

        public FirstSetupProgressWire Wire(
            string loginCode, string currentStep, string[] completed, string[] recorded,
            string schoolName = "Demo School") => new(
            loginCode == "DEMO-A" ? TenantA : TenantB,
            loginCode,
            currentStep,
            completed,
            recorded,
            ImportDeferred: false,
            TeamMembers: [],
            DocumentAcademy: "Academy Synthetic",
            DocumentDirectorate: "Directorate Synthetic",
            DocumentSchoolName: schoolName,
            DocumentCommune: "Commune Synthetic",
            DocumentDirectorName: "Demo Director",
            CurrentSchoolYear: "2026/2027",
            SelectedCycleCodes: ["collegial"],
            UpdatedAtUtc: T0);

        public async Task ActivateSchoolAsync(string schoolCode, string operationId)
        {
            string token = await IssueTokenAsync(schoolCode == "DEMO-A" ? TenantA : TenantB, Clock.Now);
            using HttpRequestMessage request = JsonRequest(
                "/api/v1/auth/invitations/activate",
                new InvitationActivationRequest(
                    token, operationId, "directeur", "Demo Director", null, PasswordSentinel),
                schoolCode);
            using HttpResponseMessage response =
                await App.GetTestServer().CreateClient().SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        public async Task<HttpResponseMessage> GetProgressAsync(
            string schoolCode, Guid tenantId, string? sessionToken = null)
        {
            using HttpRequestMessage request = ProgressRequest(
                HttpMethod.Get, $"{ProgressPath}?tenantId={tenantId:D}", schoolCode, sessionToken);
            return await App.GetTestServer().CreateClient().SendAsync(request);
        }

        public async Task<(HttpStatusCode Status, FirstSetupProgressWire? Wire, string? ETag)> GetWireAsync(
            string schoolCode, Guid tenantId, string? sessionToken = null)
        {
            using HttpResponseMessage response =
                await GetProgressAsync(schoolCode, tenantId, sessionToken);
            FirstSetupProgressWire? wire = response.IsSuccessStatusCode
                ? JsonSerializer.Deserialize<FirstSetupProgressWire>(
                    await response.Content.ReadAsStringAsync(), WebJson)
                : null;
            return (response.StatusCode, wire, response.Headers.ETag?.Tag);
        }

        public async Task<HttpResponseMessage> PutProgressAsync(
            string schoolCode, FirstSetupProgressWire wire,
            string? ifMatch = null, string? sessionToken = null)
        {
            using HttpRequestMessage request = ProgressRequest(
                HttpMethod.Put, ProgressPath, schoolCode, sessionToken, ifMatch);
            request.Content = JsonContent.Create(wire, options: WebJson);
            return await App.GetTestServer().CreateClient().SendAsync(request);
        }

        public static async Task<List<UserAccount>> UsersAsync(Pencil2DbContextFactory factory)
        {
            await using Pencil2DbContext db = factory.CreateDbContext();
            return await db.Users.AsNoTracking().ToListAsync();
        }

        public static async Task<int> ProgressSettingsCountAsync(Pencil2DbContextFactory factory)
        {
            await using Pencil2DbContext db = factory.CreateDbContext();
            return await db.Settings.AsNoTracking()
                .CountAsync(s => s.Key.StartsWith("first_setup."));
        }

        public static Task<string> ProgressPayloadAsync(Pencil2DbContextFactory factory) =>
            ProgressSettingAsync(factory, "first_setup.progress");

        public static async Task<string> ProgressSettingAsync(Pencil2DbContextFactory factory, string key)
        {
            await using Pencil2DbContext db = factory.CreateDbContext();
            SettingRow? row = await db.Settings.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Key == key);
            return row?.Value ?? string.Empty;
        }

        public static async Task DisableDirecteurAsync(Pencil2DbContextFactory factory)
        {
            await using Pencil2DbContext db = factory.CreateDbContext();
            UserAccount directeur = Assert.Single(await db.Users.ToListAsync());
            directeur.Disabled = true;
            using (AuditSaveChangesInterceptor.WithReason("wave9-test-disable-directeur"))
            {
                await db.SaveChangesAsync();
            }
        }

        private static HttpRequestMessage ProgressRequest(
            HttpMethod method, string path, string schoolCode,
            string? sessionToken = null, string? ifMatch = null)
        {
            var request = new HttpRequestMessage(method, path);
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, schoolCode);
            if (sessionToken is not null)
            {
                request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SessionToken, sessionToken);
            }

            if (ifMatch is not null)
            {
                request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
            }

            return request;
        }

        private static HttpRequestMessage JsonRequest(string path, object body, string schoolCode)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, path)
            {
                Content = JsonContent.Create(body, options: WebJson),
            };
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, schoolCode);
            return request;
        }

        public async Task<string> IssueTokenAsync(Guid tenantId, DateTimeOffset issuedAtUtc)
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
                VALUES (@id, @tenant, @code, @name, 'wave9-delegator', 'first-director-activation',
                    @fp, 'Issued', @issued, @expires)
                """;
            command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = Guid.NewGuid() });
            command.Parameters.Add(new NpgsqlParameter("tenant", NpgsqlDbType.Uuid) { Value = tenantId });
            command.Parameters.Add(new NpgsqlParameter("code", NpgsqlDbType.Text) { Value = loginCode });
            command.Parameters.Add(new NpgsqlParameter("name", NpgsqlDbType.Text)
            {
                Value = loginCode == "DEMO-A" ? "Demo A School" : "Demo B School",
            });
            command.Parameters.Add(new NpgsqlParameter("fp", NpgsqlDbType.Text) { Value = fingerprint });
            command.Parameters.Add(new NpgsqlParameter("issued", NpgsqlDbType.TimestampTz) { Value = issuedAtUtc });
            command.Parameters.Add(new NpgsqlParameter("expires", NpgsqlDbType.TimestampTz) { Value = issuedAtUtc.AddHours(24) });
            await command.ExecuteNonQueryAsync();
            return token;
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
            if (scenario.Authorizer is not null)
            {
                builder.Services.AddSingleton<IFirstSetupProgressAuthorizer>(scenario.Authorizer);
            }

            builder.Services.AddFirstSetupProgressServices(options => options.Enabled = true);
            var credentials = new FakeCredentialResolver(
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["wave9-ref-a"] = scenario.Fixture.AdminA,
                    ["wave9-ref-b"] = scenario.Fixture.AdminB,
                });
            builder.Services.AddSingleton<ITenantCredentialResolver>(credentials);
            var registrySource = NpgsqlDataSource.Create(WithPoolingOff(registryConnection));
            IInvitationTenantDestinationResolver resolver = new LimitedInvitationDestinationResolver(
                registrySource,
                credentials,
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
            app.MapFirstSetupProgressEndpoints();
            await app.StartAsync();
            return app;
        }

        private static string WithPoolingOff(string connectionString)
        {
            var builder = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false };
            return builder.ConnectionString;
        }

        private static string EncodeToken(byte[] tokenBytes) =>
            Convert.ToBase64String(tokenBytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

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
            command.Parameters.Add(new NpgsqlParameter("database_name", NpgsqlDbType.Text) { Value = databaseName });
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
            string? overridePath = Environment.GetEnvironmentVariable("PENCIL2_INVITATIONS_MIGRATION_SQL");
            if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath))
            {
                return overridePath;
            }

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
