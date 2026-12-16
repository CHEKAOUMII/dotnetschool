using Pencil2.Infrastructure.Data;
using Pencil2.Server.Tenancy.Routing;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>Resolve only router-verified, shared databases. Never take locations from a request.</summary>
internal sealed class DirectorTrialDatasetResolver(DirectorDatabase registry,
    ISchoolSessionDestinationResolver destinations) : ITrialDatasetLocationResolver
{
    public async Task<TrialDatasetLocation?> ResolveTrialSourceAsync(Guid workspaceId, CancellationToken ct)
    {
        await using var command = registry.Identity.CreateCommand("""
            SELECT w.generation FROM director.trial_workspaces w
            JOIN director.trials t ON t.workspace_id=w.workspace_id AND t.director_id=w.director_id
                AND t.tenant_id=w.tenant_id AND t.tenant_id<>w.workspace_id
            WHERE w.workspace_id=@workspace AND w.status='Allocated'
              AND t.status IN ('TrialActive','TrialExpired','ConversionPending')
            """);
        command.Parameters.AddWithValue("workspace", workspaceId);
        if (await command.ExecuteScalarAsync(ct).ConfigureAwait(false) is not long generation)
        {
            return null;
        }

        return await ResolveAsync(workspaceId, "Trial", generation, ct).ConfigureAwait(false);
    }

    public async Task<TrialDatasetLocation?> ResolveDestinationAsync(Guid tenantId, TrialDestinationApprovalRow approval,
        CancellationToken ct)
    {
        if (approval.TenantId != tenantId || approval.RevokedAt.HasValue ||
            approval.Status != TrialMergeApprovalStatuses.Approved)
        {
            return null;
        }

        await using var command = registry.Entitlements.CreateCommand("""
            SELECT EXISTS (SELECT 1 FROM director.entitlement_sources s
              JOIN director.assignments a ON a.tenant_id=s.tenant_id
              WHERE s.tenant_id=@tenant AND s.mode='Personal' AND a.id=@assignment AND a.status='Active'
              AND NOT EXISTS (SELECT 1 FROM director.archives ar WHERE ar.tenant_id=s.tenant_id
                AND ar.status NOT IN ('Restored','OperationallyDeleted','BackupExpiryVerified')))
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("assignment", approval.AssignmentId);
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) is true
            ? await ResolveAsync(tenantId, "Production", null, ct).ConfigureAwait(false) : null;
    }

    private async Task<TrialDatasetLocation?> ResolveAsync(Guid id, string kind, long? generation, CancellationToken ct)
    {
        try
        {
            TenantDestination destination = await destinations.ResolveAsync(id, ct).ConfigureAwait(false);
            if (!destination.IsSharedSource)
            {
                await destination.DataSource.DisposeAsync().ConfigureAwait(false);
                return null;
            }

            if (destination.TenantId != id || destination.TenantKind != kind ||
                (generation.HasValue && destination.AccessGeneration != generation.Value))
            {
                return null;
            }

            return new TrialDatasetLocation(FormattableString.Invariant(
                $"{kind}/{id:N}/{destination.AccessGeneration}"), destination.DataSource);
        }
        catch (Exception ex) when (ex is TenantNotFoundException or TenantNotActiveException
            or TenantCredentialResolutionException or TenantDestinationVerificationException or TenantRegistryUnavailableException)
        {
            return null;
        }
    }
}
