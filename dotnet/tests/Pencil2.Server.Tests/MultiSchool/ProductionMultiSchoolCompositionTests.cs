using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.StageRules;
using Pencil2.Contracts;
using Pencil2.Contracts.Tenancy;
using Pencil2.Infrastructure.Auth;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.ImportCenter;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Invitations;
using Pencil2.Server.Tenancy.Resources;
using Pencil2.Server.Tenancy.Routing;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Finding-1 server-hosting verification: the production multi-school
/// composition is a real, separately opt-in, fail-closed path (disabled
/// by default, refuses Testing, requires configured secret references,
/// never falls back to the single-school host), the synthetic host keeps
/// its Testing-only guard, both share one tenant host (route/service
/// parity, including teachers, weekly absences, school files and
/// correspondence), and the tenant staged-upload purge runs per tenant
/// through the background job runner. Pure gates run without a database;
/// the live cases use the disposable loopback PostgreSQL lab with
/// synthetic data only. This file does not touch shipped configuration.
/// </summary>
public sealed class ProductionMultiSchoolCompositionTests : IDisposable
{
    private const string CodeA = "DEMO-A";
    private const string CodeB = "DEMO-B";
    private const string Version = Pencil2HttpHeaders.SyntheticTenantVersion;
    private const string DirectorPassword = "Wave10Director#2026";
    private const string StudentAName = "أحمد التجريبي";
    private const string StudentBName = "سلمى التجريبية";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly PasswordHasher Hasher = new();

    private readonly List<NpgsqlDataSource> _dataSources = [];
    private readonly List<string> _tempRoots = [];

    public void Dispose()
    {
        foreach (NpgsqlDataSource source in _dataSources)
        {
            source.Dispose();
        }

        foreach (string root in _tempRoots)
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
                // Best-effort temp cleanup.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    // ------------------------------------------------------------ pure gates

    [Fact]
    public void ProductionOptionsDefaultDisabledAndKeyAbsentOrFalseNeverEnables()
    {
        Assert.False(new ProductionMultiSchoolOptions().Enabled);
        Assert.False(ProductionMultiSchoolComposition.IsEnabled(ConfigWith()));
        Assert.False(ProductionMultiSchoolComposition.IsEnabled(
            ConfigWith(("MultiSchool:Enabled", "false"))));
        Assert.True(ProductionMultiSchoolComposition.IsEnabled(
            ConfigWith(("MultiSchool:Enabled", "true"))));

        ProductionMultiSchoolOptions bound = ProductionMultiSchoolComposition.GetOptions(ConfigWith());
        Assert.False(bound.Enabled);
        Assert.Null(bound.MinClientVersion);
        Assert.Empty(bound.TenantCredentials);
    }

    [Fact]
    public async Task BuildProductionWhenDisabledRegistersNothingAndReturnsNull()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Environment.EnvironmentName = "Production";
        int before = builder.Services.Count;

        WebApplication? app = await ProductionMultiSchoolComposition.BuildProductionHostAsync(
            builder, new ProductionMultiSchoolRuntime(string.Empty, null, string.Empty));

        Assert.Null(app);
        Assert.Equal(before, builder.Services.Count);
    }

    [Fact]
    public void ValidatorReportsMissingRegistryMappingAndStorage()
    {
        IConfiguration config = ConfigWith(("MultiSchool:Enabled", "true"));
        IReadOnlyList<CandidateMultiSchoolValidationIssue> issues =
            ProductionMultiSchoolComposition.Validate(
                config, new ProductionMultiSchoolRuntime(string.Empty, null, string.Empty), "Production");

        Assert.Contains(issues, issue => issue.Code == "MULTISCHOOL_REGISTRY_CONNECTION_MISSING");
        Assert.Contains(issues, issue => issue.Code == "MULTISCHOOL_CREDENTIAL_MAPPING_MISSING");
        Assert.Contains(issues, issue => issue.Code == "MULTISCHOOL_STORAGE_ROOT_MISSING");
    }

