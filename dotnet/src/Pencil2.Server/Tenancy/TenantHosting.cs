using Npgsql;
using NpgsqlTypes;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Persistence;
using Pencil2.Server.Tenancy.Resources;
using Pencil2.Server.Tenancy.Routing;
using Pencil2.Server.Tenancy.Subscriptions;
using Pencil2.Server.Tenancy.Support;

namespace Pencil2.Server.Tenancy;

// Separate composition root. The single-school application must not install this alongside
// its startup database, calendar or background workers. No public school routes are mapped.
internal static class TenantHosting
{
    internal static IServiceCollection AddTenantHosting(this IServiceCollection services,
        string registryConnection, ITenantCredentialResolver credentials,
        bool subscriptionGateEnabled = false,
        bool platformPanelEnabled = false,
        SubscriptionSchedulingOptions? subscriptionScheduling = null,
        bool subscriptionExportDeliveryEnabled = false,
        string? subscriptionExportAllowedRoot = null,
        string? subscriptionExportDestinationRoot = null,
        IPlatformOperatorMfaProvider? platformOperatorMfaProvider = null,
        PlatformOperatorMfaService? platformOperatorMfaService = null,
        string? supportAuditAppenderConnection = null,
        bool stagedUploadPurgeEnabled = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(registryConnection);
        ArgumentNullException.ThrowIfNull(credentials);
        services.AddTenantSchoolPersistence();
        services.AddSingleton(credentials);
        // Wave-10 coordinator merge: the registry instance is created eagerly
        // (still a single singleton) so the subscription scheduler below can
        // capture a live per-tenant operational resolver at registration.
        var routingRegistry = new RoutingRegistry(registryConnection);
        services.AddSingleton(routingRegistry);
        // Wave-7 feature-15 wiring: the store object is inert while the gate
        // is off (TenantRouter never queries it). Enabling requires the
        // operator subscriptions migration + seeded contracts; absent rows
        // fail closed. Default remains false at every existing call site.
        services.AddSingleton(sp => new RegistrySubscriptionStore(
            sp.GetRequiredService<RoutingRegistry>().Source));
        // Wave-8 feature-15 wiring: administration + write gate objects are
        // inert while the gate is off (the gate loads nothing and queries no
        // subscription row). Write-path call sites remain coordinator wiring.
        services.AddSingleton(sp => new PlatformAdminService(
            sp.GetRequiredService<RegistrySubscriptionStore>(), ledgerEnabled: false,
            clock: sp.GetService<TimeProvider>(), entitlements: sp.GetService<DirectorLicensing.ITenantEntitlementEvaluator>()));
        services.AddSingleton(sp => new SubscriptionWriteGate(
            sp.GetRequiredService<RegistrySubscriptionStore>(),
            sp.GetService<TimeProvider>(),
            subscriptionGateEnabled,
            sp.GetService<DirectorLicensing.ITenantEntitlementEvaluator>()));
        // Wave-10 local trial export delivery (coordinator merge): inert
        // while disabled/unconfigured (fails closed per call, creates
        // nothing, no HTTP route, no retention scheduler). No existing
        // call site passes an enabled destination; production destination
        // and SoD scope remain human decisions.
        services.AddSingleton(sp => new SubscriptionLocalExportDeliveryWriter(
            new SubscriptionExportDeliveryOptions(
                subscriptionExportDeliveryEnabled,
                subscriptionExportAllowedRoot,
                subscriptionExportDestinationRoot),
            sp.GetService<TimeProvider>()));
        // Wave-9 platform-admin wiring (coordinator): registry-backed audit
        // sink + dual-control service (in-memory pending store, MFA null =
        // fail-closed until an operator MFA composition lands; the panel
        // itself stays mapped only behind Tenancy:PlatformPanelEnabled).
        // ledgerEnabled deliberately remains false at this call site: the
        // Wave9SubscriptionLedger migration must be applied by the registry
        // owner (RegistrySchema.MigrateAsync now carries its DDL) and
        // contracts seeded before any ledger write is enabled.
        services.AddSingleton<IPlatformAdminAuditSink>(sp =>
            new RegistryPlatformAdminAuditSink(sp.GetRequiredService<RoutingRegistry>().Source));
        // Wave-10 limited-support audit (coordinator merge): composed ONLY
        // when the caller supplies the INSERT-only audit-appender registry
        // credential explicitly. Registration alone changes no behaviour
        // (support options default disabled, no HTTP endpoint is mapped);
        // resolution without the durable sink fails closed by design.
        // Absent credential (every current call site) registers nothing.
        if (!string.IsNullOrWhiteSpace(supportAuditAppenderConnection))
        {
            services.AddSupportAccessWithDurableSink(supportAuditAppenderConnection);
        }
        // Wave-10 per-operator MFA binding (coordinator merge): only when
        // the caller explicitly supplies a provider do we compose through
        // the fail-closed factory (fresh factor assertion required for
        // approvals). Absent provider = the wave-9 registration verbatim
        // (mfa: null, approvals fail closed at the panel boundary).
        if (platformOperatorMfaProvider is not null)
        {
            services.AddSingleton<IPlatformOperatorMfaProvider>(platformOperatorMfaProvider);
            if (platformOperatorMfaService is not null)
            {
                services.AddSingleton(platformOperatorMfaService);
            }

            services.AddSingleton(sp => platformOperatorMfaProvider.CreateDualControl(
                sp.GetRequiredService<PlatformAdminService>(),
                sp.GetService<PlatformOperatorMfaService>() ?? platformOperatorMfaService,
                sp.GetRequiredService<IPlatformAdminAuditSink>(),
                sp.GetService<TimeProvider>(),
                panelEnabled: platformPanelEnabled));
        }
        else
        {
            services.AddSingleton(sp => new PlatformDualControlService(
                sp.GetRequiredService<PlatformAdminService>(),
                mfa: null,
                store: null,
                auditSink: sp.GetRequiredService<IPlatformAdminAuditSink>(),
                clock: sp.GetService<TimeProvider>(),
                panelEnabled: platformPanelEnabled));
        }
        services.AddSingleton(sp => new TenantRouter(
            sp.GetRequiredService<RoutingRegistry>().Source,
            sp.GetRequiredService<ITenantCredentialResolver>(),
            sp.GetService<ILogger<TenantRouter>>(),
            subscriptions: sp.GetRequiredService<RegistrySubscriptionStore>(),
            subscriptionGateEnabled: subscriptionGateEnabled,
            subscriptionClock: sp.GetService<TimeProvider>())
        {
            AdmissionGate = sp.GetService<DirectorLicensing.ITenantEntitlementEvaluator>() is null
                ? null : sp.GetRequiredService<SubscriptionWriteGate>(),
        });
        services.AddSingleton<TenantOperations>();
        // Wave-10 subscription state-advance scheduling (coordinator merge):
        // registered inert unless the caller supplies explicitly enabled
        // options (absent/null = disabled, no hosted service, zero store
        // queries; the ledger prerequisite stays false at every existing
        // call site). The resolver reads each tenant's routing status live
        // from the registry on every tick; it never caches across tenants.
        services.AddSubscriptionStateAdvanceScheduling(
            subscriptionScheduling ?? new SubscriptionSchedulingOptions(),
            tenantId => ResolveLiveOperationalStateAsync(routingRegistry.Source, tenantId));
        // Tenant-aware staged purge (opt-in at this seam; the shared tenant
        // school host enables it): the hosted cycle re-reads tenant ids
        // live from the routing view and purges every tenant inside its
        // own verified operation scope via TenantStagedUploadPurger.
        // Default false keeps every direct AddTenantHosting call site
        // inert (registered singleton purger, no scheduler), exactly as
        // before this seam existed.
        if (stagedUploadPurgeEnabled)
        {
            services.AddHostedService(sp => new TenantStagedUploadPurgeHostedService(
                sp.GetRequiredService<TenantStagedUploadPurger>(),
                ct => ListTenantIdsAsync(routingRegistry.Source, ct),
                sp.GetService<ILogger<TenantStagedUploadPurgeHostedService>>()));
        }

        return services;
    }

