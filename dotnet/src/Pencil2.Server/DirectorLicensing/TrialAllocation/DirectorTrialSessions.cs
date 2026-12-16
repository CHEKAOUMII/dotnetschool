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
          AND (a.starts_at IS NULL OR a.starts_at <= @now)
          AND ((a.status IN ('Verified','Active') AND (a.ends_at IS NULL OR a.ends_at > @now))
               OR (a.status = 'Ending' AND a.ends_at IS NOT NULL AND a.ends_at > @now))
          AND NOT EXISTS (SELECT 1 FROM director.licenses l WHERE l.director_id=a.director_id
              AND l.kind IN ('Paid','Grant') AND l.starts_at<=@now AND l.ends_at>@now)
        """;

    internal async Task<IResult> AllocateAsync(Guid director, Guid assignment, TrialAllocationService service, CancellationToken ct)
    {
        await using var command = database.Identity.CreateCommand("""
            SELECT a.tenant_id, EXISTS (SELECT 1 FROM director.licenses l WHERE l.director_id=a.director_id)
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
            SELECT a.id,a.version,d.full_name,w.generation,t.status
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
        string trialStatus;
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
            trialStatus = reader.GetString(4);
        }

        var services = http.RequestServices;
        var resolver = services.GetRequiredService<ISchoolSessionDestinationResolver>();
        TenantDestination destination;
        try
        {
            using (TrialTenantAdmissionScope.EnterReadyOpen(workspace))
            {
                destination = await resolver.ResolveAsync(workspace, ct).ConfigureAwait(false);
            }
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
            long? localId = await EnsureTrialDirectorUserAsync(
                destination.DataSource,
                assignment,
                director,
                name,
                requireEmptySchool: string.Equals(trialStatus, TrialStatuses.Ready, StringComparison.Ordinal),
                clock.GetUtcNow(),
                ct).ConfigureAwait(false);
            if (localId is null)
            {
                return Unavailable();
            }

            var issued = await services.GetRequiredService<ISchoolSessionIssuer>().IssueAsync(
                new SchoolSessionIssueRequest(workspace, localId.Value, "director-" + assignment.ToString("N"),
                    null, "directeur", assignment, version, director, null), ct).ConfigureAwait(false);
            // A session is unusable until the trial transaction commits. No clock starts
            // on routing failure, missing credentials, contaminated slot or failed issuance.
            TrialWorkspaceState state;
            try
            {
                state = await service.OpenAsync(database.Identity, workspace, director, ct).ConfigureAwait(false);
            }
            catch
            {
                await RevokeIssuedBindingAsync(services, issued.Session.TokenHash, ct).ConfigureAwait(false);
                throw;
            }

            if (state.Status != TrialStatuses.TrialActive || state.WorkspaceGeneration != generation)
            {
                await RevokeIssuedBindingAsync(services, issued.Session.TokenHash, ct).ConfigureAwait(false);
                return Results.Conflict();
            }

            return Results.Ok(new
            {
                state.WorkspaceId, state.TenantId, state.Status, state.StartsAt, state.EndsAt, state.Revision,
                generation, session = new SchoolSessionOpenResponse(issued.RawToken, issued.RawToken,
                    issued.Session.AbsoluteExpiresAtUtc, workspace, destination.RoutingLoginCode, assignment,
                    version, generation, localId.Value, 0),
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

    /// <summary>
    /// Ensures the passwordless local <c>directeur</c> user for this director
    /// and assignment inside the isolated trial database. Initial open from
    /// <c>Ready</c> still requires an empty <c>public.users</c> table so a
    /// contaminated slot never starts the trial clock; reopening an already
    /// <c>TrialActive</c> workspace allows local staff added during the trial
    /// while refusing any other <c>directeur</c>, personally managed user, or
    /// mismatched <c>director_account_id</c>.
    /// </summary>
    internal static async Task<long?> EnsureTrialDirectorUserAsync(
        NpgsqlDataSource trialDatabase,
        Guid assignment,
        Guid director,
        string name,
        bool requireEmptySchool,
        DateTimeOffset now,
        CancellationToken ct)
    {
        string expectedName = "director-" + assignment.ToString("N");
        string otherUserConstraint = requireEmptySchool
            ? "AND NOT EXISTS (SELECT 1 FROM public.users WHERE name <> @name)"
            : "AND NOT EXISTS (SELECT 1 FROM public.users WHERE name <> @name AND (role = 'directeur' OR is_personally_managed_director OR director_account_id IS NOT NULL))";

        await using NpgsqlConnection connection = await trialDatabase.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand($"""
            SELECT pg_advisory_xact_lock(hashtextextended(@name, 0));
            INSERT INTO public.users(name, full_name, role, password_hash, disabled, must_change_password,
                    director_account_id, is_personally_managed_director, revision, created_at)
                SELECT @name, @full, 'directeur', NULL, false, false, @director, true, 1, @created
                WHERE NOT EXISTS (SELECT 1 FROM public.users);
            SELECT id FROM public.users
                WHERE director_account_id = @director AND name = @name AND role = 'directeur'
                  AND is_personally_managed_director AND NOT disabled AND password_hash IS NULL
                  {otherUserConstraint}
                FOR UPDATE;
            """, connection, transaction);
        command.Parameters.AddWithValue("name", expectedName);
        command.Parameters.AddWithValue("full", name);
        command.Parameters.AddWithValue("director", director);
        command.Parameters.AddWithValue("created", UtcTextValueConverter.ToText(now.UtcDateTime));
        long user;
        await using (NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (!await reader.NextResultAsync(ct).ConfigureAwait(false)
                || !await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                return null;
            }

            user = reader.GetInt64(0);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return user;
    }

    private static async Task RevokeIssuedBindingAsync(
        IServiceProvider services, string tokenHash, CancellationToken ct)
    {
        if (services.GetService<ISchoolSessionBindingStore>() is { } bindings)
        {
            await bindings.DeleteByTokenHashAsync(tokenHash, ct).ConfigureAwait(false);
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
                AND a.status IN ('Verified','Active','Ending') AND (a.starts_at IS NULL OR a.starts_at<=@now)
                AND ((a.status IN ('Verified','Active') AND (a.ends_at IS NULL OR a.ends_at>@now))
                     OR (a.status='Ending' AND a.ends_at IS NOT NULL AND a.ends_at>@now))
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