    [Fact]
    public void ValidatorRefusesTestingEnvironmentOnly()
    {
        IConfiguration config = ConfigWith(("MultiSchool:Enabled", "true"));
        var runtime = new ProductionMultiSchoolRuntime(
            FakeConnectionString("unused_registry"), new StubCredentials(), Path.GetTempPath());

        IReadOnlyList<CandidateMultiSchoolValidationIssue> testing =
            ProductionMultiSchoolComposition.Validate(config, runtime, "Testing");
        Assert.Contains(testing, issue => issue.Code == "MULTISCHOOL_ENVIRONMENT_IS_TESTING");

        foreach (string environment in new[] { "Production", "Staging", "Development" })
        {
            Assert.DoesNotContain(
                ProductionMultiSchoolComposition.Validate(config, runtime, environment),
                issue => issue.Code == "MULTISCHOOL_ENVIRONMENT_IS_TESTING");
        }
    }

    [Fact]
    public void ValidatorRejectsInvalidOrTooLowMinClientVersion()
    {
        var runtime = new ProductionMultiSchoolRuntime(
            FakeConnectionString("unused_registry"), new StubCredentials(), Path.GetTempPath());

        IReadOnlyList<CandidateMultiSchoolValidationIssue> invalid =
            ProductionMultiSchoolComposition.Validate(
                ConfigWith(
                    ("MultiSchool:Enabled", "true"),
                    ("MultiSchool:MinClientVersion", "not-a-version")),
                runtime, "Production");
        Assert.Contains(invalid, issue => issue.Code == "MULTISCHOOL_MIN_CLIENT_VERSION_INVALID");

        IReadOnlyList<CandidateMultiSchoolValidationIssue> tooLow =
            ProductionMultiSchoolComposition.Validate(
                ConfigWith(
                    ("MultiSchool:Enabled", "true"),
                    ("MultiSchool:MinClientVersion", "0.2.0")),
                runtime, "Production");
        Assert.Contains(tooLow, issue => issue.Code == "MULTISCHOOL_MIN_CLIENT_VERSION_TOO_LOW");

        IReadOnlyList<CandidateMultiSchoolValidationIssue> atFloor =
            ProductionMultiSchoolComposition.Validate(
                ConfigWith(
                    ("MultiSchool:Enabled", "true"),
                    ("MultiSchool:MinClientVersion", Version)),
                runtime, "Production");
        Assert.DoesNotContain(
            atFloor, issue => issue.Code.StartsWith("MULTISCHOOL_MIN_CLIENT_VERSION", StringComparison.Ordinal));
    }

