// Durable outbox store for director notifications (V23). The shared
// director.outbox core columns (id, dedup_key, recipient_id, kind, due_at,
// delivered_at, attempts) are preserved verbatim; Notifications.sql adds
// status/claim/next-attempt/source columns. Claiming is a single atomic
// UPDATE ... SKIP LOCKED with a per-row fencing token: an expired lease may
// be reclaimed by another worker, and the stale token can then no longer
// complete, fail or cancel the row. Delivery is therefore at-least-once
// with the stable outbox id/dedup key passed to the provider for its own
// deduplication; a licence decision is never rolled back by a send failure.
using Npgsql;
using NpgsqlTypes;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>Durable claiming/delivery operations over <c>director.outbox</c>.</summary>
internal interface IDirectorNotificationStore
{
    /// <summary>Inserts one planned row; false when the dedup key already exists.</summary>
    Task<bool> EnqueueAsync(DirectorNotificationPlan plan, CancellationToken ct);

    /// <summary>
    /// Cancels pending (or expired-claim) rows for one source. When
    /// <paramref name="beforeVersionExclusive"/> is set only older versions
    /// are cancelled -- the renewal path that supersedes a licence series.
    /// Returns the number of rows cancelled.
    /// </summary>
    Task<int> CancelPendingForSourceAsync(
        string sourceKind, Guid sourceId, long? beforeVersionExclusive, DateTimeOffset nowUtc, CancellationToken ct);

    /// <summary>
    /// Cancels already-enqueued pending (or expired-claim) threshold rows of
    /// the same source version and recipient that are older (larger
    /// <c>threshold_days</c>) than the nearest useful due threshold.
    /// </summary>
    Task<int> CancelSupersededThresholdsAsync(
        string sourceKind, Guid sourceId, long sourceVersion, Guid recipientId,
        int minKeptThresholdDays, DateTimeOffset nowUtc, CancellationToken ct);

    /// <summary>
    /// Cancels pending (or expired-claim) hold escalation rows for one archive,
    /// keeping only <paramref name="keepDedupKey"/> when supplied.
    /// </summary>
    Task<int> CancelPendingHoldEscalationsAsync(
        Guid archiveId, string? keepDedupKey, DateTimeOffset nowUtc, CancellationToken ct);

    /// <summary>Records a documented audit event (e.g. overdue hold escalation) when newly triggered.</summary>
    Task RecordEventAsync(Guid actorId, Guid resourceId, string kind, DateTimeOffset occurredAtUtc, CancellationToken ct);

    /// <summary>Atomically leases up to <paramref name="batchSize"/> due rows to one worker.</summary>
    Task<IReadOnlyList<DirectorNotificationClaim>> ClaimDueAsync(
        DateTimeOffset nowUtc, TimeSpan leaseDuration, int batchSize, CancellationToken ct);

    /// <summary>Marks a leased row delivered. False when the lease was lost or expired.</summary>
    Task<bool> CompleteDeliveryAsync(Guid id, Guid claimToken, DateTimeOffset nowUtc, CancellationToken ct);

    /// <summary>
    /// Records one failed attempt under a live lease: back to Pending with a
    /// next-attempt time, or terminal Failed when <paramref name="deadLetter"/>
    /// is set. Only the sanitized error code is stored, never exception text.
    /// </summary>
    Task<DirectorNotificationFailureOutcome> RecordFailureAsync(
        Guid id, Guid claimToken, DateTimeOffset nowUtc, DateTimeOffset nextAttemptUtc,
        bool deadLetter, string errorCode, CancellationToken ct);

    /// <summary>Cancels a leased row (recipient ineligible or stale threshold). False when the lease was lost.</summary>
    Task<bool> CancelClaimedAsync(Guid id, Guid claimToken, DateTimeOffset nowUtc, CancellationToken ct);
}

