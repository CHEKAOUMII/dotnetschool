using System.Globalization;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>
/// Successor activation for existing schools (A3, P0-1/P1-3, contracts §7):
/// handles explicit join and transfer requests in <c>AwaitingHandover</c> with a
/// <c>Verified</c> assignment and an active <c>Paid</c> personal licence,
/// completely separate from <see cref="DirectorFirstActivation"/> (<c>NewSchool</c>).
/// <list type="bullet">
/// <item>When an archive is <c>Reserved</c>/<c>Restoring</c>/<c>Restored</c>: verifies the external revocation proof, restores without reviving prior director/office sessions, transitions <c>Reserved -&gt; Restoring -&gt; Restored</c>, completes <c>AwaitingHandover -&gt; Completed</c>, and opens the school.</item>
/// <item>When the latest archive is <c>OperationallyDeleted</c> or <c>BackupExpiryVerified</c>: leaves the old archive untouched, verifies a clean new-generation school database (no old users, students, office bindings, or sessions) and external proof, raises <c>access_generation</c>, completes <c>AwaitingHandover -&gt; Completed</c>, and opens the clean generation.</item>
/// </list>
/// </summary>
internal static class DirectorExistingSchoolHandover
{
    private const string CandidateQuery = """
        SELECT a.id, a.director_id, a.tenant_id, d.full_name, a.version,
               q.id AS request_id, q.revision AS request_revision,
               t.status AS tenant_status, t.access_generation
        FROM director.assignments a
        JOIN director.accounts d ON d.id = a.director_id
        JOIN director.school_requests q ON q.tenant_id = a.tenant_id
          AND q.director_id = a.director_id
          AND q.kind IN ('JoinExisting', 'Transfer')
          AND q.status = 'AwaitingHandover'
        JOIN director.licenses l ON l.director_id = a.director_id
        JOIN registry.tenants t ON t.tenant_id = a.tenant_id
        JOIN director.entitlement_sources es ON es.tenant_id = t.tenant_id AND es.mode = 'Personal'
        WHERE a.status = 'Verified'
          AND a.local_user_id IS NULL
          AND a.ends_at IS NULL
          AND a.starts_at <= @now
          AND d.status = 'Active'
          AND d.verified_at IS NOT NULL
          AND l.kind = 'Paid'
          AND l.starts_at <= @now
          AND l.ends_at > @now
          AND EXISTS (SELECT 1 FROM director.archives ar WHERE ar.tenant_id = a.tenant_id)
          AND NOT EXISTS (
              SELECT 1 FROM director.assignments other
              WHERE other.id <> a.id
                AND (
                    (other.tenant_id = a.tenant_id AND other.status IN ('Active', 'Ending'))
                    OR (other.director_id = a.director_id AND other.status IN ('Active', 'Ending'))
                )
          )
        ORDER BY a.id
        LIMIT 100
        """;

    private sealed record Candidate(
        Guid AssignmentId,
        Guid DirectorId,
        Guid TenantId,
        string FullName,
        long AssignmentVersion,
        Guid RequestId,
        long RequestRevision,
        string TenantStatus,
        long AccessGeneration);

    private sealed record LatestArchiveState(
        Guid Id,
        long Generation,
        string Status,
        long Revision,
        Guid? ClaimId,
        string? ManifestRef);