    [Fact]
    public void ValidatorRejectsFallbackSelectionAndInlineSecretsWithoutEchoingValues()
    {
        var runtime = new ProductionMultiSchoolRuntime(
            FakeConnectionString("unused_registry"), new StubCredentials(), Path.GetTempPath());

        IReadOnlyList<CandidateMultiSchoolValidationIssue> fallback =
            ProductionMultiSchoolComposition.Validate(
                ConfigWith(
                    ("MultiSchool:Enabled", "true"),
                    ("MultiSchool:FallbackSchoolCode", "DEMO-A")),
                runtime, "Production");
        CandidateMultiSchoolValidationIssue fallbackIssue = Assert.Single(
            fallback, issue => issue.Code == "MULTISCHOOL_FALLBACK_SELECTION_FORBIDDEN");
        Assert.DoesNotContain("DEMO-A", fallbackIssue.Message, StringComparison.Ordinal);

        const string inlineSecret = "should-never-appear";
        IReadOnlyList<CandidateMultiSchoolValidationIssue> secrets =
            ProductionMultiSchoolComposition.Validate(
                ConfigWith(
                    ("MultiSchool:Enabled", "true"),
                    ("MultiSchool:RegistryConnectionString", inlineSecret)),
                runtime, "Production");
        CandidateMultiSchoolValidationIssue secretIssue = Assert.Single(
            secrets, issue => issue.Code == "MULTISCHOOL_INLINE_SECRET_FORBIDDEN");
        Assert.DoesNotContain(inlineSecret, secretIssue.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BuildEnabledWithMissingSettingsThrowsCodesAndRegistersNothing()
    {
        var builder = CompositionTestHost.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.Environment.EnvironmentName = "Production";
        builder.Configuration["MultiSchool:Enabled"] = "true";
        int before = builder.Services.Count;

        InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await ProductionMultiSchoolComposition.BuildProductionHostAsync(
                builder, new ProductionMultiSchoolRuntime(string.Empty, null, string.Empty)));

        Assert.Contains("MULTISCHOOL_CREDENTIAL_MAPPING_MISSING", ex.Message, StringComparison.Ordinal);
        Assert.Contains("MULTISCHOOL_REGISTRY_CONNECTION_MISSING", ex.Message, StringComparison.Ordinal);
        Assert.Equal(before, builder.Services.Count);
    }

    [Fact]
    public void SyntheticHostStillRequiresTesting()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Environment.EnvironmentName = "Production";

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() =>
            SyntheticSchoolHost.Build(
                builder, FakeConnectionString("unused_registry"), new StubCredentials(), Path.GetTempPath()));

        Assert.Contains("testing", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------- credential resolution

    [Fact]
    public async Task EnvironmentResolverResolvesExactTupleAndFailsClosed()
    {
        string validSecret = FakeConnectionString("school_a");
        var secrets = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["PENCIL2_TENANT_SECRET_A_V1"] = validSecret,
            ["PENCIL2_TENANT_SECRET_BLANK_V1"] = "   ",
        };
        var resolver = new EnvironmentTenantCredentialResolver(
            new[]
            {
                new TenantCredentialReferenceOptions
                {
                    ClusterId = "cluster-1",
                    CredentialRef = "ref-a",
                    CredentialVersion = 1,
                    EnvironmentVariable = "PENCIL2_TENANT_SECRET_A_V1",
                },
                new TenantCredentialReferenceOptions
                {
                    ClusterId = "cluster-1",
                    CredentialRef = "ref-blank",
                    CredentialVersion = 1,
                    EnvironmentVariable = "PENCIL2_TENANT_SECRET_BLANK_V1",
                },
                new TenantCredentialReferenceOptions
                {
                    ClusterId = "cluster-1",
                    CredentialRef = "ref-missing",
                    CredentialVersion = 1,
                    EnvironmentVariable = "PENCIL2_TENANT_SECRET_NOT_SET",
                },
            },
            name => secrets.TryGetValue(name, out string? value) ? value : null);

        Assert.Equal(
            validSecret,
            await resolver.ResolveAsync("cluster-1", "ref-a", 1, CancellationToken.None));

        // Unknown cluster / reference / version: fail closed, never another school's secret.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            resolver.ResolveAsync("cluster-1", "ref-unknown", 1, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            resolver.ResolveAsync("cluster-2", "ref-a", 1, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            resolver.ResolveAsync("cluster-1", "ref-a", 2, CancellationToken.None));

        // Blank or absent secret-store values: fail closed.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            resolver.ResolveAsync("cluster-1", "ref-blank", 1, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            resolver.ResolveAsync("cluster-1", "ref-missing", 1, CancellationToken.None));
    }

    [Fact]
    public async Task EnvironmentResolverRejectsMalformedSecretWithoutEchoingIt()
    {
        const string malformed = "Database=only-database-no-host";
        var resolver = new EnvironmentTenantCredentialResolver(
            new[]
            {
                new TenantCredentialReferenceOptions
                {
                    ClusterId = "cluster-1",
                    CredentialRef = "ref-broken",
                    CredentialVersion = 1,
                    EnvironmentVariable = "PENCIL2_TENANT_SECRET_BROKEN_V1",
                },
            },
            _ => malformed);

        InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            resolver.ResolveAsync("cluster-1", "ref-broken", 1, CancellationToken.None));

