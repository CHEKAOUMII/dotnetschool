// Stage 09 persistence for director subscription requests, against the
// shared director.licenses / license_ledger / events / outbox tables
// (parent-owned core DDL) plus this unit's subscription_requests and
// subscription_request_events tables (SubscriptionRequests.sql). Director
// writes go through the Identity connection, owner reads/decisions through
// Owner. A decision is applied exactly once inside one transaction: the
// request row is locked, the expected revision and Pending status are
// rechecked, the owner proof is consumed by stage 04 bound to the exact
// payload, and only then are the licence upsert + ledger entry (on
// approval), the request transition, the audit events and the durable
// outbox row written together. A byte-identical retry of a landed decision
// returns the stored result without consuming a second proof and without
// writing a second ledger entry; any changed input conflicts.
using Npgsql;
using NpgsqlTypes;

namespace Pencil2.Server.DirectorLicensing;

internal sealed record SubscriptionRequestLicensePreview(
    long CurrentRevision,
    string? CurrentKind,
    DateTimeOffset? CurrentStartsAt,
    DateTimeOffset? CurrentEndsAt,
    DateTimeOffset? ExpectedStartsAt,
    DateTimeOffset? ExpectedEndsAt);

internal sealed record SubscriptionRequestRecord(
    Guid Id,
    Guid DirectorId,
    Guid? TenantId,
    string? SchoolName,
    string? SchoolCode,
    string Kind,
    string Status,
    long Revision,
    string? Message,
    string? PaymentRef,
    string? InternalNote,
    Guid? DecisionOperationId,
    string? DecisionAction,
    string? DecisionStatus,
    string? DecisionFingerprint,
    long? DecidedFromRevision,
    Guid? DecidedBy,
    DateTimeOffset? DecidedAt,
    DateTimeOffset? LicenseStartsAt,
    DateTimeOffset? LicenseEndsAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string IdempotencyKey,
    string CreateFingerprint)
{
    internal string FullName { get; init; } = string.Empty;

    internal SubscriptionRequestLicensePreview? LicensePreview { get; init; }
}

internal enum SubscriptionRequestWriteOutcome
{
    Created,
    Replay,
    Updated,
    NotFound,
    Conflict,
}

internal sealed record SubscriptionRequestWriteResult(
    SubscriptionRequestWriteOutcome Outcome,
    SubscriptionRequestRecord? Record,
    string? Error);

internal enum SubscriptionRequestDecisionOutcome
{
    Updated,
    NotFound,
    Conflict,
    ProofFailed,
}

/// <summary>Decision outcome values persisted on the request row; a replay returns exactly these.</summary>
internal sealed record SubscriptionRequestDecisionValues(
    Guid OperationId,
    string Status,
    long Revision,
    DateTimeOffset? StartsAt,
    DateTimeOffset? EndsAt,
    bool AlreadyApplied);

internal sealed record SubscriptionRequestDecisionResult(
    SubscriptionRequestDecisionOutcome Outcome,
    SubscriptionRequestDecisionValues? Values,
    string? Error);

internal sealed class SubscriptionRequestService
{
    /// <summary>Plural resource segment the owner challenge is bound to.</summary>
    internal const string ResourceSegment = "subscription-requests";

    private const string DetailColumns = """
        r.id, r.director_id, r.tenant_id, r.school_name, r.school_code,
        r.kind, r.status, r.revision, r.message, r.payment_ref, r.internal_note,
        r.decision_operation_id, r.decision_action, r.decision_status,
        r.decision_fingerprint, r.decided_from_revision, r.decided_by,
        r.decided_at, r.license_starts_at, r.license_ends_at, r.created_at,
        r.updated_at, r.idempotency_key, r.create_fingerprint
        """;

    private readonly DirectorDatabase _database;
    private readonly IOwnerSessions _ownerSessions;
    private readonly TimeProvider _timeProvider;
    private readonly Func<DateTimeOffset, DateTimeOffset> _addYear;

    public SubscriptionRequestService(
        DirectorDatabase database,
        IOwnerSessions ownerSessions,
        TimeProvider timeProvider,
        Func<DateTimeOffset, DateTimeOffset>? addYear = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(ownerSessions);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _database = database;
        _ownerSessions = ownerSessions;
        _timeProvider = timeProvider;
        _addYear = addYear ?? DirectorCalendar.AddYear;
    }