/// <summary>
/// Transactional outbox writer for decision transactions (stage 09): the
/// owning unit inserts the notification row inside its own licence/decision
/// transaction on its own connection, so the row commits or rolls back with
/// the decision. Re-planning the same dedup key inside a retry is a no-op.
/// </summary>
internal static class DirectorNotificationOutboxWriter
{
    internal static async Task<bool> EnqueueAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, DirectorNotificationPlan plan, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(plan);
        bool hasSource = !string.IsNullOrEmpty(plan.SourceKind);
        await using var command = new NpgsqlCommand(EnqueueSql, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = Guid.NewGuid() });
        command.Parameters.Add(new NpgsqlParameter("dedup_key", NpgsqlDbType.Text) { Value = plan.DedupKey });
        command.Parameters.Add(new NpgsqlParameter("recipient_id", NpgsqlDbType.Uuid) { Value = plan.RecipientId });
        command.Parameters.Add(new NpgsqlParameter("kind", NpgsqlDbType.Text) { Value = plan.Kind });
        command.Parameters.Add(new NpgsqlParameter("due_at", NpgsqlDbType.TimestampTz) { Value = plan.DueAtUtc });
        command.Parameters.Add(new NpgsqlParameter("source_kind", NpgsqlDbType.Text) { Value = hasSource ? plan.SourceKind : DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("source_id", NpgsqlDbType.Uuid) { Value = hasSource ? plan.SourceId : DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("source_version", NpgsqlDbType.Bigint) { Value = hasSource ? plan.SourceVersion : DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("threshold_days", NpgsqlDbType.Integer) { Value = hasSource ? plan.ThresholdDays : DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("deadline_at", NpgsqlDbType.TimestampTz) { Value = hasSource ? plan.DeadlineUtc : DBNull.Value });
        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return scalar is not null;
    }

    internal const string EnqueueSql = """
        INSERT INTO director.outbox
            (id, dedup_key, recipient_id, kind, due_at, attempts,
             status, source_kind, source_id, source_version, threshold_days, deadline_at)
        VALUES
            (@id, @dedup_key, @recipient_id, @kind, @due_at, 0,
             'Pending', @source_kind, @source_id, @source_version, @threshold_days, @deadline_at)
        ON CONFLICT (dedup_key) DO NOTHING
        RETURNING id;
        """;
}

/// <summary>Npgsql implementation of <see cref="IDirectorNotificationStore"/>.</summary>
internal sealed class DirectorNotificationNpgsqlStore : IDirectorNotificationStore
{
    private readonly NpgsqlDataSource _dataSource;

    internal DirectorNotificationNpgsqlStore(NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _dataSource = dataSource;
    }

    public async Task<bool> EnqueueAsync(DirectorNotificationPlan plan, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(plan);
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        return await DirectorNotificationOutboxWriter.EnqueueAsync(connection, null, plan, ct).ConfigureAwait(false);
    }

    public async Task<int> CancelPendingForSourceAsync(
        string sourceKind, Guid sourceId, long? beforeVersionExclusive, DateTimeOffset nowUtc, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(sourceKind))
        {
            throw new ArgumentException("Source kind is required.", nameof(sourceKind));
        }

        if (sourceId == Guid.Empty)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceId), sourceId, "Source id is required.");
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(CancelPendingSql, connection);
        command.Parameters.Add(new NpgsqlParameter("source_kind", NpgsqlDbType.Text) { Value = sourceKind });
        command.Parameters.Add(new NpgsqlParameter("source_id", NpgsqlDbType.Uuid) { Value = sourceId });
        command.Parameters.Add(new NpgsqlParameter("before_version", NpgsqlDbType.Bigint)
        {
            Value = beforeVersionExclusive ?? (object)DBNull.Value,
        });
        command.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = nowUtc.ToUniversalTime() });
        return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<int> CancelSupersededThresholdsAsync(
        string sourceKind, Guid sourceId, long sourceVersion, Guid recipientId,
        int minKeptThresholdDays, DateTimeOffset nowUtc, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(sourceKind))
        {
            throw new ArgumentException("Source kind is required.", nameof(sourceKind));
        }

        if (sourceId == Guid.Empty || recipientId == Guid.Empty)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceId), "Source id and recipient id are required.");
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(CancelSupersededThresholdsSql, connection);
        command.Parameters.Add(new NpgsqlParameter("source_kind", NpgsqlDbType.Text) { Value = sourceKind });
        command.Parameters.Add(new NpgsqlParameter("source_id", NpgsqlDbType.Uuid) { Value = sourceId });
        command.Parameters.Add(new NpgsqlParameter("source_version", NpgsqlDbType.Bigint) { Value = sourceVersion });
        command.Parameters.Add(new NpgsqlParameter("recipient_id", NpgsqlDbType.Uuid) { Value = recipientId });
        command.Parameters.Add(new NpgsqlParameter("min_kept_threshold_days", NpgsqlDbType.Integer) { Value = minKeptThresholdDays });
        command.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = nowUtc.ToUniversalTime() });
        return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<int> CancelPendingHoldEscalationsAsync(
        Guid archiveId, string? keepDedupKey, DateTimeOffset nowUtc, CancellationToken ct)
    {
        if (archiveId == Guid.Empty)
        {
            throw new ArgumentOutOfRangeException(nameof(archiveId), archiveId, "Archive id is required.");
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(CancelPendingHoldEscalationsSql, connection);
        command.Parameters.Add(new NpgsqlParameter("archive_prefix", NpgsqlDbType.Text)
        {
            Value = DirectorNotificationPlanner.HoldEscalationPrefix(archiveId) + "%",
        });
        command.Parameters.Add(new NpgsqlParameter("keep_dedup_key", NpgsqlDbType.Text)
        {
            Value = string.IsNullOrWhiteSpace(keepDedupKey) ? DBNull.Value : keepDedupKey,
        });
        command.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = nowUtc.ToUniversalTime() });
        return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task RecordEventAsync(
        Guid actorId, Guid resourceId, string kind, DateTimeOffset occurredAtUtc, CancellationToken ct)
    {
        if (actorId == Guid.Empty || resourceId == Guid.Empty || string.IsNullOrWhiteSpace(kind))
        {
            return;
        }

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using (var check = new NpgsqlCommand("SELECT to_regclass('director.events') IS NOT NULL;", connection))
        {
            if (await check.ExecuteScalarAsync(ct).ConfigureAwait(false) is not true)
            {
                return;
            }
        }

        await using var command = new NpgsqlCommand(RecordEventSql, connection);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = Guid.NewGuid() });
        command.Parameters.Add(new NpgsqlParameter("actor_id", NpgsqlDbType.Uuid) { Value = actorId });
        command.Parameters.Add(new NpgsqlParameter("resource_id", NpgsqlDbType.Uuid) { Value = resourceId });
        command.Parameters.Add(new NpgsqlParameter("kind", NpgsqlDbType.Text) { Value = kind });
        command.Parameters.Add(new NpgsqlParameter("occurred_at", NpgsqlDbType.TimestampTz) { Value = occurredAtUtc.ToUniversalTime() });
        _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DirectorNotificationClaim>> ClaimDueAsync(
        DateTimeOffset nowUtc, TimeSpan leaseDuration, int batchSize, CancellationToken ct)
    {
        if (batchSize < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(batchSize), batchSize, "Batch size must be positive.");
        }

        if (leaseDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(leaseDuration), leaseDuration, "Lease duration must be positive.");
        }

        DateTimeOffset now = nowUtc.ToUniversalTime();
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(ClaimSql, connection);
        command.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = now });
        command.Parameters.Add(new NpgsqlParameter("lease_expires_at", NpgsqlDbType.TimestampTz) { Value = now.Add(leaseDuration) });
        command.Parameters.Add(new NpgsqlParameter("batch_size", NpgsqlDbType.Integer) { Value = batchSize });

        var claims = new List<DirectorNotificationClaim>();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            claims.Add(new DirectorNotificationClaim(
                Id: reader.GetFieldValue<Guid>(0),
                DedupKey: reader.GetString(1),
                RecipientId: reader.GetFieldValue<Guid>(2),
                Kind: reader.GetString(3),
                DueAtUtc: reader.GetFieldValue<DateTimeOffset>(4),
                DeadlineUtc: reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5),
                SourceKind: reader.IsDBNull(6) ? string.Empty : reader.GetString(6),
                SourceId: reader.IsDBNull(7) ? Guid.Empty : reader.GetFieldValue<Guid>(7),
                SourceVersion: reader.IsDBNull(8) ? 0 : reader.GetFieldValue<long>(8),
                ThresholdDays: reader.IsDBNull(9) ? 0 : reader.GetFieldValue<int>(9),
                Attempts: reader.GetFieldValue<int>(10),
                ClaimToken: reader.GetFieldValue<Guid>(11),
                ClaimExpiresAtUtc: reader.GetFieldValue<DateTimeOffset>(12)));
        }

        return claims;
    }

    public async Task<bool> CompleteDeliveryAsync(Guid id, Guid claimToken, DateTimeOffset nowUtc, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(CompleteSql, connection);
        AddLeaseParameters(command, id, claimToken, nowUtc);
        return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    public async Task<DirectorNotificationFailureOutcome> RecordFailureAsync(
        Guid id, Guid claimToken, DateTimeOffset nowUtc, DateTimeOffset nextAttemptUtc,
        bool deadLetter, string errorCode, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(errorCode))
        {
            throw new ArgumentException("A sanitized error code is required.", nameof(errorCode));
        }

        string sql = deadLetter ? RecordDeadLetterSql : RecordRetrySql;
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        AddLeaseParameters(command, id, claimToken, nowUtc);
        command.Parameters.Add(new NpgsqlParameter("next_attempt_at", NpgsqlDbType.TimestampTz)
        {
            Value = deadLetter ? DBNull.Value : nextAttemptUtc.ToUniversalTime(),
        });
        command.Parameters.Add(new NpgsqlParameter("last_error", NpgsqlDbType.Text) { Value = SanitizeErrorCode(errorCode) });
        int affected = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        if (affected != 1)
        {
            return DirectorNotificationFailureOutcome.LeaseLost;
        }

        return deadLetter
            ? DirectorNotificationFailureOutcome.DeadLettered
            : DirectorNotificationFailureOutcome.RetryScheduled;
    }

    public async Task<bool> CancelClaimedAsync(Guid id, Guid claimToken, DateTimeOffset nowUtc, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(CancelClaimedSql, connection);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = id });
        command.Parameters.Add(new NpgsqlParameter("claim_token", NpgsqlDbType.Uuid) { Value = claimToken });
        command.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = nowUtc.ToUniversalTime() });
        return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    /// <summary>Truncates free-form error text to a short code-like token safe to persist and log.</summary>
    internal static string SanitizeErrorCode(string errorCode)
    {
        string trimmed = errorCode.Trim();
        return trimmed.Length <= 64 ? trimmed : trimmed[..64];
    }

    private static void AddLeaseParameters(NpgsqlCommand command, Guid id, Guid claimToken, DateTimeOffset nowUtc)
    {
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = id });
        command.Parameters.Add(new NpgsqlParameter("claim_token", NpgsqlDbType.Uuid) { Value = claimToken });
        command.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = nowUtc.ToUniversalTime() });
    }

    private const string ClaimSql = """
        WITH picked AS (
            SELECT id
            FROM director.outbox
            WHERE status IN ('Pending', 'Claimed')
              AND delivered_at IS NULL
              AND kind NOT IN ('ContactVerification', 'AccountRecovery', 'DeviceStepUp')
              AND COALESCE(next_attempt_at, due_at) <= @now
              AND (status = 'Pending' OR claim_expires_at IS NULL OR claim_expires_at <= @now)
            ORDER BY COALESCE(next_attempt_at, due_at), id
            FOR UPDATE SKIP LOCKED
            LIMIT @batch_size
        )
        UPDATE director.outbox AS o
        SET status = 'Claimed',
            claim_token = gen_random_uuid(),
            claim_expires_at = @lease_expires_at,
            version = o.version + 1,
            updated_at = @now
        FROM picked
        WHERE o.id = picked.id
        RETURNING o.id, o.dedup_key, o.recipient_id, o.kind, o.due_at, o.deadline_at,
                  o.source_kind, o.source_id, o.source_version, o.threshold_days,
                  o.attempts, o.claim_token, o.claim_expires_at;
        """;

    private const string CompleteSql = """
        UPDATE director.outbox
        SET status = 'Delivered',
            delivered_at = @now,
            attempts = attempts + 1,
            claim_token = NULL,
            claim_expires_at = NULL,
            next_attempt_at = NULL,
            last_error = NULL,
            version = version + 1,
            updated_at = @now
        WHERE id = @id AND status = 'Claimed' AND claim_token = @claim_token AND claim_expires_at > @now;
        """;

    private const string RecordRetrySql = """
        UPDATE director.outbox
        SET status = 'Pending',
            attempts = attempts + 1,
            claim_token = NULL,
            claim_expires_at = NULL,
            next_attempt_at = @next_attempt_at,
            last_error = @last_error,
            version = version + 1,
            updated_at = @now
        WHERE id = @id AND status = 'Claimed' AND claim_token = @claim_token AND claim_expires_at > @now;
        """;

    private const string RecordDeadLetterSql = """
        UPDATE director.outbox
        SET status = 'Failed',
            attempts = attempts + 1,
            claim_token = NULL,
            claim_expires_at = NULL,
            next_attempt_at = NULL,
            last_error = @last_error,
            version = version + 1,
            updated_at = @now
        WHERE id = @id AND status = 'Claimed' AND claim_token = @claim_token AND claim_expires_at > @now;
        """;

    private const string CancelClaimedSql = """
        UPDATE director.outbox
        SET status = 'Cancelled',
            claim_token = NULL,
            claim_expires_at = NULL,
            next_attempt_at = NULL,
            version = version + 1,
            updated_at = @now
        WHERE id = @id AND status = 'Claimed' AND claim_token = @claim_token;
        """;

    private const string CancelPendingSql = """
        UPDATE director.outbox
        SET status = 'Cancelled',
            claim_token = NULL,
            claim_expires_at = NULL,
            next_attempt_at = NULL,
            version = version + 1,
            updated_at = @now
        WHERE source_kind = @source_kind
          AND source_id = @source_id
          AND delivered_at IS NULL
          AND (@before_version IS NULL OR source_version < @before_version)
          AND (status = 'Pending' OR (status = 'Claimed' AND claim_expires_at <= @now));
        """;

    private const string CancelSupersededThresholdsSql = """
        UPDATE director.outbox
        SET status = 'Cancelled',
            claim_token = NULL,
            claim_expires_at = NULL,
            next_attempt_at = NULL,
            version = version + 1,
            updated_at = @now
        WHERE source_kind = @source_kind
          AND source_id = @source_id
          AND source_version = @source_version
          AND recipient_id = @recipient_id
          AND threshold_days IS NOT NULL
          AND threshold_days > @min_kept_threshold_days
          AND due_at <= @now
          AND delivered_at IS NULL
          AND (status = 'Pending' OR (status = 'Claimed' AND claim_expires_at <= @now));
        """;

    private const string CancelPendingHoldEscalationsSql = """
        UPDATE director.outbox
        SET status = 'Cancelled',
            claim_token = NULL,
            claim_expires_at = NULL,
            next_attempt_at = NULL,
            version = version + 1,
            updated_at = @now
        WHERE source_kind IS NULL
          AND dedup_key LIKE @archive_prefix
          AND (@keep_dedup_key IS NULL OR dedup_key <> @keep_dedup_key)
          AND delivered_at IS NULL
          AND (status = 'Pending' OR (status = 'Claimed' AND claim_expires_at <= @now));
        """;

    private const string RecordEventSql = """
        INSERT INTO director.events (id, actor_id, resource_id, kind, occurred_at)
        VALUES (@id, @actor_id, @resource_id, @kind, @occurred_at);
        """;
}
