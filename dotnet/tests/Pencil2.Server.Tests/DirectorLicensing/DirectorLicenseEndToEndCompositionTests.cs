using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Pencil2.Contracts;
using Pencil2.Server.DirectorLicensing;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Routing;
using Pencil2.Server.Tests.MultiSchool;
using Xunit;

namespace Pencil2.Server.Tests.DirectorLicensing;

/// <summary>
/// Unit 18 executable acceptance harness, composition slice (V01, V22 route
/// surface, V25 classification). Exercises the REAL multi-school host
/// (<see cref="SyntheticSchoolHost"/> over the shared
/// <c>TenantSchoolHost</c> the parent wires <see cref="DirectorLicenseHost"/>
/// into) in the Testing environment with fake, never-opened connection
/// strings: no database is contacted by these cases, no shipped
/// configuration is touched, and no secret value is ever asserted into a
/// message. The contract under test is the parent activation contract:
/// <c>DirectorLicensing:Enabled</c> defaults closed (absent/false maps
/// nothing and validates nothing); enabling it without
/// <c>Tenancy:SubscriptionEnforcementEnabled</c> or without any of the four
/// connection settings (<c>PENCIL2_IDENTITY_CS</c>, <c>PENCIL2_OWNER_CS</c>,
/// <c>PENCIL2_ENTITLEMENT_READER_CS</c>, <c>PENCIL2_REPORTS_CS</c>) fails
/// boot closed; enabling it maps <c>GET /api/v1/capabilities</c> plus the
/// director/platform module surface behind the parent session filter,
/// outside the tenant pipeline.
/// </summary>
public sealed class DirectorLicenseEndToEndCompositionTests : IDisposable
{
    private const string FakePasswordMarker = "synthetic-director-password";

    private readonly List<string> _tempRoots = [];

