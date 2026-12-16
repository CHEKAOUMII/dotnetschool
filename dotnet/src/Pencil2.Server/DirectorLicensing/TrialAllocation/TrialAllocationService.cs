using System.Globalization;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>Status vocabulary of the shared <c>director.trials</c> row (contracts.md section 7).</summary>
internal static class TrialStatuses
{
    internal const string Eligible = "Eligible";
    internal const string TrialReview = "TrialReview";
    internal const string Denied = "Denied";
    internal const string WaitingForCapacity = "WaitingForCapacity";
    internal const string Ready = "Ready";
    internal const string TrialActive = "TrialActive";
    internal const string TrialExpired = "TrialExpired";
    internal const string ConversionPending = "ConversionPending";
    internal const string Converted = "Converted";
    internal const string Ended = "Ended";
}

/// <summary>Status vocabulary of the provisioned pool rows owned by this unit.</summary>
internal static class TrialWorkspaceStatuses
{
    internal const string Available = "Available";
    internal const string Allocated = "Allocated";
    internal const string ReclaimPending = "ReclaimPending";
}

/// <summary>Status vocabulary of <c>director.trial_reviews</c> rows owned by this unit.</summary>
internal static class TrialReviewStatuses
{
    internal const string Pending = "Pending";
    internal const string Eligible = "Eligible";
    internal const string Denied = "Denied";
    internal const string Suspended = "Suspended";
}

/// <summary>
/// Owner actions for a trial review decision. The action string is part of the
/// owner decision challenge binding (unit 04), as are the resource name
/// <c>trial-reviews</c>, the review id, its revision and the exact payload.
/// </summary>
internal static class TrialReviewActions
{
    internal const string Resource = "trial-reviews";
    internal const string Eligible = "Eligible";
    internal const string Denied = "Denied";
    internal const string Suspended = "Suspended";

    internal static bool IsKnown(string? action) =>
        string.Equals(action, Eligible, StringComparison.Ordinal)
        || string.Equals(action, Denied, StringComparison.Ordinal)
        || string.Equals(action, Suspended, StringComparison.Ordinal);
}

/// <summary>Machine reason stored on a system-raised suspected-prior-benefit review.</summary>
internal static class TrialReviewReasons
{
    internal const string SuspectedPriorBenefit = "suspected_prior_benefit";
}

/// <summary>Snapshot of one director's trial row plus its pool generation when allocated.</summary>
internal sealed record TrialWorkspaceState(
    Guid DirectorId,
    Guid TenantId,
    Guid? WorkspaceId,
    string Status,
    DateTimeOffset? StartsAt,
    DateTimeOffset? EndsAt,
    long Revision,
    long? WorkspaceGeneration);

/// <summary>Snapshot of one pool slot. References only; never a secret or connection string.</summary>
internal sealed record TrialPoolWorkspaceState(
    Guid WorkspaceId,
    long Generation,
    string Status,
    Guid? DirectorId,
    Guid? TenantId,
    string CredentialRef,
    string StorageRef,
    long Revision);

/// <summary>
/// Director-visible snapshot of a trial review. <c>OwnerMessage</c> is the text
/// the owner declared to the director; this unit stores no private owner note.
/// </summary>
internal sealed record TrialReviewState(
    Guid Id,
    Guid DirectorId,
    Guid TenantId,
    string Status,
    string Reason,
    string? OwnerMessage,
    long Revision,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DecidedAt);

/// <summary>
/// Owner decision input (integration contract): revision, single-use challenge
/// id and proof, the action, and the exact JSON payload string whose business
/// inputs are <c>outcome</c> (must equal the action) and optional <c>message</c>.
/// The payload is passed to the owner session service verbatim, never rebuilt.
/// </summary>
internal sealed record TrialReviewDecisionRequest(
    long Revision,
    Guid ChallengeId,
    string Proof,
    string Action,
    string Payload);

/// <summary>Result of an owner trial review decision: the review and the trial effects.</summary>
internal sealed record TrialReviewDecisionResult(TrialReviewState Review, TrialWorkspaceState Trial);

/// <summary>Base for the stable, secret-free failure codes of this unit.</summary>
internal abstract class TrialAllocationException(string code, string message) : Exception(message)
{
    internal string Code { get; } = code;
}

/// <summary>Input failed validation; nothing was written.</summary>
internal sealed class TrialAllocationValidationException(string code, string message)
    : TrialAllocationException(code, message);

/// <summary>The requested transition conflicts with the current persisted state.</summary>
internal sealed class TrialAllocationConflictException(string code, string message)
    : TrialAllocationException(code, message);

/// <summary>The verified actor may not perform this transition for this resource.</summary>
internal sealed class TrialAllocationForbiddenException(string code, string message)
    : TrialAllocationException(code, message);

/// <summary>The resource does not exist or is not visible to the verified actor.</summary>
internal sealed class TrialAllocationNotFoundException(string code, string message)
    : TrialAllocationException(code, message);

/// <summary>
/// Unit 12A: isolated trial allocation, first use, review and persistence.
///
/// Persistence is the shared <c>director.trials</c> row (one per director, never
/// recreated: reinstalling or switching device cannot grant a second trial),
/// this unit's <c>director.trial_workspaces</c> pool and
/// <c>director.trial_reviews</c> tables, and append-only <c>director.events</c>
/// rows written in the same transaction as each transition.
///
/// The pool holds pre-provisioned, isolated workspace slots (own database and
/// storage identity, own credential reference). This service only ever talks to
/// the registry data source it is handed: it never opens a source-school
/// database, never accepts a connection string, path or credential value from a
/// client, and performs no live provisioning or deletion. Slot provisioning and
/// cleaning are lifecycle steps outside HTTP
/// (<see cref="ProvisionWorkspaceAsync"/> / <see cref="MarkWorkspaceCleanedAsync"/>)
/// operating on a caller-provided <see cref="NpgsqlDataSource"/>.
///
/// Lock order in every multi-row transaction (deadlock freedom): assignment row,
/// then <c>director.trials</c> row, then <c>director.trial_reviews</c> row, then
/// the pool row. Pool selection uses <c>FOR UPDATE SKIP LOCKED</c> so concurrent
/// allocations of the last slot resolve to exactly one winner and the loser
/// waits for capacity without consuming trial time. All instants come from the
/// injected <see cref="TimeProvider"/>; the trial period is
/// <see cref="TrialAllocationOptions.TrialDays"/> whole days from the first
/// successful open, end exclusive.
///
/// 12B (merge) is not implemented here: a started trial that reaches its end
/// becomes <c>TrialExpired</c> and stays allocated to its director until 12B
/// converts it; no merge-preview or merge-commit route exists in this unit.
/// </summary>
internal sealed class TrialAllocationService
{
    internal const string TrialWorkspaceAllocatedEvent = "TrialWorkspaceAllocated";
    internal const string TrialStartedEvent = "TrialStarted";
    internal const string TrialExpiredEvent = "TrialExpired";
    internal const string TrialEndedEvent = "TrialEnded";
    internal const string TrialReviewRequestedEvent = "TrialReviewRequested";
    internal const string TrialReviewDecidedEventPrefix = "TrialReview";

    private const string UniqueViolationSqlState = "23505";
    private const int MaxReferenceLength = 256;
    private const int MaxReasonLength = 1000;
    private const int MaxOwnerMessageLength = 1000;
    private const int MaxPayloadLength = 8192;
    private const int MaxProofLength = 512;
    // Assignment statuses that prove a current assignment for this director and
    // school (mirrors the stage-08 entitlement store): Verified before the
    // school opens, Active/Ending while it is (being) used. Ended never does.
    private const string VerifiedAssignmentStatus = "Verified";
    private const string ActiveAssignmentStatus = "Active";
    private const string EndingAssignmentStatus = "Ending";

    private readonly TimeProvider _timeProvider;
    private readonly TrialAllocationOptions _options;

