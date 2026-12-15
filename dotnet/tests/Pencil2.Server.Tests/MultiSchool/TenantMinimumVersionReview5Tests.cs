// Review #5 (2026-12-15): the effective tenant minimum client version must
// follow the operator configuration — raised above the synthetic floor when
// configured higher, never lowered below it — and must be enforced before
// any school context exists, including on the login and invitation routes.
// Pure helper/options tests here need no database; the single-school HTTP
// test at the bottom pins the ServerContextMiddleware half.
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Npgsql;
using Pencil2.Contracts;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Subscriptions;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

public sealed class TenantMinimumVersionReview5Tests
{
    private static readonly string[] DuplicateVersions = ["0.4.0", "0.4.0"];

    [Theory]
    [InlineData(null, "0.3.0")]
    [InlineData("", "0.3.0")]
    [InlineData("not-a-version", "0.3.0")]
    [InlineData("0.2.0", "0.3.0")]
    [InlineData("0.3.0", "0.3.0")]
    [InlineData("0.4.0", "0.4.0")]
    [InlineData("1.2.3", "1.2.3")]
    public void ResolveTenantMinimumNeverDropsBelowFloorAndHonoursHigherConfigured(string? configured, string expected)
    {
        Version resolved = ServerOptions.ResolveTenantMinimumClientVersion(configured);
        Assert.Equal(Version.Parse(expected), resolved);
        Assert.Equal(expected, ServerOptions.FormatMinimumClientVersion(resolved));
    }

    [Fact]
    public void ResolveTenantMinimumMergesConfigurationKeyAndOptionsValue()
    {
        // Configuration key vs bound options:
        // the higher of the two wins, so neither source can undercut the other.
        Assert.Equal(
            new Version(0, 4, 0),
            ServerOptions.ResolveTenantMinimumClientVersion("0.4.0", "0.2.0"));
        Assert.Equal(
            new Version(0, 5, 0),
            ServerOptions.ResolveTenantMinimumClientVersion("0.4.0", "0.5.0"));
        Assert.Equal(
            new Version(0, 3, 0),
            ServerOptions.ResolveTenantMinimumClientVersion(null, "0.2.0"));
    }

    [Theory]
    [InlineData("MultiSchool", "0.6.0", "0.3.0", "0.6.0")]
    [InlineData("MultiSchool", "0.3.0", "0.6.0", "0.6.0")]
    [InlineData("CandidateMultiSchool", "0.6.0", "0.3.0", "0.6.0")]
    [InlineData("CandidateMultiSchool", "0.3.0", "0.6.0", "0.6.0")]
    public void ActiveCompositionCannotLowerServerMinimum(
        string section, string server, string composition, string expected)
    {
        var configuration = new ConfigurationManager
        {
            ["Server:MinClientVersion"] = server,
            [section + ":Enabled"] = "true",
            [section + ":MinClientVersion"] = composition,
        };
        var options = new ServerOptions();
        new TenantMinimumClientVersionPostConfigure(configuration).PostConfigure(null, options);
        Assert.Equal(expected, options.MinClientVersion);
    }

    [Fact]
    public void PostConfigureRaisesBoundMinimumRegardlessOfRegistrationOrder()
    {
        // Bound BEFORE AddTenantAuthentication.
        using (ServiceProvider provider = BuildProvider(configureBefore: true, "0.2.0"))
        {
            Assert.Equal("0.3.0", provider.GetRequiredService<IOptions<ServerOptions>>().Value.MinClientVersion);
        }

        // Bound AFTER AddTenantAuthentication (a plain Configure would lose to
        // the old unconditional overwrite; the post-configure must still win).
        using (ServiceProvider provider = BuildProvider(configureBefore: false, "0.2.0"))
        {
            Assert.Equal("0.3.0", provider.GetRequiredService<IOptions<ServerOptions>>().Value.MinClientVersion);
        }

        // A higher configured minimum survives both orders untouched.
        using (ServiceProvider provider = BuildProvider(configureBefore: false, "0.5.2"))
        {
            Assert.Equal("0.5.2", provider.GetRequiredService<IOptions<ServerOptions>>().Value.MinClientVersion);
        }
    }

    private static ServiceProvider BuildProvider(bool configureBefore, string configuredMinimum)
    {
        var services = new ServiceCollection();
        if (configureBefore)
        {
            services.Configure<ServerOptions>(options => options.MinClientVersion = configuredMinimum);
        }

        services.AddTenantAuthentication();

        if (!configureBefore)
        {
            services.Configure<ServerOptions>(options => options.MinClientVersion = configuredMinimum);
        }

        return services.BuildServiceProvider();
    }