        Assert.DoesNotContain(malformed, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EnvironmentResolverCreateFromConfigurationIsNullWhenEmptyAndRejectsBadEntries()
    {
        Assert.Null(EnvironmentTenantCredentialResolver.Create(ConfigWith(), "MultiSchool"));
        Assert.Throws<ArgumentException>(() => EnvironmentTenantCredentialResolver.Create(
            ConfigWith(("MultiSchool:TenantCredentials:0:ClusterId", "cluster-1")), "MultiSchool"));

        IConfiguration valid = ConfigWith(
            ("MultiSchool:TenantCredentials:0:ClusterId", "cluster-1"),
            ("MultiSchool:TenantCredentials:0:CredentialRef", "ref-a"),
            ("MultiSchool:TenantCredentials:0:CredentialVersion", "1"),
            ("MultiSchool:TenantCredentials:0:EnvironmentVariable", "PENCIL2_TENANT_SECRET_A_V1"),
            ("MultiSchool:TenantCredentials:1:ClusterId", "cluster-1"),
            ("MultiSchool:TenantCredentials:1:CredentialRef", "ref-b"),
            ("MultiSchool:TenantCredentials:1:CredentialVersion", "2"),
            ("MultiSchool:TenantCredentials:1:EnvironmentVariable", "PENCIL2_TENANT_SECRET_B_V2"));
        ITenantCredentialResolver? resolver = EnvironmentTenantCredentialResolver.Create(valid, "MultiSchool");
        Assert.NotNull(resolver);
        Assert.Equal(
            2,
            Assert.IsType<EnvironmentTenantCredentialResolver>(resolver).ConfiguredReferenceCount);

        IConfiguration badName = ConfigWith(
            ("MultiSchool:TenantCredentials:0:ClusterId", "cluster-1"),
            ("MultiSchool:TenantCredentials:0:CredentialRef", "ref-a"),
            ("MultiSchool:TenantCredentials:0:CredentialVersion", "1"),
            ("MultiSchool:TenantCredentials:0:EnvironmentVariable", "1NOT-A-NAME"));
        Assert.Throws<ArgumentException>(() =>
            EnvironmentTenantCredentialResolver.Create(badName, "MultiSchool"));

        IConfiguration duplicate = ConfigWith(
            ("MultiSchool:TenantCredentials:0:ClusterId", "cluster-1"),
            ("MultiSchool:TenantCredentials:0:CredentialRef", "ref-a"),
            ("MultiSchool:TenantCredentials:0:CredentialVersion", "1"),
            ("MultiSchool:TenantCredentials:0:EnvironmentVariable", "PENCIL2_TENANT_SECRET_A_V1"),
            ("MultiSchool:TenantCredentials:1:ClusterId", "cluster-1"),
            ("MultiSchool:TenantCredentials:1:CredentialRef", "ref-a"),
            ("MultiSchool:TenantCredentials:1:CredentialVersion", "1"),
            ("MultiSchool:TenantCredentials:1:EnvironmentVariable", "PENCIL2_TENANT_SECRET_A_V1"));
        ArgumentException duplicateEx = Assert.Throws<ArgumentException>(() =>
            EnvironmentTenantCredentialResolver.Create(duplicate, "MultiSchool"));
        Assert.DoesNotContain("PENCIL2_TENANT_SECRET_A_V1", duplicateEx.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------ host parity

    [Fact]
    public async Task SyntheticAndProductionHostsShareRoutesAndTenantServices()
    {
        string storageRoot = NewStorageRoot();
        string registryReader = FakeConnectionString("unused_registry");

        await using WebApplication syntheticApp = BuildSyntheticHost(registryReader, storageRoot);
        // Mirror the candidate composition wiring on the synthetic host so
        // both sides expose the invitation surface before comparing.
        syntheticApp.MapInvitationEndpoints();
        syntheticApp.MapFirstSetupProgressEndpoints();

        await using WebApplication productionApp = BuildProductionHost(registryReader, storageRoot);

        HashSet<string> syntheticRoutes = RoutePatterns(syntheticApp);
        HashSet<string> productionRoutes = RoutePatterns(productionApp);
        Assert.True(
            syntheticRoutes.SetEquals(productionRoutes),
            "Tenant host route parity drifted. Only synthetic: "
            + string.Join(", ", syntheticRoutes.Except(productionRoutes).OrderBy(r => r, StringComparer.Ordinal))
            + ". Only production: "
            + string.Join(", ", productionRoutes.Except(syntheticRoutes).OrderBy(r => r, StringComparer.Ordinal)));

        string[] expectedFragments =
        [
            "/api/v1/teachers/manage/list",
            "/api/v1/absences/weekly/catalog",
            "/api/v1/correspondence/school-files",
            "/api/v1/correspondence/letters",
            "/api/v1/timetable/redistribution/workspace",
            "/api/v1/orientation/screen",
            "/api/v1/councils/class-council/overview",
            "/api/v1/office-telemetry",
            "/api/v1/staff/inspectors",
        ];
        foreach (string fragment in expectedFragments)
        {
            Assert.Contains(productionRoutes, route => route.Contains(fragment, StringComparison.Ordinal));
            Assert.Contains(syntheticRoutes, route => route.Contains(fragment, StringComparison.Ordinal));
        }

        AssertTenantHostServices(syntheticApp);
        AssertTenantHostServices(productionApp);
    }

    private static void AssertTenantHostServices(WebApplication app)
    {
        ISchoolCalendar calendar = app.Services.GetRequiredService<ISchoolCalendar>();
        Assert.Equal("TenantSchoolCalendar", calendar.GetType().Name);

        Assert.IsType<TenantStagedUploadStore>(
            app.Services.GetRequiredService<IServerStagedUploadStore>());

        IEnumerable<IHostedService> hosted = app.Services.GetServices<IHostedService>();
        Assert.Contains(hosted, service => service.GetType().Name == "TenantStagedUploadPurgeHostedService");

        using IServiceScope scope = app.Services.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetService<CorrespondenceService>());
        Assert.NotNull(scope.ServiceProvider.GetService<IReferenceDataService>());
    }

    private static HashSet<string> RoutePatterns(WebApplication app)
    {
        var routeBuilder = (Microsoft.AspNetCore.Routing.IEndpointRouteBuilder)app;
        return routeBuilder.DataSources
            .SelectMany(dataSource => dataSource.Endpoints)
            .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .Select(endpoint => endpoint.RoutePattern.RawText)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
    }

    private static WebApplication BuildSyntheticHost(string registryReader, string storageRoot)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Environment.EnvironmentName = "Testing";
        WebApplication app = SyntheticSchoolHost.Build(
            builder, registryReader, new StubCredentials(), storageRoot);
        return app;
    }

    private static WebApplication BuildProductionHost(string registryReader, string storageRoot)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Environment.EnvironmentName = "Production";
        var runtime = new ProductionMultiSchoolRuntime(registryReader, new StubCredentials(), storageRoot);
        return ProductionMultiSchoolComposition.BuildHost(builder, runtime);
    }