    internal TrialAllocationService(TimeProvider timeProvider, TrialAllocationOptions? options = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _options = options ?? new TrialAllocationOptions();
        if (_options.TrialDays is < 1 or > 365)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options), _options.TrialDays, "Trial duration must be between 1 and 365 days.");
        }
    }

    internal TimeSpan TrialDuration => _options.TrialDuration;

    // ------------------------------------------------------------------
    // Lifecycle (outside HTTP): pool provisioning and cleaning proof.
    // ------------------------------------------------------------------

    /// <summary>
    /// Registers one externally provisioned pool slot as Available. The caller
    /// (lifecycle step) has already created the isolated slot database/storage
    /// and rotates nothing here; only opaque references are stored.
    /// </summary>
    internal async Task<TrialPoolWorkspaceState> ProvisionWorkspaceAsync(
        NpgsqlDataSource dataSource,
        Guid workspaceId,
        string credentialRef,
        string storageRef,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        if (workspaceId == Guid.Empty)
        {
            throw new TrialAllocationValidationException(
                "TRIAL_WORKSPACE_ID_REQUIRED", "A workspace id is required.");
        }

        string credential = RequireReference(credentialRef, "TRIAL_WORKSPACE_CREDENTIAL_REF_INVALID");
        string storage = RequireReference(storageRef, "TRIAL_WORKSPACE_STORAGE_REF_INVALID");
        DateTimeOffset now = _timeProvider.GetUtcNow();

        try
        {
            await using NpgsqlConnection connection =
                await OpenConnectionAsync(dataSource, ct).ConfigureAwait(false);
            await using NpgsqlTransaction transaction =
                await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

            await using (NpgsqlCommand insert = Command(
                             connection,
                             transaction,
                             """
                             INSERT INTO director.trial_workspaces
                                 (workspace_id, generation, status, director_id, tenant_id,
                                  credential_ref, storage_ref, provisioned_at, allocated_at,
                                  cleaned_at, revision)
                             VALUES (@workspace_id, 1, @status, NULL, NULL,
                                     @credential_ref, @storage_ref, @provisioned_at, NULL,
                                     NULL, 1)
                             """,
                             GuidParam("workspace_id", workspaceId),
                             TextParam("status", TrialWorkspaceStatuses.Available),
                             TextParam("credential_ref", credential),
                             TextParam("storage_ref", storage),
                             TimestampParam("provisioned_at", now)))
            {
                await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }
        catch (PostgresException ex) when (ex.SqlState == UniqueViolationSqlState)
        {
            throw new TrialAllocationConflictException(
                "TRIAL_WORKSPACE_ALREADY_PROVISIONED",
                "This trial workspace slot (or its storage identity) is already provisioned.");
        }

        return new TrialPoolWorkspaceState(
            workspaceId, 1, TrialWorkspaceStatuses.Available, null, null, credential, storage, 1);
    }

    /// <summary>
    /// Moves an allocated workspace to <c>ReclaimPending</c> outside HTTP once its
    /// bound trial is finished (<c>Converted</c>/<c>Ended</c>) or detached, so
    /// physical cleanup and credential rotation can proceed.
    /// </summary>
    internal static async Task<TrialPoolWorkspaceState> ReclaimWorkspaceAsync(
        NpgsqlDataSource dataSource,
        Guid workspaceId,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        if (workspaceId == Guid.Empty)
        {
            throw new TrialAllocationValidationException(
                "TRIAL_WORKSPACE_ID_REQUIRED", "A workspace id is required.");
        }

        await using NpgsqlConnection connection =
            await OpenConnectionAsync(dataSource, ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        TrialPoolRecordRow pool = await LockPoolWorkspaceAsync(connection, transaction, workspaceId, ct)
            .ConfigureAwait(false)
            ?? throw new TrialAllocationNotFoundException(
                "TRIAL_WORKSPACE_NOT_FOUND", "The trial workspace was not found.");
        if (!string.Equals(pool.Status, TrialWorkspaceStatuses.Allocated, StringComparison.Ordinal))
        {
            throw new TrialAllocationConflictException(
                "TRIAL_WORKSPACE_NOT_RECLAIMABLE",
                "Only an allocated trial workspace can be reclaimed.");
        }

        if (pool.DirectorId is Guid holderId)
        {
            TrialRecordRow? trial = await LockTrialAsync(connection, transaction, holderId, ct)
                .ConfigureAwait(false);
            if (trial is not null
                && trial.WorkspaceId == workspaceId
                && trial.Status is not (TrialStatuses.Ended or TrialStatuses.Converted or TrialStatuses.TrialExpired))
            {
                throw new TrialAllocationConflictException(
                    "TRIAL_WORKSPACE_STILL_ACTIVE",
                    "An active or pending trial cannot be reclaimed before it ends or converts.");
            }
        }

        await using (NpgsqlCommand update = Command(
                         connection,
                         transaction,
                         """
                         UPDATE director.trial_workspaces
                         SET status = @status, revision = revision + 1
                         WHERE workspace_id = @workspace_id
                         """,
                         TextParam("status", TrialWorkspaceStatuses.ReclaimPending),
                         GuidParam("workspace_id", workspaceId)))
        {
            await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return new TrialPoolWorkspaceState(
            workspaceId,
            pool.Generation,
            TrialWorkspaceStatuses.ReclaimPending,
            pool.DirectorId,
            pool.TenantId,
            pool.CredentialRef,
            pool.StorageRef,
            pool.Revision + 1);
    }

    /// <summary>
    /// Confirms, outside HTTP, that a reclaimed slot has been emptied and its
    /// credential rotated, and only then returns it to the pool: generation
    /// increases, the credential reference changes, and the previous holder is
    /// cleared. A slot is never reused on the strength of an allocation alone.
    /// The ended trial row that referenced the slot is detached in the same
    /// transaction: the shared <c>director.trials.workspace_id</c> is unique,
    /// so a cleaned slot could otherwise never be allocated again.
    /// </summary>
    internal async Task<TrialPoolWorkspaceState> MarkWorkspaceCleanedAsync(
        NpgsqlDataSource dataSource,
        Guid workspaceId,
        string newCredentialRef,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        string credential = RequireReference(newCredentialRef, "TRIAL_WORKSPACE_CREDENTIAL_REF_INVALID");
        DateTimeOffset now = _timeProvider.GetUtcNow();

        await using NpgsqlConnection connection =
            await OpenConnectionAsync(dataSource, ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        TrialPoolRecordRow pool = await LockPoolWorkspaceAsync(connection, transaction, workspaceId, ct)
            .ConfigureAwait(false)
            ?? throw new TrialAllocationNotFoundException(
                "TRIAL_WORKSPACE_NOT_FOUND", "The trial workspace was not found.");
        if (!string.Equals(pool.Status, TrialWorkspaceStatuses.ReclaimPending, StringComparison.Ordinal))
        {
            throw new TrialAllocationConflictException(
                "TRIAL_WORKSPACE_NOT_RECLAIMABLE",
                "Only a reclaimed trial workspace can be marked cleaned.");
        }

        if (string.Equals(pool.CredentialRef, credential, StringComparison.Ordinal))
        {
            throw new TrialAllocationValidationException(
                "TRIAL_WORKSPACE_CREDENTIAL_NOT_ROTATED",
                "The cleaned workspace must carry a rotated credential reference.");
        }

        await using (NpgsqlCommand update = Command(
                         connection,
                         transaction,
                         """
                         UPDATE director.trial_workspaces
                         SET status = @status, director_id = NULL, tenant_id = NULL,
                             credential_ref = @credential_ref, generation = generation + 1,
                             allocated_at = NULL, cleaned_at = @cleaned_at,
                             revision = revision + 1
                         WHERE workspace_id = @workspace_id
                         """,
                         TextParam("status", TrialWorkspaceStatuses.Available),
                         TextParam("credential_ref", credential),
                         TimestampParam("cleaned_at", now),
                         GuidParam("workspace_id", workspaceId)))
        {
            await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (NpgsqlCommand detach = Command(
                         connection,
                         transaction,
                         """
                         UPDATE director.trials
                         SET workspace_id = NULL, revision = revision + 1
                         WHERE workspace_id = @workspace_id
                           AND status IN (@ended_status, @converted_status, @expired_status)
                         """,
                         GuidParam("workspace_id", workspaceId),
                         TextParam("ended_status", TrialStatuses.Ended),
                         TextParam("converted_status", TrialStatuses.Converted),
                         TextParam("expired_status", TrialStatuses.TrialExpired)))
        {
            await detach.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);

        return new TrialPoolWorkspaceState(
            workspaceId,
            pool.Generation + 1,
            TrialWorkspaceStatuses.Available,
            null,
            null,
            credential,
            pool.StorageRef,
            pool.Revision + 1);
    }

    // ------------------------------------------------------------------
    // Allocation (called by unit 11's preliminary/assignment open, or after an
    // Eligible owner decision). Never consumes trial time.
    // ------------------------------------------------------------------

    /// <summary>
    /// Allocates one provisioned pool slot to the director for the tenant of
    /// their verified assignment, or records WaitingForCapacity when the pool
    /// is exhausted. Idempotent for an already allocated/active trial. When
    /// <paramref name="priorBenefitSuspected"/> is set for a director with no
    /// trial yet, no slot is consumed: a TrialReview record plus a pending
    /// review are persisted instead (contracts.md section 7).
    /// </summary>
    internal async Task<TrialWorkspaceState> AllocateAsync(
        NpgsqlDataSource dataSource,
        Guid directorId,
        Guid tenantId,
        bool priorBenefitSuspected,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        RequireSubject(directorId, tenantId);
        DateTimeOffset now = _timeProvider.GetUtcNow();

        await using NpgsqlConnection connection =
            await OpenConnectionAsync(dataSource, ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        TrialAssignmentRecordRow? assignment = await LockAssignmentCandidateAsync(
            connection, transaction, directorId, tenantId, ct).ConfigureAwait(false);
        if (!IsAssignmentCurrent(assignment, now))
        {
            throw new TrialAllocationForbiddenException(
                "TRIAL_ASSIGNMENT_NOT_CURRENT",
                "Trial allocation requires a current verified assignment for this director and school.");
        }

        TrialRecordRow? trial = await LockTrialAsync(connection, transaction, directorId, ct).ConfigureAwait(false);
        if (trial is null)
        {
            if (priorBenefitSuspected)
            {
                trial = await InsertTrialAsync(
                    connection, transaction, directorId, tenantId, TrialStatuses.TrialReview, ct)
                    .ConfigureAwait(false);
                if (string.Equals(trial.Status, TrialStatuses.TrialReview, StringComparison.Ordinal)
                    && trial.TenantId == tenantId
                    && trial.WorkspaceId is null)
                {
                    // A concurrent winner may already have opened the review.
                    TrialReviewRecordRow? pending = await LockPendingReviewAsync(
                        connection, transaction, directorId, ct).ConfigureAwait(false);
                    if (pending is null)
                    {
                        Guid reviewId = await InsertReviewAsync(
                            connection, transaction, directorId, tenantId,
                            TrialReviewReasons.SuspectedPriorBenefit, now, ct).ConfigureAwait(false);
                        await InsertEventAsync(
                            connection, transaction, directorId, reviewId, TrialReviewRequestedEvent, now, ct)
                            .ConfigureAwait(false);
                    }

                    await transaction.CommitAsync(ct).ConfigureAwait(false);
                    return ToState(trial, null);
                }

                // A concurrent winner established a different state; fall through.
            }

            trial = await InsertTrialAsync(
                connection, transaction, directorId, tenantId, TrialStatuses.Eligible, ct)
                .ConfigureAwait(false);
        }
        else if (trial.TenantId != tenantId)
        {
            throw new TrialAllocationConflictException(
                "TRIAL_ALREADY_LINKED_TO_OTHER_SCHOOL",
                "This director's trial is already linked to another school.");
        }

        switch (trial.Status)
        {
            case TrialStatuses.Ready:
            case TrialStatuses.TrialActive:
            case TrialStatuses.TrialExpired:
            case TrialStatuses.ConversionPending:
            case TrialStatuses.Converted:
            case TrialStatuses.Ended:
            case TrialStatuses.Denied:
            case TrialStatuses.TrialReview:
                {
                    long? generation = await LoadGenerationAsync(
                        connection, transaction, trial.WorkspaceId, ct).ConfigureAwait(false);
                    await transaction.CommitAsync(ct).ConfigureAwait(false);
                    return ToState(trial, generation);
                }
        }

        // Eligible or WaitingForCapacity: try to take a slot now.
        TrialWorkspaceState state = await TryAllocatePoolSlotAsync(
            connection, transaction, trial, now, ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return state;
    }

    /// <summary>
    /// Transitions a paid director's <c>TrialActive</c> trial to <c>ConversionPending</c>
    /// inside an existing license-activation transaction so the trial remains frozen
    /// for handover/merge preview without adding more isolated trial work.
    /// </summary>
    internal static async Task<bool> MarkConversionPendingAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid directorId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        if (directorId == Guid.Empty)
        {
            return false;
        }

        await using NpgsqlCommand update = Command(
            connection,
            transaction,
            """
            UPDATE director.trials
            SET status = @conversion_pending_status,
                revision = revision + 1
            WHERE director_id = @director_id
              AND status = @trial_active_status
            RETURNING workspace_id, tenant_id
            """,
            TextParam("conversion_pending_status", TrialStatuses.ConversionPending),
            TextParam("trial_active_status", TrialStatuses.TrialActive),
            GuidParam("director_id", directorId));

        await using NpgsqlDataReader reader = await update.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return false;
        }

        Guid resourceId = reader.IsDBNull(0) ? reader.GetFieldValue<Guid>(1) : reader.GetFieldValue<Guid>(0);
        await reader.DisposeAsync().ConfigureAwait(false);

        await using NpgsqlCommand ev = Command(
            connection,
            transaction,
            """
            INSERT INTO director.events(id, actor_id, resource_id, kind, occurred_at)
            VALUES (@id, @actor_id, @resource_id, @kind, @occurred_at)
            """,
            GuidParam("id", Guid.NewGuid()),
            GuidParam("actor_id", directorId),
            GuidParam("resource_id", resourceId),
            TextParam("kind", "TrialConversionPending"),
            TimestampParam("occurred_at", now));
        await ev.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return true;
    }

    // ------------------------------------------------------------------
    // First use / reopening.
    // ------------------------------------------------------------------

    /// <summary>
    /// Opens the allocated isolated workspace. The first successful open (from
    /// Ready, after re-checking the verified assignment) starts the single
    /// per-person trial period and persists it before returning; a lost reply
    /// therefore replays the same start. Reopening while active returns the
    /// same period; reopening at or after the exclusive end persists
    /// TrialExpired exactly once. A workspace allocated to another director is
    /// indistinguishable from a missing one. No source-school database is
    /// contacted in any case.
    /// </summary>
    internal async Task<TrialWorkspaceState> OpenAsync(
        NpgsqlDataSource dataSource,
        Guid workspaceId,
        Guid directorId,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        if (workspaceId == Guid.Empty || directorId == Guid.Empty)
        {
            throw new TrialAllocationNotFoundException(
                "TRIAL_WORKSPACE_NOT_FOUND", "The trial workspace was not found.");
        }

        DateTimeOffset now = _timeProvider.GetUtcNow();

        await using NpgsqlConnection connection =
            await OpenConnectionAsync(dataSource, ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        TrialRecordRow? trial = await LockTrialAsync(connection, transaction, directorId, ct).ConfigureAwait(false);
        TrialPoolRecordRow? pool = await LockPoolWorkspaceAsync(connection, transaction, workspaceId, ct)
            .ConfigureAwait(false);
        if (trial is null
            || pool is null
            || trial.WorkspaceId != workspaceId
            || pool.DirectorId != directorId)
        {
            throw new TrialAllocationNotFoundException(
                "TRIAL_WORKSPACE_NOT_FOUND", "The trial workspace was not found.");
        }

        switch (trial.Status)
        {
            case TrialStatuses.Ready:
                {
                    if (!string.Equals(pool.Status, TrialWorkspaceStatuses.Allocated, StringComparison.Ordinal))
                    {
                        throw new TrialAllocationConflictException(
                            "TRIAL_WORKSPACE_NOT_ALLOCATED",
                            "The trial workspace is not in an allocated state.");
                    }

                    TrialAssignmentRecordRow? assignment = await ReadAssignmentAsync(
                        connection, transaction, directorId, trial.TenantId, ct).ConfigureAwait(false);
                    if (!IsAssignmentCurrent(assignment, now))
                    {
                        throw new TrialAllocationForbiddenException(
                            "TRIAL_ASSIGNMENT_NOT_CURRENT",
                            "Trial opening requires a current verified assignment for this director and school.");
                    }

                    DateTimeOffset startsAt = now;
                    DateTimeOffset endsAt = now.Add(TrialDuration);
                    await using (NpgsqlCommand update = Command(
                                     connection,
                                     transaction,
                                     """
                                     UPDATE director.trials
                                     SET status = @status, starts_at = @starts_at,
                                         ends_at = @ends_at, revision = revision + 1
                                     WHERE director_id = @director_id
                                     """,
                                     TextParam("status", TrialStatuses.TrialActive),
                                     TimestampParam("starts_at", startsAt),
                                     TimestampParam("ends_at", endsAt),
                                     GuidParam("director_id", directorId)))
                    {
                        await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    }

                    await TouchPoolRevisionAsync(connection, transaction, workspaceId, ct)
                        .ConfigureAwait(false);
                    await InsertEventAsync(
                        connection, transaction, directorId, workspaceId, TrialStartedEvent, startsAt, ct)
                        .ConfigureAwait(false);
                    await transaction.CommitAsync(ct).ConfigureAwait(false);

                    return new TrialWorkspaceState(
                        directorId, trial.TenantId, workspaceId, TrialStatuses.TrialActive,
                        startsAt, endsAt, trial.Revision + 1, pool.Generation);
                }

            case TrialStatuses.TrialActive:
                if (trial.EndsAt is not null && now < trial.EndsAt.Value)
                {
                    await transaction.CommitAsync(ct).ConfigureAwait(false);
                    return ToState(trial, pool.Generation);
                }

                await ExpireTrialAsync(connection, transaction, trial, now, ct).ConfigureAwait(false);
                await transaction.CommitAsync(ct).ConfigureAwait(false);
                return ToState(trial, pool.Generation);

            default:
                await transaction.CommitAsync(ct).ConfigureAwait(false);
                return ToState(trial, pool.Generation);
        }
    }

    /// <summary>Reads the director's persisted trial state, if any (units 11/12B/reporting).</summary>
    internal static async Task<TrialWorkspaceState?> GetTrialAsync(
        NpgsqlDataSource dataSource,
        Guid directorId,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        await using NpgsqlConnection connection =
            await OpenConnectionAsync(dataSource, ct).ConfigureAwait(false);
        await using NpgsqlCommand command = Command(
            connection,
            null,
            """
            SELECT t.director_id, t.tenant_id, t.workspace_id, t.status,
                   t.starts_at, t.ends_at, t.revision, w.generation
            FROM director.trials t
            LEFT JOIN director.trial_workspaces w ON w.workspace_id = t.workspace_id
            WHERE t.director_id = @director_id
            """,
            GuidParam("director_id", directorId));
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new TrialWorkspaceState(
            reader.GetFieldValue<Guid>(0),
            reader.GetFieldValue<Guid>(1),
            ReadNullableGuid(reader, 2),
            reader.GetFieldValue<string>(3),
            ReadNullableTimestamp(reader, 4),
            ReadNullableTimestamp(reader, 5),
            reader.GetFieldValue<long>(6),
            ReadNullableLong(reader, 7));
    }

    /// <summary>
    /// Ends a not-yet-started trial (assignment withdrawn before first use):
    /// the allocation is released to ReclaimPending for lifecycle cleaning and
    /// the consumed right is never restored. Started trials are left to expiry
    /// and to unit 12B conversion.
    /// </summary>
    internal async Task<TrialWorkspaceState> EndTrialAsync(
        NpgsqlDataSource dataSource,
        Guid directorId,
        Guid tenantId,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        RequireSubject(directorId, tenantId);
        DateTimeOffset now = _timeProvider.GetUtcNow();

        await using NpgsqlConnection connection =
            await OpenConnectionAsync(dataSource, ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        _ = await LockAssignmentCandidateAsync(connection, transaction, directorId, tenantId, ct)
            .ConfigureAwait(false);
        TrialRecordRow trial = await LockTrialAsync(connection, transaction, directorId, ct).ConfigureAwait(false)
            ?? throw new TrialAllocationNotFoundException(
                "TRIAL_NOT_FOUND", "The director has no trial record.");
        if (trial.TenantId != tenantId)
        {
            throw new TrialAllocationConflictException(
                "TRIAL_ALREADY_LINKED_TO_OTHER_SCHOOL",
                "This director's trial is already linked to another school.");
        }

        switch (trial.Status)
        {
            case TrialStatuses.Ended:
                break;
            case TrialStatuses.Denied:
                // A denial is not ended here: the director may still seek review.
                break;
            case TrialStatuses.Eligible:
            case TrialStatuses.WaitingForCapacity:
            case TrialStatuses.TrialReview:
                await UpdateTrialStatusAsync(
                    connection, transaction, directorId, TrialStatuses.Ended, ct).ConfigureAwait(false);
                trial.Status = TrialStatuses.Ended;
                trial.Revision++;
                await InsertEventAsync(
                    connection, transaction, directorId, directorId, TrialEndedEvent, now, ct)
                    .ConfigureAwait(false);
                break;
            case TrialStatuses.Ready:
                {
                    Guid workspaceId = trial.WorkspaceId
                        ?? throw new TrialAllocationConflictException(
                            "TRIAL_WORKSPACE_MISSING", "The ready trial has no allocated workspace.");
                    TrialPoolRecordRow pool = await LockPoolWorkspaceAsync(
                        connection, transaction, workspaceId, ct).ConfigureAwait(false)
                        ?? throw new TrialAllocationConflictException(
                            "TRIAL_WORKSPACE_MISSING", "The allocated trial workspace is missing.");
                    if (pool.DirectorId != directorId
                        || !string.Equals(pool.Status, TrialWorkspaceStatuses.Allocated, StringComparison.Ordinal))
                    {
                        throw new TrialAllocationConflictException(
                            "TRIAL_WORKSPACE_MISSING", "The allocated trial workspace is missing.");
                    }

                    await using (NpgsqlCommand reclaim = Command(
                                     connection,
                                     transaction,
                                     """
                                     UPDATE director.trial_workspaces
                                     SET status = @status, revision = revision + 1
                                     WHERE workspace_id = @workspace_id
                                     """,
                                     TextParam("status", TrialWorkspaceStatuses.ReclaimPending),
                                     GuidParam("workspace_id", workspaceId)))
                    {
                        await reclaim.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    }

                    await UpdateTrialStatusAsync(
                        connection, transaction, directorId, TrialStatuses.Ended, ct).ConfigureAwait(false);
                    trial.Status = TrialStatuses.Ended;
                    trial.Revision++;
                    await InsertEventAsync(
                        connection, transaction, directorId, workspaceId, TrialEndedEvent, now, ct)
                        .ConfigureAwait(false);
                    break;
                }

            default:
                throw new TrialAllocationConflictException(
                    "TRIAL_ALREADY_STARTED",
                    "A started trial is not ended here; expiry and conversion govern it.");
        }

        long? generation = await LoadGenerationAsync(connection, transaction, trial.WorkspaceId, ct)
            .ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return ToState(trial, generation);
    }

    // ------------------------------------------------------------------
    // Trial review (director request + owner decision).
    // ------------------------------------------------------------------

    /// <summary>
    /// Records the director's review request (or additional evidence on a
    /// pending review, which bumps the revision and therefore invalidates any
    /// challenge issued against the old revision). A consumed or already
    /// running trial cannot be revived through review.
    /// </summary>
    internal async Task<TrialReviewState> RequestReviewAsync(
        NpgsqlDataSource dataSource,
        Guid directorId,
        Guid? tenantId,
        string reason,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        if (directorId == Guid.Empty)
        {
            throw new TrialAllocationValidationException(
                "TRIAL_REVIEW_DIRECTOR_REQUIRED", "A verified director identity is required.");
        }

        string text = RequireReason(reason);
        DateTimeOffset now = _timeProvider.GetUtcNow();

        await using NpgsqlConnection connection =
            await OpenConnectionAsync(dataSource, ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        TrialRecordRow? trial = await LockTrialAsync(connection, transaction, directorId, ct).ConfigureAwait(false);
        TrialReviewState result;
        if (trial is null)
        {
            if (tenantId is null || tenantId.Value == Guid.Empty)
            {
                throw new TrialAllocationValidationException(
                    "TRIAL_REVIEW_TENANT_REQUIRED",
                    "The school for the trial review is required.");
            }

            if (!IsAssignmentCurrent(await ReadAssignmentAsync(connection, transaction, directorId, tenantId.Value, ct)
                    .ConfigureAwait(false), now))
            {
                throw new TrialAllocationForbiddenException("TRIAL_ASSIGNMENT_NOT_CURRENT",
                    "A current assignment is required to request a trial review.");
            }

            trial = await InsertTrialAsync(
                connection, transaction, directorId, tenantId.Value, TrialStatuses.TrialReview, ct)
                .ConfigureAwait(false);
            Guid reviewId = await InsertReviewAsync(
                connection, transaction, directorId, tenantId.Value, text, now, ct).ConfigureAwait(false);
            result = new TrialReviewState(
                reviewId, directorId, tenantId.Value, TrialReviewStatuses.Pending,
                text, null, 1, now, null);
        }
        else
        {
            if (tenantId is not null && tenantId.Value != trial.TenantId)
            {
                throw new TrialAllocationConflictException(
                    "TRIAL_ALREADY_LINKED_TO_OTHER_SCHOOL",
                    "This director's trial is already linked to another school.");
            }

            switch (trial.Status)
            {
                case TrialStatuses.TrialReview:
                    {
                        TrialReviewRecordRow? pending = await LockPendingReviewAsync(
                            connection, transaction, directorId, ct).ConfigureAwait(false);
                        if (pending is not null)
                        {
                            if (!string.Equals(pending.Reason, text, StringComparison.Ordinal))
                            {
                                await using NpgsqlCommand amend = Command(
                                    connection,
                                    transaction,
                                    """
                                    UPDATE director.trial_reviews
                                    SET reason = @reason, revision = revision + 1
                                    WHERE id = @id
                                    """,
                                    TextParam("reason", text),
                                    GuidParam("id", pending.Id));
                                await amend.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                                pending.Reason = text;
                                pending.Revision++;
                            }

                            result = ToState(pending);
                            break;
                        }

                        Guid reviewId = await InsertReviewAsync(
                            connection, transaction, directorId, trial.TenantId, text, now, ct)
                            .ConfigureAwait(false);
                        result = new TrialReviewState(
                            reviewId, directorId, trial.TenantId, TrialReviewStatuses.Pending,
                            text, null, 1, now, null);
                        break;
                    }

                case TrialStatuses.Denied:
                    await UpdateTrialStatusAsync(
                        connection, transaction, directorId, TrialStatuses.TrialReview, ct)
                        .ConfigureAwait(false);
                    Guid deniedReviewId = await InsertReviewAsync(
                        connection, transaction, directorId, trial.TenantId, text, now, ct)
                        .ConfigureAwait(false);
                    result = new TrialReviewState(
                        deniedReviewId, directorId, trial.TenantId, TrialReviewStatuses.Pending,
                        text, null, 1, now, null);
                    break;

                default:
                    throw new TrialAllocationConflictException(
                        "TRIAL_REVIEW_NOT_AVAILABLE",
                        "A trial review is not available in the current trial state.");
            }
        }

        await InsertEventAsync(
            connection, transaction, directorId, result.Id, TrialReviewRequestedEvent, now, ct)
            .ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return result;
    }

    /// <summary>Reads a review owned by the verified director; other directors' reviews are invisible.</summary>
    internal static async Task<TrialReviewState> GetReviewAsync(
        NpgsqlDataSource dataSource,
        Guid reviewId,
        Guid directorId,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        await using NpgsqlConnection connection =
            await OpenConnectionAsync(dataSource, ct).ConfigureAwait(false);
        await using NpgsqlCommand command = Command(
            connection,
            null,
            """
            SELECT id, director_id, tenant_id, status, reason, owner_message,
                   revision, created_at, decided_at
            FROM director.trial_reviews
            WHERE id = @id AND director_id = @director_id
            """,
            GuidParam("id", reviewId),
            GuidParam("director_id", directorId));
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            throw new TrialAllocationNotFoundException(
                "TRIAL_REVIEW_NOT_FOUND", "The trial review was not found.");
        }

        return ReadReview(reader);
    }

    /// <summary>Reads a review for the platform owner (no school data is involved).</summary>
    internal static async Task<TrialReviewState> GetReviewForOwnerAsync(
        NpgsqlDataSource dataSource,
        Guid reviewId,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        await using NpgsqlConnection connection =
            await OpenConnectionAsync(dataSource, ct).ConfigureAwait(false);
        await using NpgsqlCommand command = Command(
            connection,
            null,
            """
            SELECT id, director_id, tenant_id, status, reason, owner_message,
                   revision, created_at, decided_at
            FROM director.trial_reviews
            WHERE id = @id
            """,
            GuidParam("id", reviewId));
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            throw new TrialAllocationNotFoundException(
                "TRIAL_REVIEW_NOT_FOUND", "The trial review was not found.");
        }

        return ReadReview(reader);
    }

    /// <summary>
    /// Applies the owner's verified decision in one Owner-datasource
    /// transaction: the review is locked, revision/status are re-checked, the
    /// single-use proof is consumed through <see cref="IOwnerSessions"/>
    /// bound to resource <c>trial-reviews</c>, this review id and revision,
    /// the action and the exact payload string — and only then are the review,
    /// the trial state (including pool allocation on Eligible), and the audit
    /// event persisted together. The director's assignment is never modified.
    /// </summary>
    internal async Task<TrialReviewDecisionResult> DecideReviewAsync(
        NpgsqlDataSource dataSource,
        IOwnerSessions ownerSessions,
        Guid ownerId,
        string ownerSessionToken,
        Guid reviewId,
        TrialReviewDecisionRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentNullException.ThrowIfNull(ownerSessions);
        ArgumentNullException.ThrowIfNull(request);
        if (ownerId == Guid.Empty)
        {
            throw new TrialAllocationForbiddenException(
                "TRIAL_DECISION_OWNER_REQUIRED", "A verified platform owner identity is required.");
        }

        if (reviewId == Guid.Empty
            || request.Revision < 1
            || request.ChallengeId == Guid.Empty
            || string.IsNullOrWhiteSpace(request.Proof)
            || request.Proof.Trim().Length > MaxProofLength
            || !TrialReviewActions.IsKnown(request.Action)
            || string.IsNullOrWhiteSpace(request.Payload)
            || request.Payload.Length > MaxPayloadLength)
        {
            throw new TrialAllocationValidationException(
                "TRIAL_DECISION_INVALID",
                "The decision revision, challenge, proof, action and payload are required and must be well-formed.");
        }

        (string outcome, string? message) = ParseDecisionPayload(request.Action, request.Payload);
        DateTimeOffset now = _timeProvider.GetUtcNow();

        await using NpgsqlConnection connection =
            await OpenConnectionAsync(dataSource, ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        // Peek (unlocked) only to learn the director, so the lock order stays
        // trials -> reviews -> pool; everything is re-checked under lock.
        Guid? directorId;
        await using (NpgsqlCommand peek = Command(
                         connection,
                         transaction,
                         "SELECT director_id FROM director.trial_reviews WHERE id = @id",
                         GuidParam("id", reviewId)))
        await using (NpgsqlDataReader peekReader =
                         await peek.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            directorId = await peekReader.ReadAsync(ct).ConfigureAwait(false)
                ? peekReader.GetFieldValue<Guid>(0)
                : null;
        }

        if (directorId is null)
        {
            throw new TrialAllocationNotFoundException(
                "TRIAL_REVIEW_NOT_FOUND", "The trial review was not found.");
        }

        TrialRecordRow trial = await LockTrialAsync(connection, transaction, directorId.Value, ct)
            .ConfigureAwait(false)
            ?? throw new TrialAllocationConflictException(
                "TRIAL_REVIEW_STATE_CONFLICT", "The trial review has no matching trial record.");
        TrialReviewRecordRow review = await LockReviewAsync(connection, transaction, reviewId, ct)
            .ConfigureAwait(false)
            ?? throw new TrialAllocationNotFoundException(
                "TRIAL_REVIEW_NOT_FOUND", "The trial review was not found.");

        if (!string.Equals(review.Status, TrialReviewStatuses.Pending, StringComparison.Ordinal))
        {
            throw new TrialAllocationConflictException(
                "TRIAL_REVIEW_NOT_PENDING", "This trial review has already been decided.");
        }

        if (request.Revision != review.Revision)
        {
            throw new TrialAllocationConflictException(
                "TRIAL_REVIEW_REVISION_MISMATCH",
                "The trial review changed since the decision challenge was issued.");
        }

        if (!string.Equals(trial.Status, TrialStatuses.TrialReview, StringComparison.Ordinal))
        {
            throw new TrialAllocationConflictException(
                "TRIAL_REVIEW_STATE_CONFLICT", "The trial is not awaiting an owner review.");
        }

        if (outcome == TrialReviewActions.Eligible &&
            !IsAssignmentCurrent(await ReadAssignmentAsync(connection, transaction, trial.DirectorId, trial.TenantId, ct)
                .ConfigureAwait(false), now))
        {
            throw new TrialAllocationConflictException("TRIAL_ASSIGNMENT_NOT_CURRENT",
                "A current assignment is required to allocate a trial.");
        }

        bool consumed = await ownerSessions.ConsumeAsync(
            connection,
            transaction,
            ownerId,
            ownerSessionToken ?? string.Empty,
            request.ChallengeId,
            request.Proof,
            TrialReviewActions.Resource,
            reviewId,
            request.Revision,
            request.Action,
            request.Payload,
            ct).ConfigureAwait(false);
        if (!consumed)
        {
            throw new TrialAllocationForbiddenException(
                "TRIAL_DECISION_PROOF_REJECTED",
                "The owner decision proof was rejected or has already been used.");
        }

        await using (NpgsqlCommand decide = Command(
                         connection,
                         transaction,
                         """
                         UPDATE director.trial_reviews
                         SET status = @status, owner_message = @owner_message,
                             decided_at = @decided_at, revision = revision + 1
                         WHERE id = @id
                         """,
                         TextParam("status", outcome),
                         NullableTextParam("owner_message", message),
                         TimestampParam("decided_at", now),
                         GuidParam("id", reviewId)))
        {
            await decide.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        review.Status = outcome;
        review.OwnerMessage = message;
        review.DecidedAt = now;
        review.Revision++;

        await InsertEventAsync(
            connection,
            transaction,
            ownerId,
            reviewId,
            string.Concat(TrialReviewDecidedEventPrefix, outcome),
            now,
            ct).ConfigureAwait(false);

        long? generation;
        switch (outcome)
        {
            case TrialReviewActions.Eligible:
                {
                    TrialAssignmentRecordRow? assignment = await ReadAssignmentAsync(
                        connection, transaction, trial.DirectorId, trial.TenantId, ct).ConfigureAwait(false);
                    if (IsAssignmentCurrent(assignment, now))
                    {
                        TrialWorkspaceState allocated = await TryAllocatePoolSlotAsync(
                            connection, transaction, trial, now, ct).ConfigureAwait(false);
                        generation = allocated.WorkspaceGeneration;
                    }
                    else
                    {
                        await UpdateTrialStatusAsync(
                            connection, transaction, trial.DirectorId, TrialStatuses.Eligible, ct)
                            .ConfigureAwait(false);
                        trial.Status = TrialStatuses.Eligible;
                        trial.Revision++;
                        generation = null;
                    }

                    break;
                }

            case TrialReviewActions.Denied:
                await UpdateTrialStatusAsync(
                    connection, transaction, trial.DirectorId, TrialStatuses.Denied, ct).ConfigureAwait(false);
                trial.Status = TrialStatuses.Denied;
                trial.Revision++;
                generation = await LoadGenerationAsync(connection, transaction, trial.WorkspaceId, ct)
                    .ConfigureAwait(false);
                break;

            default: // Suspended: the grant stays suspended awaiting review; trial stays TrialReview.
                await UpdateTrialStatusAsync(
                    connection, transaction, trial.DirectorId, TrialStatuses.TrialReview, ct)
                    .ConfigureAwait(false);
                trial.Revision++;
                generation = await LoadGenerationAsync(connection, transaction, trial.WorkspaceId, ct)
                    .ConfigureAwait(false);
                break;
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return new TrialReviewDecisionResult(ToState(review), ToState(trial, generation));
    }

    // ------------------------------------------------------------------
    // Transaction helpers.
    // ------------------------------------------------------------------

    private static async Task<TrialWorkspaceState> TryAllocatePoolSlotAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        TrialRecordRow trial,
        DateTimeOffset now,
        CancellationToken ct)
    {
        TrialPoolRecordRow? pool;
        await using (NpgsqlCommand select = Command(
                         connection,
                         transaction,
                         """
                         SELECT workspace_id, generation, status, director_id, tenant_id,
                                credential_ref, storage_ref, revision
                         FROM director.trial_workspaces
                         WHERE status = @status
                         ORDER BY provisioned_at ASC, workspace_id ASC
                         FOR UPDATE SKIP LOCKED
                         LIMIT 1
                         """,
                         TextParam("status", TrialWorkspaceStatuses.Available)))
        await using (NpgsqlDataReader reader = await select.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            pool = await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadPool(reader) : null;
        }

        if (pool is null)
        {
            if (!string.Equals(trial.Status, TrialStatuses.WaitingForCapacity, StringComparison.Ordinal))
            {
                await UpdateTrialStatusAsync(
                    connection, transaction, trial.DirectorId, TrialStatuses.WaitingForCapacity, ct)
                    .ConfigureAwait(false);
                trial.Status = TrialStatuses.WaitingForCapacity;
                trial.Revision++;
            }

            return ToState(trial, null);
        }

        await using (NpgsqlCommand allocate = Command(
                         connection,
                         transaction,
                         """
                         UPDATE director.trial_workspaces
                         SET status = @status, director_id = @director_id,
                             tenant_id = @tenant_id, allocated_at = @allocated_at,
                             revision = revision + 1
                         WHERE workspace_id = @workspace_id
                         """,
                         TextParam("status", TrialWorkspaceStatuses.Allocated),
                         GuidParam("director_id", trial.DirectorId),
                         GuidParam("tenant_id", trial.TenantId),
                         TimestampParam("allocated_at", now),
                         GuidParam("workspace_id", pool.WorkspaceId)))
        {
            await allocate.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (NpgsqlCommand updateTrial = Command(
                         connection,
                         transaction,
                         """
                         UPDATE director.trials
                         SET status = @status, workspace_id = @workspace_id,
                             revision = revision + 1
                         WHERE director_id = @director_id
                         """,
                         TextParam("status", TrialStatuses.Ready),
                         GuidParam("workspace_id", pool.WorkspaceId),
                         GuidParam("director_id", trial.DirectorId)))
        {
            await updateTrial.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        trial.Status = TrialStatuses.Ready;
        trial.WorkspaceId = pool.WorkspaceId;
        trial.Revision++;

        await InsertEventAsync(
            connection, transaction, trial.DirectorId, pool.WorkspaceId,
            TrialWorkspaceAllocatedEvent, now, ct).ConfigureAwait(false);

        return ToState(trial, pool.Generation);
    }

    private static async Task ExpireTrialAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        TrialRecordRow trial,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await UpdateTrialStatusAsync(
            connection, transaction, trial.DirectorId, TrialStatuses.TrialExpired, ct).ConfigureAwait(false);
        trial.Status = TrialStatuses.TrialExpired;
        trial.Revision++;
        Guid resourceId = trial.WorkspaceId ?? trial.DirectorId;
        await InsertEventAsync(
            connection, transaction, trial.DirectorId, resourceId, TrialExpiredEvent, now, ct)
            .ConfigureAwait(false);
    }

    private static async Task<TrialRecordRow?> LockTrialAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid directorId,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = Command(
            connection,
            transaction,
            """
            SELECT director_id, tenant_id, workspace_id, status, starts_at, ends_at, revision
            FROM director.trials
            WHERE director_id = @director_id
            FOR UPDATE
            """,
            GuidParam("director_id", directorId));
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadTrial(reader) : null;
    }

    private static async Task<TrialRecordRow> InsertTrialAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid directorId,
        Guid tenantId,
        string status,
        CancellationToken ct)
    {
        await using (NpgsqlCommand insert = Command(
                         connection,
                         transaction,
                         """
                         INSERT INTO director.trials
                             (director_id, tenant_id, workspace_id, status,
                              starts_at, ends_at, revision)
                         VALUES (@director_id, @tenant_id, NULL, @status, NULL, NULL, 1)
                         ON CONFLICT (director_id) DO NOTHING
                         """,
                         GuidParam("director_id", directorId),
                         GuidParam("tenant_id", tenantId),
                         TextParam("status", status)))
        {
            await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        return await LockTrialAsync(connection, transaction, directorId, ct).ConfigureAwait(false)
            ?? throw new TrialAllocationConflictException(
                "TRIAL_RECORD_CONFLICT", "The trial record could not be established.");
    }

    private static async Task<Guid> InsertReviewAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid directorId,
        Guid tenantId,
        string reason,
        DateTimeOffset now,
        CancellationToken ct)
    {
        Guid reviewId = Guid.NewGuid();
        await using NpgsqlCommand insert = Command(
            connection,
            transaction,
            """
            INSERT INTO director.trial_reviews
                (id, director_id, tenant_id, status, reason, owner_message,
                 revision, created_at, decided_at)
            VALUES (@id, @director_id, @tenant_id, @status, @reason, NULL, 1, @created_at, NULL)
            """,
            GuidParam("id", reviewId),
            GuidParam("director_id", directorId),
            GuidParam("tenant_id", tenantId),
            TextParam("status", TrialReviewStatuses.Pending),
            TextParam("reason", reason),
            TimestampParam("created_at", now));
        await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return reviewId;
    }

    private static async Task<TrialReviewRecordRow?> LockPendingReviewAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid directorId,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = Command(
            connection,
            transaction,
            """
            SELECT id, director_id, tenant_id, status, reason, owner_message,
                   revision, created_at, decided_at
            FROM director.trial_reviews
            WHERE director_id = @director_id AND status = @status
            FOR UPDATE
            """,
            GuidParam("director_id", directorId),
            TextParam("status", TrialReviewStatuses.Pending));
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadReviewRow(reader) : null;
    }

    private static async Task<TrialReviewRecordRow?> LockReviewAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid reviewId,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = Command(
            connection,
            transaction,
            """
            SELECT id, director_id, tenant_id, status, reason, owner_message,
                   revision, created_at, decided_at
            FROM director.trial_reviews
            WHERE id = @id
            FOR UPDATE
            """,
            GuidParam("id", reviewId));
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadReviewRow(reader) : null;
    }

    private static async Task<TrialPoolRecordRow?> LockPoolWorkspaceAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid workspaceId,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = Command(
            connection,
            transaction,
            """
            SELECT workspace_id, generation, status, director_id, tenant_id,
                   credential_ref, storage_ref, revision
            FROM director.trial_workspaces
            WHERE workspace_id = @workspace_id
            FOR UPDATE
            """,
            GuidParam("workspace_id", workspaceId));
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadPool(reader) : null;
    }

    private static async Task TouchPoolRevisionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid workspaceId,
        CancellationToken ct)
    {
        await using NpgsqlCommand update = Command(
            connection,
            transaction,
            """
            UPDATE director.trial_workspaces
            SET revision = revision + 1
            WHERE workspace_id = @workspace_id
            """,
            GuidParam("workspace_id", workspaceId));
        await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task UpdateTrialStatusAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid directorId,
        string status,
        CancellationToken ct)
    {
        await using NpgsqlCommand update = Command(
            connection,
            transaction,
            """
            UPDATE director.trials
            SET status = @status, revision = revision + 1
            WHERE director_id = @director_id
            """,
            TextParam("status", status),
            GuidParam("director_id", directorId));
        await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<long?> LoadGenerationAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        Guid? workspaceId,
        CancellationToken ct)
    {
        if (workspaceId is null)
        {
            return null;
        }

        await using NpgsqlCommand command = Command(
            connection,
            transaction,
            "SELECT generation FROM director.trial_workspaces WHERE workspace_id = @workspace_id",
            GuidParam("workspace_id", workspaceId.Value));
        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return scalar is null or DBNull ? null : Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
    }

    private static async Task<TrialAssignmentRecordRow?> LockAssignmentCandidateAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid directorId,
        Guid tenantId,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = Command(
            connection,
            transaction,
            """
            SELECT status, ends_at, starts_at
            FROM director.assignments
            WHERE director_id = @director_id AND tenant_id = @tenant_id
            ORDER BY version DESC, id DESC
            LIMIT 1
            FOR UPDATE
            """,
            GuidParam("director_id", directorId),
            GuidParam("tenant_id", tenantId));
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new TrialAssignmentRecordRow(
            reader.GetFieldValue<string>(0), ReadNullableTimestamp(reader, 1), ReadNullableTimestamp(reader, 2));
    }

    private static async Task<TrialAssignmentRecordRow?> ReadAssignmentAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid directorId,
        Guid tenantId,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = Command(
            connection,
            transaction,
            """
            SELECT status, ends_at, starts_at
            FROM director.assignments
            WHERE director_id = @director_id AND tenant_id = @tenant_id
            ORDER BY version DESC, id DESC
            LIMIT 1
            """,
            GuidParam("director_id", directorId),
            GuidParam("tenant_id", tenantId));
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new TrialAssignmentRecordRow(
            reader.GetFieldValue<string>(0), ReadNullableTimestamp(reader, 1), ReadNullableTimestamp(reader, 2));
    }

    private static async Task InsertEventAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid actorId,
        Guid resourceId,
        string kind,
        DateTimeOffset occurredAt,
        CancellationToken ct)
    {
        await using NpgsqlCommand insert = Command(
            connection,
            transaction,
            """
            INSERT INTO director.events (id, actor_id, resource_id, kind, occurred_at)
            VALUES (@id, @actor_id, @resource_id, @kind, @occurred_at)
            """,
            GuidParam("id", Guid.NewGuid()),
            GuidParam("actor_id", actorId),
            GuidParam("resource_id", resourceId),
            TextParam("kind", kind),
            TimestampParam("occurred_at", occurredAt));
        await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------
    // Validation and payload parsing.
    // ------------------------------------------------------------------

    private static (string Outcome, string? Message) ParseDecisionPayload(string action, string payload)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(payload);
        }
        catch (JsonException)
        {
            throw new TrialAllocationValidationException(
                "TRIAL_DECISION_PAYLOAD_INVALID", "The decision payload must be a JSON object.");
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("outcome", out JsonElement outcomeElement)
                || outcomeElement.ValueKind != JsonValueKind.String)
            {
                throw new TrialAllocationValidationException(
                    "TRIAL_DECISION_PAYLOAD_INVALID",
                    "The decision payload must carry a string outcome.");
            }

            string outcome = outcomeElement.GetString() ?? string.Empty;
            if (!string.Equals(outcome, action, StringComparison.Ordinal))
            {
                throw new TrialAllocationValidationException(
                    "TRIAL_DECISION_PAYLOAD_ACTION_MISMATCH",
                    "The decision payload outcome does not match the decision action.");
            }

            string? message = null;
            if (root.TryGetProperty("message", out JsonElement messageElement)
                && messageElement.ValueKind != JsonValueKind.Null)
            {
                if (messageElement.ValueKind != JsonValueKind.String)
                {
                    throw new TrialAllocationValidationException(
                        "TRIAL_DECISION_PAYLOAD_INVALID",
                        "The decision payload message must be a string.");
                }

                message = messageElement.GetString()?.Trim();
                if (string.IsNullOrEmpty(message))
                {
                    message = null;
                }
                else if (message.Length > MaxOwnerMessageLength)
                {
                    throw new TrialAllocationValidationException(
                        "TRIAL_DECISION_MESSAGE_INVALID",
                        "The decision message is too long.");
                }
            }

            if ((outcome == TrialReviewActions.Denied || outcome == TrialReviewActions.Suspended)
                && message is null)
            {
                throw new TrialAllocationValidationException(
                    "TRIAL_DECISION_MESSAGE_REQUIRED",
                    "A denial or suspension requires a message declared to the director.");
            }

            return (outcome, message);
        }
    }

    private static string RequireReference(string? value, string code)
    {
        string trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length is < 1 or > MaxReferenceLength)
        {
            throw new TrialAllocationValidationException(
                code, "The reference must be 1 to 256 characters.");
        }

        return trimmed;
    }

    private static string RequireReason(string? reason)
    {
        string trimmed = reason?.Trim() ?? string.Empty;
        if (trimmed.Length is < 1 or > MaxReasonLength)
        {
            throw new TrialAllocationValidationException(
                "TRIAL_REVIEW_REASON_INVALID",
                "A review reason of 1 to 1000 characters is required.");
        }

        return trimmed;
    }

    private static void RequireSubject(Guid directorId, Guid tenantId)
    {
        if (directorId == Guid.Empty || tenantId == Guid.Empty)
        {
            throw new TrialAllocationValidationException(
                "TRIAL_SUBJECT_REQUIRED", "A director and a school are required.");
        }
    }

    private static bool IsAssignmentCurrent(TrialAssignmentRecordRow? assignment, DateTimeOffset now) =>
        assignment is not null
        && (assignment.StartsAt is null || now >= assignment.StartsAt.Value)
        && (string.Equals(assignment.Status, VerifiedAssignmentStatus, StringComparison.Ordinal)
            || string.Equals(assignment.Status, ActiveAssignmentStatus, StringComparison.Ordinal)
            || string.Equals(assignment.Status, EndingAssignmentStatus, StringComparison.Ordinal))
        && (assignment.EndsAt is null || now < assignment.EndsAt.Value);

    // ------------------------------------------------------------------
    // Row mapping and small helpers.
    // ------------------------------------------------------------------

    private sealed record TrialAssignmentRecordRow(string Status, DateTimeOffset? EndsAt, DateTimeOffset? StartsAt);

    private sealed class TrialRecordRow
    {
        internal required Guid DirectorId { get; init; }
        internal required Guid TenantId { get; init; }
        internal Guid? WorkspaceId { get; set; }
        internal string Status { get; set; } = string.Empty;
        internal DateTimeOffset? StartsAt { get; init; }
        internal DateTimeOffset? EndsAt { get; init; }
        internal long Revision { get; set; }
    }

    private sealed class TrialPoolRecordRow
    {
        internal required Guid WorkspaceId { get; init; }
        internal required long Generation { get; init; }
        internal required string Status { get; init; }
        internal Guid? DirectorId { get; init; }
        internal Guid? TenantId { get; init; }
        internal required string CredentialRef { get; init; }
        internal required string StorageRef { get; init; }
        internal required long Revision { get; init; }
    }

    private sealed class TrialReviewRecordRow
    {
        internal required Guid Id { get; init; }
        internal required Guid DirectorId { get; init; }
        internal required Guid TenantId { get; init; }
        internal string Status { get; set; } = string.Empty;
        internal string Reason { get; set; } = string.Empty;
        internal string? OwnerMessage { get; set; }
        internal long Revision { get; set; }
        internal required DateTimeOffset CreatedAt { get; init; }
        internal DateTimeOffset? DecidedAt { get; set; }
    }

    private static TrialRecordRow ReadTrial(NpgsqlDataReader reader) => new()
    {
        DirectorId = reader.GetFieldValue<Guid>(0),
        TenantId = reader.GetFieldValue<Guid>(1),
        WorkspaceId = ReadNullableGuid(reader, 2),
        Status = reader.GetFieldValue<string>(3),
        StartsAt = ReadNullableTimestamp(reader, 4),
        EndsAt = ReadNullableTimestamp(reader, 5),
        Revision = reader.GetFieldValue<long>(6),
    };

    private static TrialPoolRecordRow ReadPool(NpgsqlDataReader reader) => new()
    {
        WorkspaceId = reader.GetFieldValue<Guid>(0),
        Generation = reader.GetFieldValue<long>(1),
        Status = reader.GetFieldValue<string>(2),
        DirectorId = ReadNullableGuid(reader, 3),
        TenantId = ReadNullableGuid(reader, 4),
        CredentialRef = reader.GetFieldValue<string>(5),
        StorageRef = reader.GetFieldValue<string>(6),
        Revision = reader.GetFieldValue<long>(7),
    };

    private static TrialReviewRecordRow ReadReviewRow(NpgsqlDataReader reader) => new()
    {
        Id = reader.GetFieldValue<Guid>(0),
        DirectorId = reader.GetFieldValue<Guid>(1),
        TenantId = reader.GetFieldValue<Guid>(2),
        Status = reader.GetFieldValue<string>(3),
        Reason = reader.GetFieldValue<string>(4),
        OwnerMessage = ReadNullableText(reader, 5),
        Revision = reader.GetFieldValue<long>(6),
        CreatedAt = reader.GetFieldValue<DateTimeOffset>(7),
        DecidedAt = ReadNullableTimestamp(reader, 8),
    };

    private static TrialReviewState ReadReview(NpgsqlDataReader reader) => ToState(ReadReviewRow(reader));

    private static TrialWorkspaceState ToState(TrialRecordRow trial, long? generation) => new(
        trial.DirectorId,
        trial.TenantId,
        trial.WorkspaceId,
        trial.Status,
        trial.StartsAt,
        trial.EndsAt,
        trial.Revision,
        generation);

    private static TrialReviewState ToState(TrialReviewRecordRow review) => new(
        review.Id,
        review.DirectorId,
        review.TenantId,
        review.Status,
        review.Reason,
        review.OwnerMessage,
        review.Revision,
        review.CreatedAt,
        review.DecidedAt);

    private static Guid? ReadNullableGuid(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<Guid>(ordinal);

    private static long? ReadNullableLong(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<long>(ordinal);

    private static string? ReadNullableText(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<string>(ordinal);

    private static DateTimeOffset? ReadNullableTimestamp(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<DateTimeOffset>(ordinal);

    private static async Task<NpgsqlConnection> OpenConnectionAsync(
        NpgsqlDataSource dataSource, CancellationToken ct)
    {
        NpgsqlConnection connection = dataSource.CreateConnection();
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static NpgsqlCommand Command(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        string sql,
        params NpgsqlParameter[] parameters)
    {
        var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddRange(parameters);
        return command;
    }

    private static NpgsqlParameter GuidParam(string name, Guid value) =>
        new(name, NpgsqlDbType.Uuid) { Value = value };

    private static NpgsqlParameter TextParam(string name, string value) =>
        new(name, NpgsqlDbType.Text) { Value = value };

    private static NpgsqlParameter NullableTextParam(string name, string? value) =>
        new(name, NpgsqlDbType.Text) { Value = value is null ? DBNull.Value : value };

    private static NpgsqlParameter TimestampParam(string name, DateTimeOffset value) =>
        new(name, NpgsqlDbType.TimestampTz) { Value = value };
}
