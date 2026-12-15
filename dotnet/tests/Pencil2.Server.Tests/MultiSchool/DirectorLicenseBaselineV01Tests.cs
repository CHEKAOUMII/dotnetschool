using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Routing;
using Pencil2.Server.Tenancy.Subscriptions;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Unit 01 baseline for the director personal account / personal licence
/// work (implementation plan P01, acceptance case V01): the current
/// configuration matrix is pinned before any new key exists. Absent or
/// false <c>MultiSchool:Enabled</c> / <c>CandidateMultiSchool:Enabled</c>
/// keep today's single-school path (nothing registered, nothing mapped);
/// the proposed <c>Tenancy:PlatformPanelEnabled</c> and
/// <c>Tenancy:SubscriptionEnforcementEnabled</c> keys are inert while
/// that master switch is off; and an enabled composition without a
/// registry reader connection, tenant credential references or a valid
/// storage root fails closed with stable secret-free codes and never
/// selects a fallback/default school. Pure gates only: no database is
/// contacted (fake connection strings are never opened), synthetic data
/// only, shipped <c>appsettings.json</c> untouched.
/// </summary>
public sealed class DirectorLicenseBaselineV01Tests
{
    [Fact]
    public void V01MultiSchoolKeysAbsentOrFalseNeverEnableNewPaths()
    {
        Assert.False(new ProductionMultiSchoolOptions().Enabled);
        Assert.False(ProductionMultiSchoolComposition.IsEnabled(ConfigWith()));
        Assert.False(ProductionMultiSchoolComposition.IsEnabled(
            ConfigWith(("MultiSchool:Enabled", "false"))));
        Assert.True(ProductionMultiSchoolComposition.IsEnabled(
            ConfigWith(("MultiSchool:Enabled", "true"))));

        Assert.False(CandidateMultiSchoolComposition.IsEnabled(ConfigWith()));
        Assert.False(CandidateMultiSchoolComposition.IsEnabled(
            ConfigWith(("CandidateMultiSchool:Enabled", "false"))));
        Assert.True(CandidateMultiSchoolComposition.IsEnabled(
            ConfigWith(("CandidateMultiSchool:Enabled", "true"))));

        ProductionMultiSchoolOptions bound = ProductionMultiSchoolComposition.GetOptions(ConfigWith());
        Assert.False(bound.Enabled);
        Assert.Null(bound.MinClientVersion);
        Assert.Empty(bound.TenantCredentials);
    }

    [Fact]
    public void V01DisabledCompositionValidatesCleanEvenWithTenancyKeysSwitchedOn()
    {
        // The proposed Tenancy:* keys must not, on their own, turn a
        // disabled production composition into a validating or booting
        // one: with the master switch off the validator returns no
        // issues and the entry point registers nothing (see the host
        // test below), exactly as today.
        IConfiguration config = ConfigWith(
            ("MultiSchool:Enabled", "false"),
            ("Tenancy:PlatformPanelEnabled", "true"),
            ("Tenancy:SubscriptionEnforcementEnabled", "true"));

        IReadOnlyList<CandidateMultiSchoolValidationIssue> issues =
            ProductionMultiSchoolComposition.Validate(
                config, new ProductionMultiSchoolRuntime(string.Empty, null, string.Empty), "Production");

        Assert.Empty(issues);
    }