    // ------------------------------------------------------------- purge cycle

    [Fact]
    public async Task StagedPurgeCycleWithNoTenantsDoesNothing()
    {
        var store = new CountingStagedUploadStore();
        TenantStagedUploadPurger purger = CreatePurger(store, _ => throw new InvalidOperationException("must not resolve"));
        var service = new TenantStagedUploadPurgeHostedService(
            purger, _ => Task.FromResult<IReadOnlyList<Guid>>([]));

        IReadOnlyList<TenantBackgroundJobOutcome> outcomes = await service.RunOnceAsync(CancellationToken.None);

        Assert.Empty(outcomes);
        Assert.Equal(0, store.PurgeCalls);
    }

    [Fact]
    public async Task StagedPurgeCycleRunsOncePerTenantInsideFreshScopes()
    {
        Guid tenantId = Guid.NewGuid();
        var store = new CountingStagedUploadStore();
        var resolved = new List<Guid>();
        TenantStagedUploadPurger purger = CreatePurger(store, id =>
        {
            lock (resolved)
            {
                resolved.Add(id);
            }

            return Task.FromResult(NewDestination(id));
        });
        var service = new TenantStagedUploadPurgeHostedService(
            purger, _ => Task.FromResult<IReadOnlyList<Guid>>([tenantId, tenantId]));

        IReadOnlyList<TenantBackgroundJobOutcome> outcomes = await service.RunOnceAsync(CancellationToken.None);

        TenantBackgroundJobOutcome outcome = Assert.Single(outcomes);
        Assert.Equal(tenantId, outcome.TenantId);
        Assert.Equal(TenantBackgroundJobStatus.Succeeded, outcome.Status);
        Assert.Equal(1, store.PurgeCalls);
        Assert.Equal(new[] { tenantId }, resolved);
    }

