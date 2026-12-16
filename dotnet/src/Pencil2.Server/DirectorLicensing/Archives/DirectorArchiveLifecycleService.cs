using System.Globalization;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>HTTP-shaped outcome of an archive service call: status code plus exactly one payload record.</summary>
internal sealed record DirectorArchiveHttpOutcome(
    int StatusCode,
    string ReasonCode,
    DirectorArchiveResponse? Archive = null,
    DirectorArchiveDecisionResponse? Decision = null,
    DirectorArchivePurgePlanResponse? Plan = null,
    string? Message = null);

/// <summary>
/// Unit 15 archive lifecycle (contracts sections 5-9): real PostgreSQL state transitions on the
/// parent-owned <c>director.archives</c> row created by unit 14 in Archiving, plus its hold/claim/
/// purge detail tables. HTTP owner decisions run on the Owner connection inside one transaction
/// with <see cref="IOwnerSessions.ConsumeAsync"/>; eligibility facts are read on the Entitlements
/// connection; reads for the owner page use Reports. Lifecycle methods take the caller's
/// <see cref="NpgsqlDataSource"/> and never delete anything themselves: physical purge execution
/// belongs to an external executor port that this unit does not register.
/// </summary>
internal sealed class DirectorArchiveLifecycleService
{
    private const string ArchiveResource = "archives";
    private const int MaxReasonLength = 500;
    private const int MaxErrorLength = 500;

    private readonly DirectorDatabase _database;
    private readonly IOwnerSessions _ownerSessions;
    private readonly TimeProvider _clock;
    private readonly DirectorArchiveOptions _options;
    private readonly IDirectorArchiveExternalProof? _externalProof;
    private readonly IDirectorArchivePurgeExecutor? _purgeExecutor;

    internal DirectorArchiveLifecycleService(
        DirectorDatabase database,
        IOwnerSessions ownerSessions,
        TimeProvider clock,
        DirectorArchiveOptions options,
        IDirectorArchiveExternalProof? externalProof = null,
        IDirectorArchivePurgeExecutor? purgeExecutor = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(ownerSessions);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(options);
        _database = database;
        _ownerSessions = ownerSessions;
        _clock = clock;
        _options = options;
        _externalProof = externalProof;
        _purgeExecutor = purgeExecutor;
    }

    private DateTimeOffset NowUtc => _clock.GetUtcNow().ToUniversalTime();

    // ---------------------------------------------------------------- lifecycle (worker) API

    /// <summary>Reads one archive with its effective (computed) status, open hold and active claim.</summary>
    internal async Task<DirectorArchiveResponse?> GetAsync(NpgsqlDataSource source, Guid archiveId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        ct.ThrowIfCancellationRequested();
        await using NpgsqlConnection connection = await source.OpenConnectionAsync(ct).ConfigureAwait(false);
        DirectorArchiveSnapshot? snapshot = await LoadArchiveAsync(connection, null, archiveId, forUpdate: false, ct).ConfigureAwait(false);
        return snapshot is null ? null : await ToResponseAsync(connection, null, snapshot, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Archiving -> Sealed once the manifest integrity check passed; a failed check moves the row
    /// to Hold (previous Archiving) instead of sealing unverified content.
    /// </summary>
    internal async Task<DirectorArchiveTransitionResult> SealAsync(
        NpgsqlDataSource source,
        Guid archiveId,
        long expectedRevision,
        string manifestRef,
        bool integrityOk,
        DateTimeOffset? holdReviewDueAtUtc,
        CancellationToken ct,
        Guid? actorId = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (string.IsNullOrWhiteSpace(manifestRef))
        {
            throw new ArgumentException("Manifest reference must not be empty.", nameof(manifestRef));
        }

        if (expectedRevision < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(expectedRevision), expectedRevision, "Expected revision must be at least 1.");
        }

        if (!integrityOk && holdReviewDueAtUtc is null)
        {
            throw new ArgumentException("A hold review due time is required when the integrity check failed.", nameof(holdReviewDueAtUtc));
        }

        ct.ThrowIfCancellationRequested();
        await using NpgsqlConnection connection = await source.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        DirectorArchiveSnapshot? snapshot = await LoadArchiveAsync(connection, transaction, archiveId, forUpdate: true, ct).ConfigureAwait(false);
        DirectorArchiveTransitionResult? failure = CheckRevision(snapshot, archiveId, expectedRevision, out DirectorArchiveSnapshot locked);
        if (failure is not null)
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return failure;
        }

        if (!string.Equals(locked.Status, DirectorArchiveStatuses.Archiving, StringComparison.Ordinal))
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return Failed(DirectorArchiveReasonCodes.InvalidStatusTransition, locked);
        }

        DateTimeOffset now = NowUtc;
        long newRevision;
        string toStatus;
        string reasonCode;
        if (integrityOk)
        {
            newRevision = await TransitionAsync(connection, transaction, locked, DirectorArchiveStatuses.Sealed, manifestRef: manifestRef.Trim(), claimId: null, ct).ConfigureAwait(false);
            toStatus = DirectorArchiveStatuses.Sealed;
            reasonCode = DirectorArchiveReasonCodes.Applied;
            await AppendEventAsync(connection, transaction, locked, DirectorArchiveStatuses.Archiving, toStatus, actorId, "IntegrityVerified", now, newRevision, ct).ConfigureAwait(false);
        }
        else
        {
            await InsertHoldAsync(connection, transaction, locked, DirectorArchiveReasonCodes.IntegrityCheckFailed, holdReviewDueAtUtc!.Value, actorId, now, ct).ConfigureAwait(false);
            newRevision = await TransitionAsync(connection, transaction, locked, DirectorArchiveStatuses.Hold, manifestRef: null, claimId: null, ct).ConfigureAwait(false);
            toStatus = DirectorArchiveStatuses.Hold;
            reasonCode = DirectorArchiveReasonCodes.IntegrityCheckFailed;
            await AppendEventAsync(connection, transaction, locked, DirectorArchiveStatuses.Archiving, toStatus, actorId, reasonCode, now, newRevision, ct).ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return new DirectorArchiveTransitionResult(true, reasonCode, toStatus, newRevision);
    }

