using Npgsql;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy.Routing;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>
/// The workspace GUID is also the tenant id of a separately provisioned Trial database.
/// Neither the source school nor an archive is ever resolved as the destination.
/// </summary>
internal sealed class DirectorTrialSessions(DirectorDatabase database, TimeProvider clock, IConfiguration configuration)
{
    internal static IResult Unavailable() =>
        Results.Json(new { code = "TRIAL_SESSION_UNAVAILABLE" }, statusCode: 503);

    private const string CurrentAssignment = """
        JOIN director.accounts d ON d.id=a.director_id AND d.verified_at IS NOT NULL AND d.status='Active'
        WHERE a.director_id=@director AND a.status IN ('Verified','Active','Ending')
          AND a.starts_at <= @now AND (a.ends_at IS NULL OR a.ends_at>@now)
          AND NOT EXISTS (SELECT 1 FROM director.licenses l WHERE l.director_id=a.director_id
              AND l.kind IN ('Paid','Grant') AND l.starts_at<=@now AND l.ends_at>@now)
        """;

    internal async Task<IResult> AllocateAsync(Guid director, Guid assignment, TrialAllocationService service, CancellationToken ct)
    {
        await using var command = database.Identity.CreateCommand("""
            SELECT a.tenant_id, EXISTS (SELECT 1 FROM director.trials t
                WHERE t.tenant_id=a.tenant_id AND t.director_id<>a.director_id AND t.starts_at IS NOT NULL)
                OR EXISTS (SELECT 1 FROM director.licenses l WHERE l.director_id=a.director_id)
            FROM director.assignments a
            """ + "\n" + CurrentAssignment + " AND a.id=@id");
        command.Parameters.AddWithValue("director", director);
        command.Parameters.AddWithValue("id", assignment);
        command.Parameters.AddWithValue("now", clock.GetUtcNow());
        Guid tenant;
        bool previous;
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                return Results.NotFound();
            }