    /// <summary>
    /// Lists every tenant id currently present in the registry routing
    /// view, read live on each call. Used by the tenant staged-upload
    /// purge cycle; routing itself still re-verifies each tenant's status
    /// and destination per operation, so listing a suspended or broken
    /// tenant here can only produce a recorded per-tenant failure.
    /// </summary>
    internal static async Task<IReadOnlyList<Guid>> ListTenantIdsAsync(
        NpgsqlDataSource source, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        await using NpgsqlConnection connection = source.CreateConnection();
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = "SELECT tenant_id FROM registry.routing ORDER BY tenant_id";
        var tenantIds = new List<Guid>();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            tenantIds.Add(reader.GetGuid(0));
        }

        return tenantIds;
    }

    private static async Task<TenantOperationalState> ResolveLiveOperationalStateAsync(
        NpgsqlDataSource source, Guid tenantId)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        }

        await using NpgsqlConnection connection = source.CreateConnection();
        await connection.OpenAsync().ConfigureAwait(false);
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = "SELECT status FROM registry.routing WHERE tenant_id = @tenant_id";
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
        string? status = await command.ExecuteScalarAsync().ConfigureAwait(false) as string;
        if (status is null)
        {
            throw new TenantNotFoundException();
        }

        return SubscriptionDecisionIsolated.TryParseOperationalState(status, out TenantOperationalState state)
            ? state
            : TenantOperationalState.Unknown;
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
                           credential_ref, credential_version, revision, access_generation, tenant_kind, school_code_normalized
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
        // Pooling respected as configured (coordinator wave-8 decision, same
        // rationale as TenantRouter: forcing it on changed connection-peak and
        // starvation semantics; the singleton source itself is the reuse win).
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
            using var operation = scope.Enter(destination, ct);
            try
            {
                return await work(ct).ConfigureAwait(false);
            }
            finally
            {
                // Shared router sources are owned by the router (wave-8 O06 fix);
                // caller-owned manual destinations keep the old disposal.
                if (!destination.IsSharedSource)
                {
                    await destination.DataSource.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _slots.Release();
        }
    }

    /// <summary>Credential-attempt variant: resolves through
    /// <see cref="TenantRouter.ResolveForCredentialAsync"/> (fresh uncached
    /// source per attempt when the fingerprint is unchanged; the shared
    /// registered route on first sight/rotation). Disposal follows the same
    /// <see cref="TenantDestination.IsSharedSource"/> rule as <see cref="RunAsync{T}"/>.</summary>
    public async Task<T> RunForCredentialAsync<T>(string loginCode, Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(work);
        TenantOperationScope.RequireUnbound();
        await _slots.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var destination = await router.ResolveForCredentialAsync(loginCode, ct).ConfigureAwait(false);
            using var operation = scope.Enter(destination, ct);
            try
            {
                return await work(ct).ConfigureAwait(false);
            }
            finally
            {
                if (!destination.IsSharedSource)
                {
                    await destination.DataSource.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _slots.Release();
        }
    }

    public void Dispose() => _slots.Dispose();
}
