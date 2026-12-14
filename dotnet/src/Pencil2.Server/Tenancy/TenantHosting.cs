using Npgsql;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Persistence;
using Pencil2.Server.Tenancy.Routing;
using Pencil2.Server.Tenancy.Subscriptions;

namespace Pencil2.Server.Tenancy;

// Separate composition root. The single-school application must not install this alongside
// its startup database, calendar or background workers. No public school routes are mapped.
internal static class TenantHosting
{
    internal static IServiceCollection AddTenantHosting(this IServiceCollection services,
        string registryConnection, ITenantCredentialResolver credentials,
        bool subscriptionGateEnabled = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(registryConnection);
        ArgumentNullException.ThrowIfNull(credentials);
        services.AddTenantSchoolPersistence();
        services.AddSingleton(credentials);
        services.AddSingleton(_ => new RoutingRegistry(registryConnection));
        // Wave-7 feature-15 wiring: the store object is inert while the gate
        // is off (TenantRouter never queries it). Enabling requires the
        // operator subscriptions migration + seeded contracts; absent rows
        // fail closed. Default remains false at every existing call site.
        services.AddSingleton(sp => new RegistrySubscriptionStore(
            sp.GetRequiredService<RoutingRegistry>().Source));
        services.AddSingleton(sp => new TenantRouter(
            sp.GetRequiredService<RoutingRegistry>().Source,
            sp.GetRequiredService<ITenantCredentialResolver>(),
            sp.GetService<ILogger<TenantRouter>>(),
            subscriptions: sp.GetRequiredService<RegistrySubscriptionStore>(),
            subscriptionGateEnabled: subscriptionGateEnabled,
            subscriptionClock: sp.GetService<TimeProvider>()));
        services.AddSingleton<TenantOperations>();
        return services;
    }

    internal static void MapTenantHealth(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/healthz", () => Results.Ok());
        endpoints.MapGet("/readyz", async (RoutingRegistry registry, CancellationToken ct) =>
        {
            try
            {
                // Verify the reader's contract even before the first school is provisioned.
                await using var command = registry.Source.CreateCommand("""
                    SELECT tenant_id, login_code_normalized, status, cluster_id, database_name,
                           credential_ref, credential_version, revision, access_generation, tenant_kind
                    FROM registry.routing LIMIT 0
                    """);
                await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                return Results.Ok();
            }
            catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
            {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        });
    }

    private sealed class RoutingRegistry(string connection) : IAsyncDisposable
    {
        internal NpgsqlDataSource Source { get; } = NpgsqlDataSource.Create(connection);
        public ValueTask DisposeAsync() => Source.DisposeAsync();
    }
}

/// <summary>
/// Internal infrastructure boundary, not an authorization decision. Every operation resolves
/// a fresh target. Do not expose this to an HTTP caller without the school authorization layer.
/// </summary>
internal sealed class TenantOperations(TenantRouter router, TenantOperationScope scope) : IDisposable
{
    // Bound the number of simultaneously live per-operation sources on this host.
    private readonly SemaphoreSlim _slots = new(16, 16);

    public async Task<T> RunAsync<T>(string loginCode, Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(work);
        TenantOperationScope.RequireUnbound();
        await _slots.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var destination = await router.ResolveAsync(loginCode, ct).ConfigureAwait(false);
            await using var source = destination.DataSource;
            using var operation = scope.Enter(destination, ct);
            return await work(ct).ConfigureAwait(false);
        }
        finally
        {
            _slots.Release();
        }
    }

    public void Dispose() => _slots.Dispose();
}
