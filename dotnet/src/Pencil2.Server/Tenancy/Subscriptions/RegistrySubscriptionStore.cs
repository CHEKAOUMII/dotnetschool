// Batch-15 wired component (feature 15): PostgreSQL-backed registry
// subscription store behind the proposed disabled-by-default gate. Per the
// migration text in subscription-registry-migration.sql.txt it stores only
// routing-level subscription facts keyed by tenant id — never secrets, never
// student data — and appends one registry.audit_events row (in the same
// transaction) per applied mutation. It never reads or writes
// registry.tenants, so it cannot change operational status or
// access_generation and therefore never revives sessions. Not registered in
// Program.cs and not called by TenantRouter yet; coordinator integration is
// a separate step (see SubscriptionEnforcement.ProposedGateConfigurationKey).
using System.Globalization;
using Npgsql;
using NpgsqlTypes;

namespace Pencil2.Server.Tenancy.Subscriptions;

/// <summary>
/// One tenant's stored subscription contract as persisted in
/// <c>registry.tenant_subscriptions</c>. Every contract date is nullable: a
/// missing period (both bounds null) means "no contract known" and maps to
/// the <see cref="SubscriptionState.Unknown"/> fail-closed state while the
/// feature gate is on. <see cref="Revision"/> is the store-local optimistic
/// concurrency token, bumped by the table's BEFORE UPDATE trigger.
/// </summary>
public sealed record RegistrySubscriptionRecord
{
    public RegistrySubscriptionRecord(
        Guid tenantId,
        SubscriptionState storedState,
        DateTimeOffset? periodStartUtc,
        DateTimeOffset? periodEndUtc,
        DateTimeOffset? graceEndUtc,
        DateTimeOffset? retentionEndUtc,
        string? lastRenewalOperationId,
        string? lastSuspensionOperationId,
        long revision)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        }

        if (!Enum.IsDefined(storedState))
        {
            throw new ArgumentOutOfRangeException(nameof(storedState), storedState, "Unknown subscription state.");
        }

        if (revision < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(revision), revision, "Subscription revision must be at least 1.");
        }

        TenantId = tenantId;
        StoredState = storedState;
        PeriodStartUtc = periodStartUtc?.ToUniversalTime();
        PeriodEndUtc = periodEndUtc?.ToUniversalTime();
        GraceEndUtc = graceEndUtc?.ToUniversalTime();
        RetentionEndUtc = retentionEndUtc?.ToUniversalTime();
        LastRenewalOperationId = NormalizeOperationId(lastRenewalOperationId, nameof(lastRenewalOperationId));
        LastSuspensionOperationId = NormalizeOperationId(lastSuspensionOperationId, nameof(lastSuspensionOperationId));
        Revision = revision;
    }

    public Guid TenantId { get; init; }

    public SubscriptionState StoredState { get; init; }

    public DateTimeOffset? PeriodStartUtc { get; init; }

    public DateTimeOffset? PeriodEndUtc { get; init; }

    public DateTimeOffset? GraceEndUtc { get; init; }

    public DateTimeOffset? RetentionEndUtc { get; init; }

    public string? LastRenewalOperationId { get; init; }

    /// <summary>
    /// Operation id of the last applied subscription suspension. Never
    /// cleared by a later renewal, so replaying the same suspension after a
    /// renewal stays a no-op instead of re-suspending.
    /// </summary>
    public string? LastSuspensionOperationId { get; init; }

    public long Revision { get; init; }

    /// <summary>True only when both period bounds are known.</summary>
    public bool HasContractDates => PeriodStartUtc.HasValue && PeriodEndUtc.HasValue;

    /// <summary>
    /// Maps this record onto the isolated snapshot type, or returns
    /// <c>null</c> when the period is unknown (fail-closed upstream).
    /// </summary>
    public SubscriptionSnapshotIsolated? ToIsolatedSnapshot() =>
        HasContractDates
            ? new SubscriptionSnapshotIsolated(
                TenantId,
                StoredState,
                PeriodStartUtc!.Value,
                PeriodEndUtc!.Value,
                GraceEndUtc,
                RetentionEndUtc,
                LastRenewalOperationId)
            : null;

    private static string? NormalizeOperationId(string? operationId, string paramName)
    {
        if (operationId is null)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(operationId))
        {
            throw new ArgumentException("Operation id must not be blank when supplied.", paramName);
        }

        return operationId.Trim();
    }
}

