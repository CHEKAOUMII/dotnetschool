using Npgsql;
using NpgsqlTypes;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>
/// Non-HTTP lifecycle contract for physical trial pool slot preparation,
/// route closure, cleaning, credential rotation, emptiness verification,
/// and routing re-verification before a workspace returns to the pool.
/// </summary>
internal interface ITrialPoolSlotOperator
{
    /// <summary>
    /// Verifies physical emptiness, schema readiness, and routing for a newly
    /// provisioned workspace before it can become <c>Available</c>.
    /// </summary>
    Task<bool> VerifyProvisionedSlotAsync(
        Guid workspaceId,
        string credentialRef,
        string storageRef,
        CancellationToken ct);

    /// <summary>
    /// Closes active routing and sessions for a workspace being reclaimed.
    /// </summary>
    Task CloseSlotAsync(
        Guid workspaceId,
        string storageRef,
        CancellationToken ct);

    /// <summary>
    /// Empties physical database/storage, rotates credentials, verifies emptiness
    /// for <paramref name="nextGeneration"/>, and re-verifies routing. Returns
    /// the rotated credential reference on success, or <see langword="null"/>
    /// if cleanup or verification fails.
    /// </summary>
    Task<string?> CleanRotateAndVerifyAsync(
        Guid workspaceId,
        long currentGeneration,
        long nextGeneration,
        string currentCredentialRef,
        string storageRef,
        CancellationToken ct);
}

internal sealed record TrialPoolCycleResult(
    int ReclaimedCount,
    int CleanedCount,
    int AllocatedWaitingCount);

