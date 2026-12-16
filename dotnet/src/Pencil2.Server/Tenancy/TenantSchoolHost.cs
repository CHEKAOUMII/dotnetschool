using Pencil2.Server.Endpoints;
using Pencil2.Server.DirectorLicensing;
using Pencil2.Server.ImportCenter;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy.Routing;
using Pencil2.Server.Tenancy.Subscriptions;
using Pencil2.Server.Tenancy.Support;

namespace Pencil2.Server.Tenancy;

/// <summary>
/// Shared multi-school host composition used by both the Testing-only
/// synthetic host (<see cref="SyntheticSchoolHost"/>) and the separately
/// opt-in production composition (<c>ProductionMultiSchoolComposition</c>).
/// Keeping one builder makes host parity a property of the code, not of
/// two hand-kept copies: tenant hosting (registry routing + verified
/// per-tenant destinations), tenant authentication, the full academic /
/// staff / document route surface (<see cref="TenantAcademics"/>), imports,
/// tenant-scoped resources, the tenant-aware staged-upload purge cycle,
/// health probes and the (default-off) platform panel. Environment guards
/// live in the callers: the synthetic entry point additionally requires
/// the Testing environment, the production entry point refuses it.
/// </summary>
internal static class TenantSchoolHost
{
    internal static WebApplication Build(WebApplicationBuilder builder, string registryReader,
        ITenantCredentialResolver credentials, string storageRoot)
    {
        var services = builder.Services;
        // Wave-9 (coordinator): single source of truth for the subscription
        // gate (absent key = false) feeds the router, the write gate and the
        // central write-policy middleware below; the platform panel flag
        // feeds dual-control registration in TenantHosting.
        services.AddTenantHosting(
            registryReader,
            credentials,
            subscriptionGateEnabled: builder.Configuration.GetValue<bool>(
                "Tenancy:SubscriptionEnforcementEnabled"),
            platformPanelEnabled: builder.Configuration.GetValue<bool>(
                "Tenancy:PlatformPanelEnabled"),
            // Tenant-aware staged purge: enumerates registry tenants every
            // cycle and purges each school inside its own verified scope.
            stagedUploadPurgeEnabled: true);
        // Wave-8 S1 source guard: registered default-off (pass-through until
        // Tenancy:SupportSourceGuard:Enabled is explicitly true; thresholds
        // remain proposed parameters pending the D08 owner decision).
        services.AddTenantSourceGuard(options =>
        {
            options.Enabled = builder.Configuration.GetValue<bool>("Tenancy:SupportSourceGuard:Enabled");
            options.PermitLimit = builder.Configuration.GetValue<int?>("Tenancy:SupportSourceGuard:PermitLimit") ?? options.PermitLimit;
            options.WindowSeconds = builder.Configuration.GetValue<int?>("Tenancy:SupportSourceGuard:WindowSeconds") ?? options.WindowSeconds;
        });
        services.AddTenantAcademics();
        services.AddTenantSync();
        AuthEndpointProtection.Add(builder);
        services.AddTenantAuthentication();
        services.AddSubscriptionWritePolicy(builder.Configuration);
        services.AddSingleton<IImportLeaseManager, DbImportLeaseManager>();
        services.AddMassarRosterStagedPreview();
        services.AddImportCenterServerServices();
        services.AddTenantResources(storageRoot);

        if (builder.Configuration.GetValue<bool>("DirectorLicensing:Enabled") &&
            !builder.Environment.IsEnvironment("Testing") && !builder.Environment.IsDevelopment() &&
            string.Equals(builder.Configuration["DirectorLicensing:Identity:Delivery"], "Synthetic", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Synthetic director verification requires a test host.");
        }
        var directorLicensing = DirectorLicenseHost.Configure(services, builder.Configuration);
        var host = builder.Build();
        host.UseExceptionHandler();
        directorLicensing?.Map(host);
        host.MapTenantHealth();
        host.MapTenantOfficeRealtime();
        // Wave-8 feature-15 panel: maps NOTHING while Tenancy:PlatformPanelEnabled
        // is not explicitly true (default false). Wave-10 (coordinator): an
        // operator MFA service/provider is used ONLY if the caller composed
        // one into DI before Build; absent (every current call site) stays
        // mfa: null and the panel fails closed with 401. Nothing here
        // constructs or registers an MFA provider by itself.
        bool panelEnabled = builder.Configuration.GetValue<bool>("Tenancy:PlatformPanelEnabled");
        PlatformOperatorMfaService? mfaService = host.Services.GetService<PlatformOperatorMfaService>();
        IPlatformOperatorMfaProvider? mfaProvider = host.Services.GetService<IPlatformOperatorMfaProvider>();
        IPlatformAdminAuditSink? auditSink = host.Services.GetService<IPlatformAdminAuditSink>();
        var panel = new PlatformPanelService(
            host.Services.GetRequiredService<RegistrySubscriptionStore>(),
            host.Services.GetRequiredService<PlatformAdminService>(),
            mfa: mfaService,
            clock: TimeProvider.System,
            panelEnabled: panelEnabled,
            auditSink: auditSink);
        // Wave-9 dual control (wave-10 MFA binding): mutation routes create
        // pending requests and never execute directly; approvals require
        // the panel MFA session and, when a provider is composed, the
        // approver's fresh factor proof (see PlatformPanelEndpoints).
        host.MapPlatformPanelEndpoints(
            panel,
            new PlatformPanelOptions { Enabled = panelEnabled },
            mfa: mfaService,
            operationalResolver: null,
            dualControl: host.Services.GetService<PlatformDualControlService>(),
            mfaProvider: mfaProvider,
            auditSink: auditSink);
        host.MapPlatformOperatorAuthEndpoints(
            mfaService,
            new PlatformOperatorAuthOptions
            {
                Enabled = builder.Configuration.GetValue<bool>(
                    PlatformOperatorAuthOptions.ProposedConfigurationKey),
            },
            auditSink: auditSink,
            mfaProvider: mfaProvider);
        host.UseTenantSourceGuard();
        host.UseTenantAuthentication();
        host.UseTenantAcademics();
        host.MapImportStagingEndpoints();
        host.MapMassarRosterPreviewEndpoints();
        host.MapImportCenterServerEndpoints();
        return host;
    }
}
