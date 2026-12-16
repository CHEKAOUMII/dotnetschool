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
            SELECT w.generation, a.id, p.approval_operation_id FROM director.trial_workspaces w
            JOIN director.trials t ON t.workspace_id=w.workspace_id AND t.director_id=w.director_id
                AND t.tenant_id=w.tenant_id AND t.tenant_id<>w.workspace_id
            JOIN director.assignments a ON a.tenant_id=t.tenant_id AND a.director_id=t.director_id
            JOIN director.trial_destination_approvals p ON p.assignment_id=a.id AND p.tenant_id=a.tenant_id
            JOIN director.licenses l ON l.director_id=a.director_id
            WHERE w.workspace_id=@workspace AND w.status='Allocated'
              AND t.status IN ('TrialActive','TrialExpired','ConversionPending')
              AND a.status='Active' AND a.starts_at<=now() AND (a.ends_at IS NULL OR now()<a.ends_at)
              AND l.kind IN ('Paid','Grant') AND l.starts_at<=now() AND now()<l.ends_at
              AND p.status='Approved' AND p.revoked_at IS NULL
            """);
        command.Parameters.AddWithValue("workspace", workspaceId);
        long generation;
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(ct).ConfigureAwait(false) ||
                reader.GetGuid(2) != DirectorMergeApprovalService.OperationId(reader.GetGuid(1), workspaceId))
            {
                return null;
            }

            generation = reader.GetInt64(0);
        }

        return await ResolveAsync(workspaceId, "Trial", generation, exactGeneration: true, ct).ConfigureAwait(false);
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
                AND ar.status NOT IN ('Restored','OperationallyDeleted','BackupExpiryVerified'))),
              (SELECT CASE WHEN ar.status IN ('OperationallyDeleted','BackupExpiryVerified')
                         THEN COALESCE((to_jsonb(ar)->>'replacement_access_generation')::bigint, 0) END
               FROM director.archives ar WHERE ar.tenant_id=@tenant ORDER BY ar.generation DESC LIMIT 1)
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("assignment", approval.AssignmentId);
        bool eligible = false;
        long? maxDeletedGeneration = null;
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                eligible = reader.GetBoolean(0);
                maxDeletedGeneration = reader.IsDBNull(1) ? null : reader.GetInt64(1);
            }
        }

        if (!eligible || maxDeletedGeneration == 0)
        {
            return null;
        }

        long? minimumGeneration = maxDeletedGeneration;
        return await ResolveAsync(tenantId, "Production", minimumGeneration, exactGeneration: false, ct)
            .ConfigureAwait(false);
    }

    private async Task<TrialDatasetLocation?> ResolveAsync(
        Guid id, string kind, long? generation, bool exactGeneration = true, CancellationToken ct = default)
    {
        try
        {
            TenantDestination destination = kind == "Trial" && generation.HasValue
                ? await destinations.ResolveTrialMergeSourceAsync(id, generation.Value, ct).ConfigureAwait(false)
                : await destinations.ResolveAsync(id, ct).ConfigureAwait(false);
            if (!destination.IsSharedSource)
            {
                await destination.DataSource.DisposeAsync().ConfigureAwait(false);
                return null;
            }

            bool generationMismatch = generation.HasValue && (exactGeneration
                ? destination.AccessGeneration != generation.Value
                : destination.AccessGeneration < generation.Value);
            if (destination.TenantId != id || destination.TenantKind != kind || generationMismatch)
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
