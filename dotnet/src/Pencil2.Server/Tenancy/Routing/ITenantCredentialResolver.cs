namespace Pencil2.Server.Tenancy.Routing;

/// <summary>
/// Resolves a registry credential reference (cluster, reference and version,
/// all read live from <c>registry.routing</c>) to a trusted connection string
/// inside the server process. Implementations own secret-store access; the
/// returned string must never leave the process, be logged, or be accepted
/// from a client. The router builds a fresh, per-operation data source from
/// it and the caller disposes that data source.
/// </summary>
public interface ITenantCredentialResolver
{
    /// <summary>
    /// Returns the trusted connection string for
    /// (<paramref name="clusterId"/>, <paramref name="credentialRef"/>,
    /// <paramref name="credentialVersion"/>).
    /// </summary>
    Task<string> ResolveAsync(
        string clusterId,
        string credentialRef,
        long credentialVersion,
        CancellationToken ct);
}