    /// <summary>
    /// Creates one Pending request for the director. The idempotency key is
    /// scoped to the director: retrying with the same key and kind returns
    /// the request it first created (<see cref="SubscriptionRequestWriteOutcome.Replay"/>),
    /// the same key with a different kind conflicts, and a second open
    /// request of the same kind conflicts while one is already open.
    /// </summary>
    internal async Task<SubscriptionRequestWriteResult> CreateAsync(
        Guid directorId, string kind, string idempotencyKey, CancellationToken ct)
    {
        RequireDirector(directorId);
        ArgumentException.ThrowIfNullOrEmpty(kind);
        ArgumentException.ThrowIfNullOrEmpty(idempotencyKey);

        string fingerprint = SubscriptionRequestValidation.CreateFingerprint(kind);
        DateTimeOffset now = _timeProvider.GetUtcNow().ToUniversalTime();

        await using NpgsqlConnection connection = await _database.Identity
            .OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection
            .BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            await LockAdvisoryAsync(
                connection, transaction, DirectorKindLockKey(directorId, kind), ct).ConfigureAwait(false);

            if (!await AccountExistsAsync(connection, transaction, directorId, ct).ConfigureAwait(false))
            {
                return new SubscriptionRequestWriteResult(
                    SubscriptionRequestWriteOutcome.NotFound, null, null);
            }

            SubscriptionRequestRecord? byKey = await FindByIdempotencyKeyAsync(
                connection, transaction, directorId, idempotencyKey, ct).ConfigureAwait(false);
            if (byKey is not null)
            {
                return string.Equals(byKey.CreateFingerprint, fingerprint, StringComparison.Ordinal)
                    ? new SubscriptionRequestWriteResult(SubscriptionRequestWriteOutcome.Replay, byKey, null)
                    : new SubscriptionRequestWriteResult(
                        SubscriptionRequestWriteOutcome.Conflict, null, "idempotency_key_conflict");
            }

            if (await HasOpenRequestAsync(
                    connection, transaction, directorId, kind, excludeId: null, ct).ConfigureAwait(false))
            {
                return new SubscriptionRequestWriteResult(
                    SubscriptionRequestWriteOutcome.Conflict, null, "duplicate_open_request");
            }

            (Guid? tenantId, string? schoolName, string? schoolCode) =
                await FindSchoolSnapshotAsync(connection, transaction, directorId, ct).ConfigureAwait(false);

            var record = new SubscriptionRequestRecord(
                Guid.NewGuid(),
                directorId,
                tenantId,
                schoolName,
                schoolCode,
                kind,
                SubscriptionRequestStatuses.Pending,
                1,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                now,
                now,
                idempotencyKey,
                fingerprint);
            await InsertRequestAsync(connection, transaction, record, ct).ConfigureAwait(false);
            await InsertEventAsync(connection, transaction, directorId, record.Id,
                "SubscriptionRequestCreated", null, SubscriptionRequestStatuses.Pending, null, 1, null, now, ct)
                .ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return new SubscriptionRequestWriteResult(SubscriptionRequestWriteOutcome.Created, record, null);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            // A concurrent create won the idempotency or one-open race between
            // the advisory lock and the insert; classify from committed state.
            return await ClassifyCreateConflictAsync(directorId, kind, idempotencyKey, fingerprint, ct)
                .ConfigureAwait(false);
        }
    }

    internal async Task<SubscriptionRequestRecord?> GetForDirectorAsync(
        Guid directorId, Guid requestId, CancellationToken ct)
    {
        RequireDirector(directorId);
        await using NpgsqlConnection connection = await _database.Identity
            .OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand command = CreateCommand(connection, null, $"""
            SELECT {DetailColumns}
            FROM director.subscription_requests r
            WHERE r.id = @id AND r.director_id = @director_id
            """);
        AddGuid(command, "id", requestId);
        AddGuid(command, "director_id", directorId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await ReadSingleAsync(reader, ct).ConfigureAwait(false);
    }

    internal async Task<IReadOnlyList<SubscriptionRequestRecord>> ListForDirectorAsync(
        Guid directorId, CancellationToken ct)
    {
        RequireDirector(directorId);
        await using NpgsqlConnection connection = await _database.Identity
            .OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand command = CreateCommand(connection, null, $"""
            SELECT {DetailColumns}
            FROM director.subscription_requests r
            WHERE r.director_id = @director_id
            ORDER BY r.created_at DESC, r.id DESC
            """);
        AddGuid(command, "director_id", directorId);
        var records = new List<SubscriptionRequestRecord>();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            records.Add(ReadRecord(reader));
        }

        return records;
    }

    /// <summary>
    /// Returns a NeedsInfo request to Pending under a new revision so the
    /// owner can decide it again under a fresh challenge. The landed
    /// NeedsInfo decision's operation/fingerprint snapshot is retained, so
    /// retrying that decision still returns its stored result instead of
    /// being applied a second time to the reopened request.
    /// </summary>
    internal async Task<SubscriptionRequestWriteResult> ResubmitAsync(
        Guid directorId, Guid requestId, long expectedRevision, string? kind, CancellationToken ct)
    {
        RequireDirector(directorId);
        DateTimeOffset now = _timeProvider.GetUtcNow().ToUniversalTime();

        await using NpgsqlConnection connection = await _database.Identity
            .OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection
            .BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            SubscriptionRequestRecord? current = await LockRequestRowAsync(
                connection, transaction, requestId, ct).ConfigureAwait(false);
            if (current is null || current.DirectorId != directorId)
            {
                // Another director's request is indistinguishable from a missing one.
                return new SubscriptionRequestWriteResult(SubscriptionRequestWriteOutcome.NotFound, null, null);
            }

            if (!string.Equals(current.Status, SubscriptionRequestStatuses.NeedsInfo, StringComparison.Ordinal)
                || current.Revision != expectedRevision)
            {
                return new SubscriptionRequestWriteResult(
                    SubscriptionRequestWriteOutcome.Conflict, null, "stale_revision_or_state");
            }

            string newKind = kind ?? current.Kind;
            if (!string.Equals(newKind, current.Kind, StringComparison.Ordinal))
            {
                await LockAdvisoryAsync(
                    connection, transaction, DirectorKindLockKey(directorId, newKind), ct).ConfigureAwait(false);
                if (await HasOpenRequestAsync(
                        connection, transaction, directorId, newKind, excludeId: requestId, ct).ConfigureAwait(false))
                {
                    return new SubscriptionRequestWriteResult(
                        SubscriptionRequestWriteOutcome.Conflict, null, "duplicate_open_request");
                }
            }

            await using (NpgsqlCommand update = CreateCommand(connection, transaction, """
                UPDATE director.subscription_requests
                SET status = @status, kind = @kind, revision = revision + 1,
                    message = NULL, updated_at = @updated_at
                WHERE id = @id AND revision = @expected_revision AND status = @needs_info_status
                """))
            {
                AddText(update, "status", SubscriptionRequestStatuses.Pending);
                AddText(update, "kind", newKind);
                AddTimestamp(update, "updated_at", now);
                AddGuid(update, "id", requestId);
                AddLong(update, "expected_revision", expectedRevision);
                AddText(update, "needs_info_status", SubscriptionRequestStatuses.NeedsInfo);
                int affected = await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                if (affected != 1)
                {
                    return new SubscriptionRequestWriteResult(
                        SubscriptionRequestWriteOutcome.Conflict, null, "stale_revision_or_state");
                }
            }

            long newRevision = current.Revision + 1;
            await InsertEventAsync(connection, transaction, directorId, requestId,
                "SubscriptionRequestResubmitted", SubscriptionRequestStatuses.NeedsInfo,
                SubscriptionRequestStatuses.Pending, current.Revision, newRevision, null, now, ct)
                .ConfigureAwait(false);
            if (current.DecidedBy is { } notifiedOwnerId)
            {
                await InsertOutboxAsync(connection, transaction, notifiedOwnerId,
                    "SubscriptionRequestResubmitted",
                    FormattableString.Invariant($"subscription-request-resubmit:{requestId:D}:{newRevision}"),
                    now, ct).ConfigureAwait(false);
            }

            await transaction.CommitAsync(ct).ConfigureAwait(false);
            SubscriptionRequestRecord updated = current with
            {
                Kind = newKind,
                Status = SubscriptionRequestStatuses.Pending,
                Revision = newRevision,
                Message = null,
                UpdatedAt = now,
            };
            return new SubscriptionRequestWriteResult(SubscriptionRequestWriteOutcome.Updated, updated, null);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return new SubscriptionRequestWriteResult(
                SubscriptionRequestWriteOutcome.Conflict, null, "duplicate_open_request");
        }
    }

    internal async Task<IReadOnlyList<SubscriptionRequestRecord>> ListForOwnerAsync(
        string? status, string? kind, string? search, long limit, long offset, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await _database.Owner
            .OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand command = CreateCommand(connection, null, $"""
            SELECT {DetailColumns}, coalesce(a.full_name, '')
            FROM director.subscription_requests r
            LEFT JOIN director.accounts a ON a.id = r.director_id
            WHERE (@status IS NULL OR r.status = @status)
              AND (@kind IS NULL OR r.kind = @kind)
              AND (@search IS NULL
                   OR position(lower(@search) IN lower(coalesce(a.full_name, ''))) > 0
                   OR position(lower(@search) IN lower(coalesce(r.school_name, ''))) > 0
                   OR position(lower(@search) IN lower(coalesce(r.school_code, ''))) > 0
                   OR position(lower(@search) IN lower(r.id::text)) > 0)
            ORDER BY r.created_at DESC, r.id DESC
            LIMIT @limit OFFSET @offset
            """);
        AddNullableText(command, "status", status);
        AddNullableText(command, "kind", kind);
        AddNullableText(command, "search", string.IsNullOrWhiteSpace(search) ? null : search.Trim());
        AddLong(command, "limit", limit);
        AddLong(command, "offset", offset);
        var records = new List<SubscriptionRequestRecord>();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            records.Add(ReadRecord(reader, includeFullName: true));
        }

        return records;
    }

    internal async Task<SubscriptionRequestRecord?> GetForOwnerAsync(Guid requestId, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await _database.Owner
            .OpenConnectionAsync(ct).ConfigureAwait(false);
        SubscriptionRequestRecord? record;
        await using (NpgsqlCommand command = CreateCommand(connection, null, $"""
            SELECT {DetailColumns}, coalesce(a.full_name, '')
            FROM director.subscription_requests r
            LEFT JOIN director.accounts a ON a.id = r.director_id
            WHERE r.id = @id
            """))
        {
            AddGuid(command, "id", requestId);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            record = await ReadSingleAsync(reader, includeFullName: true, ct).ConfigureAwait(false);
        }

        if (record is null)
        {
            return null;
        }

        SubscriptionRequestLicensePreview preview = await LoadLicensePreviewAsync(
            connection, record.DirectorId, record.Status, ct).ConfigureAwait(false);
        return record with { LicensePreview = preview };
    }

    /// <summary>
    /// Applies one owner decision to a Pending request. The proof is consumed
    /// inside the transaction after the locked revision/status recheck and
    /// (for approvals) the settlement-reference uniqueness recheck, so a
    /// conflict never burns a proof. Approval upserts the personal licence
    /// and appends its ledger entry in the same transaction; every landed
    /// decision writes its audit events and one durable outbox row for the
    /// director (delivery/scheduling belongs to the stage-09 worker slice).
    /// </summary>
    internal async Task<SubscriptionRequestDecisionResult> DecideAsync(
        Guid ownerId,
        string ownerSessionToken,
        Guid requestId,
        long revision,
        Guid challengeId,
        string proof,
        string action,
        string payload,
        SubscriptionRequestDecisionPayload parsed,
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

        string fingerprint = SubscriptionRequestValidation.DecisionFingerprint(action, revision, payload);
        DateTimeOffset now = _timeProvider.GetUtcNow().ToUniversalTime();

        await using NpgsqlConnection connection = await _database.Owner
            .OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection
            .BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            SubscriptionRequestRecord? current = await LockRequestRowAsync(
                connection, transaction, requestId, ct).ConfigureAwait(false);
            if (current is null)
            {
                return new SubscriptionRequestDecisionResult(
                    SubscriptionRequestDecisionOutcome.NotFound, null, null);
            }

            // Byte-identical retry of the decision that already landed: same
            // owner, same decided-from revision, same action+payload
            // fingerprint. Return the stored result; consume nothing, write
            // nothing, and never apply a second licence entry.
            if (current.DecisionOperationId is { } landedOperationId
                && current.DecidedFromRevision == revision
                && current.DecidedBy == ownerId
                && string.Equals(current.DecisionFingerprint, fingerprint, StringComparison.Ordinal))
            {
                long landedRevision = (current.DecidedFromRevision ?? revision) + 1;
                return new SubscriptionRequestDecisionResult(
                    SubscriptionRequestDecisionOutcome.Updated,
                    new SubscriptionRequestDecisionValues(
                        landedOperationId,
                        current.DecisionStatus ?? current.Status,
                        landedRevision,
                        current.LicenseStartsAt,
                        current.LicenseEndsAt,
                        AlreadyApplied: true),
                    null);
            }

            if (current.Revision != revision
                || !string.Equals(current.Status, SubscriptionRequestStatuses.Pending, StringComparison.Ordinal))
            {
                return new SubscriptionRequestDecisionResult(
                    SubscriptionRequestDecisionOutcome.Conflict, null, "stale_revision_or_state");
            }

            string newStatus = SubscriptionRequestActions.ToStatus(action);
            DateTimeOffset? licenseStartsAt = null;
            DateTimeOffset? licenseEndsAt = null;
            string? existingLicenseKind = null;
            DateTimeOffset? existingLicenseEndsAt = null;
            if (string.Equals(action, SubscriptionRequestActions.Approve, StringComparison.Ordinal))
            {
                await LockAdvisoryAsync(connection, transaction,
                    FormattableString.Invariant($"subscription-request-license:{current.DirectorId:D}"), ct)
                    .ConfigureAwait(false);
                (existingLicenseKind, existingLicenseEndsAt, long existingLicenseRevision) = await LockLicenseRowAsync(
                    connection, transaction, current.DirectorId, ct).ConfigureAwait(false);
                if (parsed.LicenseRevision != existingLicenseRevision)
                {
                    return new SubscriptionRequestDecisionResult(
                        SubscriptionRequestDecisionOutcome.Conflict, null, "license_revision_changed");
                }

                if (!SubscriptionRequestValidation.TryComputePaidPeriod(
                        existingLicenseKind, existingLicenseEndsAt, now, _addYear,
                        out DateTimeOffset periodStart, out DateTimeOffset periodEnd))
                {
                    return new SubscriptionRequestDecisionResult(
                        SubscriptionRequestDecisionOutcome.Conflict, null, "invalid_license_period");
                }

                licenseStartsAt = periodStart;
                licenseEndsAt = periodEnd;
                if (await PaymentRefAlreadyUsedAsync(connection, transaction, parsed.PaymentRef!, ct)
                        .ConfigureAwait(false))
                {
                    return new SubscriptionRequestDecisionResult(
                        SubscriptionRequestDecisionOutcome.Conflict, null, "payment_ref_already_used");
                }
            }

            bool consumed = await _ownerSessions.ConsumeAsync(
                connection, transaction, ownerId, ownerSessionToken, challengeId, proof,
                ResourceSegment, requestId, revision, action, payload, ct).ConfigureAwait(false);
            if (!consumed)
            {
                return new SubscriptionRequestDecisionResult(
                    SubscriptionRequestDecisionOutcome.ProofFailed, null, "proof_failed");
            }

            Guid operationId = Guid.NewGuid();
            long newRevision = revision + 1;
            if (string.Equals(action, SubscriptionRequestActions.Approve, StringComparison.Ordinal))
            {
                await UpsertPaidLicenseAsync(connection, transaction, current.DirectorId,
                    operationId, licenseStartsAt!.Value, licenseEndsAt!.Value, ct).ConfigureAwait(false);
                await InsertLedgerEntryAsync(connection, transaction, operationId, current.DirectorId,
                    requestId, licenseStartsAt.Value, licenseEndsAt.Value, parsed.PaymentRef!, now, ct)
                    .ConfigureAwait(false);
                await TrialAllocationService.MarkConversionPendingAsync(
                    connection, transaction, current.DirectorId, now, ct).ConfigureAwait(false);
            }

            await using (NpgsqlCommand update = CreateCommand(connection, transaction, """
                UPDATE director.subscription_requests
                SET status = @status, revision = revision + 1, message = @message,
                    payment_ref = @payment_ref, internal_note = @internal_note,
                    decision_operation_id = @decision_operation_id,
                    decision_action = @decision_action, decision_status = @decision_status,
                    decision_fingerprint = @decision_fingerprint,
                    decided_from_revision = @expected_revision, decided_by = @decided_by,
                    decided_at = @decided_at, license_starts_at = @license_starts_at,
                    license_ends_at = @license_ends_at, updated_at = @updated_at
                WHERE id = @id AND revision = @expected_revision AND status = @pending_status
                """))
            {
                AddText(update, "status", newStatus);
                AddNullableText(update, "message", parsed.Message);
                AddNullableText(update, "payment_ref", parsed.PaymentRef);
                AddNullableText(update, "internal_note", parsed.InternalNote);
                AddGuid(update, "decision_operation_id", operationId);
                AddText(update, "decision_action", action);
                AddText(update, "decision_status", newStatus);
                AddText(update, "decision_fingerprint", fingerprint);
                AddLong(update, "expected_revision", revision);
                AddGuid(update, "decided_by", ownerId);
                AddTimestamp(update, "decided_at", now);
                AddNullableTimestamp(update, "license_starts_at", licenseStartsAt);
                AddNullableTimestamp(update, "license_ends_at", licenseEndsAt);
                AddTimestamp(update, "updated_at", now);
                AddGuid(update, "id", requestId);
                AddText(update, "pending_status", SubscriptionRequestStatuses.Pending);
                int affected = await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                if (affected != 1)
                {
                    return new SubscriptionRequestDecisionResult(
                        SubscriptionRequestDecisionOutcome.Conflict, null, "stale_revision_or_state");
                }
            }

            string eventKind = "SubscriptionRequest" + newStatus;
            await InsertEventAsync(connection, transaction, ownerId, requestId, eventKind,
                SubscriptionRequestStatuses.Pending, newStatus, revision, newRevision, operationId, now, ct)
                .ConfigureAwait(false);
            await InsertOutboxAsync(connection, transaction, current.DirectorId, eventKind,
                FormattableString.Invariant($"subscription-request-decision:{operationId:D}"), now, ct)
                .ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return new SubscriptionRequestDecisionResult(
                SubscriptionRequestDecisionOutcome.Updated,
                new SubscriptionRequestDecisionValues(
                    operationId, newStatus, newRevision, licenseStartsAt, licenseEndsAt, AlreadyApplied: false),
                null);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            // The ledger's unique payment reference (or its unique request /
            // operation ids) is the last line against a concurrent approval
            // settling the same payment twice.
            return new SubscriptionRequestDecisionResult(
                SubscriptionRequestDecisionOutcome.Conflict, null, "payment_ref_already_used");
        }
    }

    private static void RequireDirector(Guid directorId)
    {
        if (directorId == Guid.Empty)
        {
            throw new ArgumentException("A verified director identity is required.", nameof(directorId));
        }
    }

    private static string DirectorKindLockKey(Guid directorId, string kind) =>
        FormattableString.Invariant($"subscription-request-director:{directorId:D}:{kind}");

    private static async Task LockAdvisoryAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string lockKey, CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT pg_advisory_xact_lock(hashtextextended(@lock_key, 0))
            """);
        AddText(command, "lock_key", lockKey);
        _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<SubscriptionRequestRecord?> LockRequestRowAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid requestId, CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, $"""
            SELECT {DetailColumns}
            FROM director.subscription_requests r
            WHERE r.id = @id
            FOR UPDATE
            """);
        AddGuid(command, "id", requestId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await ReadSingleAsync(reader, ct).ConfigureAwait(false);
    }

    private async Task<SubscriptionRequestLicensePreview> LoadLicensePreviewAsync(
        NpgsqlConnection connection, Guid directorId, string requestStatus, CancellationToken ct)
    {
        string? currentKind = null;
        DateTimeOffset? currentStartsAt = null;
        DateTimeOffset? currentEndsAt = null;
        long currentRevision = 0;
        await using (NpgsqlCommand command = CreateCommand(connection, null, """
            SELECT kind, starts_at, ends_at, revision
            FROM director.licenses
            WHERE director_id = @director_id
            """))
        {
            AddGuid(command, "director_id", directorId);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                currentKind = reader.GetString(0);
                currentStartsAt = reader.GetFieldValue<DateTimeOffset>(1).ToUniversalTime();
                currentEndsAt = reader.GetFieldValue<DateTimeOffset>(2).ToUniversalTime();
                currentRevision = reader.GetInt64(3);
            }
        }

        DateTimeOffset? expectedStartsAt = null;
        DateTimeOffset? expectedEndsAt = null;
        if (string.Equals(requestStatus, SubscriptionRequestStatuses.Pending, StringComparison.Ordinal)
            || string.Equals(requestStatus, SubscriptionRequestStatuses.NeedsInfo, StringComparison.Ordinal))
        {
            DateTimeOffset now = _timeProvider.GetUtcNow().ToUniversalTime();
            if (SubscriptionRequestValidation.TryComputePaidPeriod(
                    currentKind, currentEndsAt, now, _addYear,
                    out DateTimeOffset starts, out DateTimeOffset ends))
            {
                expectedStartsAt = starts;
                expectedEndsAt = ends;
            }
        }

        return new SubscriptionRequestLicensePreview(
            currentRevision,
            currentKind,
            currentStartsAt,
            currentEndsAt,
            expectedStartsAt,
            expectedEndsAt);
    }

    private static async Task<(string? Kind, DateTimeOffset? EndsAtUtc, long Revision)> LockLicenseRowAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid directorId, CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT kind, ends_at, revision FROM director.licenses
            WHERE director_id = @director_id
            FOR UPDATE
            """);
        AddGuid(command, "director_id", directorId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return (null, null, 0L);
        }

        return (reader.GetString(0), reader.GetFieldValue<DateTimeOffset>(1).ToUniversalTime(), reader.GetInt64(2));
    }

    private static async Task<bool> AccountExistsAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, Guid directorId, CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT 1 FROM director.accounts WHERE id = @director_id
            """);
        AddGuid(command, "director_id", directorId);
        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return scalar is not null;
    }

    private static async Task<SubscriptionRequestRecord?> FindByIdempotencyKeyAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        Guid directorId,
        string idempotencyKey,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, $"""
            SELECT {DetailColumns}
            FROM director.subscription_requests r
            WHERE r.director_id = @director_id AND r.idempotency_key = @idempotency_key
            """);
        AddGuid(command, "director_id", directorId);
        AddText(command, "idempotency_key", idempotencyKey);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await ReadSingleAsync(reader, ct).ConfigureAwait(false);
    }

    private static async Task<bool> HasOpenRequestAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        Guid directorId,
        string kind,
        Guid? excludeId,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT 1 FROM director.subscription_requests
            WHERE director_id = @director_id AND kind = @kind
              AND status = ANY(@open_statuses)
              AND (@exclude_id IS NULL OR id <> @exclude_id)
            LIMIT 1
            """);
        AddGuid(command, "director_id", directorId);
        AddText(command, "kind", kind);
        command.Parameters.Add(new NpgsqlParameter("open_statuses", NpgsqlDbType.Array | NpgsqlDbType.Text)
        {
            Value = SubscriptionRequestStatuses.Open,
        });
        AddNullableGuid(command, "exclude_id", excludeId);
        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return scalar is not null;
    }

    /// <summary>
    /// School snapshot shown to the owner: the director's current assignment's
    /// profile when one exists, else the latest school request they filed,
    /// else no school yet (a subscription may legitimately precede assignment).
    /// </summary>
    private static async Task<(Guid? TenantId, string? SchoolName, string? SchoolCode)> FindSchoolSnapshotAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid directorId, CancellationToken ct)
    {
        await using (NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT a.tenant_id, p.school_name, p.school_code
            FROM director.assignments a
            LEFT JOIN director.school_profiles p ON p.tenant_id = a.tenant_id
            WHERE a.director_id = @director_id
            ORDER BY CASE
                    WHEN a.status IN ('Active', 'Verified', 'Ending') THEN 0
                    ELSE 1
                END,
                a.ends_at DESC NULLS LAST, a.starts_at DESC NULLS LAST, a.version DESC
            LIMIT 1
            """))
        {
            AddGuid(command, "director_id", directorId);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                return (
                    reader.GetGuid(0),
                    reader.IsDBNull(1) ? null : reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2));
            }
        }

        await using NpgsqlCommand fallback = CreateCommand(connection, transaction, """
            SELECT tenant_id, school_name, school_code
            FROM director.school_requests
            WHERE director_id = @director_id
            ORDER BY created_at DESC
            LIMIT 1
            """);
        AddGuid(fallback, "director_id", directorId);
        await using NpgsqlDataReader fallbackReader = await fallback.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await fallbackReader.ReadAsync(ct).ConfigureAwait(false))
        {
            return (null, null, null);
        }

        return (
            fallbackReader.IsDBNull(0) ? null : fallbackReader.GetGuid(0),
            fallbackReader.IsDBNull(1) ? null : fallbackReader.GetString(1),
            fallbackReader.IsDBNull(2) ? null : fallbackReader.GetString(2));
    }

    private static async Task<bool> PaymentRefAlreadyUsedAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string paymentRef, CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT 1 FROM director.license_ledger WHERE payment_ref = @payment_ref LIMIT 1
            """);
        AddText(command, "payment_ref", paymentRef);
        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return scalar is not null;
    }

    private static async Task UpsertPaidLicenseAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid directorId,
        Guid operationId,
        DateTimeOffset startsAtUtc,
        DateTimeOffset endsAtUtc,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            INSERT INTO director.licenses (director_id, kind, starts_at, ends_at, revision, operation_id)
            VALUES (@director_id, 'Paid', @starts_at, @ends_at, 1, @operation_id)
            ON CONFLICT (director_id) DO UPDATE
            SET kind = 'Paid',
                starts_at = CASE WHEN director.licenses.kind = 'Paid'
                    AND director.licenses.ends_at = EXCLUDED.starts_at
                    THEN director.licenses.starts_at ELSE EXCLUDED.starts_at END,
                ends_at = EXCLUDED.ends_at,
                revision = director.licenses.revision + 1, operation_id = EXCLUDED.operation_id
            """);
        AddGuid(command, "director_id", directorId);
        AddTimestamp(command, "starts_at", startsAtUtc);
        AddTimestamp(command, "ends_at", endsAtUtc);
        AddGuid(command, "operation_id", operationId);
        _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task InsertLedgerEntryAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid operationId,
        Guid directorId,
        Guid requestId,
        DateTimeOffset startsAtUtc,
        DateTimeOffset endsAtUtc,
        string paymentRef,
        DateTimeOffset createdAtUtc,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            INSERT INTO director.license_ledger
                (operation_id, director_id, request_id, kind, starts_at, ends_at, payment_ref, created_at)
            VALUES (@operation_id, @director_id, @request_id, 'Paid', @starts_at, @ends_at, @payment_ref, @created_at)
            """);
        AddGuid(command, "operation_id", operationId);
        AddGuid(command, "director_id", directorId);
        AddGuid(command, "request_id", requestId);
        AddTimestamp(command, "starts_at", startsAtUtc);
        AddTimestamp(command, "ends_at", endsAtUtc);
        AddText(command, "payment_ref", paymentRef);
        AddTimestamp(command, "created_at", createdAtUtc);
        _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task InsertRequestAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, SubscriptionRequestRecord record, CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            INSERT INTO director.subscription_requests
                (id, director_id, tenant_id, school_name, school_code, kind, status, revision,
                 message, payment_ref, internal_note, idempotency_key, create_fingerprint,
                 created_at, updated_at)
            VALUES
                (@id, @director_id, @tenant_id, @school_name, @school_code, @kind, @status, @revision,
                 @message, @payment_ref, @internal_note, @idempotency_key, @create_fingerprint,
                 @created_at, @updated_at)
            """);
        AddGuid(command, "id", record.Id);
        AddGuid(command, "director_id", record.DirectorId);
        AddNullableGuid(command, "tenant_id", record.TenantId);
        AddNullableText(command, "school_name", record.SchoolName);
        AddNullableText(command, "school_code", record.SchoolCode);
        AddText(command, "kind", record.Kind);
        AddText(command, "status", record.Status);
        AddLong(command, "revision", record.Revision);
        AddNullableText(command, "message", record.Message);
        AddNullableText(command, "payment_ref", record.PaymentRef);
        AddNullableText(command, "internal_note", record.InternalNote);
        AddText(command, "idempotency_key", record.IdempotencyKey);
        AddText(command, "create_fingerprint", record.CreateFingerprint);
        AddTimestamp(command, "created_at", record.CreatedAt);
        AddTimestamp(command, "updated_at", record.UpdatedAt);
        _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task InsertEventAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid actorId,
        Guid requestId,
        string kind,
        string? fromStatus,
        string toStatus,
        long? fromRevision,
        long toRevision,
        Guid? operationId,
        DateTimeOffset occurredAtUtc,
        CancellationToken ct)
    {
        await using (NpgsqlCommand command = CreateCommand(connection, transaction, """
            INSERT INTO director.events (id, actor_id, resource_id, kind, occurred_at)
            VALUES (@id, @actor_id, @resource_id, @kind, @occurred_at)
            """))
        {
            AddGuid(command, "id", Guid.NewGuid());
            AddGuid(command, "actor_id", actorId);
            AddGuid(command, "resource_id", requestId);
            AddText(command, "kind", kind);
            AddTimestamp(command, "occurred_at", occurredAtUtc);
            _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using NpgsqlCommand transition = CreateCommand(connection, transaction, """
            INSERT INTO director.subscription_request_events
                (id, request_id, actor_id, kind, from_status, to_status,
                 from_revision, to_revision, operation_id, created_at)
            VALUES (@id, @request_id, @actor_id, @kind, @from_status, @to_status,
                    @from_revision, @to_revision, @operation_id, @created_at)
            """);
        AddGuid(transition, "id", Guid.NewGuid());
        AddGuid(transition, "request_id", requestId);
        AddGuid(transition, "actor_id", actorId);
        AddText(transition, "kind", kind);
        AddNullableText(transition, "from_status", fromStatus);
        AddText(transition, "to_status", toStatus);
        AddNullableLong(transition, "from_revision", fromRevision);
        AddLong(transition, "to_revision", toRevision);
        AddNullableGuid(transition, "operation_id", operationId);
        AddTimestamp(transition, "created_at", occurredAtUtc);
        _ = await transition.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task InsertOutboxAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid recipientId,
        string kind,
        string dedupKey,
        DateTimeOffset dueAtUtc,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            INSERT INTO director.outbox (id, dedup_key, recipient_id, kind, due_at, attempts)
            VALUES (@id, @dedup_key, @recipient_id, @kind, @due_at, 0)
            ON CONFLICT (dedup_key) DO NOTHING
            """);
        AddGuid(command, "id", Guid.NewGuid());
        AddText(command, "dedup_key", dedupKey);
        AddGuid(command, "recipient_id", recipientId);
        AddText(command, "kind", kind);
        AddTimestamp(command, "due_at", dueAtUtc);
        _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task<SubscriptionRequestWriteResult> ClassifyCreateConflictAsync(
        Guid directorId, string kind, string idempotencyKey, string fingerprint, CancellationToken ct)
    {
        _ = kind;
        await using NpgsqlConnection connection = await _database.Identity
            .OpenConnectionAsync(ct).ConfigureAwait(false);
        SubscriptionRequestRecord? byKey = await FindByIdempotencyKeyAsync(
            connection, null, directorId, idempotencyKey, ct).ConfigureAwait(false);
        if (byKey is not null)
        {
            return string.Equals(byKey.CreateFingerprint, fingerprint, StringComparison.Ordinal)
                ? new SubscriptionRequestWriteResult(SubscriptionRequestWriteOutcome.Replay, byKey, null)
                : new SubscriptionRequestWriteResult(
                    SubscriptionRequestWriteOutcome.Conflict, null, "idempotency_key_conflict");
        }

        return new SubscriptionRequestWriteResult(
            SubscriptionRequestWriteOutcome.Conflict, null, "duplicate_open_request");
    }

    private static async Task<SubscriptionRequestRecord?> ReadSingleAsync(
        NpgsqlDataReader reader, CancellationToken ct) =>
        await ReadSingleAsync(reader, includeFullName: false, ct).ConfigureAwait(false);

    private static async Task<SubscriptionRequestRecord?> ReadSingleAsync(
        NpgsqlDataReader reader, bool includeFullName, CancellationToken ct)
    {
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return ReadRecord(reader, includeFullName);
    }

    private static SubscriptionRequestRecord ReadRecord(NpgsqlDataReader reader, bool includeFullName = false)
    {
        var record = new SubscriptionRequestRecord(
            reader.GetGuid(0),
            reader.GetGuid(1),
            GetNullableGuid(reader, 2),
            GetNullableString(reader, 3),
            GetNullableString(reader, 4),
            reader.GetString(5),
            reader.GetString(6),
            reader.GetInt64(7),
            GetNullableString(reader, 8),
            GetNullableString(reader, 9),
            GetNullableString(reader, 10),
            GetNullableGuid(reader, 11),
            GetNullableString(reader, 12),
            GetNullableString(reader, 13),
            GetNullableString(reader, 14),
            GetNullableLong(reader, 15),
            GetNullableGuid(reader, 16),
            GetNullableTimestamp(reader, 17),
            GetNullableTimestamp(reader, 18),
            GetNullableTimestamp(reader, 19),
            reader.GetFieldValue<DateTimeOffset>(20).ToUniversalTime(),
            reader.GetFieldValue<DateTimeOffset>(21).ToUniversalTime(),
            reader.GetString(22),
            reader.GetString(23));
        return includeFullName
            ? record with { FullName = reader.GetString(24) }
            : record;
    }

    private static Guid? GetNullableGuid(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetGuid(ordinal);

    private static string? GetNullableString(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private static long? GetNullableLong(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetInt64(ordinal);

    private static DateTimeOffset? GetNullableTimestamp(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<DateTimeOffset>(ordinal).ToUniversalTime();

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

    private static void AddNullableText(NpgsqlCommand command, string name, string? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Text)
        {
            Value = (object?)value ?? DBNull.Value,
        });

    private static void AddLong(NpgsqlCommand command, string name, long value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Bigint) { Value = value });

    private static void AddNullableLong(NpgsqlCommand command, string name, long? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Bigint)
        {
            Value = (object?)value ?? DBNull.Value,
        });

    private static void AddTimestamp(NpgsqlCommand command, string name, DateTimeOffset value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz) { Value = value });

    private static void AddNullableTimestamp(NpgsqlCommand command, string name, DateTimeOffset? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz)
        {
            Value = (object?)value ?? DBNull.Value,
        });
}