    [Fact]
    public void RaisedMinimumRejectsFloorVersionClientWithRaisedMinimumInMessage()
    {
        Version minimum = ServerOptions.ResolveTenantMinimumClientVersion("0.4.0");
        var headers = new HeaderDictionary
        {
            [Pencil2HttpHeaders.AppVersion] = new StringValues(Pencil2HttpHeaders.SyntheticTenantVersion),
        };

        bool ok = TenantAuthentication.TryValidateTenantVersion(headers, minimum, out string code, out string message);

        Assert.False(ok);
        Assert.Equal("APP_VERSION_OUTDATED", code);
        Assert.Contains("0.4.0", message, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingInvalidAndDuplicatedVersionsAreRefusedAgainstEveryMinimum()
    {
        Version minimum = ServerOptions.ResolveTenantMinimumClientVersion("0.4.0");

        Assert.False(
            TenantAuthentication.TryValidateTenantVersion(new HeaderDictionary(), minimum, out string missingCode, out string missingMessage));
        Assert.Equal("APP_VERSION_REQUIRED", missingCode);
        Assert.Contains("0.4.0", missingMessage, StringComparison.Ordinal);

        var invalid = new HeaderDictionary { [Pencil2HttpHeaders.AppVersion] = "not-a-version" };
        Assert.False(TenantAuthentication.TryValidateTenantVersion(invalid, minimum, out string invalidCode, out _));
        Assert.Equal("APP_VERSION_INVALID", invalidCode);

        var duplicated = new HeaderDictionary
        {
            [Pencil2HttpHeaders.AppVersion] = new StringValues(DuplicateVersions),
        };
        Assert.False(TenantAuthentication.TryValidateTenantVersion(duplicated, minimum, out string duplicatedCode, out _));
        Assert.Equal("APP_VERSION_REQUIRED", duplicatedCode);

        var exact = new HeaderDictionary { [Pencil2HttpHeaders.AppVersion] = "0.4.0" };
        Assert.True(TenantAuthentication.TryValidateTenantVersion(exact, minimum, out _, out _));

        var newer = new HeaderDictionary { [Pencil2HttpHeaders.AppVersion] = "0.4.1" };
        Assert.True(TenantAuthentication.TryValidateTenantVersion(newer, minimum, out _, out _));
    }

    [Theory]
    [InlineData("/api/v1/auth/invitations/preview", true)]
    [InlineData("/api/v1/auth/invitations/activate", true)]
    [InlineData("/api/v1/auth/invitations/first-setup/progress", true)]
    [InlineData("/api/v1/auth/login", false)]
    [InlineData("/api/v1/auth/change-password", false)]
    [InlineData("/api/v1/platform/panel", false)]
    [InlineData("/healthz", false)]
    public void InvitationPathsAreExactlyThePreSessionInvitationArea(string path, bool expected)
    {
        Assert.Equal(expected, TenantAuthentication.IsInvitationPath(new PathString(path)));
    }

    [Fact]
    public async Task CalendarSettlementPolicyAllowsSettlementWhenNoGateIsRegistered()
    {
        var policy = new SubscriptionCalendarSettlementPolicy(gate: null);
        Assert.True(await policy.MayPersistExpiredYearSettlementAsync(Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    public async Task CalendarSettlementPolicyAllowsSettlementWhileEnforcementGateIsDisabled()
    {
        // Gate off: SubscriptionWriteGate never queries the store, so a dummy
        // (never-connected) data source is enough and settlement stays today's.
        await using var source = NpgsqlDataSource.Create("Host=localhost;Database=unused;Username=unused;Password=unused");
        var gate = new SubscriptionWriteGate(new RegistrySubscriptionStore(source), TimeProvider.System, gateEnabled: false);
        var policy = new SubscriptionCalendarSettlementPolicy(gate);
        Assert.True(await policy.MayPersistExpiredYearSettlementAsync(Guid.NewGuid(), CancellationToken.None));
    }
}

/// <summary>
/// Legacy single-school login keeps its existing header contract. Multi-school
/// sign-in is covered separately by Wave4T20 and the raised-minimum host tests.
/// </summary>
public sealed class SingleSchoolLoginVersionHeaderReview5Tests(Pencil2ServerTestFactory factory)
    : IClassFixture<Pencil2ServerTestFactory>
{
    [Fact]
    public async Task LegacySingleSchoolLoginWithoutVersionStillAdvertisesConfiguredMinimum()
    {
        using HttpClient http = factory.CreateClient();
        http.DefaultRequestHeaders.Remove(Pencil2HttpHeaders.AppVersion);

        using HttpResponseMessage response = await http.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest(Pencil2ServerTestFactory.SupervisorUserName, Pencil2ServerTestFactory.TestPassword));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("0.1.0", Assert.Single(response.Headers.GetValues(Pencil2HttpHeaders.AppMinVersion)));
    }

    [Fact]
    public async Task LoginWithVersionStillSucceedsAndStampsConfiguredMinimum()
    {
        using HttpClient http = factory.CreateClient();

        using HttpResponseMessage response = await http.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest(Pencil2ServerTestFactory.SupervisorUserName, Pencil2ServerTestFactory.TestPassword));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("0.1.0", Assert.Single(response.Headers.GetValues(Pencil2HttpHeaders.AppMinVersion)));
    }

    [Fact]
    public async Task HealthProbeNeedsNoVersionHeader()
    {
        using HttpClient http = factory.CreateClient();
        http.DefaultRequestHeaders.Remove(Pencil2HttpHeaders.AppVersion);

        using HttpResponseMessage response = await http.GetAsync("/healthz");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