/// <summary>
/// Stage 12A non-HTTP trial pool lifecycle coordinator (C4). Orchestrates verified
/// slot provisioning, reclamation of finished or assignment-ended slots,
/// cleaning with generation bump + emptiness/route verification, and
/// promotion of <c>WaitingForCapacity</c> directors.
/// </summary>
internal sealed class TrialPoolLifecycleService(
    TrialAllocationService allocationService,
    ITrialPoolSlotOperator slotOperator,
    TimeProvider? timeProvider = null)
{
    private readonly TrialAllocationService _allocationService =
        allocationService ?? throw new ArgumentNullException(nameof(allocationService));
    private readonly ITrialPoolSlotOperator _slotOperator =
        slotOperator ?? throw new ArgumentNullException(nameof(slotOperator));
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    internal async Task<TrialPoolWorkspaceState> ProvisionSlotAsync(
        NpgsqlDataSource dataSource,
        Guid workspaceId,
        string credentialRef,
        string storageRef,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        bool verified = await _slotOperator
            .VerifyProvisionedSlotAsync(workspaceId, credentialRef, storageRef, ct)
            .ConfigureAwait(false);
        if (!verified)
        {
            throw new TrialAllocationConflictException(
                "TRIAL_WORKSPACE_PROVISION_NOT_VERIFIED",
                "The trial slot failed physical emptiness, schema, or routing verification.");
        }

        return await _allocationService
            .ProvisionWorkspaceAsync(dataSource, workspaceId, credentialRef, storageRef, ct)
            .ConfigureAwait(false);
    }

    internal async Task<IReadOnlyList<TrialPoolWorkspaceState>> ReclaimFinishedWorkspacesAsync(
        NpgsqlDataSource dataSource,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        DateTimeOffset now = _timeProvider.GetUtcNow();
        List<ReclaimCandidate> candidates = await LoadReclaimCandidatesAsync(dataSource, now, ct)
            .ConfigureAwait(false);
        var reclaimed = new List<TrialPoolWorkspaceState>(candidates.Count);

        foreach (ReclaimCandidate candidate in candidates)
        {
            await _slotOperator
                .CloseSlotAsync(candidate.WorkspaceId, candidate.StorageRef, ct)
                .ConfigureAwait(false);

            if (candidate.EndTrial)
            {
                await TryEndTrialAsync(dataSource, candidate.DirectorId, candidate.WorkspaceId, ct)
                    .ConfigureAwait(false);
            }

            try
            {
                TrialPoolWorkspaceState state = await TrialAllocationService
                    .ReclaimWorkspaceAsync(dataSource, candidate.WorkspaceId, ct)
                    .ConfigureAwait(false);
                reclaimed.Add(state);
            }
            catch (TrialAllocationConflictException)
            {
                // Concurrent worker already reclaimed or altered state; skip safely.
            }
        }

        return reclaimed;
    }

    internal async Task<IReadOnlyList<TrialPoolWorkspaceState>> CleanReclaimedWorkspacesAsync(
        NpgsqlDataSource dataSource,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        List<CleanCandidate> candidates = await LoadCleanCandidatesAsync(dataSource, ct)
            .ConfigureAwait(false);
        var cleaned = new List<TrialPoolWorkspaceState>(candidates.Count);

        foreach (CleanCandidate candidate in candidates)
        {
            string? nextCredentialRef = await _slotOperator
                .CleanRotateAndVerifyAsync(
                    candidate.WorkspaceId,
                    candidate.Generation,
                    candidate.Generation + 1,
                    candidate.CredentialRef,
                    candidate.StorageRef,
                    ct)
                .ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(nextCredentialRef)
                || string.Equals(nextCredentialRef.Trim(), candidate.CredentialRef, StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                TrialPoolWorkspaceState state = await _allocationService
                    .MarkWorkspaceCleanedAsync(dataSource, candidate.WorkspaceId, nextCredentialRef, ct)
                    .ConfigureAwait(false);
                cleaned.Add(state);
            }
            catch (TrialAllocationException)
            {
                // Leave ReclaimPending so the next lifecycle cycle retries verification/cleaning.
            }
        }

        return cleaned;
    }

    internal async Task<IReadOnlyList<TrialWorkspaceState>> AllocateWaitingTrialsAsync(
        NpgsqlDataSource dataSource,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        List<(Guid DirectorId, Guid TenantId)> waiting = await LoadWaitingTrialsAsync(dataSource, ct)
            .ConfigureAwait(false);
        var promoted = new List<TrialWorkspaceState>();

        foreach ((Guid directorId, Guid tenantId) in waiting)
        {
            try
            {
                TrialWorkspaceState state = await _allocationService
                    .AllocateAsync(dataSource, directorId, tenantId, priorBenefitSuspected: false, ct)
                    .ConfigureAwait(false);
                if (state.WorkspaceId is not null
                    && !string.Equals(state.Status, TrialStatuses.WaitingForCapacity, StringComparison.Ordinal))
                {
                    promoted.Add(state);
                }
            }
            catch (TrialAllocationException)
            {
                // Skip invalid or already-transitioned rows so remaining waiting directors proceed.
            }
        }

        return promoted;
    }

    internal async Task<TrialPoolCycleResult> RunPoolCycleAsync(
        NpgsqlDataSource dataSource,
        CancellationToken ct)
    {
        IReadOnlyList<TrialPoolWorkspaceState> reclaimed =
            await ReclaimFinishedWorkspacesAsync(dataSource, ct).ConfigureAwait(false);
        IReadOnlyList<TrialPoolWorkspaceState> cleaned =
            await CleanReclaimedWorkspacesAsync(dataSource, ct).ConfigureAwait(false);
        IReadOnlyList<TrialWorkspaceState> allocated =
            await AllocateWaitingTrialsAsync(dataSource, ct).ConfigureAwait(false);
        return new TrialPoolCycleResult(reclaimed.Count, cleaned.Count, allocated.Count);
    }

    private static async Task<List<ReclaimCandidate>> LoadReclaimCandidatesAsync(
        NpgsqlDataSource dataSource,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await using NpgsqlConnection connection = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT w.workspace_id, w.storage_ref, w.director_id,
                   CASE
                       WHEN t.director_id IS NULL THEN false
                       WHEN t.status IN (@converted_status, @ended_status) THEN false
                       ELSE true
                   END AS end_trial
            FROM director.trial_workspaces w
            LEFT JOIN director.trials t
              ON t.workspace_id = w.workspace_id
            WHERE w.status = @allocated_status
              AND (
                  t.director_id IS NULL
                  OR t.status IN (@converted_status, @ended_status)
                  OR (
                      t.status IN (@ready_status, @trial_active_status, @trial_expired_status)
                      AND NOT EXISTS (
                          SELECT 1
                          FROM director.assignments a
                          WHERE a.director_id = w.director_id
                            AND a.tenant_id = w.tenant_id
                            AND a.status IN ('Verified', 'Active', 'Ending')
                            AND (a.starts_at IS NULL OR a.starts_at <= @now)
                            AND (a.ends_at IS NULL OR a.ends_at > @now)
                      )
                  )
              )
            ORDER BY w.allocated_at NULLS FIRST, w.workspace_id
            """;
        command.Parameters.Add(new NpgsqlParameter("allocated_status", NpgsqlDbType.Text) { Value = TrialWorkspaceStatuses.Allocated });
        command.Parameters.Add(new NpgsqlParameter("converted_status", NpgsqlDbType.Text) { Value = TrialStatuses.Converted });
        command.Parameters.Add(new NpgsqlParameter("ended_status", NpgsqlDbType.Text) { Value = TrialStatuses.Ended });
        command.Parameters.Add(new NpgsqlParameter("ready_status", NpgsqlDbType.Text) { Value = TrialStatuses.Ready });
        command.Parameters.Add(new NpgsqlParameter("trial_active_status", NpgsqlDbType.Text) { Value = TrialStatuses.TrialActive });
        command.Parameters.Add(new NpgsqlParameter("trial_expired_status", NpgsqlDbType.Text) { Value = TrialStatuses.TrialExpired });
        command.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = now });

        var candidates = new List<ReclaimCandidate>();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            candidates.Add(new ReclaimCandidate(
                reader.GetFieldValue<Guid>(0),
                reader.GetFieldValue<string>(1),
                reader.IsDBNull(2) ? null : reader.GetFieldValue<Guid>(2),
                reader.GetFieldValue<bool>(3)));
        }

        return candidates;
    }

    private static async Task TryEndTrialAsync(
        NpgsqlDataSource dataSource,
        Guid? directorId,
        Guid workspaceId,
        CancellationToken ct)
    {
        if (directorId is null)
        {
            return;
        }

        await using NpgsqlConnection connection = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = """
            UPDATE director.trials
            SET status = @ended_status,
                revision = revision + 1
            WHERE director_id = @director_id
              AND workspace_id = @workspace_id
              AND status IN (@ready_status, @trial_active_status, @trial_expired_status)
            """;
        command.Parameters.Add(new NpgsqlParameter("ended_status", NpgsqlDbType.Text) { Value = TrialStatuses.Ended });
        command.Parameters.Add(new NpgsqlParameter("director_id", NpgsqlDbType.Uuid) { Value = directorId.Value });
        command.Parameters.Add(new NpgsqlParameter("workspace_id", NpgsqlDbType.Uuid) { Value = workspaceId });
        command.Parameters.Add(new NpgsqlParameter("ready_status", NpgsqlDbType.Text) { Value = TrialStatuses.Ready });
        command.Parameters.Add(new NpgsqlParameter("trial_active_status", NpgsqlDbType.Text) { Value = TrialStatuses.TrialActive });
        command.Parameters.Add(new NpgsqlParameter("trial_expired_status", NpgsqlDbType.Text) { Value = TrialStatuses.TrialExpired });
        _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<List<CleanCandidate>> LoadCleanCandidatesAsync(
        NpgsqlDataSource dataSource,
        CancellationToken ct)
    {
        await using NpgsqlConnection connection = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT workspace_id, generation, credential_ref, storage_ref
            FROM director.trial_workspaces
            WHERE status = @reclaim_pending_status
            ORDER BY revision, workspace_id
            """;
        command.Parameters.Add(new NpgsqlParameter("reclaim_pending_status", NpgsqlDbType.Text)
        {
            Value = TrialWorkspaceStatuses.ReclaimPending,
        });

        var candidates = new List<CleanCandidate>();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            candidates.Add(new CleanCandidate(
                reader.GetFieldValue<Guid>(0),
                reader.GetFieldValue<long>(1),
                reader.GetFieldValue<string>(2),
                reader.GetFieldValue<string>(3)));
        }

        return candidates;
    }

    private static async Task<List<(Guid DirectorId, Guid TenantId)>> LoadWaitingTrialsAsync(
        NpgsqlDataSource dataSource,
        CancellationToken ct)
    {
        await using NpgsqlConnection connection = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT director_id, tenant_id
            FROM director.trials
            WHERE status = @waiting_status
            ORDER BY revision, director_id
            """;
        command.Parameters.Add(new NpgsqlParameter("waiting_status", NpgsqlDbType.Text)
        {
            Value = TrialStatuses.WaitingForCapacity,
        });

        var waiting = new List<(Guid, Guid)>();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            waiting.Add((reader.GetFieldValue<Guid>(0), reader.GetFieldValue<Guid>(1)));
        }

        return waiting;
    }

    private sealed record ReclaimCandidate(
        Guid WorkspaceId,
        string StorageRef,
        Guid? DirectorId,
        bool EndTrial);

    private sealed record CleanCandidate(
        Guid WorkspaceId,
        long Generation,
        string CredentialRef,
        string StorageRef);
}