    private static TenantStagedUploadPurger CreatePurger(
        IServerStagedUploadStore store,
        Func<Guid, Task<TenantDestination>> resolve)
    {
        var runner = new TenantBackgroundJobRunner(
            (tenantId, _) => resolve(tenantId),
            new TenantOperationScope());
        return new TenantStagedUploadPurger(runner, store);
    }

    private TenantDestination NewDestination(Guid tenantId)
    {
        NpgsqlDataSource source = NpgsqlDataSource.Create(FakeConnectionString($"tenant_{tenantId:N}"));
        _dataSources.Add(source);
        return new TenantDestination(
            tenantId,
            "cluster-test",
            $"tenant_{tenantId:N}",
            AccessGeneration: 1,
            Revision: 1,
            CredentialVersion: 1,
            DataSource: source);
    }

    private sealed class CountingStagedUploadStore : IServerStagedUploadStore
    {
        internal int PurgeCalls;

        public Task<ImportStagedUploadResponse> StageAsync(
            Stream content, string originalFileName, long actorUserId, string sessionTokenHash,
            string cycleCode, string schoolYear, string targetKind, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<StagedUploadClaim> OpenVerifiedClaimAsync(
            string uploadId, long actorUserId, string sessionTokenHash,
            string cycleCode, string schoolYear, string targetKind, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task ConsumeAndDeleteAsync(
            string uploadId, long actorUserId, string sessionTokenHash, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> PurgeExpiredAsync(CancellationToken ct = default)
        {
            Interlocked.Increment(ref PurgeCalls);
            return Task.FromResult(0);
        }
    }

    // ------------------------------------------------------------- live lab

    [MultiSchoolPostgreSqlFact]
    public async Task ProductionHostServesTwoIsolatedSchoolsWithFullRouteSurface()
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
            var builder = CompositionTestHost.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Environment.EnvironmentName = "Production";
            builder.Configuration["MultiSchool:Enabled"] = "true";
            builder.Configuration["MultiSchool:MinClientVersion"] = Version;
            builder.Configuration["Server:AuthRateLimitPermitLimit"] = "100000";
            builder.Configuration["Server:AuthRateLimitWindowSeconds"] = "60";

            var runtime = new ProductionMultiSchoolRuntime(db.RegistryReader, credentials, storageRoot);
            WebApplication? app = await ProductionMultiSchoolComposition.BuildProductionHostAsync(builder, runtime);
            Assert.NotNull(app);
            await using WebApplication host = app!;
            await host.StartAsync();
            using HttpClient http = host.GetTestClient();

            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/healthz")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/readyz")).StatusCode);

