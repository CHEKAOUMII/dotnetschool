// Owner merge-approval persistence, on the Owner connection only. The
// queue lists Active assignments whose director owns an allocated trial
// workspace in TrialActive/TrialExpired state for the same school; the
// item status flips to Approved once a live destination approval exists.
// A decision revalidates every eligibility fact inside one transaction
// (row locks on the assignment, trial, licence, pool workspace and
// archives; the account, entitlement mode and existing-approval reads are
// serialized by the assignment lock and the per-tenant advisory lock), then
// consumes the owner proof bound to resource
// "merge-approvals" / assignment id / assignment version / action / exact
// payload, then inserts the trial_destination_approvals row and its audit
// event together. The approval's operation id is the trial workspace GUID
// itself, which constrains the approval to that matching workspace (the
// row's own id stays a fresh random GUID).
using Npgsql;
using NpgsqlTypes;
using Pencil2.Server.Tenancy.Routing;

namespace Pencil2.Server.DirectorLicensing;

internal enum DirectorMergeApprovalDecisionOutcome
{
    Updated,
    NotFound,
    Conflict,
    ProofFailed,
}

internal sealed record DirectorMergeApprovalDecisionResult(
    DirectorMergeApprovalDecisionOutcome Outcome,
    DirectorMergeApprovalItemResponse? Item,
    string? Error,
    bool AlreadyApplied = false);

internal sealed class DirectorMergeApprovalService
{
    /// <summary>Plural resource segment the owner challenge is bound to.</summary>
    internal const string ResourceSegment = "merge-approvals";

    // A cleaned pool slot can later be assigned to a different school. Bind the unique
    // approval to both identities, so old evidence cannot authorize or block the new use.
    internal static Guid OperationId(Guid assignment, Guid workspace)
    {
        Span<byte> input = stackalloc byte[32];
        assignment.TryWriteBytes(input);
        workspace.TryWriteBytes(input[16..]);
        return new Guid(System.Security.Cryptography.SHA256.HashData(input).AsSpan(0, 16));
    }

    private const string ApprovalCreatedEvent = "TrialDestinationApprovalApproved";
    private const string ApprovalRevokedEvent = "TrialDestinationApprovalRevoked";

    private const string ItemColumns = """
        a.id, acct.full_name, p.school_name, p.school_code,
        CASE WHEN EXISTS (
            SELECT 1 FROM director.trial_destination_approvals ap
            WHERE ap.tenant_id = a.tenant_id AND ap.assignment_id = a.id
              AND ap.status = @approved_status)
            THEN @approved_text ELSE @pending_text END,
        a.version, t.workspace_id, t.revision, a.tenant_id, t.starts_at
        """;

    private const string ItemFromSql = """
        FROM director.assignments a
        JOIN director.accounts acct ON acct.id = a.director_id
        JOIN director.trials t
          ON t.director_id = a.director_id AND t.tenant_id = a.tenant_id
        JOIN director.trial_workspaces w
          ON w.workspace_id = t.workspace_id
          AND w.director_id = a.director_id AND w.tenant_id = a.tenant_id
        LEFT JOIN director.school_profiles p ON p.tenant_id = a.tenant_id
        WHERE a.status = @active_assignment_status
          AND (a.starts_at IS NULL OR a.starts_at <= @now)
          AND (a.ends_at IS NULL OR a.ends_at > @now)
          AND t.workspace_id IS NOT NULL
          AND t.status = ANY (@approvable_trial_statuses)
          AND t.starts_at IS NOT NULL
          AND w.status = @allocated_workspace_status
        """;

    private readonly DirectorDatabase _database;
    private readonly IOwnerSessions _ownerSessions;
    private readonly TimeProvider _timeProvider;
    private readonly ISchoolSessionDestinationResolver? _destinationResolver;

