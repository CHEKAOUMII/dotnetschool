using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Tenancy;
using Pencil2.Infrastructure.Auth;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Routing;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Wave-10 track-2 candidate multi-school composition verification
/// (synthetic data only, disposable loopback PostgreSQL 19 lab).
///
/// The candidate builder (<see cref="CandidateMultiSchoolComposition"/>)
/// delegates hosting to the existing synthetic multi-school host, so these
/// tests pin the builder's own contract rather than re-proving routing:
/// (1) absent/false key registers nothing and defaults stay disabled in the
/// shipped files and in the candidate example template; (2) enabled
/// validation is secret-free and rejects a missing credential resolver,
/// registry connection or storage root, a non-Testing environment, an
/// invalid/too-low minimum client version, any fallback/first/last school
/// selection key, and inline secret material; (3) on a live empty registry
/// the host boots, <c>/healthz</c> and <c>/readyz</c> answer, and requests
/// fail closed with zero school credential resolutions (no fallback to a
/// first/legacy school); (4) missing/outdated client versions are rejected
/// with 426 and missing/unknown school codes with 400/401 before any school
/// connection; (5) operational suspension raises the access generation, old
/// sessions die with 401 after reactivation, and the other school keeps
/// working throughout; (6) platform readiness (<c>/healthz</c>/<c>/readyz</c>)
/// stays green while one school's destination is broken, whose requests
/// fail 503 while the healthy school keeps serving.
///
/// Nothing here touches production composition (<c>Program.cs</c>), the
/// daily <c>appsettings.json</c> files, or any network beyond loopback.
/// </summary>
public sealed class Wave10CandidateCompositionTests
{
    private const string CodeA = "DEMO-A";
    private const string CodeB = "DEMO-B";
    private const string Version = Pencil2HttpHeaders.SyntheticTenantVersion;
    private const string DirectorPassword = "Wave10Director#2026";
    private const string StudentAName = "أحمد التجريبي";
    private const string StudentBName = "سلمى التجريبية";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly PasswordHasher Hasher = new();

    // ------------------------------------------------------------ pure gates

    [Fact]
    public void OptionsDefaultDisabledAndKeyAbsentOrFalseNeverEnables()
    {
        Assert.False(new CandidateMultiSchoolOptions().Enabled);
        Assert.False(CandidateMultiSchoolComposition.IsEnabled(ConfigWith()));
        Assert.False(CandidateMultiSchoolComposition.IsEnabled(
            ConfigWith(("CandidateMultiSchool:Enabled", "false"))));
        Assert.True(CandidateMultiSchoolComposition.IsEnabled(
            ConfigWith(("CandidateMultiSchool:Enabled", "true"))));

        CandidateMultiSchoolOptions bound = CandidateMultiSchoolComposition.GetOptions(ConfigWith());
        Assert.False(bound.Enabled);
        Assert.Null(bound.MinClientVersion);
    }

    [Fact]
    public async Task BuildWhenDisabledRegistersNothingAndReturnsNull()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Environment.EnvironmentName = "Testing";
        int before = builder.Services.Count;

        WebApplication? app = await CandidateMultiSchoolComposition.BuildCandidateHostAsync(
            builder, new CandidateMultiSchoolRuntime(string.Empty, null, string.Empty));