    [Fact]
    public void V01EnabledWithoutRegistryCredentialsOrStorageFailsClosedWithoutEchoingSecrets()
    {
        const string inlineSecret = "director-license-baseline-secret-value";
        IConfiguration config = ConfigWith(
            ("MultiSchool:Enabled", "true"),
            ("MultiSchool:FallbackSchoolCode", "DEMO-A"),
            ("MultiSchool:RegistryConnectionString", inlineSecret),
            ("Tenancy:PlatformPanelEnabled", "true"),
            ("Tenancy:SubscriptionEnforcementEnabled", "true"));

        IReadOnlyList<CandidateMultiSchoolValidationIssue> issues =
            ProductionMultiSchoolComposition.Validate(
                config, new ProductionMultiSchoolRuntime(string.Empty, null, string.Empty), "Production");

        Assert.Contains(issues, issue => issue.Code == "MULTISCHOOL_REGISTRY_CONNECTION_MISSING");
        Assert.Contains(issues, issue => issue.Code == "MULTISCHOOL_CREDENTIAL_MAPPING_MISSING");
        Assert.Contains(issues, issue => issue.Code == "MULTISCHOOL_STORAGE_ROOT_MISSING");
        Assert.Contains(issues, issue => issue.Code == "MULTISCHOOL_FALLBACK_SELECTION_FORBIDDEN");
        Assert.Contains(issues, issue => issue.Code == "MULTISCHOOL_INLINE_SECRET_FORBIDDEN");

        // No fallback school is echoed or selected, and no configured
        // secret value leaks into any validation message.
        Assert.All(issues, issue =>
        {
            Assert.DoesNotContain(inlineSecret, issue.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("DEMO-A", issue.Message, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task V01BuildProductionHostWhileDisabledReturnsNullAndRegistersNothing()
    {
        var builder = CompositionTestHost.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.Environment.EnvironmentName = "Production";
        builder.Configuration["Tenancy:PlatformPanelEnabled"] = "true";
        builder.Configuration["Tenancy:SubscriptionEnforcementEnabled"] = "true";
        int before = builder.Services.Count;

        WebApplication? app = await ProductionMultiSchoolComposition.BuildProductionHostAsync(
            builder, new ProductionMultiSchoolRuntime(string.Empty, null, string.Empty));

        Assert.Null(app);
        Assert.Equal(before, builder.Services.Count);
    }

    [Fact]
    public async Task V01BuildProductionHostWhileEnabledButIncompleteThrowsCodesAndRegistersNothing()
    {
        var builder = CompositionTestHost.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.Environment.EnvironmentName = "Production";
        builder.Configuration["MultiSchool:Enabled"] = "true";
        builder.Configuration["Tenancy:PlatformPanelEnabled"] = "true";
        builder.Configuration["Tenancy:SubscriptionEnforcementEnabled"] = "true";
        int before = builder.Services.Count;

        InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await ProductionMultiSchoolComposition.BuildProductionHostAsync(
                builder, new ProductionMultiSchoolRuntime(string.Empty, null, string.Empty)));

        Assert.Contains("MULTISCHOOL_REGISTRY_CONNECTION_MISSING", ex.Message, StringComparison.Ordinal);
        Assert.Contains("MULTISCHOOL_CREDENTIAL_MAPPING_MISSING", ex.Message, StringComparison.Ordinal);
        Assert.Contains("MULTISCHOOL_STORAGE_ROOT_MISSING", ex.Message, StringComparison.Ordinal);
        Assert.Equal(before, builder.Services.Count);
    }

    [Fact]
    public async Task V01SubscriptionWriteGateWhileDisabledIgnoresStoreAndKeepsTodaysOperationalDecision()
    {
        // The store points at a fake, never-opened database: while the
        // gate is disabled the gate must not query it at all, so the
        // decision is the pre-feature one (active proceeds, inactive
        // denied) with no subscription consulted.
        await using NpgsqlDataSource source = NpgsqlDataSource.Create(FakeConnectionString("unused_registry"));
        var store = new RegistrySubscriptionStore(source);
        var gate = new SubscriptionWriteGate(store, TimeProvider.System, gateEnabled: false);
        Guid tenantId = Guid.NewGuid();

        SubscriptionEnforcementDecision active = await gate.RequireWriteAllowedAsync(
            tenantId, TenantOperationalState.Active);
        Assert.True(active.Allowed);
        Assert.False(active.GateEnabled);

        await Assert.ThrowsAsync<SubscriptionWriteDeniedException>(() =>
            gate.RequireWriteAllowedAsync(tenantId, TenantOperationalState.Suspended));
    }

    [Fact]
    public async Task V01TenantHostMapsNoPlatformPanelRoutesWhilePanelKeyAbsent()
    {
        HashSet<string> routes = await BuildSyntheticRoutesAsync(panelEnabled: null);

        Assert.DoesNotContain(routes, route =>
            route.Contains("/api/v1/platform/subscriptions", StringComparison.Ordinal));
        // The ordinary tenant surface is still mapped (today's path).
        Assert.Contains(routes, route =>
            route.Contains("/api/v1/auth/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task V01TenantHostMapsPlatformPanelRoutesOnlyWhenPanelKeyExplicitlyTrue()
    {
        HashSet<string> routes = await BuildSyntheticRoutesAsync(panelEnabled: "true");

        Assert.Contains(routes, route =>
            route.Contains("/api/v1/platform/subscriptions", StringComparison.Ordinal));
    }

    private static async Task<HashSet<string>> BuildSyntheticRoutesAsync(string? panelEnabled)
    {
        string storageRoot = Path.Combine(
            Path.GetTempPath(), "pencil2-director-license-baseline-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(storageRoot);
        try
        {
            var builder = CompositionTestHost.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Environment.EnvironmentName = "Testing";
            if (panelEnabled is not null)
            {
                builder.Configuration["Tenancy:PlatformPanelEnabled"] = panelEnabled;
            }

            await using WebApplication app = SyntheticSchoolHost.Build(
                builder, FakeConnectionString("unused_registry"), new StubCredentials(), storageRoot);
            var routeBuilder = (Microsoft.AspNetCore.Routing.IEndpointRouteBuilder)app;
            return routeBuilder.DataSources
                .SelectMany(dataSource => dataSource.Endpoints)
                .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
                .Select(endpoint => endpoint.RoutePattern.RawText)
                .OfType<string>()
                .ToHashSet(StringComparer.Ordinal);
        }
        finally
        {
            try
            {
                if (Directory.Exists(storageRoot))
                {
                    Directory.Delete(storageRoot, recursive: true);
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
            Password = "synthetic-test-password",
        }.ConnectionString;

    private static IConfiguration ConfigWith(params (string Key, string Value)[] entries) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(entries.ToDictionary(entry => entry.Key, entry => (string?)entry.Value))
            .Build();
}