    /// <summary>
    /// Worker sealing pass over all <c>Archiving</c> rows: verifies physical integrity through
    /// <paramref name="sealVerifier"/> and seals verified archives into <c>Sealed</c>. Transient
    /// dependency unavailability leaves the row in <c>Archiving</c> so the next run resumes; an
    /// explicit integrity failure moves the row to <c>Hold</c> (<c>IntegrityCheckFailed</c>).
    /// </summary>
    internal async Task<DirectorArchiveSealPassResult> SealPendingAsync(
        NpgsqlDataSource source,
        IDirectorArchiveSealVerifier sealVerifier,
        DateTimeOffset holdReviewDueAtUtc,
        CancellationToken ct,
        int maxArchives = 100)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(sealVerifier);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxArchives);
        ct.ThrowIfCancellationRequested();

        var pending = new List<DirectorArchiveSnapshot>();
        await using (NpgsqlConnection connection = await source.OpenConnectionAsync(ct).ConfigureAwait(false))
        await using (NpgsqlCommand command = new(
            """
            SELECT id, tenant_id, generation, cutoff, purge_at, status, revision, claim_id, manifest_ref
            FROM director.archives
            WHERE status = 'Archiving'
            ORDER BY cutoff, id
            LIMIT @max_archives
            """, connection))
        {
            command.Parameters.Add(new NpgsqlParameter("max_archives", NpgsqlDbType.Integer) { Value = maxArchives });
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                pending.Add(new DirectorArchiveSnapshot(
                    reader.GetGuid(0),
                    reader.GetGuid(1),
                    reader.GetInt64(2),
                    reader.GetFieldValue<DateTimeOffset>(3).ToUniversalTime(),
                    reader.GetFieldValue<DateTimeOffset>(4).ToUniversalTime(),
                    reader.GetString(5),
                    reader.GetInt64(6),
                    reader.IsDBNull(7) ? null : reader.GetGuid(7),
                    reader.IsDBNull(8) ? null : reader.GetString(8)));
            }
        }

        int sealedCount = 0;
        int heldCount = 0;
        int deferredCount = 0;
        var sealedTenants = new List<Guid>();

        foreach (DirectorArchiveSnapshot archive in pending)
        {
            DirectorArchiveSealVerificationResult verification =
                await sealVerifier.VerifyAndBuildManifestAsync(archive, ct).ConfigureAwait(false);
            if (!verification.IsReady)
            {
                deferredCount++;
                continue;
            }

            if (verification.IntegrityVerified && !string.IsNullOrWhiteSpace(verification.ManifestRef))
            {
                DirectorArchiveTransitionResult sealedResult = await SealAsync(
                    source,
                    archive.Id,
                    archive.Revision,
                    verification.ManifestRef.Trim(),
                    integrityOk: true,
                    holdReviewDueAtUtc: null,
                    ct).ConfigureAwait(false);
                if (sealedResult.Applied && string.Equals(sealedResult.Status, DirectorArchiveStatuses.Sealed, StringComparison.Ordinal))
                {
                    sealedCount++;
                    sealedTenants.Add(archive.TenantId);
                }
            }
            else
            {
                string fallbackRef = string.IsNullOrWhiteSpace(verification.ManifestRef)
                    ? string.Create(CultureInfo.InvariantCulture, $"integrity-failed:{archive.Id:N}:g{archive.Generation}")
                    : verification.ManifestRef.Trim();
                DirectorArchiveTransitionResult holdResult = await SealAsync(
                    source,
                    archive.Id,
                    archive.Revision,
                    fallbackRef,
                    integrityOk: false,
                    holdReviewDueAtUtc: holdReviewDueAtUtc,
                    ct).ConfigureAwait(false);
                if (holdResult.Applied && string.Equals(holdResult.Status, DirectorArchiveStatuses.Hold, StringComparison.Ordinal))
                {
                    heldCount++;
                }
            }
        }

        return new DirectorArchiveSealPassResult(sealedCount, heldCount, deferredCount, sealedTenants);
    }

    /// <summary>
    /// Worker hold (any pre-purge state -> Hold). The service-level home of blockers such as an
    /// unsettled pre-deadline payment: the archive stays closed, gains no access, and its deadline
    /// is never extended; the sweep and purge planning both honour the open hold.
    /// </summary>
    internal async Task<DirectorArchiveTransitionResult> HoldAsync(
        NpgsqlDataSource source,
        Guid archiveId,
        long expectedRevision,
        string reason,
        DateTimeOffset reviewDueAtUtc,
        CancellationToken ct,
        Guid? actorId = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ValidateHoldInputs(expectedRevision, reason);
        ct.ThrowIfCancellationRequested();
        await using NpgsqlConnection connection = await source.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        DirectorArchiveSnapshot? snapshot = await LoadArchiveAsync(connection, transaction, archiveId, forUpdate: true, ct).ConfigureAwait(false);
        DirectorArchiveTransitionResult? failure = CheckRevision(snapshot, archiveId, expectedRevision, out DirectorArchiveSnapshot locked);
        if (failure is not null)
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return failure;
        }

        if (!IsHoldable(locked.Status))
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return Failed(
                string.Equals(locked.Status, DirectorArchiveStatuses.Hold, StringComparison.Ordinal)
                    ? DirectorArchiveReasonCodes.AlreadyHeld
                    : DirectorArchiveReasonCodes.InvalidStatusTransition,
                locked);
        }

        long newRevision = await ApplyHoldAsync(connection, transaction, locked, reason.Trim(), reviewDueAtUtc.ToUniversalTime(), actorId, NowUtc, ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return new DirectorArchiveTransitionResult(true, DirectorArchiveReasonCodes.Applied, DirectorArchiveStatuses.Hold, newRevision);
    }

    /// <summary>
    /// Sealed -> Reserved for a proven successor claim. Eligibility is re-read from the registry
    /// inside the same transaction; both proof instants must be strictly before purge_at. A claim
    /// proven before the deadline stays reserved even when execution finishes after it.
    /// </summary>
    internal async Task<DirectorArchiveTransitionResult> ReserveAsync(
        NpgsqlDataSource source,
        Guid archiveId,
        long expectedRevision,
        DirectorArchiveClaimInput input,
        CancellationToken ct,
        Guid? actorId = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(input);
        if (expectedRevision < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(expectedRevision), expectedRevision, "Expected revision must be at least 1.");
        }

        ct.ThrowIfCancellationRequested();
        await using NpgsqlConnection connection = await source.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        DirectorArchiveSnapshot? snapshot = await LoadArchiveAsync(connection, transaction, archiveId, forUpdate: true, ct).ConfigureAwait(false);
        DirectorArchiveTransitionResult? failure = CheckRevision(snapshot, archiveId, expectedRevision, out DirectorArchiveSnapshot locked);
        if (failure is not null)
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return failure;
        }

        if (!string.Equals(locked.Status, DirectorArchiveStatuses.Sealed, StringComparison.Ordinal))
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return Failed(DirectorArchiveReasonCodes.InvalidStatusTransition, locked);
        }

        DirectorArchiveEligibilitySnapshot? eligibility = await LoadEligibilityAsync(connection, transaction, input.AssignmentId, input.DirectorId, ct).ConfigureAwait(false);
        if (eligibility is null)
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return Failed(DirectorArchiveReasonCodes.AssignmentNotVerifiedAtProof, locked);
        }

        (bool applied, string reasonCode, Guid? claimId, long newRevision) = await ApplyReserveAsync(
            connection, transaction, locked, eligibility, input, actorId, NowUtc, ct).ConfigureAwait(false);
        if (!applied)
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return Failed(reasonCode, locked);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return new DirectorArchiveTransitionResult(true, reasonCode, DirectorArchiveStatuses.Reserved, newRevision, claimId);
    }

    /// <summary>
    /// Reserved -> Restoring in a destination that is not user-visible. Generation and manifest must
    /// match exactly and the external revocation checkpoint must verify; entitlement conflicts and
    /// generation/manifest mismatches move the archive to Hold for owner review instead of restoring.
    /// </summary>
    internal async Task<DirectorArchiveTransitionResult> BeginRestoreAsync(
        NpgsqlDataSource source,
        Guid archiveId,
        long expectedRevision,
        long expectedGeneration,
        string expectedManifestRef,
        string revocationCheckpointRef,
        DateTimeOffset holdReviewDueAtUtc,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (string.IsNullOrWhiteSpace(expectedManifestRef) || string.IsNullOrWhiteSpace(revocationCheckpointRef))
        {
            throw new ArgumentException("Expected manifest and revocation checkpoint references must not be empty.");
        }

        if (expectedRevision < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(expectedRevision), expectedRevision, "Expected revision must be at least 1.");
        }

        ct.ThrowIfCancellationRequested();

        // Preliminary read (no lock) only to run the external proof check outside any transaction.
        DirectorArchiveSnapshot? preliminary;
        DirectorArchiveClaimRow? preliminaryClaim;
        await using (NpgsqlConnection readConnection = await source.OpenConnectionAsync(ct).ConfigureAwait(false))
        {
            preliminary = await LoadArchiveAsync(readConnection, null, archiveId, forUpdate: false, ct).ConfigureAwait(false);
            preliminaryClaim = preliminary?.ClaimId is { } claimId
                ? await LoadClaimByIdAsync(readConnection, null, claimId, ct).ConfigureAwait(false)
                : null;
        }

        if (preliminary is null)
        {
            return new DirectorArchiveTransitionResult(false, DirectorArchiveReasonCodes.ArchiveNotFound, null, null);
        }

        bool proofPreliminarilyUsable = string.Equals(preliminary.Status, DirectorArchiveStatuses.Reserved, StringComparison.Ordinal)
            && preliminaryClaim is not null
            && preliminary.Generation == expectedGeneration
            && string.Equals(preliminary.ManifestRef, expectedManifestRef.Trim(), StringComparison.Ordinal);
        if (proofPreliminarilyUsable && !await VerifyRevocationAsync(preliminary.TenantId, preliminary.Generation, revocationCheckpointRef.Trim(), ct).ConfigureAwait(false))
        {
            return Failed(DirectorArchiveReasonCodes.ExternalProofMissingOrRejected, preliminary);
        }

        await using NpgsqlConnection connection = await source.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        DirectorArchiveSnapshot? snapshot = await LoadArchiveAsync(connection, transaction, archiveId, forUpdate: true, ct).ConfigureAwait(false);
        DirectorArchiveTransitionResult? failure = CheckRevision(snapshot, archiveId, expectedRevision, out DirectorArchiveSnapshot locked);
        if (failure is not null)
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return failure;
        }

        DateTimeOffset now = NowUtc;
        if (!string.Equals(locked.Status, DirectorArchiveStatuses.Reserved, StringComparison.Ordinal))
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return Failed(DirectorArchiveReasonCodes.InvalidStatusTransition, locked);
        }

        DirectorArchiveClaimRow? claim = locked.ClaimId is { } lockedClaimId
            ? await LoadClaimByIdAsync(connection, transaction, lockedClaimId, ct).ConfigureAwait(false)
            : null;
        bool generationOrManifestMismatch = claim is null
            || locked.Generation != expectedGeneration
            || claim.Generation != expectedGeneration
            || !string.Equals(locked.ManifestRef, expectedManifestRef.Trim(), StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(locked.ManifestRef);
        if (generationOrManifestMismatch)
        {
            return await MoveToHoldAsync(connection, transaction, locked, DirectorArchiveReasonCodes.ManifestOrGenerationMismatch, holdReviewDueAtUtc, now, ct).ConfigureAwait(false);
        }

        DirectorArchiveEligibilitySnapshot? eligibility = await LoadEligibilityAsync(connection, transaction, claim!.AssignmentId, claim.DirectorId, ct).ConfigureAwait(false);
        if (eligibility is null)
        {
            return await MoveToHoldAsync(connection, transaction, locked, DirectorArchiveReasonCodes.EntitlementConflictAtRestore, holdReviewDueAtUtc, now, ct).ConfigureAwait(false);
        }

        (bool eligible, string eligibilityCode) = DirectorArchiveRules.EvaluateRestoreEligibility(
            eligibility, claim.DirectorId, locked.TenantId, now);
        if (!eligible)
        {
            return await MoveToHoldAsync(connection, transaction, locked, eligibilityCode, holdReviewDueAtUtc, now, ct).ConfigureAwait(false);
        }

        if (!proofPreliminarilyUsable)
        {
            // The preliminary read raced a state change; the external proof was never verified for
            // this attempt, so fail closed without touching the row.
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return Failed(DirectorArchiveReasonCodes.ExternalProofMissingOrRejected, locked);
        }

        await using (NpgsqlCommand updateClaim = new(
            """
            UPDATE director.archive_claims
            SET status = 'Restoring', revocation_checkpoint_ref = @checkpoint_ref, updated_at = @now
            WHERE id = @claim_id AND status = 'Reserved'
            """, connection, transaction))
        {
            updateClaim.Parameters.Add(new NpgsqlParameter("checkpoint_ref", NpgsqlDbType.Text) { Value = revocationCheckpointRef.Trim() });
            updateClaim.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = now });
            updateClaim.Parameters.Add(new NpgsqlParameter("claim_id", NpgsqlDbType.Uuid) { Value = claim.Id });
            await updateClaim.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        long newRevision = await TransitionAsync(connection, transaction, locked, DirectorArchiveStatuses.Restoring, manifestRef: null, claimId: null, ct).ConfigureAwait(false);
        await AppendEventAsync(connection, transaction, locked, DirectorArchiveStatuses.Reserved, DirectorArchiveStatuses.Restoring, null, DirectorArchiveReasonCodes.Applied, now, newRevision, ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return new DirectorArchiveTransitionResult(true, DirectorArchiveReasonCodes.Applied, DirectorArchiveStatuses.Restoring, newRevision, claim.Id);
    }

    /// <summary>
    /// Restoring -> Restored after the stored revocation checkpoint verifies again and the
    /// generation/manifest still match. Cancels any planned purge of the restored content; office
    /// accounts stay suspended until re-approved one by one (unit 13/14 surface, not this unit).
    /// </summary>
    internal async Task<DirectorArchiveTransitionResult> CompleteRestoreAsync(
        NpgsqlDataSource source,
        Guid archiveId,
        long expectedRevision,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (expectedRevision < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(expectedRevision), expectedRevision, "Expected revision must be at least 1.");
        }

        ct.ThrowIfCancellationRequested();
        DirectorArchiveSnapshot? preliminary;
        DirectorArchiveClaimRow? preliminaryClaim;
        await using (NpgsqlConnection readConnection = await source.OpenConnectionAsync(ct).ConfigureAwait(false))
        {
            preliminary = await LoadArchiveAsync(readConnection, null, archiveId, forUpdate: false, ct).ConfigureAwait(false);
            preliminaryClaim = preliminary?.ClaimId is { } claimId
                ? await LoadClaimByIdAsync(readConnection, null, claimId, ct).ConfigureAwait(false)
                : null;
        }

        if (preliminary is null)
        {
            return new DirectorArchiveTransitionResult(false, DirectorArchiveReasonCodes.ArchiveNotFound, null, null);
        }

        bool checkpointUsable = preliminaryClaim is not null
            && string.Equals(preliminaryClaim.Status, DirectorArchiveStatuses.Restoring, StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(preliminaryClaim.RevocationCheckpointRef);
        if (checkpointUsable
            && !await VerifyRevocationAsync(preliminary.TenantId, preliminary.Generation, preliminaryClaim!.RevocationCheckpointRef!, ct).ConfigureAwait(false))
        {
            return Failed(DirectorArchiveReasonCodes.ExternalProofMissingOrRejected, preliminary);
        }

        await using NpgsqlConnection connection = await source.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        DirectorArchiveSnapshot? snapshot = await LoadArchiveAsync(connection, transaction, archiveId, forUpdate: true, ct).ConfigureAwait(false);
        DirectorArchiveTransitionResult? failure = CheckRevision(snapshot, archiveId, expectedRevision, out DirectorArchiveSnapshot locked);
        if (failure is not null)
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return failure;
        }

        if (!string.Equals(locked.Status, DirectorArchiveStatuses.Restoring, StringComparison.Ordinal))
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return Failed(DirectorArchiveReasonCodes.InvalidStatusTransition, locked);
        }

        DirectorArchiveClaimRow? claim = locked.ClaimId is { } lockedClaimId
            ? await LoadClaimByIdAsync(connection, transaction, lockedClaimId, ct).ConfigureAwait(false)
            : null;
        if (claim is null
            || !string.Equals(claim.Status, DirectorArchiveStatuses.Restoring, StringComparison.Ordinal)
            || claim.Generation != locked.Generation
            || claim.TenantId != locked.TenantId
            || string.IsNullOrWhiteSpace(locked.ManifestRef)
            || !checkpointUsable)
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return Failed(DirectorArchiveReasonCodes.ManifestOrGenerationMismatch, locked);
        }

        DateTimeOffset now = NowUtc;
        long newRevision = await TransitionAsync(connection, transaction, locked, DirectorArchiveStatuses.Restored, manifestRef: null, claimId: null, ct).ConfigureAwait(false);
        await using (NpgsqlCommand updateClaim = new(
            "UPDATE director.archive_claims SET status = 'Restored', updated_at = @now WHERE id = @claim_id",
            connection, transaction))
        {
            updateClaim.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = now });
            updateClaim.Parameters.Add(new NpgsqlParameter("claim_id", NpgsqlDbType.Uuid) { Value = claim.Id });
            await updateClaim.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (NpgsqlCommand cancelPlan = new(
            """
            UPDATE director.archive_purge_records
            SET status = 'Cancelled', updated_at = @now
            WHERE archive_id = @archive_id AND status = 'Planned'
            """, connection, transaction))
        {
            cancelPlan.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = now });
            cancelPlan.Parameters.Add(new NpgsqlParameter("archive_id", NpgsqlDbType.Uuid) { Value = locked.Id });
            await cancelPlan.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await AppendEventAsync(connection, transaction, locked, DirectorArchiveStatuses.Restoring, DirectorArchiveStatuses.Restored, null, DirectorArchiveReasonCodes.Applied, now, newRevision, ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return new DirectorArchiveTransitionResult(true, DirectorArchiveReasonCodes.Applied, DirectorArchiveStatuses.Restored, newRevision, claim.Id);
    }

    /// <summary>
    /// Due sweep: in a single transaction, locks <c>Sealed</c> rows without active claims or open
    /// holds, re-checks verified successor assignments, paid licences and proof timestamps strictly
    /// before <c>purge_at</c> (auto-reserving proven pre-deadline rights even when the worker runs
    /// late), places pre-deadline unsettled payments or pending requests on <c>Hold</c>, and moves
    /// remaining overdue rows to <c>PurgePending</c> (and <c>PurgeOverdue</c> when purge execution is
    /// disabled). The stored <c>purge_at</c> (= cutoff + 90 * 24h) is never extended.
    /// </summary>
    internal async Task<DirectorArchiveSweepResult> SweepDueAsync(NpgsqlDataSource source, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        ct.ThrowIfCancellationRequested();
        await using NpgsqlConnection connection = await source.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        DateTimeOffset now = NowUtc;

        OptionalDirectorTables optionalTables = await ProbeOptionalTablesAsync(connection, transaction, ct).ConfigureAwait(false);

        var sealedCandidates = new List<DirectorArchiveSnapshot>();
        await using (NpgsqlCommand lockSealed = new(
            """
            SELECT a.id, a.tenant_id, a.generation, a.cutoff, a.purge_at, a.status, a.revision, a.claim_id, a.manifest_ref
            FROM director.archives a
            WHERE a.status = 'Sealed'
              AND a.claim_id IS NULL
              AND NOT EXISTS (
                    SELECT 1 FROM director.archive_holds h
                    WHERE h.archive_id = a.id AND h.released_at IS NULL)
            ORDER BY a.purge_at, a.id
            FOR UPDATE OF a
            """, connection, transaction))
        {
            await using NpgsqlDataReader reader = await lockSealed.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                sealedCandidates.Add(new DirectorArchiveSnapshot(
                    reader.GetGuid(0),
                    reader.GetGuid(1),
                    reader.GetInt64(2),
                    reader.GetFieldValue<DateTimeOffset>(3).ToUniversalTime(),
                    reader.GetFieldValue<DateTimeOffset>(4).ToUniversalTime(),
                    reader.GetString(5),
                    reader.GetInt64(6),
                    reader.IsDBNull(7) ? null : reader.GetGuid(7),
                    reader.IsDBNull(8) ? null : reader.GetString(8)));
            }
        }

        int becameReserved = 0;
        int becameHold = 0;
        int becamePending = 0;
        int becameOverdue = 0;

        foreach (DirectorArchiveSnapshot locked in sealedCandidates)
        {
            (List<DirectorArchiveRules.DeadlineSuccessorCandidate> successors, bool hasPendingPayment, bool hasPendingRequest) =
                await LoadDeadlineContextAsync(connection, transaction, locked, optionalTables, ct).ConfigureAwait(false);

            DirectorArchiveRules.DeadlineDisposition disposition = DirectorArchiveRules.EvaluateDeadlineDisposition(
                locked, now, successors, hasPendingPayment, hasPendingRequest);

            switch (disposition.Kind)
            {
                case DirectorArchiveRules.DeadlineDispositionKind.Reserve:
                    DirectorArchiveRules.DeadlineSuccessorCandidate matched = disposition.MatchedSuccessor!;
                    var claimInput = new DirectorArchiveClaimInput(
                        matched.Eligibility.DirectorId,
                        matched.Eligibility.AssignmentId,
                        matched.Eligibility.LicenseRevision!.Value,
                        matched.AssignmentProvenAtUtc,
                        matched.LicenseProvenAtUtc);
                    (bool applied, _, _, _) = await ApplyReserveAsync(
                        connection, transaction, locked, matched.Eligibility, claimInput, actorId: null, now, ct)
                        .ConfigureAwait(false);
                    if (applied)
                    {
                        becameReserved++;
                    }

                    break;

                case DirectorArchiveRules.DeadlineDispositionKind.Hold:
                    await ApplyHoldAsync(
                        connection, transaction, locked, disposition.ReasonCode, now.AddDays(7), actorId: null, now, ct)
                        .ConfigureAwait(false);
                    becameHold++;
                    break;

                case DirectorArchiveRules.DeadlineDispositionKind.PurgeDue:
                    long pendingRevision = await TransitionAsync(
                        connection, transaction, locked, DirectorArchiveStatuses.PurgePending, manifestRef: null, claimId: null, ct)
                        .ConfigureAwait(false);
                    await AppendEventAsync(
                        connection, transaction, locked, DirectorArchiveStatuses.Sealed, DirectorArchiveStatuses.PurgePending,
                        actorId: null, DirectorArchiveReasonCodes.Applied, now, pendingRevision, ct).ConfigureAwait(false);
                    becamePending++;

                    if (!_options.PurgeExecutionEnabled)
                    {
                        DirectorArchiveSnapshot pendingSnapshot = locked with
                        {
                            Status = DirectorArchiveStatuses.PurgePending,
                            Revision = pendingRevision,
                        };
                        long overdueRevision = await TransitionAsync(
                            connection, transaction, pendingSnapshot, DirectorArchiveStatuses.PurgeOverdue, manifestRef: null, claimId: null, ct)
                            .ConfigureAwait(false);
                        await AppendEventAsync(
                            connection, transaction, pendingSnapshot, DirectorArchiveStatuses.PurgePending, DirectorArchiveStatuses.PurgeOverdue,
                            actorId: null, DirectorArchiveReasonCodes.Applied, now, overdueRevision, ct).ConfigureAwait(false);
                        becameOverdue++;
                    }

                    break;
            }
        }

        if (!_options.PurgeExecutionEnabled)
        {
            becameOverdue += await SweepTransitionAsync(
                connection, transaction, DirectorArchiveStatuses.PurgePending, DirectorArchiveStatuses.PurgeOverdue, now, ct).ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return new DirectorArchiveSweepResult(becamePending, becameOverdue, becameReserved, becameHold);
    }

    /// <summary>
    /// Builds (or replays) the dry-run purge plan for one archive generation and records it.
    /// Never changes the archive status and never deletes anything.
    /// </summary>
    internal async Task<DirectorArchivePurgePlanResponse?> RecordPurgePlanAsync(
        NpgsqlDataSource source, Guid archiveId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        ct.ThrowIfCancellationRequested();
        await using NpgsqlConnection connection = await source.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        DirectorArchiveSnapshot? snapshot = await LoadArchiveAsync(connection, transaction, archiveId, forUpdate: true, ct).ConfigureAwait(false);
        if (snapshot is null)
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return null;
        }

        DirectorArchivePurgePlanResponse plan = await BuildOrLoadPlanAsync(connection, transaction, snapshot, NowUtc, ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return plan;
    }

    /// <summary>
    /// PurgePending/PurgeOverdue -> Purging and execution of the generation's plan items through
    /// the external executor. Fails closed when execution is disabled, no executor is composed, or
    /// the external decision proof does not verify. This method registers no executor itself.
    /// </summary>
    internal async Task<DirectorArchiveTransitionResult> BeginPurgeAsync(
        NpgsqlDataSource source,
        Guid archiveId,
        long expectedRevision,
        string externalDecisionProofRef,
        CancellationToken ct) =>
        await ExecutePurgeAsync(source, archiveId, expectedRevision, externalDecisionProofRef, resume: false, ct).ConfigureAwait(false);

    /// <summary>Resumes a partially purged generation: only Pending/Failed items are executed again.</summary>
    internal async Task<DirectorArchiveTransitionResult> ResumePurgeAsync(
        NpgsqlDataSource source,
        Guid archiveId,
        long expectedRevision,
        string externalDecisionProofRef,
        CancellationToken ct) =>
        await ExecutePurgeAsync(source, archiveId, expectedRevision, externalDecisionProofRef, resume: true, ct).ConfigureAwait(false);

    /// <summary>
    /// OperationallyDeleted -> BackupExpiryVerified. Requires a non-empty external backup-expiry
    /// proof reference that the composed verifier accepts; elapsed days alone never suffice and no
    /// backup retention duration is assumed by this unit.
    /// </summary>
    internal async Task<DirectorArchiveTransitionResult> VerifyBackupExpiryAsync(
        NpgsqlDataSource source,
        Guid archiveId,
        long expectedRevision,
        string backupExpiryProofRef,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (string.IsNullOrWhiteSpace(backupExpiryProofRef))
        {
            throw new ArgumentException("Backup expiry proof reference must not be empty.", nameof(backupExpiryProofRef));
        }

        if (expectedRevision < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(expectedRevision), expectedRevision, "Expected revision must be at least 1.");
        }

        ct.ThrowIfCancellationRequested();
        await using NpgsqlConnection readConnection = await source.OpenConnectionAsync(ct).ConfigureAwait(false);
        DirectorArchiveSnapshot? preliminary = await LoadArchiveAsync(readConnection, null, archiveId, forUpdate: false, ct).ConfigureAwait(false);
        if (preliminary is null)
        {
            return new DirectorArchiveTransitionResult(false, DirectorArchiveReasonCodes.ArchiveNotFound, null, null);
        }

        if (_externalProof is null
            || !await _externalProof.VerifyBackupExpiryAsync(archiveId, preliminary.TenantId, preliminary.Generation, backupExpiryProofRef.Trim(), ct).ConfigureAwait(false))
        {
            return Failed(DirectorArchiveReasonCodes.ExternalProofMissingOrRejected, preliminary);
        }

        await using NpgsqlConnection connection = await source.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        DirectorArchiveSnapshot? snapshot = await LoadArchiveAsync(connection, transaction, archiveId, forUpdate: true, ct).ConfigureAwait(false);
        DirectorArchiveTransitionResult? failure = CheckRevision(snapshot, archiveId, expectedRevision, out DirectorArchiveSnapshot locked);
        if (failure is not null)
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return failure;
        }

        if (!string.Equals(locked.Status, DirectorArchiveStatuses.OperationallyDeleted, StringComparison.Ordinal))
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return Failed(DirectorArchiveReasonCodes.InvalidStatusTransition, locked);
        }

        DateTimeOffset now = NowUtc;
        long newRevision = await TransitionAsync(connection, transaction, locked, DirectorArchiveStatuses.BackupExpiryVerified, manifestRef: null, claimId: null, ct).ConfigureAwait(false);
        await using (NpgsqlCommand updateRecord = new(
            """
            UPDATE director.archive_purge_records
            SET status = 'BackupExpiryVerified', backup_expiry_proof_ref = @proof_ref,
                backup_expiry_verified_at = @now, updated_at = @now
            WHERE archive_id = @archive_id
            """, connection, transaction))
        {
            updateRecord.Parameters.Add(new NpgsqlParameter("proof_ref", NpgsqlDbType.Text) { Value = backupExpiryProofRef.Trim() });
            updateRecord.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = now });
            updateRecord.Parameters.Add(new NpgsqlParameter("archive_id", NpgsqlDbType.Uuid) { Value = locked.Id });
            await updateRecord.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await AppendEventAsync(connection, transaction, locked, DirectorArchiveStatuses.OperationallyDeleted, DirectorArchiveStatuses.BackupExpiryVerified, null, DirectorArchiveReasonCodes.Applied, now, newRevision, ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return new DirectorArchiveTransitionResult(true, DirectorArchiveReasonCodes.Applied, DirectorArchiveStatuses.BackupExpiryVerified, newRevision);
    }

    // ---------------------------------------------------------------- owner HTTP decisions

    /// <summary>Owner read (Reports connection): full archive detail or null when missing.</summary>
    internal async Task<DirectorArchiveHttpOutcome> GetByOwnerAsync(Guid archiveId, CancellationToken ct)
    {
        DirectorArchiveResponse? archive = await GetAsync(_database.Reports, archiveId, ct).ConfigureAwait(false);
        return archive is null
            ? new DirectorArchiveHttpOutcome(404, DirectorArchiveReasonCodes.ArchiveNotFound)
            : new DirectorArchiveHttpOutcome(200, DirectorArchiveReasonCodes.Applied, Archive: archive);
    }

    /// <summary>POST /archives/{id}/hold: owner-verified hold with reason and review due time.</summary>
    internal async Task<DirectorArchiveHttpOutcome> HoldByOwnerAsync(
        Guid ownerId, string sessionToken, Guid archiveId, DirectorArchiveOwnerDecisionRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        DirectorArchiveHttpOutcome? invalid = ValidateEnvelope(request, DirectorArchiveActions.Hold);
        if (invalid is not null)
        {
            return invalid;
        }

        if (!TryParseHoldPayload(request.Payload, out string reason, out DateTimeOffset reviewDueAtUtc, out string payloadError))
        {
            return InvalidPayload(payloadError);
        }

        if (reviewDueAtUtc <= NowUtc)
        {
            return InvalidPayload("reviewDueAtUtc must be in the future.");
        }

        await using NpgsqlConnection connection = await _database.Owner.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        DirectorArchiveSnapshot? snapshot = await LoadArchiveAsync(connection, transaction, archiveId, forUpdate: true, ct).ConfigureAwait(false);
        if (snapshot is null)
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return new DirectorArchiveHttpOutcome(404, DirectorArchiveReasonCodes.ArchiveNotFound);
        }

        if (snapshot.Revision != request.Revision)
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return Conflict(DirectorArchiveReasonCodes.RevisionConflict, snapshot);
        }

        if (!IsHoldable(snapshot.Status))
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return Conflict(
                string.Equals(snapshot.Status, DirectorArchiveStatuses.Hold, StringComparison.Ordinal)
                    ? DirectorArchiveReasonCodes.AlreadyHeld
                    : DirectorArchiveReasonCodes.InvalidStatusTransition,
                snapshot);
        }

        if (!await ConsumeOwnerProofAsync(connection, transaction, ownerId, sessionToken, archiveId, request, ct).ConfigureAwait(false))
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return new DirectorArchiveHttpOutcome(403, DirectorArchiveReasonCodes.OwnerProofRejected);
        }

        long newRevision = await ApplyHoldAsync(connection, transaction, snapshot, reason, reviewDueAtUtc, ownerId, NowUtc, ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        DirectorArchiveResponse archive = await ReloadResponseAsync(snapshot.Id, ct).ConfigureAwait(false);
        return new DirectorArchiveHttpOutcome(
            200, DirectorArchiveReasonCodes.Applied,
            Archive: archive,
            Decision: new DirectorArchiveDecisionResponse(archiveId, DirectorArchiveActions.Hold, DirectorArchiveStatuses.Hold, archive.EffectiveStatus, newRevision, DirectorArchiveReasonCodes.Applied));
    }

    /// <summary>POST /archives/{id}/release: owner-verified hold release to the computed resume status. The deadline never moves.</summary>
    internal async Task<DirectorArchiveHttpOutcome> ReleaseByOwnerAsync(
        Guid ownerId, string sessionToken, Guid archiveId, DirectorArchiveOwnerDecisionRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        DirectorArchiveHttpOutcome? invalid = ValidateEnvelope(request, DirectorArchiveActions.Release);
        if (invalid is not null)
        {
            return invalid;
        }

        if (!TryParseReasonPayload(request.Payload, out string reason, out string payloadError))
        {
            return InvalidPayload(payloadError);
        }

        await using NpgsqlConnection connection = await _database.Owner.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        DirectorArchiveSnapshot? snapshot = await LoadArchiveAsync(connection, transaction, archiveId, forUpdate: true, ct).ConfigureAwait(false);
        if (snapshot is null)
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return new DirectorArchiveHttpOutcome(404, DirectorArchiveReasonCodes.ArchiveNotFound);
        }

        if (snapshot.Revision != request.Revision)
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return Conflict(DirectorArchiveReasonCodes.RevisionConflict, snapshot);
        }

        DirectorArchiveHoldRow? openHold = await LoadOpenHoldAsync(connection, transaction, archiveId, ct).ConfigureAwait(false);
        if (!string.Equals(snapshot.Status, DirectorArchiveStatuses.Hold, StringComparison.Ordinal) || openHold is null)
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return Conflict(DirectorArchiveReasonCodes.InvalidStatusTransition, snapshot);
        }

        if (!await ConsumeOwnerProofAsync(connection, transaction, ownerId, sessionToken, archiveId, request, ct).ConfigureAwait(false))
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return new DirectorArchiveHttpOutcome(403, DirectorArchiveReasonCodes.OwnerProofRejected);
        }

        DateTimeOffset now = NowUtc;
        string resumeStatus = DirectorArchiveRules.ResumeStatusAfterHold(snapshot.ClaimId, snapshot.ManifestRef, now, snapshot.PurgeAtUtc);
        await ReleaseHoldRowAsync(connection, transaction, archiveId, reason, ownerId, now, ct).ConfigureAwait(false);
        long newRevision = await TransitionAsync(connection, transaction, snapshot, resumeStatus, manifestRef: null, claimId: null, ct).ConfigureAwait(false);
        await AppendEventAsync(connection, transaction, snapshot, DirectorArchiveStatuses.Hold, resumeStatus, ownerId, reason, now, newRevision, ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        DirectorArchiveResponse archive = await ReloadResponseAsync(snapshot.Id, ct).ConfigureAwait(false);
        return new DirectorArchiveHttpOutcome(
            200, DirectorArchiveReasonCodes.Applied,
            Archive: archive,
            Decision: new DirectorArchiveDecisionResponse(archiveId, DirectorArchiveActions.Release, resumeStatus, archive.EffectiveStatus, newRevision, DirectorArchiveReasonCodes.Applied));
    }

    /// <summary>
    /// POST /archives/{id}/claim: owner-verified reservation. Eligibility facts (assignment and
    /// licence) are read on the Entitlements connection before the owner transaction; the locked
    /// archive row is rechecked inside it. Caller timestamps are only attestations to be verified.
    /// </summary>
    internal async Task<DirectorArchiveHttpOutcome> ClaimByOwnerAsync(
        Guid ownerId, string sessionToken, Guid archiveId, DirectorArchiveOwnerDecisionRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        DirectorArchiveHttpOutcome? invalid = ValidateEnvelope(request, DirectorArchiveActions.Claim);
        if (invalid is not null)
        {
            return invalid;
        }

        if (!TryParseClaimPayload(request.Payload, out DirectorArchiveClaimInput? input, out string payloadError))
        {
            return InvalidPayload(payloadError);
        }

        DirectorArchiveEligibilitySnapshot? eligibility;
        DirectorArchiveSnapshot? preliminary;
        await using (NpgsqlConnection ownerReadConnection = await _database.Owner.OpenConnectionAsync(ct).ConfigureAwait(false))
        {
            preliminary = await LoadArchiveAsync(ownerReadConnection, null, archiveId, forUpdate: false, ct).ConfigureAwait(false);
        }

        if (preliminary is null)
        {
            eligibility = null;
        }
        else
        {
            await using NpgsqlConnection entitlementsConnection = await _database.Entitlements.OpenConnectionAsync(ct).ConfigureAwait(false);
            eligibility = await LoadEligibilityAsync(entitlementsConnection, null, input!.AssignmentId, input.DirectorId, ct).ConfigureAwait(false);
        }

        if (preliminary is null)
        {
            return new DirectorArchiveHttpOutcome(404, DirectorArchiveReasonCodes.ArchiveNotFound);
        }

        if (eligibility is null)
        {
            return ConflictResponse(DirectorArchiveReasonCodes.AssignmentNotVerifiedAtProof, preliminary);
        }

        (bool eligible, string eligibilityCode) = DirectorArchiveRules.EvaluateEligibility(
            eligibility,
            input!.DirectorId,
            preliminary.TenantId,
            input.LicenseRevision,
            input.AssignmentProvenAtUtc,
            input.LicenseProvenAtUtc,
            preliminary.PurgeAtUtc);
        if (!eligible)
        {
            return ConflictResponse(eligibilityCode, preliminary);
        }

        await using NpgsqlConnection connection = await _database.Owner.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        DirectorArchiveSnapshot? snapshot = await LoadArchiveAsync(connection, transaction, archiveId, forUpdate: true, ct).ConfigureAwait(false);
        if (snapshot is null)
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return new DirectorArchiveHttpOutcome(404, DirectorArchiveReasonCodes.ArchiveNotFound);
        }

        if (snapshot.Revision != request.Revision)
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return Conflict(DirectorArchiveReasonCodes.RevisionConflict, snapshot);
        }

        if (!string.Equals(snapshot.Status, DirectorArchiveStatuses.Sealed, StringComparison.Ordinal))
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return Conflict(DirectorArchiveReasonCodes.InvalidStatusTransition, snapshot);
        }

        // Re-evaluate against the locked row's deadline/tenant before consuming the proof.
        (bool stillEligible, string stillCode) = DirectorArchiveRules.EvaluateEligibility(
            eligibility,
            input.DirectorId,
            snapshot.TenantId,
            input.LicenseRevision,
            input.AssignmentProvenAtUtc,
            input.LicenseProvenAtUtc,
            snapshot.PurgeAtUtc);
        if (!stillEligible)
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return Conflict(stillCode, snapshot);
        }

        if (!await ConsumeOwnerProofAsync(connection, transaction, ownerId, sessionToken, archiveId, request, ct).ConfigureAwait(false))
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return new DirectorArchiveHttpOutcome(403, DirectorArchiveReasonCodes.OwnerProofRejected);
        }

        (bool applied, string reasonCode, Guid? claimId, long newRevision) = await ApplyReserveAsync(
            connection, transaction, snapshot, eligibility, input, ownerId, NowUtc, ct).ConfigureAwait(false);
        if (!applied)
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return Conflict(reasonCode, snapshot);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        DirectorArchiveResponse archive = await ReloadResponseAsync(snapshot.Id, ct).ConfigureAwait(false);
        return new DirectorArchiveHttpOutcome(
            200, reasonCode,
            Archive: archive,
            Decision: new DirectorArchiveDecisionResponse(archiveId, DirectorArchiveActions.Claim, DirectorArchiveStatuses.Reserved, archive.EffectiveStatus, newRevision, reasonCode, claimId));
    }

    /// <summary>
    /// POST /archives/{id}/purge-plan: owner-verified dry run. Records/replays the deterministic
    /// plan and its blockers; it never transitions the archive and never executes an item.
    /// </summary>
    internal async Task<DirectorArchiveHttpOutcome> PurgePlanByOwnerAsync(
        Guid ownerId, string sessionToken, Guid archiveId, DirectorArchiveOwnerDecisionRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        DirectorArchiveHttpOutcome? invalid = ValidateEnvelope(request, DirectorArchiveActions.PurgePlan);
        if (invalid is not null)
        {
            return invalid;
        }

        if (!TryParsePurgePlanPayload(request.Payload, out string? expectedManifestRef, out string payloadError))
        {
            return InvalidPayload(payloadError);
        }

        await using NpgsqlConnection connection = await _database.Owner.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        DirectorArchiveSnapshot? snapshot = await LoadArchiveAsync(connection, transaction, archiveId, forUpdate: true, ct).ConfigureAwait(false);
        if (snapshot is null)
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return new DirectorArchiveHttpOutcome(404, DirectorArchiveReasonCodes.ArchiveNotFound);
        }

        if (snapshot.Revision != request.Revision)
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return Conflict(DirectorArchiveReasonCodes.RevisionConflict, snapshot);
        }

        if (expectedManifestRef is not null
            && !string.Equals(snapshot.ManifestRef, expectedManifestRef, StringComparison.Ordinal))
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return Conflict(DirectorArchiveReasonCodes.ManifestOrGenerationMismatch, snapshot);
        }

        if (!await ConsumeOwnerProofAsync(connection, transaction, ownerId, sessionToken, archiveId, request, ct).ConfigureAwait(false))
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return new DirectorArchiveHttpOutcome(403, DirectorArchiveReasonCodes.OwnerProofRejected);
        }

        DirectorArchivePurgePlanResponse plan = await BuildOrLoadPlanAsync(connection, transaction, snapshot, NowUtc, ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return new DirectorArchiveHttpOutcome(200, DirectorArchiveReasonCodes.Applied, Plan: plan);
    }

    // ---------------------------------------------------------------- purge execution (external port)

    private async Task<DirectorArchiveTransitionResult> ExecutePurgeAsync(
        NpgsqlDataSource source,
        Guid archiveId,
        long expectedRevision,
        string externalDecisionProofRef,
        bool resume,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (expectedRevision < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(expectedRevision), expectedRevision, "Expected revision must be at least 1.");
        }

        ct.ThrowIfCancellationRequested();
        if (!_options.PurgeExecutionEnabled || _purgeExecutor is null)
        {
            return new DirectorArchiveTransitionResult(false, DirectorArchiveReasonCodes.PurgeExecutionDisabled, null, null);
        }

        if (string.IsNullOrWhiteSpace(externalDecisionProofRef) || _externalProof is null)
        {
            return new DirectorArchiveTransitionResult(false, DirectorArchiveReasonCodes.ExternalProofMissingOrRejected, null, null);
        }

        DirectorArchiveSnapshot? preliminary;
        await using (NpgsqlConnection readConnection = await source.OpenConnectionAsync(ct).ConfigureAwait(false))
        {
            preliminary = await LoadArchiveAsync(readConnection, null, archiveId, forUpdate: false, ct).ConfigureAwait(false);
        }

        if (preliminary is null)
        {
            return new DirectorArchiveTransitionResult(false, DirectorArchiveReasonCodes.ArchiveNotFound, null, null);
        }

        if (!await _externalProof.VerifyPurgeDecisionAsync(archiveId, preliminary.TenantId, preliminary.Generation, externalDecisionProofRef.Trim(), ct).ConfigureAwait(false))
        {
            return Failed(DirectorArchiveReasonCodes.ExternalProofMissingOrRejected, preliminary);
        }

        long purgingRevision;
        Guid purgeRecordId;
        await using (NpgsqlConnection connection = await source.OpenConnectionAsync(ct).ConfigureAwait(false))
        await using (NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false))
        {
            DirectorArchiveSnapshot? snapshot = await LoadArchiveAsync(connection, transaction, archiveId, forUpdate: true, ct).ConfigureAwait(false);
            DirectorArchiveTransitionResult? failure = CheckRevision(snapshot, archiveId, expectedRevision, out DirectorArchiveSnapshot locked);
            if (failure is not null)
            {
                await transaction.RollbackAsync(ct).ConfigureAwait(false);
                return failure;
            }

            bool statusOk = resume
                ? string.Equals(locked.Status, DirectorArchiveStatuses.Purging, StringComparison.Ordinal)
                : string.Equals(locked.Status, DirectorArchiveStatuses.PurgePending, StringComparison.Ordinal)
                    || string.Equals(locked.Status, DirectorArchiveStatuses.PurgeOverdue, StringComparison.Ordinal);
            if (!statusOk || string.IsNullOrWhiteSpace(locked.ManifestRef))
            {
                await transaction.RollbackAsync(ct).ConfigureAwait(false);
                return Failed(
                    string.IsNullOrWhiteSpace(locked.ManifestRef)
                        ? DirectorArchiveReasonCodes.ManifestOrGenerationMismatch
                        : DirectorArchiveReasonCodes.InvalidStatusTransition,
                    locked);
            }

            if (!resume)
            {
                DateTimeOffset recheckNow = NowUtc;
                DirectorArchiveHoldRow? openHold = await LoadOpenHoldAsync(connection, transaction, locked.Id, ct).ConfigureAwait(false);
                DirectorArchiveClaimRow? activeClaim = await LoadActiveClaimAsync(connection, transaction, locked.Id, ct).ConfigureAwait(false);
                OptionalDirectorTables optionalTables = await ProbeOptionalTablesAsync(connection, transaction, ct).ConfigureAwait(false);
                (List<DirectorArchiveRules.DeadlineSuccessorCandidate> successors, bool hasPendingPayment, bool hasPendingRequest) =
                    await LoadDeadlineContextAsync(connection, transaction, locked, optionalTables, ct).ConfigureAwait(false);

                (bool canPurge, string recheckCode, bool shouldHold) = DirectorArchiveRules.EvaluatePrePurgeRecheck(
                    locked, recheckNow, openHold is not null, activeClaim is not null, successors, hasPendingPayment, hasPendingRequest);
                if (!canPurge)
                {
                    if (shouldHold)
                    {
                        return await MoveToHoldAsync(connection, transaction, locked, recheckCode, recheckNow.AddDays(7), recheckNow, ct).ConfigureAwait(false);
                    }

                    await transaction.RollbackAsync(ct).ConfigureAwait(false);
                    return Failed(recheckCode, locked);
                }
            }

            await BuildOrLoadPlanAsync(connection, transaction, locked, NowUtc, ct).ConfigureAwait(false);
            purgeRecordId = await LoadPurgeRecordIdAsync(connection, transaction, locked.Id, ct).ConfigureAwait(false);

            await using (NpgsqlCommand updateRecord = new(
                """
                UPDATE director.archive_purge_records
                SET status = 'Purging', external_decision_proof_ref = @proof_ref, updated_at = @now
                WHERE id = @record_id
                """, connection, transaction))
            {
                updateRecord.Parameters.Add(new NpgsqlParameter("proof_ref", NpgsqlDbType.Text) { Value = externalDecisionProofRef.Trim() });
                updateRecord.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = NowUtc });
                updateRecord.Parameters.Add(new NpgsqlParameter("record_id", NpgsqlDbType.Uuid) { Value = purgeRecordId });
                await updateRecord.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            purgingRevision = resume
                ? locked.Revision
                : await TransitionAsync(connection, transaction, locked, DirectorArchiveStatuses.Purging, manifestRef: null, claimId: null, ct).ConfigureAwait(false);
            if (!resume)
            {
                await AppendEventAsync(connection, transaction, locked, locked.Status, DirectorArchiveStatuses.Purging, null, DirectorArchiveReasonCodes.Applied, NowUtc, purgingRevision, ct).ConfigureAwait(false);
            }

            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }

        // Execute only the remaining items, outside any transaction, one by one.
        List<DirectorArchivePurgeItem> remaining;
        await using (NpgsqlConnection readConnection = await source.OpenConnectionAsync(ct).ConfigureAwait(false))
        {
            remaining = await LoadRemainingItemsAsync(readConnection, null, purgeRecordId, ct).ConfigureAwait(false);
        }

        foreach (DirectorArchivePurgeItem item in remaining)
        {
            DirectorArchivePurgeItemOutcome outcome = await _purgeExecutor.ExecuteItemAsync(item, ct).ConfigureAwait(false);
            await using NpgsqlConnection itemConnection = await source.OpenConnectionAsync(ct).ConfigureAwait(false);
            await using NpgsqlCommand updateItem = new(
                """
                UPDATE director.archive_purge_items
                SET status = @status, last_error = @error, updated_at = @now
                WHERE purge_record_id = @record_id AND item_kind = @kind AND item_ref = @item_ref
                """, itemConnection, null);
            updateItem.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Text) { Value = outcome.Deleted ? "Deleted" : "Failed" });
            updateItem.Parameters.Add(new NpgsqlParameter("error", NpgsqlDbType.Text) { Value = (object?)Truncate(outcome.Error, MaxErrorLength) ?? DBNull.Value });
            updateItem.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = NowUtc });
            updateItem.Parameters.Add(new NpgsqlParameter("record_id", NpgsqlDbType.Uuid) { Value = purgeRecordId });
            updateItem.Parameters.Add(new NpgsqlParameter("kind", NpgsqlDbType.Text) { Value = item.Kind });
            updateItem.Parameters.Add(new NpgsqlParameter("item_ref", NpgsqlDbType.Text) { Value = item.ItemRef });
            await updateItem.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            if (!outcome.Deleted)
            {
                // Continue with the other scoped items; the partial state is recorded below and
                // a resume retries only Pending/Failed rows.
            }
        }

        await using NpgsqlConnection finalConnection = await source.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction finalTransaction = await finalConnection.BeginTransactionAsync(ct).ConfigureAwait(false);
        DirectorArchiveSnapshot? finalSnapshot = await LoadArchiveAsync(finalConnection, finalTransaction, archiveId, forUpdate: true, ct).ConfigureAwait(false);
        if (finalSnapshot is null)
        {
            await finalTransaction.RollbackAsync(ct).ConfigureAwait(false);
            return new DirectorArchiveTransitionResult(false, DirectorArchiveReasonCodes.ArchiveNotFound, null, null);
        }

        (int total, int deleted) = await LoadPurgeItemCountsAsync(finalConnection, finalTransaction, purgeRecordId, ct).ConfigureAwait(false);
        DateTimeOffset now = NowUtc;
        if (total > 0 && deleted == total)
        {
            long newRevision = await TransitionAsync(finalConnection, finalTransaction, finalSnapshot, DirectorArchiveStatuses.OperationallyDeleted, manifestRef: null, claimId: null, ct).ConfigureAwait(false);
            await using (NpgsqlCommand updateRecord = new(
                "UPDATE director.archive_purge_records SET status = 'OperationallyDeleted', updated_at = @now WHERE id = @record_id",
                finalConnection, finalTransaction))
            {
                updateRecord.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = now });
                updateRecord.Parameters.Add(new NpgsqlParameter("record_id", NpgsqlDbType.Uuid) { Value = purgeRecordId });
                await updateRecord.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await AppendEventAsync(finalConnection, finalTransaction, finalSnapshot, DirectorArchiveStatuses.Purging, DirectorArchiveStatuses.OperationallyDeleted, null, DirectorArchiveReasonCodes.Applied, now, newRevision, ct).ConfigureAwait(false);
            await finalTransaction.CommitAsync(ct).ConfigureAwait(false);
            return new DirectorArchiveTransitionResult(true, DirectorArchiveReasonCodes.Applied, DirectorArchiveStatuses.OperationallyDeleted, newRevision);
        }

        await using (NpgsqlCommand updateRecord = new(
            "UPDATE director.archive_purge_records SET status = 'PartiallyPurged', updated_at = @now WHERE id = @record_id",
            finalConnection, finalTransaction))
        {
            updateRecord.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = now });
            updateRecord.Parameters.Add(new NpgsqlParameter("record_id", NpgsqlDbType.Uuid) { Value = purgeRecordId });
            await updateRecord.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await AppendEventAsync(finalConnection, finalTransaction, finalSnapshot, DirectorArchiveStatuses.Purging, DirectorArchiveStatuses.Purging, null, DirectorArchiveReasonCodes.PartialPurgeFailure, now, finalSnapshot.Revision, ct).ConfigureAwait(false);
        await finalTransaction.CommitAsync(ct).ConfigureAwait(false);
        return new DirectorArchiveTransitionResult(true, DirectorArchiveReasonCodes.PartialPurgeFailure, DirectorArchiveStatuses.Purging, purgingRevision);
    }

    private static async Task<DirectorArchiveTransitionResult> MoveToHoldAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        DirectorArchiveSnapshot locked,
        string reasonCode,
        DateTimeOffset reviewDueAtUtc,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await InsertHoldAsync(connection, transaction, locked, reasonCode, reviewDueAtUtc.ToUniversalTime(), null, now, ct).ConfigureAwait(false);
        long newRevision = await TransitionAsync(connection, transaction, locked, DirectorArchiveStatuses.Hold, manifestRef: null, claimId: null, ct).ConfigureAwait(false);
        await AppendEventAsync(connection, transaction, locked, locked.Status, DirectorArchiveStatuses.Hold, null, reasonCode, now, newRevision, ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return new DirectorArchiveTransitionResult(true, reasonCode, DirectorArchiveStatuses.Hold, newRevision, locked.ClaimId);
    }

    private static async Task<(bool Applied, string ReasonCode, Guid? ClaimId, long NewRevision)> ApplyReserveAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        DirectorArchiveSnapshot locked,
        DirectorArchiveEligibilitySnapshot eligibility,
        DirectorArchiveClaimInput input,
        Guid? actorId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        (bool eligible, string code) = DirectorArchiveRules.EvaluateEligibility(
            eligibility, input.DirectorId, locked.TenantId, input.LicenseRevision,
            input.AssignmentProvenAtUtc, input.LicenseProvenAtUtc, locked.PurgeAtUtc);
        if (!eligible)
        {
            return (false, code, null, locked.Revision);
        }

        Guid claimId = Guid.NewGuid();
        await using (NpgsqlCommand insertClaim = new(
            """
            INSERT INTO director.archive_claims
                (id, archive_id, tenant_id, generation, director_id, assignment_id, license_revision,
                 assignment_proven_at, license_proven_at, reserved_at, status)
            VALUES
                (@id, @archive_id, @tenant_id, @generation, @director_id, @assignment_id, @license_revision,
                 @assignment_proven_at, @license_proven_at, @reserved_at, 'Reserved')
            """, connection, transaction))
        {
            insertClaim.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = claimId });
            insertClaim.Parameters.Add(new NpgsqlParameter("archive_id", NpgsqlDbType.Uuid) { Value = locked.Id });
            insertClaim.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = locked.TenantId });
            insertClaim.Parameters.Add(new NpgsqlParameter("generation", NpgsqlDbType.Bigint) { Value = locked.Generation });
            insertClaim.Parameters.Add(new NpgsqlParameter("director_id", NpgsqlDbType.Uuid) { Value = input.DirectorId });
            insertClaim.Parameters.Add(new NpgsqlParameter("assignment_id", NpgsqlDbType.Uuid) { Value = input.AssignmentId });
            insertClaim.Parameters.Add(new NpgsqlParameter("license_revision", NpgsqlDbType.Bigint) { Value = input.LicenseRevision });
            insertClaim.Parameters.Add(new NpgsqlParameter("assignment_proven_at", NpgsqlDbType.TimestampTz) { Value = input.AssignmentProvenAtUtc.ToUniversalTime() });
            insertClaim.Parameters.Add(new NpgsqlParameter("license_proven_at", NpgsqlDbType.TimestampTz) { Value = input.LicenseProvenAtUtc.ToUniversalTime() });
            insertClaim.Parameters.Add(new NpgsqlParameter("reserved_at", NpgsqlDbType.TimestampTz) { Value = now });
            await insertClaim.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        long newRevision = await TransitionAsync(connection, transaction, locked, DirectorArchiveStatuses.Reserved, manifestRef: null, claimId: claimId, ct).ConfigureAwait(false);
        await AppendEventAsync(connection, transaction, locked, DirectorArchiveStatuses.Sealed, DirectorArchiveStatuses.Reserved, actorId, DirectorArchiveReasonCodes.Applied, now, newRevision, ct).ConfigureAwait(false);
        return (true, DirectorArchiveReasonCodes.Applied, claimId, newRevision);
    }

    private static async Task<long> ApplyHoldAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        DirectorArchiveSnapshot locked,
        string reason,
        DateTimeOffset reviewDueAtUtc,
        Guid? actorId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await InsertHoldAsync(connection, transaction, locked, reason, reviewDueAtUtc, actorId, now, ct).ConfigureAwait(false);
        long newRevision = await TransitionAsync(connection, transaction, locked, DirectorArchiveStatuses.Hold, manifestRef: null, claimId: null, ct).ConfigureAwait(false);
        await AppendEventAsync(connection, transaction, locked, locked.Status, DirectorArchiveStatuses.Hold, actorId, reason, now, newRevision, ct).ConfigureAwait(false);
        return newRevision;
    }

    private async Task<DirectorArchivePurgePlanResponse> BuildOrLoadPlanAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        DirectorArchiveSnapshot snapshot,
        DateTimeOffset now,
        CancellationToken ct)
    {
        string manifestRef = snapshot.ManifestRef?.Trim() ?? string.Empty;
        string planId = DirectorArchiveRules.ComputePlanId(snapshot.Id, snapshot.TenantId, snapshot.Generation, manifestRef);
        DirectorArchiveHoldRow? openHold = await LoadOpenHoldAsync(connection, transaction, snapshot.Id, ct).ConfigureAwait(false);
        DirectorArchiveClaimRow? activeClaim = await LoadActiveClaimAsync(connection, transaction, snapshot.Id, ct).ConfigureAwait(false);
        string? purgeRecordStatus = await LoadPurgeRecordStatusAsync(connection, transaction, snapshot.Id, ct).ConfigureAwait(false);

        var blockers = new List<string>();
        if (string.IsNullOrWhiteSpace(manifestRef))
        {
            blockers.Add("ManifestMissing");
        }

        if (openHold is not null)
        {
            blockers.Add("HoldActive");
            if (string.Equals(openHold.Reason, DirectorArchiveReasonCodes.UnsettledPayment, StringComparison.Ordinal))
            {
                blockers.Add(DirectorArchiveReasonCodes.UnsettledPayment);
            }
        }

        if (activeClaim is not null)
        {
            blockers.Add("ClaimReserved");
        }

        if (string.Equals(snapshot.Status, DirectorArchiveStatuses.Restored, StringComparison.Ordinal)
            || string.Equals(purgeRecordStatus, "Cancelled", StringComparison.Ordinal))
        {
            blockers.Add("AlreadyRestored");
        }

        if (string.Equals(snapshot.Status, DirectorArchiveStatuses.OperationallyDeleted, StringComparison.Ordinal)
            || string.Equals(snapshot.Status, DirectorArchiveStatuses.BackupExpiryVerified, StringComparison.Ordinal))
        {
            blockers.Add("AlreadyOperationallyDeleted");
        }

        if (string.Equals(snapshot.Status, DirectorArchiveStatuses.Purging, StringComparison.Ordinal))
        {
            blockers.Add("PurgeInProgress");
        }

        if (!DirectorArchiveRules.IsPurgeDue(snapshot.PurgeAtUtc, now)
            && (string.Equals(snapshot.Status, DirectorArchiveStatuses.Sealed, StringComparison.Ordinal)
                || string.Equals(snapshot.Status, DirectorArchiveStatuses.Archiving, StringComparison.Ordinal)))
        {
            blockers.Add("NotDue");
        }

        if (!_options.PurgeExecutionEnabled)
        {
            blockers.Add(DirectorArchiveReasonCodes.PurgeExecutionDisabled);
        }

        if (_externalProof is null)
        {
            blockers.Add("ExternalProofVerifierUnavailable");
        }

        if (_purgeExecutor is null)
        {
            blockers.Add("PurgeExecutorUnavailable");
        }

        string effective = DirectorArchiveRules.EffectiveStatus(snapshot.Status, snapshot.PurgeAtUtc, now, _options.PurgeExecutionEnabled);

        if (string.IsNullOrWhiteSpace(manifestRef))
        {
            // Without a manifest there is no storable plan; report the blockers only.
            return new DirectorArchivePurgePlanResponse(
                snapshot.Id, snapshot.TenantId, snapshot.Generation, planId,
                DryRun: true, Executable: false, blockers,
                Array.Empty<DirectorArchivePurgeItemResponse>(), manifestRef, snapshot.Status, effective);
        }

        Guid recordId = await LoadPurgeRecordIdAsync(connection, transaction, snapshot.Id, ct).ConfigureAwait(false);
        if (recordId == Guid.Empty)
        {
            recordId = Guid.NewGuid();
            await using (NpgsqlCommand insertRecord = new(
                """
                INSERT INTO director.archive_purge_records
                    (id, archive_id, tenant_id, generation, manifest_ref, plan_id, status)
                VALUES (@id, @archive_id, @tenant_id, @generation, @manifest_ref, @plan_id, 'Planned')
                """, connection, transaction))
            {
                insertRecord.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = recordId });
                insertRecord.Parameters.Add(new NpgsqlParameter("archive_id", NpgsqlDbType.Uuid) { Value = snapshot.Id });
                insertRecord.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = snapshot.TenantId });
                insertRecord.Parameters.Add(new NpgsqlParameter("generation", NpgsqlDbType.Bigint) { Value = snapshot.Generation });
                insertRecord.Parameters.Add(new NpgsqlParameter("manifest_ref", NpgsqlDbType.Text) { Value = manifestRef });
                insertRecord.Parameters.Add(new NpgsqlParameter("plan_id", NpgsqlDbType.Text) { Value = planId });
                await insertRecord.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            foreach (DirectorArchivePurgeItem item in DirectorArchiveRules.BuildPurgeItems(snapshot.TenantId, snapshot.Generation, manifestRef))
            {
                await using NpgsqlCommand insertItem = new(
                    """
                    INSERT INTO director.archive_purge_items
                        (id, purge_record_id, archive_id, tenant_id, generation, item_kind, item_ref, status)
                    VALUES (@id, @record_id, @archive_id, @tenant_id, @generation, @kind, @item_ref, 'Pending')
                    ON CONFLICT (purge_record_id, item_kind, item_ref) DO NOTHING
                    """, connection, transaction);
                insertItem.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = Guid.NewGuid() });
                insertItem.Parameters.Add(new NpgsqlParameter("record_id", NpgsqlDbType.Uuid) { Value = recordId });
                insertItem.Parameters.Add(new NpgsqlParameter("archive_id", NpgsqlDbType.Uuid) { Value = snapshot.Id });
                insertItem.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = snapshot.TenantId });
                insertItem.Parameters.Add(new NpgsqlParameter("generation", NpgsqlDbType.Bigint) { Value = snapshot.Generation });
                insertItem.Parameters.Add(new NpgsqlParameter("kind", NpgsqlDbType.Text) { Value = item.Kind });
                insertItem.Parameters.Add(new NpgsqlParameter("item_ref", NpgsqlDbType.Text) { Value = item.ItemRef });
                await insertItem.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }

        List<DirectorArchivePurgeItem> storedItems = await LoadRemainingItemsAsync(connection, transaction, recordId, includeDeleted: true, ct).ConfigureAwait(false);
        var itemResponses = storedItems
            .Select(item => new DirectorArchivePurgeItemResponse(item.Kind, item.ItemRef, item.Status))
            .ToList();
        return new DirectorArchivePurgePlanResponse(
            snapshot.Id, snapshot.TenantId, snapshot.Generation, planId,
            DryRun: true, Executable: false, blockers, itemResponses, manifestRef, snapshot.Status, effective);
    }

    // ---------------------------------------------------------------- store primitives

    private sealed record DirectorArchiveHoldRow(string Reason, string PreviousStatus, DateTimeOffset ReviewDueAtUtc, DateTimeOffset CreatedAtUtc);

    private sealed record DirectorArchiveClaimRow(
        Guid Id,
        Guid ArchiveId,
        Guid TenantId,
        long Generation,
        Guid DirectorId,
        Guid AssignmentId,
        string Status,
        string? RevocationCheckpointRef,
        DateTimeOffset AssignmentProvenAtUtc,
        DateTimeOffset LicenseProvenAtUtc,
        DateTimeOffset ReservedAtUtc);

    private static DirectorArchiveTransitionResult Failed(string reasonCode, DirectorArchiveSnapshot snapshot) =>
        new(false, reasonCode, snapshot.Status, snapshot.Revision, snapshot.ClaimId);

    private static DirectorArchiveTransitionResult? CheckRevision(
        DirectorArchiveSnapshot? snapshot, Guid archiveId, long expectedRevision, out DirectorArchiveSnapshot locked)
    {
        locked = snapshot!;
        if (snapshot is null)
        {
            return new DirectorArchiveTransitionResult(false, DirectorArchiveReasonCodes.ArchiveNotFound, null, null);
        }

        if (snapshot.Revision != expectedRevision)
        {
            return Failed(DirectorArchiveReasonCodes.RevisionConflict, snapshot);
        }

        _ = archiveId;
        return null;
    }

    private static bool IsHoldable(string status) =>
        string.Equals(status, DirectorArchiveStatuses.Archiving, StringComparison.Ordinal)
        || string.Equals(status, DirectorArchiveStatuses.Sealed, StringComparison.Ordinal)
        || string.Equals(status, DirectorArchiveStatuses.Reserved, StringComparison.Ordinal)
        || string.Equals(status, DirectorArchiveStatuses.Restoring, StringComparison.Ordinal)
        || string.Equals(status, DirectorArchiveStatuses.PurgePending, StringComparison.Ordinal)
        || string.Equals(status, DirectorArchiveStatuses.PurgeOverdue, StringComparison.Ordinal);

    private static void ValidateHoldInputs(long expectedRevision, string reason)
    {
        if (expectedRevision < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(expectedRevision), expectedRevision, "Expected revision must be at least 1.");
        }

        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > MaxReasonLength)
        {
            throw new ArgumentException("Hold reason must be non-empty and at most 500 characters.", nameof(reason));
        }
    }

    private async Task<bool> VerifyRevocationAsync(Guid tenantId, long generation, string checkpointRef, CancellationToken ct) =>
        _externalProof is not null
        && await _externalProof.VerifyRevocationCheckpointAsync(tenantId, generation, checkpointRef, ct).ConfigureAwait(false);

    private async Task<DirectorArchiveResponse> ReloadResponseAsync(Guid archiveId, CancellationToken ct)
    {
        DirectorArchiveResponse? archive = await GetAsync(_database.Reports, archiveId, ct).ConfigureAwait(false);
        return archive ?? throw new InvalidOperationException("Archive disappeared after a committed decision.");
    }

    private async Task<DirectorArchiveResponse> ToResponseAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, DirectorArchiveSnapshot snapshot, CancellationToken ct)
    {
        DateTimeOffset now = NowUtc;
        DirectorArchiveHoldRow? hold = await LoadOpenHoldAsync(connection, transaction, snapshot.Id, ct).ConfigureAwait(false);
        DirectorArchiveClaimRow? claim = await LoadActiveClaimAsync(connection, transaction, snapshot.Id, ct).ConfigureAwait(false);
        return new DirectorArchiveResponse(
            snapshot.Id,
            snapshot.TenantId,
            snapshot.Generation,
            snapshot.CutoffUtc,
            snapshot.PurgeAtUtc,
            snapshot.Status,
            DirectorArchiveRules.EffectiveStatus(snapshot.Status, snapshot.PurgeAtUtc, now, _options.PurgeExecutionEnabled),
            snapshot.Revision,
            snapshot.ClaimId,
            snapshot.ManifestRef,
            hold is null ? null : new DirectorArchiveHoldResponse(
                hold.Reason,
                hold.PreviousStatus,
                hold.ReviewDueAtUtc,
                DirectorArchiveRules.IsReviewOverdue(hold.ReviewDueAtUtc, now),
                hold.CreatedAtUtc),
            claim is null ? null : new DirectorArchiveClaimResponse(
                claim.Id, claim.DirectorId, claim.AssignmentProvenAtUtc, claim.LicenseProvenAtUtc, claim.ReservedAtUtc, claim.Status));
    }

    private static async Task<DirectorArchiveSnapshot?> LoadArchiveAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, Guid archiveId, bool forUpdate, CancellationToken ct)
    {
        await using NpgsqlCommand command = new(
            $"""
            SELECT id, tenant_id, generation, cutoff, purge_at, status, revision, claim_id, manifest_ref
            FROM director.archives
            WHERE id = @archive_id
            {(forUpdate ? "FOR UPDATE" : string.Empty)}
            """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("archive_id", NpgsqlDbType.Uuid) { Value = archiveId });
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new DirectorArchiveSnapshot(
            reader.GetGuid(0),
            reader.GetGuid(1),
            reader.GetInt64(2),
            reader.GetFieldValue<DateTimeOffset>(3).ToUniversalTime(),
            reader.GetFieldValue<DateTimeOffset>(4).ToUniversalTime(),
            reader.GetString(5),
            reader.GetInt64(6),
            reader.IsDBNull(7) ? null : reader.GetGuid(7),
            reader.IsDBNull(8) ? null : reader.GetString(8));
    }

    private static async Task<DirectorArchiveHoldRow?> LoadOpenHoldAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, Guid archiveId, CancellationToken ct)
    {
        await using NpgsqlCommand command = new(
            """
            SELECT reason, previous_status, review_due_at, created_at
            FROM director.archive_holds
            WHERE archive_id = @archive_id AND released_at IS NULL
            ORDER BY created_at DESC, id DESC
            LIMIT 1
            """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("archive_id", NpgsqlDbType.Uuid) { Value = archiveId });
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new DirectorArchiveHoldRow(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetFieldValue<DateTimeOffset>(2).ToUniversalTime(),
            reader.GetFieldValue<DateTimeOffset>(3).ToUniversalTime());
    }

    private static async Task<DirectorArchiveClaimRow?> LoadActiveClaimAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, Guid archiveId, CancellationToken ct)
    {
        await using NpgsqlCommand command = new(
            """
            SELECT id, archive_id, tenant_id, generation, director_id, assignment_id, status,
                   revocation_checkpoint_ref, assignment_proven_at, license_proven_at, reserved_at
            FROM director.archive_claims
            WHERE archive_id = @archive_id AND status IN ('Reserved', 'Restoring')
            ORDER BY reserved_at DESC, id DESC
            LIMIT 1
            """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("archive_id", NpgsqlDbType.Uuid) { Value = archiveId });
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadClaim(reader) : null;
    }

    private static async Task<DirectorArchiveClaimRow?> LoadClaimByIdAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, Guid claimId, CancellationToken ct)
    {
        await using NpgsqlCommand command = new(
            """
            SELECT id, archive_id, tenant_id, generation, director_id, assignment_id, status,
                   revocation_checkpoint_ref, assignment_proven_at, license_proven_at, reserved_at
            FROM director.archive_claims
            WHERE id = @claim_id
            """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("claim_id", NpgsqlDbType.Uuid) { Value = claimId });
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadClaim(reader) : null;
    }

    private static DirectorArchiveClaimRow ReadClaim(NpgsqlDataReader reader) =>
        new(
            reader.GetGuid(0),
            reader.GetGuid(1),
            reader.GetGuid(2),
            reader.GetInt64(3),
            reader.GetGuid(4),
            reader.GetGuid(5),
            reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.GetFieldValue<DateTimeOffset>(8).ToUniversalTime(),
            reader.GetFieldValue<DateTimeOffset>(9).ToUniversalTime(),
            reader.GetFieldValue<DateTimeOffset>(10).ToUniversalTime());

    private static async Task<DirectorArchiveEligibilitySnapshot?> LoadEligibilityAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, Guid assignmentId, Guid directorId, CancellationToken ct)
    {
        Guid foundDirectorId = Guid.Empty;
        Guid foundTenantId = Guid.Empty;
        string? assignmentStatus = null;
        DateTimeOffset? startsAt = null;
        DateTimeOffset? endsAt = null;
        await using (NpgsqlCommand assignmentCommand = new(
            """
            SELECT director_id, tenant_id, status, starts_at, ends_at
            FROM director.assignments
            WHERE id = @assignment_id
            """, connection, transaction))
        {
            assignmentCommand.Parameters.Add(new NpgsqlParameter("assignment_id", NpgsqlDbType.Uuid) { Value = assignmentId });
            await using NpgsqlDataReader reader = await assignmentCommand.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                return null;
            }

            foundDirectorId = reader.GetGuid(0);
            foundTenantId = reader.GetGuid(1);
            assignmentStatus = reader.GetString(2);
            startsAt = reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3).ToUniversalTime();
            endsAt = reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4).ToUniversalTime();
        }

        string? licenseKind = null;
        DateTimeOffset? licenseStartsAt = null;
        DateTimeOffset? licenseEndsAt = null;
        long? licenseRevision = null;
        await using NpgsqlCommand licenseCommand = new(
            """
            SELECT kind, starts_at, ends_at, revision
            FROM director.licenses
            WHERE director_id = @director_id
            """, connection, transaction);
        licenseCommand.Parameters.Add(new NpgsqlParameter("director_id", NpgsqlDbType.Uuid) { Value = directorId });
        await using (NpgsqlDataReader licenseReader = await licenseCommand.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (await licenseReader.ReadAsync(ct).ConfigureAwait(false))
            {
                licenseKind = licenseReader.GetString(0);
                licenseStartsAt = licenseReader.IsDBNull(1) ? null : licenseReader.GetFieldValue<DateTimeOffset>(1).ToUniversalTime();
                licenseEndsAt = licenseReader.IsDBNull(2) ? null : licenseReader.GetFieldValue<DateTimeOffset>(2).ToUniversalTime();
                licenseRevision = licenseReader.IsDBNull(3) ? null : licenseReader.GetInt64(3);
            }
        }

        return new DirectorArchiveEligibilitySnapshot(
            assignmentId,
            foundDirectorId,
            foundTenantId,
            assignmentStatus ?? string.Empty,
            startsAt,
            endsAt,
            licenseKind,
            licenseStartsAt,
            licenseEndsAt,
            licenseRevision);
    }

    private sealed record OptionalDirectorTables(
        bool HasLicenseLedger,
        bool HasSubscriptionRequests,
        bool HasSchoolRequests,
        bool HasSchoolProfiles);

    private static async Task<OptionalDirectorTables> ProbeOptionalTablesAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        await using NpgsqlCommand command = new(
            """
            SELECT to_regclass('director.license_ledger') IS NOT NULL,
                   to_regclass('director.subscription_requests') IS NOT NULL,
                   to_regclass('director.school_requests') IS NOT NULL,
                   to_regclass('director.school_profiles') IS NOT NULL
            """, connection, transaction);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await reader.ReadAsync(ct).ConfigureAwait(false);
        return new OptionalDirectorTables(
            reader.GetBoolean(0),
            reader.GetBoolean(1),
            reader.GetBoolean(2),
            reader.GetBoolean(3));
    }

    private static async Task<(
        List<DirectorArchiveRules.DeadlineSuccessorCandidate> Successors,
        bool HasPendingPayment,
        bool HasPendingRequest)> LoadDeadlineContextAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        DirectorArchiveSnapshot archive,
        OptionalDirectorTables optionalTables,
        CancellationToken ct)
    {
        var successors = new List<DirectorArchiveRules.DeadlineSuccessorCandidate>();
        string ledgerSelect = optionalTables.HasLicenseLedger ? "ll.created_at" : "NULL::timestamptz";
        string ledgerJoin = optionalTables.HasLicenseLedger
            ? "LEFT JOIN director.license_ledger ll ON ll.operation_id = l.operation_id"
            : string.Empty;

        await using (NpgsqlCommand candidatesCmd = new(
            $"""
            SELECT a.id, a.director_id, a.tenant_id, a.status, a.starts_at, a.ends_at,
                   l.kind, l.starts_at, l.ends_at, l.revision,
                   {ledgerSelect},
                   EXISTS (
                       SELECT 1 FROM director.archive_claims c
                       WHERE c.assignment_id = a.id
                         AND c.archive_id <> @archive_id
                         AND c.status IN ('Reserved', 'Restoring', 'Restored')
                   ) AS claimed_elsewhere
            FROM director.assignments a
            JOIN director.accounts acc ON acc.id = a.director_id
            JOIN director.licenses l ON l.director_id = a.director_id
            {ledgerJoin}
            WHERE a.tenant_id = @tenant_id
              AND a.status = 'Verified'
              AND acc.status = 'Active'
              AND acc.verified_at IS NOT NULL
            ORDER BY a.id
            FOR UPDATE OF a, l
            """, connection, transaction))
        {
            candidatesCmd.Parameters.Add(new NpgsqlParameter("archive_id", NpgsqlDbType.Uuid) { Value = archive.Id });
            candidatesCmd.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = archive.TenantId });
            await using NpgsqlDataReader reader = await candidatesCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                if (reader.IsDBNull(4) || reader.IsDBNull(6) || reader.IsDBNull(7) || reader.IsDBNull(8) || reader.IsDBNull(9))
                {
                    continue;
                }

                DateTimeOffset assignmentStartsAt = reader.GetFieldValue<DateTimeOffset>(4).ToUniversalTime();
                DateTimeOffset? assignmentEndsAt = reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5).ToUniversalTime();
                DateTimeOffset licenseStartsAt = reader.GetFieldValue<DateTimeOffset>(7).ToUniversalTime();
                DateTimeOffset licenseEndsAt = reader.GetFieldValue<DateTimeOffset>(8).ToUniversalTime();
                long licenseRevision = reader.GetInt64(9);
                DateTimeOffset? ledgerCreatedAt = reader.IsDBNull(10) ? null : reader.GetFieldValue<DateTimeOffset>(10).ToUniversalTime();
                bool claimedElsewhere = reader.GetBoolean(11);

                DateTimeOffset licenseProvenAt = ledgerCreatedAt is { } lc && lc > licenseStartsAt
                    ? lc
                    : licenseStartsAt;

                var eligibility = new DirectorArchiveEligibilitySnapshot(
                    reader.GetGuid(0),
                    reader.GetGuid(1),
                    reader.GetGuid(2),
                    reader.GetString(3),
                    assignmentStartsAt,
                    assignmentEndsAt,
                    reader.GetString(6),
                    licenseStartsAt,
                    licenseEndsAt,
                    licenseRevision);

                successors.Add(new DirectorArchiveRules.DeadlineSuccessorCandidate(
                    eligibility,
                    assignmentStartsAt,
                    licenseProvenAt,
                    claimedElsewhere));
            }
        }

        bool hasPendingPayment = false;
        if (optionalTables.HasSubscriptionRequests)
        {
            string schoolCodeFilter = optionalTables.HasSchoolProfiles
                ? "OR EXISTS (SELECT 1 FROM director.school_profiles sp WHERE sp.tenant_id = @tenant_id AND sr.school_code = sp.school_code)"
                : string.Empty;
            await using NpgsqlCommand paymentCmd = new(
                $"""
                SELECT EXISTS (
                    SELECT 1
                    FROM director.subscription_requests sr
                    WHERE sr.status IN ('Pending', 'NeedsInfo')
                      AND sr.created_at < @purge_at
                      AND (
                          sr.tenant_id = @tenant_id
                          {schoolCodeFilter}
                          OR EXISTS (
                              SELECT 1 FROM director.assignments a2
                              WHERE a2.tenant_id = @tenant_id
                                AND a2.director_id = sr.director_id
                                AND a2.status IN ('Verified', 'Active', 'Ending')
                          )
                      )
                )
                """, connection, transaction);
            paymentCmd.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = archive.TenantId });
            paymentCmd.Parameters.Add(new NpgsqlParameter("purge_at", NpgsqlDbType.TimestampTz) { Value = archive.PurgeAtUtc });
            hasPendingPayment = Convert.ToBoolean(await paymentCmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
        }

        bool hasPendingRequest = false;
        if (optionalTables.HasSchoolRequests)
        {
            string schoolCodeFilter = optionalTables.HasSchoolProfiles
                ? "OR EXISTS (SELECT 1 FROM director.school_profiles sp WHERE sp.tenant_id = @tenant_id AND qr.school_code = sp.school_code)"
                : string.Empty;
            await using NpgsqlCommand requestCmd = new(
                $"""
                SELECT EXISTS (
                    SELECT 1
                    FROM director.school_requests qr
                    WHERE qr.kind IN ('JoinExisting', 'Transfer')
                      AND qr.status IN ('Pending', 'NeedsInfo')
                      AND qr.created_at < @purge_at
                      AND (
                          qr.tenant_id = @tenant_id
                          {schoolCodeFilter}
                      )
                )
                """, connection, transaction);
            requestCmd.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = archive.TenantId });
            requestCmd.Parameters.Add(new NpgsqlParameter("purge_at", NpgsqlDbType.TimestampTz) { Value = archive.PurgeAtUtc });
            hasPendingRequest = Convert.ToBoolean(await requestCmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
        }

        return (successors, hasPendingPayment, hasPendingRequest);
    }

    private static async Task<long> TransitionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        DirectorArchiveSnapshot locked,
        string toStatus,
        string? manifestRef,
        Guid? claimId,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new(
            """
            UPDATE director.archives
            SET status = @to_status,
                revision = revision + 1,
                manifest_ref = COALESCE(@manifest_ref, manifest_ref),
                claim_id = COALESCE(@claim_id, claim_id)
            WHERE id = @archive_id AND status = @from_status AND revision = @expected_revision
            RETURNING revision
            """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("to_status", NpgsqlDbType.Text) { Value = toStatus });
        command.Parameters.Add(new NpgsqlParameter("manifest_ref", NpgsqlDbType.Text) { Value = (object?)manifestRef ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("claim_id", NpgsqlDbType.Uuid) { Value = (object?)claimId ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("archive_id", NpgsqlDbType.Uuid) { Value = locked.Id });
        command.Parameters.Add(new NpgsqlParameter("from_status", NpgsqlDbType.Text) { Value = locked.Status });
        command.Parameters.Add(new NpgsqlParameter("expected_revision", NpgsqlDbType.Bigint) { Value = locked.Revision });
        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return scalar is null
            ? throw new InvalidOperationException("Archive transition lost its optimistic-concurrency guard.")
            : Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
    }

    private static async Task InsertHoldAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        DirectorArchiveSnapshot locked,
        string reason,
        DateTimeOffset reviewDueAtUtc,
        Guid? actorId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new(
            """
            INSERT INTO director.archive_holds
                (id, archive_id, tenant_id, generation, previous_status, reason, review_due_at, created_by, created_at)
            VALUES (@id, @archive_id, @tenant_id, @generation, @previous_status, @reason, @review_due_at, @created_by, @created_at)
            """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = Guid.NewGuid() });
        command.Parameters.Add(new NpgsqlParameter("archive_id", NpgsqlDbType.Uuid) { Value = locked.Id });
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = locked.TenantId });
        command.Parameters.Add(new NpgsqlParameter("generation", NpgsqlDbType.Bigint) { Value = locked.Generation });
        command.Parameters.Add(new NpgsqlParameter("previous_status", NpgsqlDbType.Text) { Value = locked.Status });
        command.Parameters.Add(new NpgsqlParameter("reason", NpgsqlDbType.Text) { Value = reason });
        command.Parameters.Add(new NpgsqlParameter("review_due_at", NpgsqlDbType.TimestampTz) { Value = reviewDueAtUtc.ToUniversalTime() });
        command.Parameters.Add(new NpgsqlParameter("created_by", NpgsqlDbType.Uuid) { Value = (object?)actorId ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("created_at", NpgsqlDbType.TimestampTz) { Value = now });
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task ReleaseHoldRowAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid archiveId,
        string reason,
        Guid actorId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new(
            """
            UPDATE director.archive_holds
            SET released_at = @now, release_reason = @reason, released_by = @actor_id
            WHERE archive_id = @archive_id AND released_at IS NULL
            """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = now });
        command.Parameters.Add(new NpgsqlParameter("reason", NpgsqlDbType.Text) { Value = reason });
        command.Parameters.Add(new NpgsqlParameter("actor_id", NpgsqlDbType.Uuid) { Value = actorId });
        command.Parameters.Add(new NpgsqlParameter("archive_id", NpgsqlDbType.Uuid) { Value = archiveId });
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task AppendEventAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        DirectorArchiveSnapshot locked,
        string? fromStatus,
        string toStatus,
        Guid? actorId,
        string? reason,
        DateTimeOffset occurredAt,
        long newRevision,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new(
            """
            INSERT INTO director.archive_events
                (id, archive_id, tenant_id, generation, from_status, to_status, actor_id, reason, revision, occurred_at)
            VALUES (@id, @archive_id, @tenant_id, @generation, @from_status, @to_status, @actor_id, @reason, @revision, @occurred_at)
            """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = Guid.NewGuid() });
        command.Parameters.Add(new NpgsqlParameter("archive_id", NpgsqlDbType.Uuid) { Value = locked.Id });
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = locked.TenantId });
        command.Parameters.Add(new NpgsqlParameter("generation", NpgsqlDbType.Bigint) { Value = locked.Generation });
        command.Parameters.Add(new NpgsqlParameter("from_status", NpgsqlDbType.Text) { Value = (object?)fromStatus ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("to_status", NpgsqlDbType.Text) { Value = toStatus });
        command.Parameters.Add(new NpgsqlParameter("actor_id", NpgsqlDbType.Uuid) { Value = (object?)actorId ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("reason", NpgsqlDbType.Text) { Value = (object?)reason ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("revision", NpgsqlDbType.Bigint) { Value = newRevision });
        command.Parameters.Add(new NpgsqlParameter("occurred_at", NpgsqlDbType.TimestampTz) { Value = occurredAt });
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<int> SweepTransitionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string fromStatus,
        string toStatus,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var transitioned = new List<(Guid Id, Guid TenantId, long Generation, long Revision)>();
        await using (NpgsqlCommand command = new(
            """
            UPDATE director.archives
            SET status = @to_status, revision = revision + 1
            WHERE status = @from_status
              AND purge_at <= @now
              AND claim_id IS NULL
              AND NOT EXISTS (
                    SELECT 1 FROM director.archive_holds h
                    WHERE h.archive_id = director.archives.id AND h.released_at IS NULL)
            RETURNING id, tenant_id, generation, revision
            """, connection, transaction))
        {
            command.Parameters.Add(new NpgsqlParameter("to_status", NpgsqlDbType.Text) { Value = toStatus });
            command.Parameters.Add(new NpgsqlParameter("from_status", NpgsqlDbType.Text) { Value = fromStatus });
            command.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = now });
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                transitioned.Add((reader.GetGuid(0), reader.GetGuid(1), reader.GetInt64(2), reader.GetInt64(3)));
            }
        }

        foreach ((Guid id, Guid tenantId, long generation, long revision) in transitioned)
        {
            var snapshot = new DirectorArchiveSnapshot(id, tenantId, generation, now, now, fromStatus, revision - 1, null, null);
            await AppendEventAsync(connection, transaction, snapshot, fromStatus, toStatus, null, DirectorArchiveReasonCodes.Applied, now, revision, ct).ConfigureAwait(false);
        }

        return transitioned.Count;
    }

    private static async Task<Guid> LoadPurgeRecordIdAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, Guid archiveId, CancellationToken ct)
    {
        await using NpgsqlCommand command = new(
            "SELECT id FROM director.archive_purge_records WHERE archive_id = @archive_id",
            connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("archive_id", NpgsqlDbType.Uuid) { Value = archiveId });
        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return scalar is null || scalar is DBNull ? Guid.Empty : (Guid)scalar;
    }

    private static async Task<string?> LoadPurgeRecordStatusAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, Guid archiveId, CancellationToken ct)
    {
        await using NpgsqlCommand command = new(
            "SELECT status FROM director.archive_purge_records WHERE archive_id = @archive_id",
            connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("archive_id", NpgsqlDbType.Uuid) { Value = archiveId });
        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return scalar as string;
    }

    private static async Task<List<DirectorArchivePurgeItem>> LoadRemainingItemsAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, Guid purgeRecordId, CancellationToken ct) =>
        await LoadRemainingItemsAsync(connection, transaction, purgeRecordId, includeDeleted: false, ct).ConfigureAwait(false);

    private static async Task<List<DirectorArchivePurgeItem>> LoadRemainingItemsAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, Guid purgeRecordId, bool includeDeleted, CancellationToken ct)
    {
        var items = new List<DirectorArchivePurgeItem>();
        await using NpgsqlCommand command = new(
            includeDeleted
                ? """
                  SELECT item_kind, item_ref, status FROM director.archive_purge_items
                  WHERE purge_record_id = @record_id
                  ORDER BY item_kind, item_ref
                  """
                : """
                  SELECT item_kind, item_ref, status FROM director.archive_purge_items
                  WHERE purge_record_id = @record_id AND status IN ('Pending', 'Failed')
                  ORDER BY item_kind, item_ref
                  """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("record_id", NpgsqlDbType.Uuid) { Value = purgeRecordId });
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            items.Add(new DirectorArchivePurgeItem(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        }

        return items;
    }

    private static async Task<(int Total, int Deleted)> LoadPurgeItemCountsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid purgeRecordId, CancellationToken ct)
    {
        await using NpgsqlCommand command = new(
            """
            SELECT count(*)::int,
                   count(*) FILTER (WHERE status = 'Deleted')::int
            FROM director.archive_purge_items
            WHERE purge_record_id = @record_id
            """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("record_id", NpgsqlDbType.Uuid) { Value = purgeRecordId });
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await reader.ReadAsync(ct).ConfigureAwait(false);
        return (reader.GetInt32(0), reader.GetInt32(1));
    }

    private Task<bool> ConsumeOwnerProofAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid ownerId,
        string sessionToken,
        Guid archiveId,
        DirectorArchiveOwnerDecisionRequest request,
        CancellationToken ct) =>
        _ownerSessions.ConsumeAsync(
            connection, transaction, ownerId, sessionToken,
            request.ChallengeId, request.Proof!, ArchiveResource, archiveId,
            request.Revision, request.Action!, request.Payload!, ct);

    // ---------------------------------------------------------------- envelope / payload parsing

    private static DirectorArchiveHttpOutcome? ValidateEnvelope(DirectorArchiveOwnerDecisionRequest request, string expectedAction)
    {
        if (request.Revision < 1)
        {
            return InvalidPayload("revision must be at least 1.");
        }

        if (request.ChallengeId == Guid.Empty)
        {
            return InvalidPayload("challengeId must not be empty.");
        }

        if (string.IsNullOrWhiteSpace(request.Proof))
        {
            return InvalidPayload("proof must not be empty.");
        }

        if (!string.Equals(request.Action, expectedAction, StringComparison.Ordinal))
        {
            return InvalidPayload("action does not match this endpoint.");
        }

        if (string.IsNullOrWhiteSpace(request.Payload))
        {
            return InvalidPayload("payload must not be empty.");
        }

        return null;
    }

    private static DirectorArchiveHttpOutcome InvalidPayload(string message) =>
        new(422, DirectorArchiveReasonCodes.InvalidPayload, Message: message);

    private DirectorArchiveHttpOutcome ConflictResponse(string reasonCode, DirectorArchiveSnapshot snapshot) =>
        new(409, reasonCode, Archive: ToConflictArchive(snapshot));

    private DirectorArchiveHttpOutcome Conflict(string reasonCode, DirectorArchiveSnapshot snapshot) =>
        ConflictResponse(reasonCode, snapshot);

    private DirectorArchiveResponse ToConflictArchive(DirectorArchiveSnapshot snapshot) =>
        new(
            snapshot.Id, snapshot.TenantId, snapshot.Generation, snapshot.CutoffUtc, snapshot.PurgeAtUtc,
            snapshot.Status,
            DirectorArchiveRules.EffectiveStatus(snapshot.Status, snapshot.PurgeAtUtc, NowUtc, _options.PurgeExecutionEnabled),
            snapshot.Revision, snapshot.ClaimId, snapshot.ManifestRef, null, null);

    private static bool TryParsePayloadObject(string? payload, out JsonDocument? document, out string error)
    {
        document = null;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(payload))
        {
            error = "payload must be a JSON object string.";
            return false;
        }

        try
        {
            document = JsonDocument.Parse(payload);
        }
        catch (JsonException)
        {
            error = "payload is not valid JSON.";
            return false;
        }

        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            error = "payload must be a JSON object.";
            document.Dispose();
            document = null;
            return false;
        }

        return true;
    }

    private static bool TryGetReason(JsonElement root, out string reason, out string error)
    {
        reason = string.Empty;
        error = string.Empty;
        if (!root.TryGetProperty("reason", out JsonElement element)
            || element.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(element.GetString())
            || element.GetString()!.Trim().Length > MaxReasonLength)
        {
            error = "payload.reason must be a non-empty string of at most 500 characters.";
            return false;
        }

        reason = element.GetString()!.Trim();
        return true;
    }

    private static bool TryGetDateTimeOffset(JsonElement root, string name, out DateTimeOffset value, out string error)
    {
        value = default;
        error = string.Empty;
        if (!root.TryGetProperty(name, out JsonElement element)
            || element.ValueKind != JsonValueKind.String
            || !DateTimeOffset.TryParse(element.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out value))
        {
            error = $"payload.{name} must be an ISO-8601 timestamp string.";
            return false;
        }

        value = value.ToUniversalTime();
        return true;
    }

    private static bool TryParseHoldPayload(string? payload, out string reason, out DateTimeOffset reviewDueAtUtc, out string error)
    {
        reason = string.Empty;
        reviewDueAtUtc = default;
        error = string.Empty;
        if (!TryParsePayloadObject(payload, out JsonDocument? document, out error))
        {
            return false;
        }

        using JsonDocument doc = document!;
        if (!TryGetReason(doc.RootElement, out reason, out error))
        {
            return false;
        }

        return TryGetDateTimeOffset(doc.RootElement, "reviewDueAtUtc", out reviewDueAtUtc, out error);
    }

    private static bool TryParseReasonPayload(string? payload, out string reason, out string error)
    {
        reason = string.Empty;
        error = string.Empty;
        if (!TryParsePayloadObject(payload, out JsonDocument? document, out error))
        {
            return false;
        }

        using JsonDocument doc = document!;
        return TryGetReason(doc.RootElement, out reason, out error);
    }

    private static bool TryParseClaimPayload(string? payload, out DirectorArchiveClaimInput? input, out string error)
    {
        input = null;
        error = string.Empty;
        if (!TryParsePayloadObject(payload, out JsonDocument? document, out error))
        {
            return false;
        }

        using JsonDocument doc = document!;
        JsonElement root = doc.RootElement;
        if (!root.TryGetProperty("directorId", out JsonElement directorElement)
            || directorElement.ValueKind != JsonValueKind.String
            || !Guid.TryParse(directorElement.GetString(), out Guid directorId)
            || directorId == Guid.Empty)
        {
            error = "payload.directorId must be a non-empty Guid string.";
            return false;
        }

        if (!root.TryGetProperty("assignmentId", out JsonElement assignmentElement)
            || assignmentElement.ValueKind != JsonValueKind.String
            || !Guid.TryParse(assignmentElement.GetString(), out Guid assignmentId)
            || assignmentId == Guid.Empty)
        {
            error = "payload.assignmentId must be a non-empty Guid string.";
            return false;
        }

        if (!root.TryGetProperty("licenseRevision", out JsonElement licenseRevisionElement)
            || licenseRevisionElement.ValueKind != JsonValueKind.Number
            || !licenseRevisionElement.TryGetInt64(out long licenseRevision)
            || licenseRevision < 1)
        {
            error = "payload.licenseRevision must be a positive integer.";
            return false;
        }

        if (!TryGetDateTimeOffset(root, "assignmentProvenAtUtc", out DateTimeOffset assignmentProvenAt, out error))
        {
            return false;
        }

        if (!TryGetDateTimeOffset(root, "licenseProvenAtUtc", out DateTimeOffset licenseProvenAt, out error))
        {
            return false;
        }

        input = new DirectorArchiveClaimInput(directorId, assignmentId, licenseRevision, assignmentProvenAt, licenseProvenAt);
        return true;
    }

    private static bool TryParsePurgePlanPayload(string? payload, out string? expectedManifestRef, out string error)
    {
        expectedManifestRef = null;
        error = string.Empty;
        if (!TryParsePayloadObject(payload, out JsonDocument? document, out error))
        {
            return false;
        }

        using JsonDocument doc = document!;
        if (doc.RootElement.TryGetProperty("expectedManifestRef", out JsonElement element))
        {
            if (element.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(element.GetString()))
            {
                error = "payload.expectedManifestRef must be a non-empty string when present.";
                return false;
            }

            expectedManifestRef = element.GetString()!.Trim();
        }

        return true;
    }

    private static string? Truncate(string? value, int maxLength) =>
        value is null ? null : value.Length <= maxLength ? value : value[..maxLength];
}