    internal static async Task<int> RunAsync(
        NpgsqlDataSource registry,
        Func<Guid, CancellationToken, Task<NpgsqlDataSource?>> resolveSchool,
        DirectorArchiveLifecycleService archiveService,
        IDirectorArchiveExternalProof? externalProof,
        Func<Guid, long, string?>? resolveRevocationCheckpointRef,
        TimeProvider clock,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(resolveSchool);
        ArgumentNullException.ThrowIfNull(archiveService);
        ArgumentNullException.ThrowIfNull(clock);
        ct.ThrowIfCancellationRequested();

        DateTimeOffset now = clock.GetUtcNow().ToUniversalTime();
        var candidates = new List<Candidate>();

        await using (NpgsqlConnection conn = await registry.OpenConnectionAsync(ct).ConfigureAwait(false))
        await using (NpgsqlCommand cmd = new(CandidateQuery, conn))
        {
            cmd.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = now });
            await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                candidates.Add(new Candidate(
                    reader.GetGuid(0),
                    reader.GetGuid(1),
                    reader.GetGuid(2),
                    reader.GetString(3),
                    reader.GetInt64(4),
                    reader.GetGuid(5),
                    reader.GetInt64(6),
                    reader.GetString(7),
                    reader.GetInt64(8)));
            }
        }

        int activated = 0;
        foreach (Candidate candidate in candidates)
        {
            if (candidate.TenantStatus is not ("Archiving" or "Archived" or "Suspended"))
            {
                continue;
            }

            LatestArchiveState? archive = await LoadLatestArchiveAsync(registry, candidate.TenantId, ct).ConfigureAwait(false);
            if (archive is null)
            {
                continue;
            }

            if (archive.Status is DirectorArchiveStatuses.Reserved
                or DirectorArchiveStatuses.Restoring
                or DirectorArchiveStatuses.Restored)
            {
                bool ok = await TryRestoreHandoverAsync(
                    registry, resolveSchool, archiveService, externalProof,
                    resolveRevocationCheckpointRef, candidate, archive, now, ct).ConfigureAwait(false);
                if (ok)
                {
                    activated++;
                }
            }
            else if (archive.Status is DirectorArchiveStatuses.OperationallyDeleted
                or DirectorArchiveStatuses.BackupExpiryVerified)
            {
                bool ok = await TryActivateCleanNewGenerationAsync(
                    registry, resolveSchool, externalProof,
                    resolveRevocationCheckpointRef, candidate, archive, now, ct).ConfigureAwait(false);
                if (ok)
                {
                    activated++;
                }
            }
        }

        return activated;
    }

    private static async Task<bool> TryRestoreHandoverAsync(
        NpgsqlDataSource registry,
        Func<Guid, CancellationToken, Task<NpgsqlDataSource?>> resolveSchool,
        DirectorArchiveLifecycleService archiveService,
        IDirectorArchiveExternalProof? externalProof,
        Func<Guid, long, string?>? resolveRevocationCheckpointRef,
        Candidate candidate,
        LatestArchiveState archive,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (externalProof is null)
        {
            return false;
        }

        if (!await ClaimMatchesCandidateAsync(registry, archive, candidate, ct).ConfigureAwait(false))
        {
            return false;
        }

        long currentRevision = archive.Revision;
        string currentStatus = archive.Status;

        if (string.Equals(currentStatus, DirectorArchiveStatuses.Reserved, StringComparison.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(archive.ManifestRef))
            {
                return false;
            }

            string? checkpointRef = resolveRevocationCheckpointRef?.Invoke(candidate.TenantId, archive.Generation);
            if (string.IsNullOrWhiteSpace(checkpointRef))
            {
                return false;
            }

            DirectorArchiveTransitionResult begin = await archiveService.BeginRestoreAsync(
                registry,
                archive.Id,
                currentRevision,
                archive.Generation,
                archive.ManifestRef,
                checkpointRef,
                now.AddDays(7),
                ct).ConfigureAwait(false);
            if (!begin.Applied || !string.Equals(begin.Status, DirectorArchiveStatuses.Restoring, StringComparison.Ordinal))
            {
                return false;
            }

            currentStatus = begin.Status!;
            currentRevision = begin.Revision!.Value;
        }

        NpgsqlDataSource? school = await resolveSchool(candidate.TenantId, ct).ConfigureAwait(false);
        if (school is null)
        {
            return false;
        }

        long localUserId = await PrepareRestoredSchoolAsync(school, candidate, now, ct).ConfigureAwait(false);

        if (string.Equals(currentStatus, DirectorArchiveStatuses.Restoring, StringComparison.Ordinal))
        {
            DirectorArchiveTransitionResult complete = await archiveService.CompleteRestoreAsync(
                registry, archive.Id, currentRevision, ct).ConfigureAwait(false);
            if (!complete.Applied || !string.Equals(complete.Status, DirectorArchiveStatuses.Restored, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return await ActivateInRegistryAsync(
            registry,
            candidate,
            archive.Id,
            expectedArchiveStatus: DirectorArchiveStatuses.Restored,
            localUserId,
            bumpAccessGeneration: false,
            eventKind: "ExistingSchoolHandoverRestored",
            now,
            ct).ConfigureAwait(false);
    }

    private static async Task<bool> TryActivateCleanNewGenerationAsync(
        NpgsqlDataSource registry,
        Func<Guid, CancellationToken, Task<NpgsqlDataSource?>> resolveSchool,
        IDirectorArchiveExternalProof? externalProof,
        Func<Guid, long, string?>? resolveRevocationCheckpointRef,
        Candidate candidate,
        LatestArchiveState archive,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (externalProof is null)
        {
            return false;
        }

        string? checkpointRef = resolveRevocationCheckpointRef?.Invoke(candidate.TenantId, archive.Generation);
        if (string.IsNullOrWhiteSpace(checkpointRef))
        {
            return false;
        }

        if (!await externalProof.VerifyDeletionAsync(archive.Id, candidate.TenantId, archive.Generation,
                candidate.AccessGeneration, checkpointRef, ct).ConfigureAwait(false))
        {
            return false;
        }

        NpgsqlDataSource? school = await resolveSchool(candidate.TenantId, ct).ConfigureAwait(false);
        if (school is null)
        {
            return false;
        }

        long? localUserId = await EnsureCleanNewGenerationSchoolAsync(school, candidate, now, ct).ConfigureAwait(false);
        if (localUserId is null)
        {
            return false;
        }

        return await ActivateInRegistryAsync(
            registry,
            candidate,
            archive.Id,
            expectedArchiveStatus: archive.Status,
            localUserId.Value,
            bumpAccessGeneration: true,
            eventKind: "ExistingSchoolCleanGenerationActivated",
            now,
            ct).ConfigureAwait(false);
    }

    private static async Task<long> PrepareRestoredSchoolAsync(
        NpgsqlDataSource school,
        Candidate candidate,
        DateTimeOffset now,
        CancellationToken ct)
    {
        string userName = "director-" + candidate.AssignmentId.ToString("N");
        string nowText = UtcTextValueConverter.ToText(now.UtcDateTime);

        await using NpgsqlConnection connection = await school.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        await using (var cmd = new NpgsqlCommand(
            """
            SELECT pg_advisory_xact_lock(hashtextextended(@name, 0));

            DELETE FROM public.server_sessions;

            UPDATE public.users
            SET disabled = true
            WHERE role = 'directeur'
              AND (director_account_id IS NULL OR director_account_id <> @director)
              AND NOT disabled;

            INSERT INTO public.server_user_session_generations (user_id, latest_generation, min_valid_generation, updated_at_utc)
            SELECT id, 1, 2, @created
            FROM public.users
            WHERE role = 'directeur'
              AND (director_account_id IS NULL OR director_account_id <> @director)
            ON CONFLICT (user_id) DO UPDATE SET
                latest_generation = public.server_user_session_generations.latest_generation + 1,
                min_valid_generation = GREATEST(
                    public.server_user_session_generations.min_valid_generation,
                    public.server_user_session_generations.latest_generation + 2),
                updated_at_utc = @created;

            INSERT INTO public.users
                (name, full_name, role, password_hash, disabled, must_change_password,
                 director_account_id, is_personally_managed_director, revision, created_at)
            SELECT @name, @full, 'directeur', NULL, false, false, @director, true, 1, @created
            WHERE NOT EXISTS (SELECT 1 FROM public.users WHERE name = @name);

            SELECT id
            FROM public.users
            WHERE name = @name
              AND role = 'directeur'
              AND director_account_id = @director
              AND is_personally_managed_director
              AND NOT disabled
              AND password_hash IS NULL
            FOR UPDATE;
            """, connection, transaction))
        {
            cmd.Parameters.AddWithValue("name", userName);
            cmd.Parameters.AddWithValue("full", candidate.FullName);
            cmd.Parameters.AddWithValue("director", candidate.DirectorId);
            cmd.Parameters.AddWithValue("created", nowText);

            await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.NextResultAsync(ct).ConfigureAwait(false))
            {
                if (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    long userId = reader.GetInt64(0);
                    await reader.CloseAsync().ConfigureAwait(false);
                    await transaction.CommitAsync(ct).ConfigureAwait(false);
                    return userId;
                }
            }
        }

        throw new InvalidOperationException("RestoredSchoolSuccessorUserProvisionFailed");
    }

    private static async Task<long?> EnsureCleanNewGenerationSchoolAsync(
        NpgsqlDataSource school,
        Candidate candidate,
        DateTimeOffset now,
        CancellationToken ct)
    {
        string userName = "director-" + candidate.AssignmentId.ToString("N");
        string nowText = UtcTextValueConverter.ToText(now.UtcDateTime);

        await using NpgsqlConnection connection = await school.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        await using (var cleanCheck = new NpgsqlCommand(
            """
            SELECT pg_advisory_xact_lock(hashtextextended(@name, 0));

            SELECT
                EXISTS (SELECT 1 FROM public.users WHERE name <> @name),
                EXISTS (SELECT 1 FROM public.server_sessions),
                EXISTS (
                    SELECT 1 FROM public.settings
                    WHERE key LIKE 'office_binding.device.%' OR key LIKE 'office_binding.enrollment.%'
                ),
                CASE
                    WHEN to_regclass('public.students') IS NOT NULL
                    THEN EXISTS (SELECT 1 FROM public.students)
                    ELSE false
                END;
            """, connection, transaction))
        {
            cleanCheck.Parameters.AddWithValue("name", userName);
            await using NpgsqlDataReader reader = await cleanCheck.ExecuteReaderAsync(ct).ConfigureAwait(false);
            bool hasResult = await reader.NextResultAsync(ct).ConfigureAwait(false)
                && await reader.ReadAsync(ct).ConfigureAwait(false);
            if (!hasResult
                || reader.GetBoolean(0)
                || reader.GetBoolean(1)
                || reader.GetBoolean(2)
                || reader.GetBoolean(3))
            {
                await reader.CloseAsync().ConfigureAwait(false);
                await transaction.RollbackAsync(ct).ConfigureAwait(false);
                return null;
            }
        }

        long userId;
        await using (var upsertUser = new NpgsqlCommand(
            """
            INSERT INTO public.users
                (name, full_name, role, password_hash, disabled, must_change_password,
                 director_account_id, is_personally_managed_director, revision, created_at)
            SELECT @name, @full, 'directeur', NULL, false, false, @director, true, 1, @created
            WHERE NOT EXISTS (SELECT 1 FROM public.users);

            SELECT id
            FROM public.users
            WHERE name = @name
              AND role = 'directeur'
              AND director_account_id = @director
              AND is_personally_managed_director
              AND NOT disabled
              AND password_hash IS NULL
              AND NOT EXISTS (SELECT 1 FROM public.users WHERE name <> @name)
            FOR UPDATE;
            """, connection, transaction))
        {
            upsertUser.Parameters.AddWithValue("name", userName);
            upsertUser.Parameters.AddWithValue("full", candidate.FullName);
            upsertUser.Parameters.AddWithValue("director", candidate.DirectorId);
            upsertUser.Parameters.AddWithValue("created", nowText);

            if (await upsertUser.ExecuteScalarAsync(ct).ConfigureAwait(false) is not long linkedUserId)
            {
                await transaction.RollbackAsync(ct).ConfigureAwait(false);
                return null;
            }

            userId = linkedUserId;
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return userId;
    }

    private static async Task<bool> ActivateInRegistryAsync(
        NpgsqlDataSource registry,
        Candidate candidate,
        Guid archiveId,
        string expectedArchiveStatus,
        long localUserId,
        bool bumpAccessGeneration,
        string eventKind,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await using NpgsqlConnection connection = await registry.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        await using (var recheck = new NpgsqlCommand(
            """
            SELECT 1
            FROM director.assignments a
            JOIN director.accounts d ON d.id = a.director_id
            JOIN director.school_requests q ON q.id = @request_id
            JOIN director.licenses l ON l.director_id = a.director_id
            JOIN director.archives ar ON ar.id = @archive_id
            JOIN registry.tenants t ON t.tenant_id = a.tenant_id
            JOIN director.entitlement_sources es ON es.tenant_id = t.tenant_id AND es.mode = 'Personal'
            WHERE a.id = @assignment_id
              AND a.director_id = @director_id
              AND a.tenant_id = @tenant_id
              AND a.version = @assignment_version
              AND a.status = 'Verified'
              AND a.local_user_id IS NULL
              AND q.kind IN ('JoinExisting', 'Transfer')
              AND q.director_id = a.director_id AND q.tenant_id = a.tenant_id
              AND ar.tenant_id = a.tenant_id AND t.access_generation = @access_generation
              AND NOT EXISTS (SELECT 1 FROM director.archives newer
                              WHERE newer.tenant_id = ar.tenant_id AND newer.generation > ar.generation)
              AND q.status = 'AwaitingHandover'
              AND q.revision = @request_revision
              AND d.status = 'Active'
              AND d.verified_at IS NOT NULL
              AND l.kind = 'Paid'
              AND l.starts_at <= @now
              AND l.ends_at > @now
              AND ar.status = @archive_status
              AND t.status IN ('Archiving', 'Archived', 'Suspended')
              AND NOT EXISTS (
                  SELECT 1 FROM director.assignments other
                  WHERE other.id <> a.id
                    AND (
                        (other.tenant_id = a.tenant_id AND other.status IN ('Active', 'Ending'))
                        OR (other.director_id = a.director_id AND other.status IN ('Active', 'Ending'))
                    )
              )
            FOR UPDATE OF a, q, l, ar, t, es, d
            """, connection, transaction))
        {
            recheck.Parameters.AddWithValue("assignment_id", candidate.AssignmentId);
            recheck.Parameters.AddWithValue("access_generation", candidate.AccessGeneration);
            recheck.Parameters.AddWithValue("director_id", candidate.DirectorId);
            recheck.Parameters.AddWithValue("tenant_id", candidate.TenantId);
            recheck.Parameters.AddWithValue("assignment_version", candidate.AssignmentVersion);
            recheck.Parameters.AddWithValue("request_id", candidate.RequestId);
            recheck.Parameters.AddWithValue("request_revision", candidate.RequestRevision);
            recheck.Parameters.AddWithValue("archive_id", archiveId);
            recheck.Parameters.AddWithValue("archive_status", expectedArchiveStatus);
            recheck.Parameters.AddWithValue("now", now);
            if (await recheck.ExecuteScalarAsync(ct).ConfigureAwait(false) is null)
            {
                await transaction.RollbackAsync(ct).ConfigureAwait(false);
                return false;
            }
        }

        string tenantUpdateSql = bumpAccessGeneration
            ? """
              UPDATE director.archives SET replacement_access_generation = @closed_generation + 1
              WHERE id = @archived_id AND tenant_id = @tenant_id;
              UPDATE registry.tenants
              SET status = 'Active', access_generation = access_generation + 1, updated_at_utc = @now
              WHERE tenant_id = @tenant_id AND status IN ('Archiving', 'Archived', 'Suspended');
              """
            : """
              UPDATE registry.tenants
              SET status = 'Active', updated_at_utc = @now
              WHERE tenant_id = @tenant_id AND status IN ('Archiving', 'Archived', 'Suspended');
              """;

        await using (var activate = new NpgsqlCommand(
            $"""
            UPDATE director.assignments
            SET local_user_id = @local_user_id, status = 'Active', version = version + 1
            WHERE id = @assignment_id AND status = 'Verified';

            UPDATE director.school_requests
            SET status = 'Completed', revision = revision + 1
            WHERE id = @request_id AND status = 'AwaitingHandover';

            {tenantUpdateSql}

            INSERT INTO director.events (id, actor_id, resource_id, kind, occurred_at)
            VALUES (@event_id, @director_id, @assignment_id, @event_kind, @now);
            """, connection, transaction))
        {
            activate.Parameters.AddWithValue("tenant_id", candidate.TenantId);
            if (bumpAccessGeneration)
            {
                activate.Parameters.AddWithValue("archived_id", archiveId);
                activate.Parameters.AddWithValue("closed_generation", candidate.AccessGeneration);
            }
            activate.Parameters.AddWithValue("assignment_id", candidate.AssignmentId);
            activate.Parameters.AddWithValue("request_id", candidate.RequestId);
            activate.Parameters.AddWithValue("director_id", candidate.DirectorId);
            activate.Parameters.AddWithValue("local_user_id", localUserId);
            activate.Parameters.AddWithValue("event_id", Guid.NewGuid());
            activate.Parameters.AddWithValue("event_kind", eventKind);
            activate.Parameters.AddWithValue("now", now);
            await activate.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return true;
    }

    private static async Task<LatestArchiveState?> LoadLatestArchiveAsync(
        NpgsqlDataSource registry, Guid tenantId, CancellationToken ct)
    {
        await using NpgsqlConnection conn = await registry.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            """
            SELECT id, generation, status, revision, claim_id, manifest_ref
            FROM director.archives
            WHERE tenant_id = @tenant_id
            ORDER BY generation DESC
            LIMIT 1
            """, conn);
        cmd.Parameters.AddWithValue("tenant_id", tenantId);
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new LatestArchiveState(
            reader.GetGuid(0),
            reader.GetInt64(1),
            reader.GetString(2),
            reader.GetInt64(3),
            reader.IsDBNull(4) ? null : reader.GetGuid(4),
            reader.IsDBNull(5) ? null : reader.GetString(5));
    }

    private static async Task<bool> ClaimMatchesCandidateAsync(
        NpgsqlDataSource registry,
        LatestArchiveState archive,
        Candidate candidate,
        CancellationToken ct)
    {
        if (archive.ClaimId is not { } claimId)
        {
            return false;
        }

        await using NpgsqlConnection conn = await registry.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            """
            SELECT 1
            FROM director.archive_claims
            WHERE id = @claim_id
              AND archive_id = @archive_id
              AND tenant_id = @tenant_id
              AND director_id = @director_id
              AND assignment_id = @assignment_id
              AND status IN ('Reserved', 'Restoring', 'Restored')
            """, conn);
        cmd.Parameters.AddWithValue("claim_id", claimId);
        cmd.Parameters.AddWithValue("archive_id", archive.Id);
        cmd.Parameters.AddWithValue("tenant_id", candidate.TenantId);
        cmd.Parameters.AddWithValue("director_id", candidate.DirectorId);
        cmd.Parameters.AddWithValue("assignment_id", candidate.AssignmentId);
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is not null;
    }
}