    public void Dispose()
    {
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
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    // ------------------------------------------------------- disabled default

    [Fact]
    public async Task V01E2EDisabledByDefaultNoDirectorRoutesExistingSurfaceKept()
    {
        await using WebApplication app = BuildHost(_ => { });

        HashSet<string> routes = RoutePatterns(app);
        AssertNoDirectorSurface(routes);
        Assert.Contains(routes, route => route.Contains("/api/v1/auth/login", StringComparison.Ordinal));
        Assert.Contains(routes, route => route.Contains("/api/v1/auth/me", StringComparison.Ordinal));
        Assert.Contains(routes, route => route.Contains("/api/v1/teachers/manage/list", StringComparison.Ordinal));

        await app.StartAsync();
        using HttpClient http = app.GetTestClient();
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/healthz")).StatusCode);

        // The capabilities route must not answer on the disabled host, with
        // or without tenant headers: on the pre-feature surface there is no
        // such endpoint for a rolled-back build to lean on (V22).
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/capabilities");
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.AppVersion, Pencil2HttpHeaders.SyntheticTenantVersion);
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, "DEMO-A");
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.CycleCode, "secondary_collegial");
        using HttpResponseMessage capabilities = await http.SendAsync(request);
        Assert.NotEqual(HttpStatusCode.OK, capabilities.StatusCode);
        string body = await capabilities.Content.ReadAsStringAsync();
        Assert.DoesNotContain("directorLicensing", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task V01E2EDisabledExplicitFalseIgnoresInvalidDirectorSettingsAndMapsNothing()
    {
        // Disabled wins over every director setting: enforcement flipped on,
        // connection settings absent or garbage, nonsense identity limits --
        // none of it may throw, register, or map a route (V01 defaults).
        await using WebApplication app = BuildHost(config =>
        {
            config["DirectorLicensing:Enabled"] = "false";
            config["Tenancy:SubscriptionEnforcementEnabled"] = "true";
            config["DirectorLicensing:Identity:MaxActiveDevices"] = "not-a-number";
            // Deliberately no PENCIL2_*_CS settings at all.
        });

        AssertNoDirectorSurface(RoutePatterns(app));
        await app.StartAsync();
        using HttpClient http = app.GetTestClient();
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/healthz")).StatusCode);
    }

    // --------------------------------------------------------- invalid boot

    [Theory]
    [InlineData("false")]
    public void InvalidActivationEnabledWithoutSubscriptionEnforcementFailsClosedAndRegistersNothing(string enforcementValue)
    {
        var services = new ServiceCollection();
        IConfiguration config = ConfigWith(
            ("DirectorLicensing:Enabled", "true"),
            ("Tenancy:SubscriptionEnforcementEnabled", enforcementValue));

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => DirectorLicenseHost.Configure(services, config));

        Assert.Contains("subscription enforcement", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(services);
    }

    [Fact]
    public void InvalidActivationEnabledWithEnforcementAbsentFailsClosedAndRegistersNothing()
    {
        var services = new ServiceCollection();
        IConfiguration config = ConfigWith(("DirectorLicensing:Enabled", "true"));

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => DirectorLicenseHost.Configure(services, config));

        Assert.Contains("subscription enforcement", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(services);
    }

    [Theory]
    [InlineData("PENCIL2_IDENTITY_CS")]
    [InlineData("PENCIL2_OWNER_CS")]
    [InlineData("PENCIL2_ENTITLEMENT_READER_CS")]
    [InlineData("PENCIL2_REPORTS_CS")]
    public void InvalidActivationEnabledMissingEachConnectionFailsClosedWithoutEchoingSecrets(string missingSetting)
    {
        var services = new ServiceCollection();
        var entries = new List<(string, string)>
        {
            ("DirectorLicensing:Enabled", "true"),
            ("Tenancy:SubscriptionEnforcementEnabled", "true"),
        };
        foreach (string setting in new[]
                 {
                     "PENCIL2_IDENTITY_CS", "PENCIL2_OWNER_CS",
                     "PENCIL2_ENTITLEMENT_READER_CS", "PENCIL2_REPORTS_CS",
                 })
        {
            if (!string.Equals(setting, missingSetting, StringComparison.Ordinal))
            {
                entries.Add((setting, FakeConnectionString(setting)));
            }
        }

        IConfiguration config = ConfigWith([.. entries]);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => DirectorLicenseHost.Configure(services, config));

        Assert.Contains(missingSetting, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(FakePasswordMarker, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void InvalidActivationEnabledWhitespaceConnectionValueFailsClosed()
    {
        var services = new ServiceCollection();
        IConfiguration config = ConfigWith(
            ("DirectorLicensing:Enabled", "true"),
            ("Tenancy:SubscriptionEnforcementEnabled", "true"),
            ("PENCIL2_IDENTITY_CS", FakeConnectionString("identity")),
            ("PENCIL2_OWNER_CS", "   "),
            ("PENCIL2_ENTITLEMENT_READER_CS", FakeConnectionString("entitlements")),
            ("PENCIL2_REPORTS_CS", FakeConnectionString("reports")));

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => DirectorLicenseHost.Configure(services, config));

        Assert.Contains("PENCIL2_OWNER_CS", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void InvalidActivationEnabledHostBootThrowsBeforeAnyAppExists()
    {
        // Through the real shared host: an enabled-but-incomplete activation
        // must fail while composing, never produce a half-wired application
        // that could fall back to the single-school surface.
        string storageRoot = NewStorageRoot();
        var builder = CompositionTestHost.CreateBuilder("Testing");
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Environment.EnvironmentName = "Testing";
        builder.Configuration["DirectorLicensing:Enabled"] = "true";
        builder.Configuration["Tenancy:SubscriptionEnforcementEnabled"] = "true";
        builder.Configuration["PENCIL2_IDENTITY_CS"] = FakeConnectionString("identity");
        builder.Configuration["PENCIL2_OWNER_CS"] = FakeConnectionString("owner");
        builder.Configuration["PENCIL2_ENTITLEMENT_READER_CS"] = FakeConnectionString("entitlements");
        // PENCIL2_REPORTS_CS intentionally missing.

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() =>
            SyntheticSchoolHost.Build(builder, FakeConnectionString("unused_registry"), new StubCredentials(), storageRoot));

        Assert.Contains("PENCIL2_REPORTS_CS", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(FakePasswordMarker, ex.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------ enabled host

    [Fact]
    public async Task V25E2EEnabledCapabilitiesAnswersWithoutSchoolCodeOrSession()
    {
        await using WebApplication app = BuildHost(ApplyEnabledDirectorSettings);
        await app.StartAsync();
        using HttpClient http = app.GetTestClient();

        // No school-code, cycle, or session headers: the capabilities
        // discovery route lives outside tenant routing. The desktop
        // app-version header is still honoured by the tenant version guard
        // that runs before the director-API bypass, exactly as for the
        // invitation routes.
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/capabilities");
        request.Headers.TryAddWithoutValidation(
            Pencil2HttpHeaders.AppVersion, Pencil2HttpHeaders.SyntheticTenantVersion);
        using HttpResponseMessage response = await http.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString(), StringComparison.Ordinal);
        string json = await response.Content.ReadAsStringAsync();
        using JsonDocument document = JsonDocument.Parse(json);
        Assert.True(document.RootElement.TryGetProperty("directorLicensing", out JsonElement flag));
        Assert.True(flag.GetBoolean());
    }

    [Fact]
    public async Task V25E2EEnabledProtectedRoutesRejectUnauthenticated()
    {
        await using WebApplication app = BuildHost(ApplyEnabledDirectorSettings);
        await app.StartAsync();
        using HttpClient http = app.GetTestClient();

        // Director session routes, owner session routes, and the decision
        // challenge endpoint must fail closed (401 from the parent filter)
        // when no personal/owner credential is presented -- never fall
        // through to the school-session pipeline (400) or a handler. The
        // app-version header is sent (the version guard precedes the
        // director bypass); school code and session headers are not.
        (HttpMethod Method, string Path)[] probes =
        [
            (HttpMethod.Get, "/api/v1/director/me"),
            (HttpMethod.Post, "/api/v1/director/school-requests"),
            (HttpMethod.Get, $"/api/v1/director/school-requests/{Guid.NewGuid():D}"),
            (HttpMethod.Post, "/api/v1/director/invitations/redeem"),
            (HttpMethod.Get, "/api/v1/platform/owner/me"),
            (HttpMethod.Get, "/api/v1/platform/school-requests"),
            (HttpMethod.Post, "/api/v1/platform/decision-challenges"),
        ];
        foreach ((HttpMethod method, string path) in probes)
        {
            using var request = new HttpRequestMessage(method, path)
            {
                Content = method == HttpMethod.Post
                    ? new StringContent("{}", System.Text.Encoding.UTF8, "application/json")
                    : null,
            };
            request.Headers.TryAddWithoutValidation(
                Pencil2HttpHeaders.AppVersion, Pencil2HttpHeaders.SyntheticTenantVersion);
            using HttpResponseMessage response = await http.SendAsync(request);
            Assert.True(
                response.StatusCode == HttpStatusCode.Unauthorized,
                $"{method} {path} returned {(int)response.StatusCode}, expected 401 Unauthorized.");
        }
    }

    [Fact]
    public async Task V25E2EEnabledRouteInventoryContainsContractSurfaceExactlyOnce()
    {
        await using WebApplication app = BuildHost(ApplyEnabledDirectorSettings);

        HashSet<string> routes = RoutePatterns(app);
        string[] expectedContractRoutes =
        [
            "/api/v1/capabilities",
            "/api/v1/director/accounts",
            "/api/v1/director/verify",
            "/api/v1/director/login",
            "/api/v1/director/recovery/start",
            "/api/v1/director/recovery/complete",
            "/api/v1/director/recovery/manual",
            "/api/v1/director/me",
            "/api/v1/director/school-requests",
            "/api/v1/director/school-requests/{id:guid}",
            "/api/v1/director/invitations/redeem",
            "/api/v1/platform/owner/login",
            "/api/v1/platform/owner/recovery/start",
            "/api/v1/platform/owner/recovery/complete",
            "/api/v1/platform/decision-challenges",
            "/api/v1/platform/school-requests",
            "/api/v1/platform/school-requests/{id:guid}",
            "/api/v1/platform/school-requests/{id:guid}/decision",
        ];
        foreach (string expected in expectedContractRoutes)
        {
            Assert.Contains(routes, route => string.Equals(route, expected, StringComparison.Ordinal));
        }

        // Capabilities is a discovery surface, not a tenant route: it must
        // be mapped exactly once, and the pre-existing tenant surface must
        // still be there alongside it (no host swap on enable).
        Assert.Single(routes, route => string.Equals(route, "/api/v1/capabilities", StringComparison.Ordinal));
        Assert.Contains(routes, route => route.Contains("/api/v1/auth/me", StringComparison.Ordinal));
        Assert.Contains(routes, route => route.Contains("/api/v1/auth/login", StringComparison.Ordinal));

        await app.StartAsync();
        using HttpClient http = app.GetTestClient();
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/healthz")).StatusCode);
    }

    [Fact]
    public async Task V25E2EEnabledPlatformWebAssetServedOutsideTenantPipeline()
    {
        await using WebApplication app = BuildHost(ApplyEnabledDirectorSettings);
        await app.StartAsync();
        using HttpClient http = app.GetTestClient();

        using HttpResponseMessage response = await http.GetAsync("/platform");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("text/html", response.Content.Headers.ContentType?.MediaType, StringComparison.Ordinal);
        string html = await response.Content.ReadAsStringAsync();
        Assert.Contains("/platform/styles.css", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task V01E2EDisabledPlatformWebAssetRouteAbsent()
    {
        await using WebApplication app = BuildHost(_ => { });

        HashSet<string> routes = RoutePatterns(app);
        Assert.DoesNotContain(routes, route => string.Equals(route, "/platform", StringComparison.Ordinal));
        Assert.DoesNotContain(routes, route => route.StartsWith("/platform/", StringComparison.Ordinal));
        await Task.CompletedTask;
    }

    // --------------------------------------------------------------- helpers

    private static readonly string[] DirectorSurfacePrefixes =
    [
        "/api/v1/director/",
        "/api/v1/platform/owner/",
        "/api/v1/platform/decision-challenges",
    ];

    private static void AssertNoDirectorSurface(HashSet<string> routes)
    {
        Assert.DoesNotContain(routes, route =>
            string.Equals(route, "/api/v1/capabilities", StringComparison.Ordinal));
        foreach (string prefix in DirectorSurfacePrefixes)
        {
            Assert.DoesNotContain(routes, route => route.StartsWith(prefix, StringComparison.Ordinal));
        }

        Assert.DoesNotContain(routes, route =>
            string.Equals(route, "/api/v1/platform/school-requests", StringComparison.Ordinal)
            || route.StartsWith("/api/v1/platform/school-requests/", StringComparison.Ordinal));
    }

    private static void ApplyEnabledDirectorSettings(IConfigurationRoot config)
    {
        config["DirectorLicensing:Enabled"] = "true";
        config["Tenancy:SubscriptionEnforcementEnabled"] = "true";
        // Synthetic contact delivery is confined to Testing/Development by
        // the identity module; the host under test is Testing. The fake
        // connection strings are never opened by these cases (keyed data
        // sources are created lazily and unauthenticated probes fail before
        // any query).
        config["DirectorLicensing:Identity:Delivery"] = "Synthetic";
        config["DirectorLicensing:Identity:Environment"] = "Testing";
        config["PENCIL2_IDENTITY_CS"] = FakeConnectionString("synthetic_identity");
        config["PENCIL2_OWNER_CS"] = FakeConnectionString("synthetic_owner");
        config["PENCIL2_ENTITLEMENT_READER_CS"] = FakeConnectionString("synthetic_entitlements");
        config["PENCIL2_REPORTS_CS"] = FakeConnectionString("synthetic_reports");
    }

    private WebApplication BuildHost(Action<IConfigurationRoot> configure)
    {
        var builder = CompositionTestHost.CreateBuilder("Testing");
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Environment.EnvironmentName = "Testing";
        configure((IConfigurationRoot)builder.Configuration);
        return SyntheticSchoolHost.Build(
            builder, FakeConnectionString("unused_registry"), new StubCredentials(), NewStorageRoot());
    }

    private string NewStorageRoot()
    {
        string root = Path.Combine(
            Path.GetTempPath(), "pencil2-e2e-director-storage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        _tempRoots.Add(root);
        return root;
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

    private sealed class StubCredentials : ITenantCredentialResolver
    {
        public Task<string> ResolveAsync(
            string clusterId, string credentialRef, long credentialVersion, CancellationToken ct) =>
            Task.FromResult(FakeConnectionString("unused_school"));
    }

    private static string FakeConnectionString(string database) =>
        new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1",
            Port = 5432,
            Database = database,
            Username = "synthetic_app",
            Password = FakePasswordMarker,
        }.ConnectionString;

    private static IConfiguration ConfigWith(params (string Key, string Value)[] entries) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(entries.ToDictionary(entry => entry.Key, entry => (string?)entry.Value))
            .Build();
}