            LoginResponse loginA = await LoginOkAsync(http, CodeA);
            LoginResponse loginB = await LoginOkAsync(http, CodeB);
            Assert.Equal(db.IdA, (await MeOkAsync(http, CodeA, loginA.SessionToken)).School!.TenantId);
            Assert.Equal(db.IdB, (await MeOkAsync(http, CodeB, loginB.SessionToken)).School!.TenantId);

            // Newly parity-mapped surfaces answer inside each tenant scope
            // (a missing mapping would surface as 404 from endpoint routing).
            using (HttpResponseMessage correspondence = await SendAsync(
                       http, HttpMethod.Get,
                       "/api/v1/correspondence/letters?schoolYear=2026/2027",
                       CodeA, loginA.SessionToken, schoolYear: "2026/2027"))
            {
                Assert.Equal(HttpStatusCode.OK, correspondence.StatusCode);
            }

            using (HttpResponseMessage weekly = await SendAsync(
                       http, HttpMethod.Get,
                       "/api/v1/absences/weekly/catalog?schoolYear=2026/2027",
                       CodeB, loginB.SessionToken, schoolYear: "2026/2027"))
            {
                Assert.NotEqual(HttpStatusCode.NotFound, weekly.StatusCode);
            }

            using (HttpResponseMessage teachers = await SendAsync(
                       http, HttpMethod.Get,
                       "/api/v1/teachers/manage/list",
                       CodeA, loginA.SessionToken, schoolYear: "2026/2027"))
            {
                Assert.NotEqual(HttpStatusCode.NotFound, teachers.StatusCode);
            }

            // Cross-tenant session misuse is still refused by routing.
            using HttpResponseMessage cross = await SendAsync(
                http, HttpMethod.Get, "/api/v1/auth/me", CodeB, loginA.SessionToken);
            Assert.NotEqual(HttpStatusCode.OK, cross.StatusCode);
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
            Task.FromResult(FakeConnectionString("unused_school"));
    }

    private sealed class TestCredentials(string schoolA, string schoolB) : ITenantCredentialResolver
    {
        public Task<string> ResolveAsync(
            string clusterId, string credentialRef, long credentialVersion, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult((clusterId, credentialRef, credentialVersion) switch
            {
                ("synthetic", "ref-a", 1) => schoolA,
                ("synthetic", "ref-b", 1) => schoolB,
                _ => throw new InvalidOperationException("Unknown synthetic credential reference."),
            });
        }
    }

    private static string FakeConnectionString(string database) =>
        new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1",
            Port = 5432,
            Database = database,
            Username = "synthetic_app",
            Password = "synthetic-test-password",
        }.ConnectionString;

    private string NewStorageRoot()
    {
        string root = Path.Combine(
            Path.GetTempPath(), "pencil2-production-hosting-storage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        _tempRoots.Add(root);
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
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    // -------------------------------------------------------------- http/API

    private static HttpRequestMessage CredentialRequest(
        HttpMethod method, string path, string? code, string? token = null,
        string? version = Version, string? schoolYear = null, object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.AppVersion, version ?? Version);
        if (code is not null)
        {
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, code);
        }

        if (token is not null)
        {
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SessionToken, token);
        }

        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.CycleCode, "secondary_collegial");
        if (schoolYear is not null)
        {
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolYear, schoolYear);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: JsonOptions);
        }

        return request;
    }

    private static Task<HttpResponseMessage> SendAsync(
        HttpClient http, HttpMethod method, string path, string? code, string? token,
        string? schoolYear = null) =>
        http.SendAsync(CredentialRequest(method, path, code, token, schoolYear: schoolYear));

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
        (HttpStatusCode status, LoginResponse? body) =
            await LoginAsync(http, code, "directeur", DirectorPassword);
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

    // ---------------------------------------------------------------- helpers

    private static IConfiguration ConfigWith(params (string Key, string Value)[] entries) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(entries.ToDictionary(entry => entry.Key, entry => (string?)entry.Value))
            .Build();
}
