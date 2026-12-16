using Microsoft.Extensions.DependencyInjection.Extensions;
using Pencil2.Server.Tenancy.Subscriptions;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>
/// Stage-08 module: registers the entitlement reader and the unified
/// tenant evaluator for the parent host. This unit maps no HTTP endpoints —
/// the evaluator is consumed in-process by the tenant host (router
/// admission and the subscription write gate, both parent-wired), so
/// <see cref="Map"/> is intentionally empty. The legacy gate flag is read
/// from the same configuration key the router/gate use
/// (<see cref="SubscriptionEnforcement.ProposedGateConfigurationKey"/>);
/// absent means off, exactly as today.
/// </summary>
internal sealed class DirectorEntitlementModule : IDirectorModule
{
    public DirectorEntitlementModule()
    {
    }

    public void Register(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        bool legacyGateEnabled = configuration.GetValue<bool>(
            SubscriptionEnforcement.ProposedGateConfigurationKey);
        services.TryAddSingleton<DirectorEntitlementStore>(sp =>
            new DirectorEntitlementStore(sp.GetRequiredService<DirectorDatabase>().Entitlements));
        services.TryAddSingleton<ITenantEntitlementEvaluator>(sp =>
            new DirectorTenantEntitlementEvaluator(
                new RegistrySubscriptionStore(sp.GetRequiredService<DirectorDatabase>().Entitlements),
                sp.GetRequiredService<DirectorEntitlementStore>(),
                sp.GetService<TimeProvider>(),
                legacyGateEnabled));
    }

    public void Map(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        // No endpoints: entitlement decisions are made inside the tenant
        // pipeline by the parent host, not over HTTP.
    }
}
