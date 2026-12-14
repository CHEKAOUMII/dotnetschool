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
        services.AddTenantHosting(registryReader, credentials);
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
            panelEnabled: panelEnabled);
        host.MapPlatformPanelEndpoints(panel, new PlatformPanelOptions { Enabled = panelEnabled }, mfa: null, operationalResolver: null);
        host.UseTenantSourceGuard();
        host.UseTenantAuthentication();
        host.UseTenantAcademics();
        host.MapImportStagingEndpoints();
        host.MapMassarRosterPreviewEndpoints();
        host.MapImportCenterServerEndpoints();
        return host;
    }
}