        Assert.Null(app);
        Assert.Equal(before, builder.Services.Count);
    }

    [Fact]
    public void ValidatorReportsMissingResolverRegistryConnectionAndStorage()
    {
        IConfiguration config = ConfigWith(("CandidateMultiSchool:Enabled", "true"));
        IReadOnlyList<CandidateMultiSchoolValidationIssue> issues =
            CandidateMultiSchoolComposition.Validate(
                config, new CandidateMultiSchoolRuntime(string.Empty, null, string.Empty), "Testing");

        Assert.Contains(issues, issue => issue.Code == "CANDIDATE_REGISTRY_CONNECTION_MISSING");
        Assert.Contains(issues, issue => issue.Code == "CANDIDATE_CREDENTIAL_RESOLVER_MISSING");
        Assert.Contains(issues, issue => issue.Code == "CANDIDATE_STORAGE_ROOT_MISSING");
    }

    [Fact]
    public void ValidatorRejectsNonTestingEnvironment()
    {
        IConfiguration config = ConfigWith(("CandidateMultiSchool:Enabled", "true"));
        var runtime = new CandidateMultiSchoolRuntime(
            "Host=127.0.0.1;Database=unused", new StubCredentials(), Path.GetTempPath());

        IReadOnlyList<CandidateMultiSchoolValidationIssue> production =
            CandidateMultiSchoolComposition.Validate(config, runtime, "Production");

        Assert.Contains(production, issue => issue.Code == "CANDIDATE_ENVIRONMENT_NOT_TESTING");
        Assert.DoesNotContain(
            CandidateMultiSchoolComposition.Validate(config, runtime, "Testing"),
            issue => issue.Code == "CANDIDATE_ENVIRONMENT_NOT_TESTING");
    }

    [Fact]
    public void ValidatorRejectsInvalidOrTooLowMinClientVersion()
    {
        var runtime = new CandidateMultiSchoolRuntime(
            "Host=127.0.0.1;Database=unused", new StubCredentials(), Path.GetTempPath());

        IReadOnlyList<CandidateMultiSchoolValidationIssue> invalid =
            CandidateMultiSchoolComposition.Validate(
                ConfigWith(
                    ("CandidateMultiSchool:Enabled", "true"),
                    ("CandidateMultiSchool:MinClientVersion", "not-a-version")),
                runtime, "Testing");
        Assert.Contains(invalid, issue => issue.Code == "CANDIDATE_MIN_CLIENT_VERSION_INVALID");

        IReadOnlyList<CandidateMultiSchoolValidationIssue> tooLow =
            CandidateMultiSchoolComposition.Validate(
                ConfigWith(
                    ("CandidateMultiSchool:Enabled", "true"),
                    ("CandidateMultiSchool:MinClientVersion", "0.2.0")),
                runtime, "Testing");
        Assert.Contains(tooLow, issue => issue.Code == "CANDIDATE_MIN_CLIENT_VERSION_TOO_LOW");

        // The exact synthetic floor is accepted.
        IReadOnlyList<CandidateMultiSchoolValidationIssue> atFloor =
            CandidateMultiSchoolComposition.Validate(
                ConfigWith(
                    ("CandidateMultiSchool:Enabled", "true"),
                    ("CandidateMultiSchool:MinClientVersion", Version)),
                runtime, "Testing");
        Assert.DoesNotContain(atFloor, issue => issue.Code.StartsWith("CANDIDATE_MIN_CLIENT_VERSION", StringComparison.Ordinal));
    }

    [Fact]
    public void ValidatorRejectsFallbackSelectionAndInlineSecretsWithoutEchoingValues()
    {
        var runtime = new CandidateMultiSchoolRuntime(
            "Host=127.0.0.1;Database=unused", new StubCredentials(), Path.GetTempPath());

        IReadOnlyList<CandidateMultiSchoolValidationIssue> fallback =
            CandidateMultiSchoolComposition.Validate(
                ConfigWith(
                    ("CandidateMultiSchool:Enabled", "true"),
                    ("CandidateMultiSchool:FallbackSchoolCode", "DEMO-A")),
                runtime, "Testing");
        CandidateMultiSchoolValidationIssue fallbackIssue = Assert.Single(
            fallback, issue => issue.Code == "CANDIDATE_FALLBACK_SELECTION_FORBIDDEN");
        Assert.DoesNotContain("DEMO-A", fallbackIssue.Message, StringComparison.Ordinal);

        const string inlineSecret = "Host=127.0.0.1;Password=should-never-appear";
        IReadOnlyList<CandidateMultiSchoolValidationIssue> secrets =
            CandidateMultiSchoolComposition.Validate(
                ConfigWith(
                    ("CandidateMultiSchool:Enabled", "true"),
                    ("CandidateMultiSchool:RegistryConnectionString", inlineSecret)),
                runtime, "Testing");
        CandidateMultiSchoolValidationIssue secretIssue = Assert.Single(
            secrets, issue => issue.Code == "CANDIDATE_INLINE_SECRET_FORBIDDEN");
        Assert.DoesNotContain(inlineSecret, secretIssue.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("should-never-appear", secretIssue.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BuildEnabledWithMissingResolverThrowsSecretFreeCodesAndRegistersNothing()
    {
        var builder = CompositionTestHost.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.Environment.EnvironmentName = "Testing";
        builder.Configuration["CandidateMultiSchool:Enabled"] = "true";
        int before = builder.Services.Count;

        InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await CandidateMultiSchoolComposition.BuildCandidateHostAsync(
                builder, new CandidateMultiSchoolRuntime(string.Empty, null, string.Empty)));

        Assert.Contains("CANDIDATE_CREDENTIAL_RESOLVER_MISSING", ex.Message, StringComparison.Ordinal);
        Assert.Contains("CANDIDATE_REGISTRY_CONNECTION_MISSING", ex.Message, StringComparison.Ordinal);
        Assert.Equal(before, builder.Services.Count);
    }

    [Fact]
    public void ShippedDailyConfigsKeepCandidateOff()
    {
        string serverSettings = ReadRepoText(Path.Combine("src", "Pencil2.Server", "appsettings.json"));
        Assert.DoesNotContain("CandidateMultiSchool", serverSettings, StringComparison.Ordinal);

        string appSettings = ReadRepoText(Path.Combine("src", "Pencil2.App", "appsettings.json"));
        Assert.DoesNotContain("CandidateMultiSchool", appSettings, StringComparison.Ordinal);
        Assert.Contains("\"ServerPilot\"", appSettings, StringComparison.Ordinal);
        Assert.Contains("\"Enabled\": true", appSettings, StringComparison.Ordinal);
    }

    [Fact]
    public void CandidateExampleTemplateIsDisabledAndSecretFree()
    {
        string template = ReadRepoText(Path.Combine(
            "deploy", "postgresql", "candidate", "appsettings.candidate.example.json"));
        using JsonDocument document = JsonDocument.Parse(template);
        JsonElement root = document.RootElement;

        Assert.False(root.GetProperty("CandidateMultiSchool").GetProperty("Enabled").GetBoolean());
        Assert.Equal(Version, root.GetProperty("CandidateMultiSchool").GetProperty("MinClientVersion").GetString());
        Assert.False(root.GetProperty("Tenancy").GetProperty("SubscriptionEnforcementEnabled").GetBoolean());
        Assert.False(root.GetProperty("Invitations").GetProperty("Enabled").GetBoolean());
        Assert.False(root.GetProperty("FirstSetupProgress").GetProperty("Enabled").GetBoolean());

        var propertyNames = new List<string>();
        CollectPropertyNames(root, propertyNames);
        foreach (string name in propertyNames)
        {
            Assert.DoesNotContain("password", name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("secret", name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("token", name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("apikey", name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("connectionstring", name, StringComparison.OrdinalIgnoreCase);
        }

        Assert.DoesNotContain("Password=", template, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Host=", template, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("never copy it over", template, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------- live labs

    [MultiSchoolPostgreSqlFact]
    public async Task EmptyRegistryBootsHealthyAndFailsClosedWithZeroSchoolConnections()
    {
        await using MultiSchoolFixture db = await MultiSchoolFixture.CreateAsync();
        // Deliberately NO tenant registration: the migrated registry is empty
        // even though both school databases exist and are fully migrated.
        var credentials = new TestCredentials(db.SchoolA, db.SchoolB);
        string storageRoot = NewStorageRoot();
        try
        {
            await using WebApplication app = await CreateCandidateHostAsync(db, credentials, storageRoot);
            using HttpClient http = app.GetTestClient();

            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/healthz")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/readyz")).StatusCode);

            // Login against a known-looking but unregistered code: uniform
            // credential refusal, and no school credential was ever resolved.
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await LoginAsync(http, CodeA, "directeur", DirectorPassword)).Status);
            Assert.Equal(0, credentials.Calls);

            // Authenticated-shape request: 404 routing refusal, still zero.
            using HttpResponseMessage me = await SendAsync(
                http, HttpMethod.Get, "/api/v1/auth/me", CodeA, new string('a', 43));
            Assert.Equal(HttpStatusCode.NotFound, me.StatusCode);
            Assert.Equal("TENANT_NOT_FOUND", (await ReadErrorAsync(me)).Code);
            Assert.Equal(0, credentials.Calls);

            // Feature-14 routes are mapped by the candidate builder but stay
            // fail-closed (503) without a coordinator activation port.
            using HttpRequestMessage preview = new(HttpMethod.Post, "/api/v1/auth/invitations/preview")
            {
                Content = JsonContent.Create(new InvitationPreviewRequest("synthetic-token"), options: JsonOptions),
            };
            preview.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, CodeA);
            preview.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.AppVersion, Pencil2HttpHeaders.SyntheticTenantVersion);
            using HttpResponseMessage previewResponse = await http.SendAsync(preview);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, previewResponse.StatusCode);
            Assert.Equal("INVITATION_UNAVAILABLE", (await ReadErrorAsync(previewResponse)).Code);
            Assert.Equal(0, credentials.Calls);
        }
        finally
        {
            DeleteStorageRoot(storageRoot);
        }
    }

    [MultiSchoolPostgreSqlFact]
    public async Task VersionAndSchoolCodeGatesRejectBeforeAnySchoolConnection()
    {
        await using MultiSchoolFixture db = await MultiSchoolFixture.CreateAsync();
        await RegisterTenantAsync(db.RegistryAdmin, db.IdA, CodeA, db.SchoolA, "ref-a");
        await RegisterTenantAsync(db.RegistryAdmin, db.IdB, CodeB, db.SchoolB, "ref-b");
        await SeedSchoolDataAsync(db.AdminA, StudentAName);
        await SeedSchoolDataAsync(db.AdminB, StudentBName);

        var credentials = new TestCredentials(db.SchoolA, db.SchoolB);
        string storageRoot = NewStorageRoot();
        try
        {
            await using WebApplication app = await CreateCandidateHostAsync(db, credentials, storageRoot);
            using HttpClient http = app.GetTestClient();

            // Outdated client version: 426 before registry/school work.
            (HttpStatusCode oldStatus, _, string oldBody) =
                await LoginRawAsync(http, CodeA, "0.2.0", DirectorPassword);
            Assert.Equal(HttpStatusCode.UpgradeRequired, oldStatus);
            Assert.Contains("APP_VERSION_OUTDATED", oldBody, StringComparison.Ordinal);
            Assert.Equal(0, credentials.Calls);

            // Missing version header: 426, still no school connection.
            using (HttpRequestMessage request = CredentialRequest(
                       HttpMethod.Post, "/api/v1/auth/login", CodeA, version: null,
                       body: new LoginRequest("directeur", DirectorPassword)))
            using (HttpResponseMessage response = await http.SendAsync(request))
            {
                Assert.Equal(HttpStatusCode.UpgradeRequired, response.StatusCode);
                Assert.Equal("APP_VERSION_REQUIRED", (await ReadErrorAsync(response)).Code);
            }

            Assert.Equal(0, credentials.Calls);

            // Malformed version: 426 invalid, still no school connection.
            (HttpStatusCode garbageStatus, _, string garbageBody) =
                await LoginRawAsync(http, CodeA, "not-a-version", DirectorPassword);
            Assert.Equal(HttpStatusCode.UpgradeRequired, garbageStatus);
            Assert.Contains("APP_VERSION_INVALID", garbageBody, StringComparison.Ordinal);
            Assert.Equal(0, credentials.Calls);

            // Missing school code: 400 before any school connection.
            using (HttpRequestMessage request = CredentialRequest(
                       HttpMethod.Post, "/api/v1/auth/login", code: null,
                       body: new LoginRequest("directeur", DirectorPassword)))
            using (HttpResponseMessage response = await http.SendAsync(request))
            {
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                Assert.Equal("SCHOOL_CODE_REQUIRED", (await ReadErrorAsync(response)).Code);
            }

            Assert.Equal(0, credentials.Calls);

            // Unnormalizable school code: 400 before any school connection.
            using (HttpResponseMessage response = await SendAsync(
                       http, HttpMethod.Post, "/api/v1/auth/login", "bad code!", null,
                       body: new LoginRequest("directeur", DirectorPassword)))
            {
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                Assert.Equal("SCHOOL_CODE_INVALID", (await ReadErrorAsync(response)).Code);
            }

            Assert.Equal(0, credentials.Calls);

            // Unknown (well-formed) school code: uniform 401 after registry
            // lookup only; no school credential resolution happened.
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await LoginAsync(http, "DEMO-UNKNOWN", "directeur", DirectorPassword)).Status);
            Assert.Equal(0, credentials.Calls);

            // Positive control: a fully gated request reaches school A.
            LoginResponse loginA = await LoginOkAsync(http, CodeA);
            Assert.True(credentials.Calls >= 1,
                $"Admitted login must resolve school credentials, got {credentials.Calls}.");
            SessionInfoDto meA = await MeOkAsync(http, CodeA, loginA.SessionToken);
            Assert.NotNull(meA.School);
            Assert.Equal(db.IdA, meA.School!.TenantId);
            Assert.Equal(Roles.Directeur, meA.Role);
        }
        finally
        {
            DeleteStorageRoot(storageRoot);
        }
    }

    [MultiSchoolPostgreSqlFact]
    public async Task SuspensionBumpsGenerationKillsOldSessions401AndOtherSchoolContinues()
    {
        await using MultiSchoolFixture db = await MultiSchoolFixture.CreateAsync();
        await RegisterTenantAsync(db.RegistryAdmin, db.IdA, CodeA, db.SchoolA, "ref-a");
        await RegisterTenantAsync(db.RegistryAdmin, db.IdB, CodeB, db.SchoolB, "ref-b");
        await SeedSchoolDataAsync(db.AdminA, StudentAName);
        await SeedSchoolDataAsync(db.AdminB, StudentBName);

        var credentials = new TestCredentials(db.SchoolA, db.SchoolB);
        string storageRoot = NewStorageRoot();
        try
        {
            await using WebApplication app = await CreateCandidateHostAsync(db, credentials, storageRoot);
            using HttpClient http = app.GetTestClient();

            LoginResponse loginA = await LoginOkAsync(http, CodeA);
            LoginResponse loginB = await LoginOkAsync(http, CodeB);
            Assert.Equal(db.IdA, (await MeOkAsync(http, CodeA, loginA.SessionToken)).School!.TenantId);
            Assert.Equal(db.IdB, (await MeOkAsync(http, CodeB, loginB.SessionToken)).School!.TenantId);

            (long revisionBefore, long generationBefore) = await TenantCountersAsync(db.RegistryAdmin, db.IdA);
            (long revisionBBefore, long generationBBefore) = await TenantCountersAsync(db.RegistryAdmin, db.IdB);

            // Operational suspension of A (generation +1 per registry update).
            await SetOperationalStatusAsync(db.RegistryAdmin, db.IdA, "Suspended");

            // Fresh credential attempt for suspended A: uniform 401.
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await LoginAsync(http, CodeA, "directeur", DirectorPassword)).Status);

            // Existing A session on a school route: 503 tenant-not-active.
            using (HttpResponseMessage suspendedMe = await SendAsync(
                       http, HttpMethod.Get, "/api/v1/auth/me", CodeA, loginA.SessionToken))
            {
                Assert.Equal(HttpStatusCode.ServiceUnavailable, suspendedMe.StatusCode);
                Assert.Equal("TENANT_NOT_ACTIVE", (await ReadErrorAsync(suspendedMe)).Code);
            }

            // B keeps serving through A's whole suspension.
            Assert.Equal(HttpStatusCode.OK,
                (await SendAsync(http, HttpMethod.Get, "/api/v1/auth/me", CodeB, loginB.SessionToken)).StatusCode);

            // Reactivation raises the generation again; the pre-suspension
            // session must now be dead with 401, a fresh login works, and B's
            // session/generation/revision never moved.
            await SetOperationalStatusAsync(db.RegistryAdmin, db.IdA, "Active");
            (long revisionAfter, long generationAfter) = await TenantCountersAsync(db.RegistryAdmin, db.IdA);
            Assert.True(generationAfter > generationBefore,
                $"Suspension/reactivation must raise access generation ({generationBefore} -> {generationAfter}).");
            Assert.True(revisionAfter > revisionBefore);
            (long revisionBAfter, long generationBAfter) = await TenantCountersAsync(db.RegistryAdmin, db.IdB);
            Assert.Equal(revisionBBefore, revisionBAfter);
            Assert.Equal(generationBBefore, generationBAfter);

            using (HttpResponseMessage staleMe = await SendAsync(
                       http, HttpMethod.Get, "/api/v1/auth/me", CodeA, loginA.SessionToken))
            {
                Assert.Equal(HttpStatusCode.Unauthorized, staleMe.StatusCode);
            }

            LoginResponse loginA2 = await LoginOkAsync(http, CodeA);
            Assert.Equal(db.IdA, (await MeOkAsync(http, CodeA, loginA2.SessionToken)).School!.TenantId);
            Assert.Equal(HttpStatusCode.OK,
                (await SendAsync(http, HttpMethod.Get, "/api/v1/auth/me", CodeB, loginB.SessionToken)).StatusCode);
        }
        finally
        {
            DeleteStorageRoot(storageRoot);
        }
    }

    [MultiSchoolPostgreSqlFact]
    public async Task PlatformReadyWhileOneSchoolBrokenHealthySchoolKeepsServing()
    {
        await using MultiSchoolFixture db = await MultiSchoolFixture.CreateAsync();
        await RegisterTenantAsync(db.RegistryAdmin, db.IdA, CodeA, db.SchoolA, "ref-a");
        await RegisterTenantAsync(db.RegistryAdmin, db.IdB, CodeB, db.SchoolB, "ref-b");
        await SeedSchoolDataAsync(db.AdminA, StudentAName);
        await SeedSchoolDataAsync(db.AdminB, StudentBName);

        var credentials = new TestCredentials(db.SchoolA, db.SchoolB);
        string storageRoot = NewStorageRoot();
        try
        {
            await using WebApplication app = await CreateCandidateHostAsync(db, credentials, storageRoot);
            using HttpClient http = app.GetTestClient();

            LoginResponse loginA = await LoginOkAsync(http, CodeA);
            LoginResponse loginB = await LoginOkAsync(http, CodeB);
            Assert.Equal(HttpStatusCode.OK,
                (await SendAsync(http, HttpMethod.Get, "/api/v1/auth/me", CodeB, loginB.SessionToken)).StatusCode);

            // Break school B's destination only (registry now points B at a
            // database the B credential cannot verify as B).
            await SetTenantDatabaseAsync(db.RegistryAdmin, db.IdB, "pencil2_broken_wave10");

            // Platform readiness is independent of any single school.
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/healthz")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/readyz")).StatusCode);

            // B fails closed with 503 on credential and session paths.
            using (HttpResponseMessage brokenLogin = await SendLoginRawHttpAsync(http, CodeB))
            {
                Assert.Equal(HttpStatusCode.ServiceUnavailable, brokenLogin.StatusCode);
                Assert.Equal("TENANT_DESTINATION_UNVERIFIED", (await ReadErrorAsync(brokenLogin)).Code);
            }

            using (HttpResponseMessage brokenMe = await SendAsync(
                       http, HttpMethod.Get, "/api/v1/auth/me", CodeB, loginB.SessionToken))
            {
                Assert.Equal(HttpStatusCode.ServiceUnavailable, brokenMe.StatusCode);
                Assert.Equal("TENANT_DESTINATION_UNVERIFIED", (await ReadErrorAsync(brokenMe)).Code);
            }

            // A is untouched: existing session and fresh login both work.
            Assert.Equal(db.IdA, (await MeOkAsync(http, CodeA, loginA.SessionToken)).School!.TenantId);
            LoginResponse loginA2 = await LoginOkAsync(http, CodeA);
            Assert.Equal(db.IdA, (await MeOkAsync(http, CodeA, loginA2.SessionToken)).School!.TenantId);
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/readyz")).StatusCode);

            // Restoring B's destination serves B again with a fresh login;
            // the pre-breakage B session stays revoked by the rotation fence.
            await SetTenantDatabaseAsync(db.RegistryAdmin, db.IdB, db.SchoolBDatabaseName);
            using (HttpResponseMessage staleB = await SendAsync(
                       http, HttpMethod.Get, "/api/v1/auth/me", CodeB, loginB.SessionToken))
            {
                Assert.Equal(HttpStatusCode.Unauthorized, staleB.StatusCode);
            }

            LoginResponse loginB2 = await LoginOkAsync(http, CodeB);
            Assert.Equal(db.IdB, (await MeOkAsync(http, CodeB, loginB2.SessionToken)).School!.TenantId);
        }
        finally
        {
            DeleteStorageRoot(storageRoot);
        }
    }

    // ------------------------------------------------------------ host setup

    private sealed class StubCredentials : ITenantCredentialResolver
    {
        public Task<string> ResolveAsync(
            string clusterId, string credentialRef, long credentialVersion, CancellationToken ct) =>
            Task.FromResult(string.Empty);
    }

    private sealed class TestCredentials(string schoolA, string schoolB) : ITenantCredentialResolver
    {
        private int _calls;

        internal int Calls => Volatile.Read(ref _calls);

        public Task<string> ResolveAsync(
            string clusterId, string credentialRef, long credentialVersion, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _calls);
            return Task.FromResult((clusterId, credentialRef, credentialVersion) switch
            {
                ("synthetic", "ref-a", 1) => schoolA,
                ("synthetic", "ref-b", 1) => schoolB,
                _ => throw new InvalidOperationException("Unknown synthetic credential reference."),
            });
        }
    }

    private static async Task<WebApplication> CreateCandidateHostAsync(
        MultiSchoolFixture db, TestCredentials credentials, string storageRoot)
    {
        var builder = CompositionTestHost.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Environment.EnvironmentName = "Testing";
        builder.Configuration["CandidateMultiSchool:Enabled"] = "true";
        builder.Configuration["CandidateMultiSchool:MinClientVersion"] = Version;
        // Test-only: map the feature-14 routes so their fail-closed 503
        // (no activation port registered by the candidate builder) is proven;
        // shipped configurations keep Invitations disabled by default.
        builder.Configuration["Invitations:Enabled"] = "true";
        builder.Configuration["Server:AuthRateLimitPermitLimit"] = "100000";
        builder.Configuration["Server:AuthRateLimitWindowSeconds"] = "60";

        var runtime = new CandidateMultiSchoolRuntime(db.RegistryReader, credentials, storageRoot);
        WebApplication? app = await CandidateMultiSchoolComposition.BuildCandidateHostAsync(builder, runtime);
        Assert.NotNull(app);
        await app!.StartAsync();
        return app;
    }

    private static string NewStorageRoot()
    {
        string root = Path.Combine(
            Path.GetTempPath(), "pencil2-wave10-track2-storage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void DeleteStorageRoot(string root)
    {
        try
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best-effort temp cleanup; the lab database disposal is the gate.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    // -------------------------------------------------------------- http/API

    private static HttpRequestMessage CredentialRequest(
        HttpMethod method, string path, string? code, string? token = null,
        string? version = Version, object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (version is not null)
        {
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.AppVersion, version);
        }

        if (code is not null)
        {
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, code);
        }

        if (token is not null)
        {
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SessionToken, token);
        }

        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.CycleCode, "secondary_collegial");
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: JsonOptions);
        }

        return request;
    }

    private static Task<HttpResponseMessage> SendAsync(
        HttpClient http, HttpMethod method, string path, string? code, string? token,
        string? version = Version, object? body = null) =>
        http.SendAsync(CredentialRequest(method, path, code, token, version, body));

    private static async Task<(HttpStatusCode Status, LoginResponse? Body, string Raw)> LoginRawAsync(
        HttpClient http, string code, string? version, string password)
    {
        using HttpRequestMessage request = CredentialRequest(
            HttpMethod.Post, "/api/v1/auth/login", code, version: version,
            body: new LoginRequest("directeur", password));
        using HttpResponseMessage response = await http.SendAsync(request);
        string raw = await response.Content.ReadAsStringAsync();
        LoginResponse? body = response.StatusCode == HttpStatusCode.OK
            ? JsonSerializer.Deserialize<LoginResponse>(raw, JsonOptions)
            : null;
        return (response.StatusCode, body, raw);
    }

    private static async Task<HttpResponseMessage> SendLoginRawHttpAsync(HttpClient http, string code) =>
        await http.SendAsync(CredentialRequest(
            HttpMethod.Post, "/api/v1/auth/login", code,
            body: new LoginRequest("directeur", DirectorPassword)));

    private static async Task<(HttpStatusCode Status, LoginResponse? Body)> LoginAsync(
        HttpClient http, string code, string userName, string password)
    {
        using HttpRequestMessage request = CredentialRequest(
            HttpMethod.Post, "/api/v1/auth/login", code,
            body: new LoginRequest(userName, password));
        using HttpResponseMessage response = await http.SendAsync(request);
        LoginResponse? body = response.StatusCode == HttpStatusCode.OK
            ? await response.Content.ReadFromJsonAsync<LoginResponse>(JsonOptions)
            : null;
        return (response.StatusCode, body);
    }

    private static async Task<LoginResponse> LoginOkAsync(HttpClient http, string code)
    {
        (HttpStatusCode status, LoginResponse? body) = await LoginAsync(http, code, "directeur", DirectorPassword);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.NotNull(body);
        Assert.False(string.IsNullOrWhiteSpace(body!.SessionToken));
        Assert.NotNull(body.Session.School);
        return body;
    }

    private static async Task<SessionInfoDto> MeOkAsync(HttpClient http, string code, string token)
    {
        using HttpResponseMessage response = await SendAsync(http, HttpMethod.Get, "/api/v1/auth/me", code, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        SessionInfoDto? me = await response.Content.ReadFromJsonAsync<SessionInfoDto>(JsonOptions);
        Assert.NotNull(me);
        return me!;
    }

    private static async Task<ApiErrorResponse> ReadErrorAsync(HttpResponseMessage response)
    {
        ApiErrorResponse? error = await response.Content.ReadFromJsonAsync<ApiErrorResponse>(JsonOptions);
        Assert.NotNull(error);
        return error!;
    }

    // ------------------------------------------------------------ db seeding

    private static async Task RegisterTenantAsync(
        string admin, Guid id, string code, string schoolConnection, string reference)
    {
        await using var connection = new NpgsqlConnection(admin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            INSERT INTO registry.tenants(tenant_id,login_code_normalized,tenant_kind,display_name,status,
                cluster_id,database_name,credential_ref,credential_version)
            VALUES (@id,@code,'Demo',@code,'Active','synthetic',@database,@reference,1)
            """, connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("code", LoginCode.Normalize(code));
        command.Parameters.AddWithValue("database", new NpgsqlConnectionStringBuilder(schoolConnection).Database!);
        command.Parameters.AddWithValue("reference", reference);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task SeedSchoolDataAsync(string adminConnection, string studentName)
    {
        await using var connection = new NpgsqlConnection(adminConnection);
        await connection.OpenAsync();

        await using (var insert = connection.CreateCommand())
        {
            insert.CommandText = """
                INSERT INTO users(id,name,full_name,email,role,password_hash,disabled,must_change_password,revision,created_at)
                VALUES (1,'directeur','directeur','directeur@school.local',@role,@hash,false,false,0,'2026-12-13T10:00:00.000Z')
                """;
            insert.Parameters.AddWithValue("role", Roles.Directeur);
            insert.Parameters.AddWithValue("hash", Hasher.Hash(DirectorPassword));
            await insert.ExecuteNonQueryAsync();
        }

        await using var seed = new NpgsqlCommand("""
            INSERT INTO school_identity(key,value) VALUES ('logo','logo-seed');
            INSERT INTO school_years(school_year,state,start_date,end_date,created_at,updated_at)
                VALUES ('2026/2027','active','2026-08-01','2027-07-31','2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z');
            INSERT INTO cycles(code,label_ar,sort_order,is_active,created_at,updated_at)
                VALUES ('secondary_collegial','إعدادي',2,true,'2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z');
            INSERT INTO education_levels(level_code,cycle_code,label_ar,sort_order,is_active,is_wildcard,created_at,updated_at)
                VALUES ('1AC','secondary_collegial','الأولى',1,true,false,'2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z');
            INSERT INTO sections(section_code,raw_name,normalized_name,cycle_code,level_code,school_year,is_active,
                                 normalizer_version,created_at,updated_at)
                VALUES ('1APIC-1','1APIC-1','1apic-1','secondary_collegial','1AC','2026/2027',true,1,'2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z');
            INSERT INTO students(id,code,full_name,birth_place,section,level,school_name,school_year,status,
                                 registration_type,cycle_code,created_at,updated_at)
                VALUES (100,'100',@student,'','1APIC-1','1AC','seed','2026/2027','active','new','secondary_collegial','2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z')
            """, connection);
        seed.Parameters.AddWithValue("student", studentName);
        await seed.ExecuteNonQueryAsync();
    }

    private static async Task SetOperationalStatusAsync(string admin, Guid tenantId, string status)
    {
        await using var connection = new NpgsqlConnection(admin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            UPDATE registry.tenants
               SET status = @status, access_generation = access_generation + 1, revision = revision + 1
             WHERE tenant_id = @tenant_id
            """, connection);
        command.Parameters.AddWithValue("status", status);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task SetTenantDatabaseAsync(string admin, Guid tenantId, string databaseName)
    {
        await using var connection = new NpgsqlConnection(admin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            UPDATE registry.tenants SET database_name = @database WHERE tenant_id = @tenant_id
            """, connection);
        command.Parameters.AddWithValue("database", databaseName);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<(long Revision, long Generation)> TenantCountersAsync(string admin, Guid tenantId)
    {
        await using var connection = new NpgsqlConnection(admin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT revision, access_generation FROM registry.tenants WHERE tenant_id = @tenant_id", connection);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetInt64(0), reader.GetInt64(1));
    }

    // ---------------------------------------------------------------- helpers

    private static IConfiguration ConfigWith(params (string Key, string Value)[] entries) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(entries.ToDictionary(entry => entry.Key, entry => (string?)entry.Value))
            .Build();

    private static void CollectPropertyNames(JsonElement element, List<string> names)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in element.EnumerateObject())
            {
                names.Add(property.Name);
                CollectPropertyNames(property.Value, names);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
            {
                CollectPropertyNames(item, names);
            }
        }
    }

    private static string ReadRepoText(string relativePath, [CallerFilePath] string callerFilePath = "")
    {
        string[] roots =
        [
            Path.GetDirectoryName(callerFilePath) ?? string.Empty,
            AppContext.BaseDirectory,
            Directory.GetCurrentDirectory(),
        ];
        foreach (string root in roots)
        {
            DirectoryInfo? directory = string.IsNullOrEmpty(root) ? null : new DirectoryInfo(root);
            for (int depth = 0; depth < 16 && directory is not null; depth++)
            {
                string candidate = Path.Combine(directory.FullName, relativePath);
                if (File.Exists(candidate))
                {
                    return File.ReadAllText(candidate);
                }

                candidate = Path.Combine(directory.FullName, "dotnet", relativePath);
                if (File.Exists(candidate))
                {
                    return File.ReadAllText(candidate);
                }

                directory = directory.Parent;
            }
        }

        throw new FileNotFoundException($"Could not locate {relativePath} within the repository tree.");
    }
}
