using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pencil2.Contracts;
using Pencil2.Server.Realtime;
using Pencil2.Server.Tenancy.Routing;

namespace Pencil2.Server.Tenancy;

/// <summary>
/// Composition seam for tenant-pinned office realtime subscriptions. The host
/// calls <see cref="AddTenantSync"/> alongside tenant hosting
/// (<see cref="TenantHosting"/>) and maps the hub with
/// <see cref="MapTenantOfficeRealtime"/>; the preserved single-school host
/// simply never calls these helpers and keeps its existing SignalR wiring.
/// When a <see cref="TenantRouter"/> is registered the hub revalidates the
/// pinned tenant, access generation and session on every tick; without one the
/// same hub keeps the original single-school behavior.
/// </summary>
public static class TenantSyncServiceCollectionExtensions
{
    public static IServiceCollection AddTenantSync(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSignalR()
            .AddHubOptions<OfficeRealtimeHub>(options => options.AddFilter<TenantOfficeSyncFilter>());
        services.TryAddTransient<OfficeRevisionReader>();
        services.TryAddTransient<TenantOfficeSyncFilter>();
        return services;
    }

    /// <summary>Maps the office realtime hub for a tenant host (WebSockets only, as in single mode).</summary>
    public static HubEndpointConventionBuilder MapTenantOfficeRealtime(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        return endpoints.MapHub<OfficeRealtimeHub>(OfficeWatch.HubPath, options =>
            options.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.WebSockets);
    }
}