    public DirectorMergeApprovalService(
        DirectorDatabase database,
        IOwnerSessions ownerSessions,
        TimeProvider timeProvider,
        ISchoolSessionDestinationResolver? destinationResolver = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(ownerSessions);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _database = database;
        _ownerSessions = ownerSessions;
        _timeProvider = timeProvider;
        _destinationResolver = destinationResolver;
    }

    internal async Task<IReadOnlyList<DirectorMergeApprovalItemResponse>> ListForOwnerAsync(CancellationToken ct)
    {
        await using NpgsqlConnection connection = await _database.Owner
            .OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand command = CreateCommand(
            connection, null, $"SELECT {ItemColumns} {ItemFromSql} ORDER BY t.starts_at DESC, a.id DESC");
        AddItemParameters(command, _timeProvider.GetUtcNow().ToUniversalTime());
        var items = new List<DirectorMergeApprovalItemResponse>();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            items.Add(ReadItem(reader));
        }

        return items;
    }

    internal async Task<DirectorMergeApprovalItemResponse?> GetForOwnerAsync(Guid assignmentId, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await _database.Owner
            .OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand command = CreateCommand(
            connection, null, $"SELECT {ItemColumns} {ItemFromSql} AND a.id = @assignment_id");
        AddItemParameters(command, _timeProvider.GetUtcNow().ToUniversalTime());
        AddGuid(command, "assignment_id", assignmentId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadItem(reader) : null;
    }

    /// <summary>
    /// Revokes any live <c>Approved</c> destination approvals for
    /// <paramref name="tenantId"/> whose assignment has ended or passed cutoff,
    /// freeing the tenant for a successor's approval. Runs on the Identity data
    /// source which holds <c>UPDATE</c> on <c>trial_destination_approvals</c>.
    /// </summary>
    internal async Task<int> RevokeExpiredApprovalsAsync(Guid tenantId, CancellationToken ct)
    {
        if (tenantId == Guid.Empty)
        {
            return 0;
        }

        DateTimeOffset now = _timeProvider.GetUtcNow().ToUniversalTime();
        await using NpgsqlConnection connection = await _database.Identity
            .OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection
            .BeginTransactionAsync(ct).ConfigureAwait(false);
        var revokedIds = new List<Guid>();
        await using (NpgsqlCommand command = CreateCommand(connection, transaction, """
            UPDATE director.trial_destination_approvals ap
            SET status = @revoked_status, revoked_at = @now, revision = ap.revision + 1
            FROM director.assignments a
            WHERE ap.tenant_id = @tenant_id
              AND ap.status = @approved_status
              AND a.id = ap.assignment_id
              AND (a.status IN ('Ended', 'Ending') OR (a.ends_at IS NOT NULL AND a.ends_at <= @now))
            RETURNING ap.id
            """))
        {
            AddText(command, "revoked_status", TrialMergeApprovalStatuses.Revoked);
            AddTimestamp(command, "now", now);
            AddGuid(command, "tenant_id", tenantId);
            AddText(command, "approved_status", TrialMergeApprovalStatuses.Approved);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                revokedIds.Add(reader.GetGuid(0));
            }
        }

        foreach (Guid approvalId in revokedIds)
        {
            await InsertEventAsync(
                connection, transaction, tenantId, approvalId, ApprovalRevokedEvent, now, ct)
                .ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return revokedIds.Count;
    }

    /// <summary>
    /// Applies the owner's Approve decision for one assignment. Everything
    /// is rechecked under lock before the proof is consumed, so a conflict
    /// never burns a proof; a byte-identical retry by the same owner (same
    /// assignment, same workspace operation id) returns the stored approval
    /// without consuming a second proof or inserting a second row.
    /// </summary>
    internal async Task<DirectorMergeApprovalDecisionResult> DecideAsync(
        Guid ownerId,
        string ownerSessionToken,
        Guid assignmentId,
        long revision,
        Guid challengeId,
        string proof,
        string action,
        string payload,
        DirectorMergeApprovalDecisionPayload parsed,
        CancellationToken ct)
    {
        if (ownerId == Guid.Empty)
        {
            throw new ArgumentException("A verified owner identity is required.", nameof(ownerId));
        }

        ArgumentException.ThrowIfNullOrEmpty(ownerSessionToken);
        ArgumentException.ThrowIfNullOrEmpty(proof);
        ArgumentException.ThrowIfNullOrEmpty(action);
        ArgumentException.ThrowIfNullOrEmpty(payload);
        ArgumentNullException.ThrowIfNull(parsed);

        DateTimeOffset now = _timeProvider.GetUtcNow().ToUniversalTime();

        for (int attempt = 0; attempt < 2; attempt++)
        {
            await using NpgsqlConnection connection = await _database.Owner
                .OpenConnectionAsync(ct).ConfigureAwait(false);
            await using NpgsqlTransaction transaction = await connection
                .BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct).ConfigureAwait(false);
            try
            {
                // Read-only account, approval and entitlement facts use the serializable
                // snapshot. FOR UPDATE on those tables would require excess privileges.
                AssignmentRow? assignment = await LockAssignmentAsync(
                    connection, transaction, assignmentId, ct).ConfigureAwait(false);
                if (assignment is null)
                {
                    return NotFound();
                }

                await LockTenantAdvisoryAsync(connection, transaction, assignment.TenantId, ct)
                    .ConfigureAwait(false);

                TrialRowData? trial = await LockTrialAsync(
                    connection, transaction, assignment.DirectorId, ct).ConfigureAwait(false);
                if (trial is null
                    || trial.TenantId != assignment.TenantId
                    || trial.WorkspaceId is null)
                {
                    return NotFound();
                }

                AccountRow? account = await ReadAccountAsync(
                    connection, transaction, assignment.DirectorId, ct).ConfigureAwait(false);
                (string? schoolName, string? schoolCode) = await LoadSchoolProfileAsync(
                    connection, transaction, assignment.TenantId, ct).ConfigureAwait(false);

                if (assignment.Version != revision)
                {
                    return Conflict(DirectorMergeApprovalCodes.StaleRevisionOrState);
                }

                List<ExistingApprovalRow> existingApprovals = await ReadExistingApprovalsAsync(
                    connection, transaction, assignment.TenantId, now, ct).ConfigureAwait(false);
                if (attempt == 0 && existingApprovals.Any(approval => approval.IsExpired))
                {
                    await transaction.RollbackAsync(ct).ConfigureAwait(false);
                    await connection.CloseAsync().ConfigureAwait(false);
                    await RevokeExpiredApprovalsAsync(assignment.TenantId, ct).ConfigureAwait(false);
                    continue;
                }

                if (trial.StartsAt is not null && trial.Revision == parsed.TrialRevision &&
                    trial.WorkspaceId == parsed.WorkspaceId && existingApprovals.Any(approval =>
                        approval.AssignmentId == assignmentId
                        && approval.ApprovalOperationId == OperationId(assignmentId, parsed.WorkspaceId)
                        && approval.ApprovedBy == ownerId))
                {
                    // Byte-identical retry of the approval that already landed
                    // for this owner, assignment and workspace: return it
                    // without consuming a second proof or writing a second row.
                    return new DirectorMergeApprovalDecisionResult(
                        DirectorMergeApprovalDecisionOutcome.Updated,
                        BuildItem(assignment, account?.FullName, schoolName, schoolCode,
                            DirectorMergeApprovalStatuses.Approved, trial),
                        null,
                        AlreadyApplied: true);
                }

                if (!AssignmentIsActiveNow(assignment, now))
                {
                    return Conflict(DirectorMergeApprovalCodes.AssignmentNotValid);
                }

                if (trial.Status is not (TrialStatuses.TrialActive or TrialStatuses.TrialExpired or TrialStatuses.ConversionPending)
                    || trial.StartsAt is null)
                {
                    return Conflict(DirectorMergeApprovalCodes.TrialNotApprovable);
                }

                Guid workspaceId = trial.WorkspaceId.Value;
                if (parsed.WorkspaceId != workspaceId)
                {
                    return Conflict(DirectorMergeApprovalCodes.WorkspaceMismatch);
                }

                if (parsed.TrialRevision != trial.Revision)
                {
                    return Conflict(DirectorMergeApprovalCodes.TrialRevisionMismatch);
                }

                PoolRow? pool = await LockPoolWorkspaceAsync(
                    connection, transaction, workspaceId, ct).ConfigureAwait(false);
                if (pool is null
                    || pool.Status != TrialWorkspaceStatuses.Allocated
                    || pool.DirectorId != assignment.DirectorId
                    || pool.TenantId != assignment.TenantId)
                {
                    return Conflict(DirectorMergeApprovalCodes.WorkspaceMismatch);
                }

                if (account is null
                    || account.VerifiedAt is null
                    || account.Status != DirectorAssignmentStatuses.Active)
                {
                    return Conflict(DirectorMergeApprovalCodes.AccountNotVerified);
                }

                LicenseRowData? license = await LockLicenseAsync(
                    connection, transaction, assignment.DirectorId, ct).ConfigureAwait(false);
                if (license is null
                    || license.Kind != DirectorLicenseKinds.Paid
                    || now < license.StartsAtUtc
                    || now >= license.EndsAtUtc)
                {
                    return Conflict(DirectorMergeApprovalCodes.LicenseNotValid);
                }

                string? mode = await ReadEntitlementModeAsync(
                    connection, transaction, assignment.TenantId, ct).ConfigureAwait(false);
                if (mode != DirectorEntitlementModes.Personal)
                {
                    return Conflict(DirectorMergeApprovalCodes.EntitlementModeNotPersonal);
                }

                List<ArchiveRowData> archives = await LockArchivesAsync(
                    connection, transaction, assignment.TenantId, ct).ConfigureAwait(false);
                long? currentAccessGeneration = null;
                if (archives.Count > 0
                    && !archives.Any(archive => IsOpenArchive(archive.Status))
                    && archives[0].Status is DirectorArchiveStatuses.OperationallyDeleted
                        or DirectorArchiveStatuses.BackupExpiryVerified)
                {
                    currentAccessGeneration = await ResolveActiveAccessGenerationAsync(assignment.TenantId, ct)
                        .ConfigureAwait(false);
                }

                if (!TryResolveDestination(archives, currentAccessGeneration,
                        out string destinationKind, out Guid? archiveId,
                        out long? archiveGeneration, out long? archiveRevision))
                {
                    return Conflict(DirectorMergeApprovalCodes.ArchiveNotRestored);
                }

                if (existingApprovals.Count > 0)
                {
                    return Conflict(DirectorMergeApprovalCodes.DuplicateActiveApproval);
                }

                bool consumed = await _ownerSessions.ConsumeAsync(
                    connection, transaction, ownerId, ownerSessionToken, challengeId, proof,
                    ResourceSegment, assignmentId, revision, action, payload, ct).ConfigureAwait(false);
                if (!consumed)
                {
                    return new DirectorMergeApprovalDecisionResult(
                        DirectorMergeApprovalDecisionOutcome.ProofFailed, null,
                        DirectorMergeApprovalCodes.ProofFailed);
                }

                Guid approvalId = Guid.NewGuid();
                await InsertApprovalAsync(
                    connection, transaction, approvalId, assignment, workspaceId,
                    destinationKind, archiveId, archiveGeneration, archiveRevision, ownerId, now, ct)
                    .ConfigureAwait(false);
                await InsertEventAsync(
                    connection, transaction, ownerId, assignmentId, ApprovalCreatedEvent, now, ct)
                    .ConfigureAwait(false);
                await transaction.CommitAsync(ct).ConfigureAwait(false);

                return new DirectorMergeApprovalDecisionResult(
                    DirectorMergeApprovalDecisionOutcome.Updated,
                    BuildItem(assignment, account.FullName, schoolName, schoolCode,
                        DirectorMergeApprovalStatuses.Approved, trial),
                    null);
            }
            catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected)
            {
                return Conflict(DirectorMergeApprovalCodes.StaleRevisionOrState);
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                // The one-live-approval-per-tenant index (or the workspace
                // operation id) is the last line against a concurrent approval.
                return Conflict(DirectorMergeApprovalCodes.DuplicateActiveApproval);
            }
        }

        return Conflict(DirectorMergeApprovalCodes.DuplicateActiveApproval);
    }

    /// <summary>
    /// Destination rule: with no archive for the school the destination is
    /// a new generation; with any archive, no archive may be open, and either
    /// the latest generation is Restored or it is OperationallyDeleted /
    /// BackupExpiryVerified with a proven active newer generation
    /// (<paramref name="currentAccessGeneration"/> strictly greater than the
    /// latest deleted archive generation).
    /// </summary>
    internal static bool TryResolveDestination(
        IReadOnlyList<ArchiveRowData> archivesByGenerationDesc,
        out string destinationKind,
        out Guid? archiveId,
        out long? archiveGeneration,
        out long? archiveRevision) =>
        TryResolveDestination(
            archivesByGenerationDesc,
            currentAccessGeneration: null,
            out destinationKind,
            out archiveId,
            out archiveGeneration,
            out archiveRevision);

    internal static bool TryResolveDestination(
        IReadOnlyList<ArchiveRowData> archivesByGenerationDesc,
        long? currentAccessGeneration,
        out string destinationKind,
        out Guid? archiveId,
        out long? archiveGeneration,
        out long? archiveRevision)
    {
        destinationKind = TrialMergeDestinationKinds.NewGeneration;
        archiveId = null;
        archiveGeneration = null;
        archiveRevision = null;
        if (archivesByGenerationDesc.Count == 0)
        {
            return true;
        }

        if (archivesByGenerationDesc.Any(archive => IsOpenArchive(archive.Status)))
        {
            return false;
        }

        ArchiveRowData latest = archivesByGenerationDesc[0];
        if (latest.Status == DirectorArchiveStatuses.Restored)
        {

            destinationKind = TrialMergeDestinationKinds.RestoredArchive;
            archiveId = latest.Id;
            archiveGeneration = latest.Generation;
            archiveRevision = latest.Revision;
            return true;
        }

        if (latest.Status is DirectorArchiveStatuses.OperationallyDeleted
            or DirectorArchiveStatuses.BackupExpiryVerified)
        {
            return latest.ReplacementAccessGeneration is > 0
                && currentAccessGeneration >= latest.ReplacementAccessGeneration;
        }

        return false;
    }

    private async Task<long?> ResolveActiveAccessGenerationAsync(Guid tenantId, CancellationToken ct)
    {
        if (_destinationResolver is null)
        {
            return null;
        }

        try
        {
            var destination = await _destinationResolver.ResolveAsync(tenantId, ct)
                .ConfigureAwait(false);
            try
            {
                if (destination.TenantId != tenantId
                    || !string.Equals(destination.TenantKind, "Production", StringComparison.Ordinal))
                {
                    return null;
                }

                return destination.AccessGeneration;
            }
            finally
            {
                if (!destination.IsSharedSource)
                {
                    await destination.DataSource.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) when (ex is TenantNotFoundException
            or TenantNotActiveException
            or TenantDestinationVerificationException
            or TenantCredentialResolutionException
            or TenantRegistryUnavailableException)
        {
            return null;
        }
    }

    private static bool IsOpenArchive(string status) =>
        status is not (DirectorArchiveStatuses.Restored
            or DirectorArchiveStatuses.OperationallyDeleted
            or DirectorArchiveStatuses.BackupExpiryVerified);

    private static bool AssignmentIsActiveNow(AssignmentRow assignment, DateTimeOffset now) =>
        assignment.Status == DirectorAssignmentStatuses.Active
        && (assignment.StartsAtUtc is null || now >= assignment.StartsAtUtc.Value)
        && (assignment.EndsAtUtc is null || now < assignment.EndsAtUtc.Value);

    private static DirectorMergeApprovalDecisionResult NotFound() =>
        new(DirectorMergeApprovalDecisionOutcome.NotFound, null, null);

    private static DirectorMergeApprovalDecisionResult Conflict(string code) =>
        new(DirectorMergeApprovalDecisionOutcome.Conflict, null, code);

    private static DirectorMergeApprovalItemResponse BuildItem(
        AssignmentRow assignment, string? fullName, string? schoolName, string? schoolCode,
        string status, TrialRowData trial) =>
        new(
            assignment.Id,
            fullName ?? string.Empty,
            schoolName,
            schoolCode,
            status,
            assignment.Version,
            trial.WorkspaceId!.Value,
            trial.Revision,
            assignment.TenantId,
            trial.StartsAt!.Value);

    private static async Task<AssignmentRow?> LockAssignmentAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid assignmentId, CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT id, director_id, tenant_id, status, version, starts_at, ends_at
            FROM director.assignments
            WHERE id = @assignment_id
            FOR UPDATE
            """);
        AddGuid(command, "assignment_id", assignmentId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new AssignmentRow(
            reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3),
            reader.GetInt64(4), GetNullableTimestamp(reader, 5), GetNullableTimestamp(reader, 6));
    }

    private static async Task LockTenantAdvisoryAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tenantId, CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT pg_advisory_xact_lock(hashtextextended(@lock_key, 0))
            """);
        AddText(command, "lock_key", FormattableString.Invariant($"merge-approval-tenant:{tenantId:D}"));
        _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<TrialRowData?> LockTrialAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid directorId, CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT director_id, tenant_id, workspace_id, status, starts_at, revision
            FROM director.trials
            WHERE director_id = @director_id
            FOR UPDATE
            """);
        AddGuid(command, "director_id", directorId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new TrialRowData(
            reader.GetGuid(0), reader.GetGuid(1),
            reader.IsDBNull(2) ? null : reader.GetGuid(2),
            reader.GetString(3), GetNullableTimestamp(reader, 4), reader.GetInt64(5));
    }

    private static async Task<AccountRow?> ReadAccountAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid directorId, CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT full_name, status, verified_at
            FROM director.accounts
            WHERE id = @director_id
            """);
        AddGuid(command, "director_id", directorId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new AccountRow(
            reader.GetString(0), reader.GetString(1), GetNullableTimestamp(reader, 2));
    }

    private static async Task<(string? SchoolName, string? SchoolCode)> LoadSchoolProfileAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tenantId, CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT school_name, school_code
            FROM director.school_profiles
            WHERE tenant_id = @tenant_id
            """);
        AddGuid(command, "tenant_id", tenantId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return (null, null);
        }

        return (reader.GetString(0), reader.GetString(1));
    }

    private static async Task<List<ExistingApprovalRow>> ReadExistingApprovalsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid tenantId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT ap.id, ap.assignment_id, ap.approval_operation_id, ap.approved_by, ap.destination_kind,
                   (a.id IS NULL OR a.status IN ('Ended', 'Ending') OR (a.ends_at IS NOT NULL AND a.ends_at <= @now))
            FROM director.trial_destination_approvals ap
            LEFT JOIN director.assignments a ON a.id = ap.assignment_id
            WHERE ap.tenant_id = @tenant_id AND ap.status = @approved_status
            ORDER BY ap.created_at, ap.id
            """);
        AddGuid(command, "tenant_id", tenantId);
        AddText(command, "approved_status", TrialMergeApprovalStatuses.Approved);
        AddTimestamp(command, "now", now);
        var approvals = new List<ExistingApprovalRow>();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            approvals.Add(new ExistingApprovalRow(
                reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2),
                reader.GetGuid(3), reader.GetString(4), reader.GetBoolean(5)));
        }

        return approvals;
    }

    private static async Task<LicenseRowData?> LockLicenseAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid directorId, CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT kind, starts_at, ends_at
            FROM director.licenses
            WHERE director_id = @director_id
            FOR UPDATE
            """);
        AddGuid(command, "director_id", directorId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new LicenseRowData(
            reader.GetString(0),
            reader.GetFieldValue<DateTimeOffset>(1).ToUniversalTime(),
            reader.GetFieldValue<DateTimeOffset>(2).ToUniversalTime());
    }

    private static async Task<string?> ReadEntitlementModeAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tenantId, CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT mode
            FROM director.entitlement_sources
            WHERE tenant_id = @tenant_id
            """);
        AddGuid(command, "tenant_id", tenantId);
        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return scalar as string;
    }

    private static async Task<PoolRow?> LockPoolWorkspaceAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid workspaceId, CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT workspace_id, status, director_id, tenant_id
            FROM director.trial_workspaces
            WHERE workspace_id = @workspace_id
            FOR UPDATE
            """);
        AddGuid(command, "workspace_id", workspaceId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new PoolRow(
            reader.GetGuid(0), reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetGuid(2),
            reader.IsDBNull(3) ? null : reader.GetGuid(3));
    }

    private static async Task<List<ArchiveRowData>> LockArchivesAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tenantId, CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT id, generation, status, revision, (to_jsonb(ar)->>'replacement_access_generation')::bigint
            FROM director.archives ar
            WHERE tenant_id = @tenant_id
            ORDER BY generation DESC
            FOR UPDATE
            """);
        AddGuid(command, "tenant_id", tenantId);
        var archives = new List<ArchiveRowData>();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            archives.Add(new ArchiveRowData(
                reader.GetGuid(0), reader.GetInt64(1), reader.GetString(2), reader.GetInt64(3),
                reader.IsDBNull(4) ? null : reader.GetInt64(4)));
        }

        return archives;
    }

    private static async Task InsertApprovalAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid approvalId,
        AssignmentRow assignment,
        Guid workspaceId,
        string destinationKind,
        Guid? archiveId,
        long? archiveGeneration,
        long? archiveRevision,
        Guid ownerId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            INSERT INTO director.trial_destination_approvals
                (id, tenant_id, assignment_id, archive_id, archive_generation, archive_revision,
                 destination_kind, destination_version, allowed_scopes, status, revision,
                 approved_by, approval_operation_id, created_at, revoked_at, consumed_operation_id)
            VALUES
                (@id, @tenant_id, @assignment_id, @archive_id, @archive_generation, @archive_revision,
                 @destination_kind, 0, ARRAY['SchoolWork']::text[], @approved_status, 1,
                 @approved_by, @approval_operation_id, @created_at, NULL, NULL)
            """);
        AddGuid(command, "id", approvalId);
        AddGuid(command, "tenant_id", assignment.TenantId);
        AddGuid(command, "assignment_id", assignment.Id);
        AddNullableGuid(command, "archive_id", archiveId);
        AddNullableLong(command, "archive_generation", archiveGeneration);
        AddNullableLong(command, "archive_revision", archiveRevision);
        AddText(command, "destination_kind", destinationKind);
        AddText(command, "approved_status", TrialMergeApprovalStatuses.Approved);
        AddGuid(command, "approved_by", ownerId);
        AddGuid(command, "approval_operation_id", OperationId(assignment.Id, workspaceId));
        AddTimestamp(command, "created_at", now);
        _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task InsertEventAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid actorId,
        Guid assignmentId,
        string kind,
        DateTimeOffset occurredAtUtc,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            INSERT INTO director.events (id, actor_id, resource_id, kind, occurred_at)
            VALUES (@id, @actor_id, @resource_id, @kind, @occurred_at)
            """);
        AddGuid(command, "id", Guid.NewGuid());
        AddGuid(command, "actor_id", actorId);
        AddGuid(command, "resource_id", assignmentId);
        AddText(command, "kind", kind);
        AddTimestamp(command, "occurred_at", occurredAtUtc);
        _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static void AddItemParameters(NpgsqlCommand command, DateTimeOffset now)
    {
        AddText(command, "approved_status", TrialMergeApprovalStatuses.Approved);
        AddText(command, "approved_text", DirectorMergeApprovalStatuses.Approved);
        AddText(command, "pending_text", DirectorMergeApprovalStatuses.Pending);
        AddText(command, "active_assignment_status", DirectorAssignmentStatuses.Active);
        AddText(command, "allocated_workspace_status", TrialWorkspaceStatuses.Allocated);
        AddTimestamp(command, "now", now);
        command.Parameters.Add(
            new NpgsqlParameter("approvable_trial_statuses", NpgsqlDbType.Array | NpgsqlDbType.Text)
            {
                Value = new[]
                {
                    TrialStatuses.TrialActive,
                    TrialStatuses.TrialExpired,
                    TrialStatuses.ConversionPending,
                },
            });
    }

    private static DirectorMergeApprovalItemResponse ReadItem(NpgsqlDataReader reader) => new(
        reader.GetGuid(0),
        reader.GetString(1),
        GetNullableString(reader, 2),
        GetNullableString(reader, 3),
        reader.GetString(4),
        reader.GetInt64(5),
        reader.GetGuid(6),
        reader.GetInt64(7),
        reader.GetGuid(8),
        reader.GetFieldValue<DateTimeOffset>(9).ToUniversalTime());

    private static DateTimeOffset? GetNullableTimestamp(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<DateTimeOffset>(ordinal).ToUniversalTime();

    private static string? GetNullableString(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private static NpgsqlCommand CreateCommand(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql)
    {
        NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        if (transaction is not null)
        {
            command.Transaction = transaction;
        }

        return command;
    }

    private static void AddGuid(NpgsqlCommand command, string name, Guid value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Uuid) { Value = value });

    private static void AddNullableGuid(NpgsqlCommand command, string name, Guid? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Uuid)
        {
            Value = (object?)value ?? DBNull.Value,
        });

    private static void AddText(NpgsqlCommand command, string name, string value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Text) { Value = value });

    private static void AddNullableLong(NpgsqlCommand command, string name, long? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Bigint)
        {
            Value = (object?)value ?? DBNull.Value,
        });

    private static void AddTimestamp(NpgsqlCommand command, string name, DateTimeOffset value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz) { Value = value });

    internal sealed record AssignmentRow(
        Guid Id,
        Guid DirectorId,
        Guid TenantId,
        string Status,
        long Version,
        DateTimeOffset? StartsAtUtc,
        DateTimeOffset? EndsAtUtc);

    internal sealed record TrialRowData(
        Guid DirectorId,
        Guid TenantId,
        Guid? WorkspaceId,
        string Status,
        DateTimeOffset? StartsAt,
        long Revision);

    internal sealed record AccountRow(string FullName, string Status, DateTimeOffset? VerifiedAt);

    internal sealed record LicenseRowData(string Kind, DateTimeOffset StartsAtUtc, DateTimeOffset EndsAtUtc);

    internal sealed record PoolRow(Guid WorkspaceId, string Status, Guid? DirectorId, Guid? TenantId);

    internal sealed record ArchiveRowData(Guid Id, long Generation, string Status, long Revision,
        long? ReplacementAccessGeneration = null);

    private sealed record ExistingApprovalRow(
        Guid Id,
        Guid AssignmentId,
        Guid ApprovalOperationId,
        Guid ApprovedBy,
        string DestinationKind,
        bool IsExpired);
}
