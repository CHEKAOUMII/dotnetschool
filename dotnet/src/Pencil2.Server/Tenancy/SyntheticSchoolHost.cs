using Pencil2.Server.Endpoints;
using Pencil2.Server.ImportCenter;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy.Routing;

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
        host.UseTenantAuthentication();
        host.UseTenantAcademics();
        host.MapImportStagingEndpoints();
        host.MapMassarRosterPreviewEndpoints();
        host.MapImportCenterServerEndpoints();
        return host;
    }
}