            tenant = reader.GetGuid(0);
            previous = reader.GetBoolean(1);
        }

        var allocation = await service.AllocateAsync(database.Identity, director, tenant, previous, ct).ConfigureAwait(false);
        return Results.Ok(new { allocation.Status, allocation.WorkspaceId, allocation.TenantId, allocation.Revision });
    }

    internal async Task<IResult> OpenAsync(HttpContext http, Guid director, Guid workspace, TrialAllocationService service, CancellationToken ct)
    {
        await using var command = database.Identity.CreateCommand("""
            SELECT a.id,a.version,d.full_name,w.generation
            FROM director.assignments a
            JOIN director.trials t ON t.director_id=a.director_id AND t.tenant_id=a.tenant_id
            JOIN director.trial_workspaces w ON w.workspace_id=t.workspace_id AND w.director_id=t.director_id
              AND w.tenant_id=t.tenant_id AND w.status='Allocated'
            """ + "\n" + CurrentAssignment + """
             AND w.workspace_id=@workspace AND w.workspace_id<>a.tenant_id
             AND (t.status='Ready' OR (t.status='TrialActive' AND t.starts_at<=@now AND t.ends_at>@now))
             AND NOT EXISTS (SELECT 1 FROM director.school_profiles p WHERE p.tenant_id=w.workspace_id)
             ORDER BY a.status='Verified',a.id LIMIT 1
            """);
        command.Parameters.AddWithValue("director", director);
        command.Parameters.AddWithValue("workspace", workspace);
        command.Parameters.AddWithValue("now", clock.GetUtcNow());
        Guid assignment;
        long version;
        string name;
        long generation;
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                return Results.NotFound();
            }

            assignment = reader.GetGuid(0);
            version = reader.GetInt64(1);
            name = reader.GetString(2);
            generation = reader.GetInt64(3);
        }

        var services = http.RequestServices;
        var resolver = services.GetRequiredService<ISchoolSessionDestinationResolver>();
        TenantDestination destination;
        try
        {
            destination = await resolver.ResolveAsync(workspace, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TenantNotFoundException or TenantNotActiveException
            or TenantDestinationVerificationException or TenantCredentialResolutionException or TenantRegistryUnavailableException)
        {
            return Unavailable();
        }
        try
        {
            if (destination.TenantId != workspace || destination.TenantKind != "Trial"
                || destination.AccessGeneration != generation || string.IsNullOrEmpty(destination.RoutingLoginCode))
            {
                return Unavailable();
            }

            using var scope = services.GetRequiredService<TenantOperationScope>().Enter(destination, ct);
            long localId = await DirectorFirstActivation.EnsurePasswordlessUserAsync(
                destination.DataSource, assignment, director, name, clock.GetUtcNow(), ct).ConfigureAwait(false);
            var issued = await services.GetRequiredService<ISchoolSessionIssuer>().IssueAsync(
                new SchoolSessionIssueRequest(workspace, localId, "director-" + assignment.ToString("N"),
                    null, "directeur", assignment, version, director, null), ct).ConfigureAwait(false);
            // A session is unusable until the trial transaction commits. No clock starts
            // on routing failure, missing credentials, contaminated slot or failed issuance.
            var state = await service.OpenAsync(database.Identity, workspace, director, ct).ConfigureAwait(false);
            if (state.Status != TrialStatuses.TrialActive || state.WorkspaceGeneration != generation)
            {
                return Results.Conflict();
            }

            return Results.Ok(new
            {
                state.WorkspaceId, state.TenantId, state.Status, state.StartsAt, state.EndsAt, state.Revision,
                generation, session = new SchoolSessionOpenResponse(issued.RawToken, issued.RawToken,
                    issued.Session.AbsoluteExpiresAtUtc, workspace, destination.RoutingLoginCode, assignment,
                    version, generation, localId, 0),
            });
        }
        finally
        {
            if (!destination.IsSharedSource)
            {
                await destination.DataSource.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    // Null means this tenant has never been a pooled workspace. A released slot
    // still exists in the pool and must never regain access via a legacy session.
    internal async Task<SchoolSessionDecision?> ValidateAsync(OpaqueSessionRecord session,
        Guid tenant, long generation, CancellationToken ct)
    {
        await using var command = database.Identity.CreateCommand("""
            SELECT EXISTS (
              SELECT 1 FROM director.school_session_bindings b
              JOIN director.assignments a ON a.id=b.assignment_id AND a.version=b.assignment_version
                AND a.director_id=b.director_id AND a.tenant_id=w.tenant_id
              JOIN director.accounts d ON d.id=b.director_id AND d.status='Active' AND d.verified_at IS NOT NULL
              JOIN director.trials t ON t.workspace_id=w.workspace_id AND t.director_id=b.director_id AND t.tenant_id=w.tenant_id
              WHERE b.token_hash=@hash AND b.tenant_id=w.workspace_id AND b.local_user_id=@user
                AND b.access_generation=@generation AND w.generation=@generation
                AND w.status='Allocated' AND w.director_id=b.director_id AND w.workspace_id<>w.tenant_id
                AND t.status='TrialActive' AND t.starts_at<=@now AND t.ends_at>@now
                AND a.status IN ('Verified','Active','Ending') AND a.starts_at<=@now AND (a.ends_at IS NULL OR a.ends_at>@now)
                AND NOT EXISTS (SELECT 1 FROM director.licenses l WHERE l.director_id=b.director_id
                    AND l.kind IN ('Paid','Grant') AND l.starts_at<=@now AND l.ends_at>@now)
            ) FROM director.trial_workspaces w WHERE w.workspace_id=@tenant
            """);
        command.Parameters.AddWithValue("tenant", tenant);
        command.Parameters.AddWithValue("generation", generation);
        command.Parameters.AddWithValue("hash", session.TokenHash);
        command.Parameters.AddWithValue("user", session.UserId);
        command.Parameters.AddWithValue("now", clock.GetUtcNow());
        object? allowed = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return allowed is null ? null : allowed is true &&
            configuration.GetValue<bool>("DirectorLicensing:TrialSchoolSessionsEnabled") ? SchoolSessionDecision.Allow() :
            SchoolSessionDecision.Deny("TRIAL_ACCESS_ENDED");
    }
}
