using Pencil2.Server.Tenancy.Routing;

namespace Pencil2.Server.Tenancy;

/// <summary>
/// Explicit synthetic composition. The desktop server entry point never
/// selects it directly (the opt-in candidate composition delegates here in
/// the Testing environment only). Hosting itself lives in
/// <see cref="TenantSchoolHost"/> so the synthetic and production tenant
/// hosts cannot drift apart; this type keeps only the Testing guard.
/// </summary>
internal static class SyntheticSchoolHost
{
    internal static WebApplication Build(WebApplicationBuilder builder, string registryReader,
        ITenantCredentialResolver credentials, string storageRoot)
    {
        if (!builder.Environment.IsEnvironment("Testing"))
        {
            throw new InvalidOperationException("Synthetic school hosting requires the testing environment.");
        }

        return TenantSchoolHost.Build(builder, registryReader, credentials, storageRoot);
    }
}
