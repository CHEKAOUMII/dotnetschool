using Microsoft.Extensions.DependencyInjection;
using Pencil2.Server.Endpoints;
using Pencil2.Server.ImportCenter;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy.Routing;
using Pencil2.Server.Tenancy.Subscriptions;
using Pencil2.Server.Tenancy.Support;

namespace Pencil2.Server.Tenancy;

/// <summary>Explicit synthetic composition. The desktop server entry point never selects it.</summary>
internal static class SyntheticSchoolHost
{
    internal static WebApplication Build(WebApplicationBuilder builder, string registryReader,
        ITenantCredentialResolver credentials, string storageRoot)
    {
        if (!builder.Environment.IsEnvironment("Testing"))
        {
            throw new InvalidOperationException("Synthetic school hosting requires the testing environment.");
        }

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
                "Tenancy:PlatformPanelEnabled"));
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

        var host = builder.Build();
        host.UseExceptionHandler();
        host.MapTenantHealth();
        host.MapTenantOfficeRealtime();
        // Wave-8 feature-15 panel: maps NOTHING while Tenancy:PlatformPanelEnabled
        // is not explicitly true (default false). No MFA credential store is
        // composed in this candidate host (mfa: null), so even an enabled panel
        // here fails closed with 401 until operator composition lands.
        bool panelEnabled = builder.Configuration.GetValue<bool>("Tenancy:PlatformPanelEnabled");
        var panel = new PlatformPanelService(
            host.Services.GetRequiredService<RegistrySubscriptionStore>(),
            host.Services.GetRequiredService<PlatformAdminService>(),
            mfa: null,
            clock: TimeProvider.System,
            panelEnabled: panelEnabled,
            auditSink: host.Services.GetService<IPlatformAdminAuditSink>());
        // Wave-9 (coordinator): dual control composed (MFA still null, so
        // approvals fail closed until operator MFA lands); mutation routes
        // create pending requests and never execute directly.
        host.MapPlatformPanelEndpoints(
            panel,
            new PlatformPanelOptions { Enabled = panelEnabled },
            mfa: null,
            operationalResolver: null,
            dualControl: host.Services.GetService<PlatformDualControlService>());
        host.UseTenantSourceGuard();
        host.UseTenantAuthentication();
        host.UseTenantAcademics();
        host.MapImportStagingEndpoints();
        host.MapMassarRosterPreviewEndpoints();
        host.MapImportCenterServerEndpoints();
        return host;
    }
}