/// <summary>
/// The full contract values a mutation writes. All dates are explicit caller
/// supplied parameters (no decided period/grace/retention value is assumed
/// anywhere in this track); nulls are stored as-is and fail closed upstream.
/// </summary>
public sealed record RegistrySubscriptionWrite(
    Guid TenantId,
    SubscriptionState StoredState,
    DateTimeOffset? PeriodStartUtc,
    DateTimeOffset? PeriodEndUtc,
    DateTimeOffset? GraceEndUtc,
    DateTimeOffset? RetentionEndUtc,
    string? LastRenewalOperationId,
    string? LastSuspensionOperationId);

/// <summary>
/// One append-only audit row for a subscription mutation. The wired layer
/// uses a <see cref="Guid"/> operation id so it maps 1:1 onto
/// <c>registry.audit_events.operation_id</c>; <see cref="Actor"/> for platform
/// actions is <c>platform-operator:&lt;operator-guid&gt;</c> (built by
/// <see cref="PlatformAdminService"/>), never a school account.
/// </summary>
public sealed record RegistrySubscriptionAudit
{
    public RegistrySubscriptionAudit(Guid operationId, string actor, string action, string reason, string outcome)
    {
        if (operationId == Guid.Empty)
        {
            throw new ArgumentException("Audit operation id must not be empty.", nameof(operationId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        ArgumentException.ThrowIfNullOrWhiteSpace(outcome);
        if (actor.Trim().Length > 256 || action.Trim().Length > 128 || reason.Trim().Length > 500 || outcome.Trim().Length > 64)
        {
            throw new ArgumentException("Audit actor, action, reason or outcome exceeds its length limit.");
        }

        if (ContainsControlCharacters(actor) || ContainsControlCharacters(action)
            || ContainsControlCharacters(reason) || ContainsControlCharacters(outcome))
        {
            throw new ArgumentException("Audit actor, action, reason and outcome must not contain control characters.");
        }

        OperationId = operationId;
        Actor = actor.Trim();
        Action = action.Trim();
        Reason = reason.Trim();
        Outcome = outcome.Trim();
    }

    public Guid OperationId { get; init; }

    public string Actor { get; init; }

    public string Action { get; init; }

    public string Reason { get; init; }

    public string Outcome { get; init; }

    private static bool ContainsControlCharacters(string value)
    {
        foreach (char c in value)
        {
            if (char.IsControl(c))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>Optimistic-concurrency failure after all service retries.</summary>
public sealed class RegistrySubscriptionConcurrencyException : InvalidOperationException
{
    public RegistrySubscriptionConcurrencyException()
        : base("The subscription record changed concurrently; the operation was not applied.")
    {
    }
}

/// <summary>
/// PostgreSQL store for <c>registry.tenant_subscriptions</c> on the registry
/// data source. Reads return <c>null</c> when no row exists (missing
/// subscription = Unknown = fail-closed when the gate is on). Writes are
/// single transactions that update the contract row and append the audit row
/// together; <see cref="UpdateAsync"/> is guarded by the expected
/// <see cref="RegistrySubscriptionRecord.Revision"/> and returns <c>null</c>
/// on a revision conflict (or <c>23505</c> on insert conflict) so the caller
/// can re-read and retry idempotently. The data source is caller-owned and
/// is never disposed here.
/// </summary>
public sealed class RegistrySubscriptionStore
{
    private const string UniqueViolationSqlState = "23505";

    private readonly NpgsqlDataSource _registry;

    public RegistrySubscriptionStore(NpgsqlDataSource registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        _registry = registry;
    }

    /// <summary>Returns the tenant's subscription, or <c>null</c> when none is stored.</summary>
    public async Task<RegistrySubscriptionRecord?> GetAsync(Guid tenantId, CancellationToken ct = default)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        }

        ct.ThrowIfCancellationRequested();
        await using NpgsqlConnection connection = await _registry.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT tenant_id, stored_state, period_start_utc, period_end_utc,
                   grace_end_utc, retention_end_utc, last_renewal_operation_id,
                   last_suspension_operation_id, revision
            FROM registry.tenant_subscriptions
            WHERE tenant_id = @tenant_id
            """,
            connection);
        command.Parameters.Add(TenantParameter(tenantId));
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return ReadRecord(reader);
    }

    /// <summary>
    /// Inserts a new contract row plus its audit row in one transaction.
    /// Returns <c>null</c> when the tenant already has a row (unique
    /// violation) so the caller can re-read and decide idempotently.
    /// Wave-9: when <paramref name="ledger"/> is supplied, its hash-chained
    /// entry is appended in the same transaction (revision_after is the
    /// revision this insert actually produced); a duplicate ledger
    /// operation id also returns <c>null</c> so the caller replays
    /// idempotently instead of double-applying. Ledger writes are opt-in:
    /// existing callers that pass none keep the pre-wave-9 behaviour.
    /// </summary>
    public async Task<RegistrySubscriptionRecord?> InsertAsync(
        RegistrySubscriptionWrite write,
        RegistrySubscriptionAudit audit,
        SubscriptionLedgerWrite? ledger = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(write);
        ArgumentNullException.ThrowIfNull(audit);
        ValidateWrite(write);
        SubscriptionLedgerWrite? checkedLedger = ValidateLedger(ledger, write.TenantId, audit.OperationId);
        ct.ThrowIfCancellationRequested();

        try
        {
            await using NpgsqlConnection connection = await _registry.OpenConnectionAsync(ct).ConfigureAwait(false);
            await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

            await using var insert = new NpgsqlCommand(
                """
                INSERT INTO registry.tenant_subscriptions
                    (tenant_id, stored_state, period_start_utc, period_end_utc,
                     grace_end_utc, retention_end_utc, last_renewal_operation_id,
                     last_suspension_operation_id)
                VALUES (@tenant_id, @stored_state, @period_start_utc, @period_end_utc,
                        @grace_end_utc, @retention_end_utc, @last_renewal_operation_id,
                        @last_suspension_operation_id)
                RETURNING revision
                """,
                connection,
                transaction);
            AddWriteParameters(insert, write);
            object? revisionScalar = await insert.ExecuteScalarAsync(ct).ConfigureAwait(false);
            long revision = Convert.ToInt64(revisionScalar, CultureInfo.InvariantCulture);

            if (checkedLedger is not null)
            {
                await AppendLedgerAsync(connection, transaction, checkedLedger, revision, ct).ConfigureAwait(false);
            }

            await InsertAuditAsync(connection, transaction, write.TenantId, audit, ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);

            return ToRecord(write, revision);
        }
        catch (PostgresException ex) when (ex.SqlState == UniqueViolationSqlState)
        {
            return null;
        }
    }

    /// <summary>
    /// Updates a contract row guarded by <paramref name="expectedRevision"/>
    /// plus its audit row in one transaction. Returns <c>null</c> when the
    /// row is missing or the revision no longer matches (someone else won),
    /// or when a supplied wave-9 <paramref name="ledger"/> entry's operation
    /// id was already applied (unique violation) — in both cases the caller
    /// re-reads and decides idempotently. The ledger entry, when supplied,
    /// is appended in the same transaction with revision_after set to the
    /// revision this update actually produced.
    /// </summary>
    public async Task<RegistrySubscriptionRecord?> UpdateAsync(
        RegistrySubscriptionWrite write,
        long expectedRevision,
        RegistrySubscriptionAudit audit,
        SubscriptionLedgerWrite? ledger = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(write);
        ArgumentNullException.ThrowIfNull(audit);
        ValidateWrite(write);
        SubscriptionLedgerWrite? checkedLedger = ValidateLedger(ledger, write.TenantId, audit.OperationId);
        if (expectedRevision < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(expectedRevision), expectedRevision, "Expected revision must be at least 1.");
        }

        ct.ThrowIfCancellationRequested();
        try
        {
        await using NpgsqlConnection connection = await _registry.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        await using var update = new NpgsqlCommand(
            """
            UPDATE registry.tenant_subscriptions
            SET stored_state = @stored_state,
                period_start_utc = @period_start_utc,
                period_end_utc = @period_end_utc,
                grace_end_utc = @grace_end_utc,
                retention_end_utc = @retention_end_utc,
                last_renewal_operation_id = @last_renewal_operation_id,
                last_suspension_operation_id = @last_suspension_operation_id
            WHERE tenant_id = @tenant_id AND revision = @expected_revision
            RETURNING revision
            """,
            connection,
            transaction);
        AddWriteParameters(update, write);
        update.Parameters.Add(new NpgsqlParameter("expected_revision", NpgsqlDbType.Bigint) { Value = expectedRevision });
        object? revisionScalar = await update.ExecuteScalarAsync(ct).ConfigureAwait(false);
        if (revisionScalar is null)
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return null;
        }

        long revision = Convert.ToInt64(revisionScalar, CultureInfo.InvariantCulture);
        if (checkedLedger is not null)
        {
            await AppendLedgerAsync(connection, transaction, checkedLedger, revision, ct).ConfigureAwait(false);
        }

        await InsertAuditAsync(connection, transaction, write.TenantId, audit, ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);

        return ToRecord(write, revision);
        }
        catch (PostgresException ex) when (ex.SqlState == UniqueViolationSqlState)
        {
            // Ledger operation id already applied (or lost an insert race):
            // the transaction is aborted and disposed here; the caller
            // re-reads and turns the replay into AlreadyApplied.
            return null;
        }
    }

    /// <summary>
    /// Returns the tenant's ledger entries in chain (seq ascending) order,
    /// or an empty list when the tenant has none. Requires the wave-9
    /// migration; on a registry without it the PostgreSQL undefined-table
    /// error propagates so the misconfiguration is visible, never hidden.
    /// </summary>
    public async Task<IReadOnlyList<SubscriptionLedgerEntry>> GetLedgerAsync(Guid tenantId, CancellationToken ct = default)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        }

        ct.ThrowIfCancellationRequested();
        await using NpgsqlConnection connection = await _registry.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT seq, tenant_id, operation_id, kind, from_state, to_state,
                   period_start_utc, period_end_utc, grace_end_utc, retention_end_utc,
                   revision_after, actor, reason, occurred_at_utc, prev_fingerprint, entry_fingerprint
            FROM registry.subscription_ledger
            WHERE tenant_id = @tenant_id
            ORDER BY seq ASC
            """,
            connection);
        command.Parameters.Add(TenantParameter(tenantId));
        var entries = new List<SubscriptionLedgerEntry>();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            entries.Add(new SubscriptionLedgerEntry(
                reader.GetInt64(0),
                reader.GetGuid(1),
                reader.GetGuid(2),
                ParseLedgerKind(reader.GetString(3)),
                ParseStoredState(reader.GetString(4)),
                ParseStoredState(reader.GetString(5)),
                ReadTimestamp(reader, 6),
                ReadTimestamp(reader, 7),
                ReadTimestamp(reader, 8),
                ReadTimestamp(reader, 9),
                reader.GetInt64(10),
                reader.GetString(11),
                reader.GetString(12),
                ReadTimestamp(reader, 13) ?? DateTimeOffset.UnixEpoch,
                reader.IsDBNull(14) ? null : reader.GetString(14),
                reader.GetString(15)));
        }

        return entries;
    }

    /// <summary>
    /// Lists every stored contract row (any state, dated or not), ordered by
    /// tenant id, for the coordinator's background enumeration. The caller
    /// supplies each tenant's operational state; this list only enumerates
    /// commercial facts and reads no routing or school data.
    /// </summary>
    public async Task<IReadOnlyList<RegistrySubscriptionRecord>> ListContractsAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        await using NpgsqlConnection connection = await _registry.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT tenant_id, stored_state, period_start_utc, period_end_utc,
                   grace_end_utc, retention_end_utc, last_renewal_operation_id,
                   last_suspension_operation_id, revision
            FROM registry.tenant_subscriptions
            ORDER BY tenant_id ASC
            """,
            connection);
        var records = new List<RegistrySubscriptionRecord>();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            records.Add(ReadRecord(reader));
        }

        return records;
    }

    private static SubscriptionLedgerKind ParseLedgerKind(string? value) => value switch
    {
        nameof(SubscriptionLedgerKind.ContractEstablished) => SubscriptionLedgerKind.ContractEstablished,
        nameof(SubscriptionLedgerKind.ContractRenewed) => SubscriptionLedgerKind.ContractRenewed,
        nameof(SubscriptionLedgerKind.ContractExtended) => SubscriptionLedgerKind.ContractExtended,
        nameof(SubscriptionLedgerKind.SubscriptionSuspended) => SubscriptionLedgerKind.SubscriptionSuspended,
        nameof(SubscriptionLedgerKind.StateAdvanced) => SubscriptionLedgerKind.StateAdvanced,
        _ => throw new InvalidDataException("Unknown subscription ledger kind in registry."),
    };

    private static SubscriptionLedgerWrite? ValidateLedger(
        SubscriptionLedgerWrite? ledger,
        Guid tenantId,
        Guid auditOperationId)
    {
        if (ledger is null)
        {
            return null;
        }

        SubscriptionLedgerWrite validated = ledger.Validate();
        if (validated.TenantId != tenantId)
        {
            throw new ArgumentException("Ledger tenant id must match the contract write tenant id.", nameof(ledger));
        }

        if (validated.OperationId != auditOperationId)
        {
            throw new ArgumentException("Ledger operation id must match the audit operation id.", nameof(ledger));
        }

        return validated;
    }

    private static async Task AppendLedgerAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        SubscriptionLedgerWrite ledger,
        long revisionAfter,
        CancellationToken ct)
    {
        string? prevFingerprint;
        await using (var prevCommand = new NpgsqlCommand(
            """
            SELECT entry_fingerprint
            FROM registry.subscription_ledger
            WHERE tenant_id = @tenant_id
            ORDER BY seq DESC
            LIMIT 1
            """,
            connection,
            transaction))
        {
            prevCommand.Parameters.Add(TenantParameter(ledger.TenantId));
            object? scalar = await prevCommand.ExecuteScalarAsync(ct).ConfigureAwait(false);
            prevFingerprint = scalar as string;
        }

        string fingerprint = SubscriptionLedgerFingerprint.Compute(
            ledger.TenantId,
            ledger.OperationId,
            ledger.Kind,
            ledger.FromState,
            ledger.ToState,
            ledger.PeriodStartUtc,
            ledger.PeriodEndUtc,
            ledger.GraceEndUtc,
            ledger.RetentionEndUtc,
            revisionAfter,
            ledger.Actor,
            ledger.Reason,
            ledger.OccurredAtUtc,
            prevFingerprint);

        await using var insert = new NpgsqlCommand(
            """
            INSERT INTO registry.subscription_ledger
                (tenant_id, operation_id, kind, from_state, to_state,
                 period_start_utc, period_end_utc, grace_end_utc, retention_end_utc,
                 revision_after, actor, reason, occurred_at_utc, prev_fingerprint, entry_fingerprint)
            VALUES (@tenant_id, @operation_id, @kind, @from_state, @to_state,
                    @period_start_utc, @period_end_utc, @grace_end_utc, @retention_end_utc,
                    @revision_after, @actor, @reason, @occurred_at_utc, @prev_fingerprint, @entry_fingerprint)
            """,
            connection,
            transaction);
        insert.Parameters.Add(TenantParameter(ledger.TenantId));
        insert.Parameters.Add(new NpgsqlParameter("operation_id", NpgsqlDbType.Uuid) { Value = ledger.OperationId });
        insert.Parameters.Add(new NpgsqlParameter("kind", NpgsqlDbType.Text) { Value = ledger.Kind.ToString() });
        insert.Parameters.Add(new NpgsqlParameter("from_state", NpgsqlDbType.Text) { Value = ledger.FromState.ToString() });
        insert.Parameters.Add(new NpgsqlParameter("to_state", NpgsqlDbType.Text) { Value = ledger.ToState.ToString() });
        insert.Parameters.Add(TimestampParameter("period_start_utc", ledger.PeriodStartUtc));
        insert.Parameters.Add(TimestampParameter("period_end_utc", ledger.PeriodEndUtc));
        insert.Parameters.Add(TimestampParameter("grace_end_utc", ledger.GraceEndUtc));
        insert.Parameters.Add(TimestampParameter("retention_end_utc", ledger.RetentionEndUtc));
        insert.Parameters.Add(new NpgsqlParameter("revision_after", NpgsqlDbType.Bigint) { Value = revisionAfter });
        insert.Parameters.Add(new NpgsqlParameter("actor", NpgsqlDbType.Text) { Value = ledger.Actor });
        insert.Parameters.Add(new NpgsqlParameter("reason", NpgsqlDbType.Text) { Value = ledger.Reason });
        insert.Parameters.Add(new NpgsqlParameter("occurred_at_utc", NpgsqlDbType.TimestampTz)
        {
            Value = ledger.OccurredAtUtc.ToUniversalTime(),
        });
        insert.Parameters.Add(new NpgsqlParameter("prev_fingerprint", NpgsqlDbType.Text)
        {
            Value = (object?)prevFingerprint ?? DBNull.Value,
        });
        insert.Parameters.Add(new NpgsqlParameter("entry_fingerprint", NpgsqlDbType.Text) { Value = fingerprint });
        await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static RegistrySubscriptionRecord ReadRecord(NpgsqlDataReader reader)
    {
        var record = new RegistrySubscriptionRecord(
            reader.GetGuid(0),
            ParseStoredState(reader.GetString(1)),
            ReadTimestamp(reader, 2),
            ReadTimestamp(reader, 3),
            ReadTimestamp(reader, 4),
            ReadTimestamp(reader, 5),
            ReadOperationId(reader, 6),
            ReadOperationId(reader, 7),
            reader.GetInt64(8));
        return record;
    }

    private static SubscriptionState ParseStoredState(string? value) => value switch
    {
        "Active" => SubscriptionState.Active,
        "Grace" => SubscriptionState.Grace,
        "ReadOnly" => SubscriptionState.ReadOnly,
        "Expired" => SubscriptionState.Expired,
        "NotStarted" => SubscriptionState.NotStarted,
        _ => SubscriptionState.Unknown,
    };

    private static DateTimeOffset? ReadTimestamp(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<DateTimeOffset>(ordinal).ToUniversalTime();

    private static string? ReadOperationId(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private static void ValidateWrite(RegistrySubscriptionWrite write)
    {
        if (write.TenantId == Guid.Empty)
        {
            throw new ArgumentException("Tenant id must not be empty.", nameof(write));
        }

        if (!Enum.IsDefined(write.StoredState))
        {
            throw new ArgumentOutOfRangeException(nameof(write), write.StoredState, "Unknown subscription state.");
        }
    }

    private static RegistrySubscriptionRecord ToRecord(RegistrySubscriptionWrite write, long revision) => new(
        write.TenantId,
        write.StoredState,
        write.PeriodStartUtc,
        write.PeriodEndUtc,
        write.GraceEndUtc,
        write.RetentionEndUtc,
        write.LastRenewalOperationId,
        write.LastSuspensionOperationId,
        revision);

    private static NpgsqlParameter TenantParameter(Guid tenantId) =>
        new("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId };

    private static void AddWriteParameters(NpgsqlCommand command, RegistrySubscriptionWrite write)
    {
        command.Parameters.Add(TenantParameter(write.TenantId));
        command.Parameters.Add(new NpgsqlParameter("stored_state", NpgsqlDbType.Text)
        {
            Value = write.StoredState.ToString(),
        });
        command.Parameters.Add(TimestampParameter("period_start_utc", write.PeriodStartUtc));
        command.Parameters.Add(TimestampParameter("period_end_utc", write.PeriodEndUtc));
        command.Parameters.Add(TimestampParameter("grace_end_utc", write.GraceEndUtc));
        command.Parameters.Add(TimestampParameter("retention_end_utc", write.RetentionEndUtc));
        command.Parameters.Add(new NpgsqlParameter("last_renewal_operation_id", NpgsqlDbType.Text)
        {
            Value = (object?)write.LastRenewalOperationId?.Trim() ?? DBNull.Value,
        });
        command.Parameters.Add(new NpgsqlParameter("last_suspension_operation_id", NpgsqlDbType.Text)
        {
            Value = (object?)write.LastSuspensionOperationId?.Trim() ?? DBNull.Value,
        });
    }

    private static NpgsqlParameter TimestampParameter(string name, DateTimeOffset? value) =>
        new(name, NpgsqlDbType.TimestampTz)
        {
            Value = value.HasValue ? value.Value.ToUniversalTime() : DBNull.Value,
        };

    private static async Task InsertAuditAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid tenantId,
        RegistrySubscriptionAudit audit,
        CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO registry.audit_events (operation_id, tenant_id, actor, action, reason, outcome)
            VALUES (@operation_id, @tenant_id, @actor, @action, @reason, @outcome)
            """,
            connection,
            transaction);
        command.Parameters.Add(new NpgsqlParameter("operation_id", NpgsqlDbType.Uuid) { Value = audit.OperationId });
        command.Parameters.Add(TenantParameter(tenantId));
        command.Parameters.Add(new NpgsqlParameter("actor", NpgsqlDbType.Text) { Value = audit.Actor });
        command.Parameters.Add(new NpgsqlParameter("action", NpgsqlDbType.Text) { Value = audit.Action });
        command.Parameters.Add(new NpgsqlParameter("reason", NpgsqlDbType.Text) { Value = audit.Reason });
        command.Parameters.Add(new NpgsqlParameter("outcome", NpgsqlDbType.Text) { Value = audit.Outcome });
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
