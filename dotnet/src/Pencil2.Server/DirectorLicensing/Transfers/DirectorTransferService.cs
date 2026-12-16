// Stage 14 web persistence for director transfer requests and the owner's
// proof-bound confirm/reject decision. Director writes go through the
// Identity connection, owner decisions through Owner. Confirming a cutoff
// moves the source assignment Active -> Ending with ends_at = cutoff (the
// permission path in units 08/11 already denies access at that instant);
// ending the assignment, closing the registry tenant and every later step
// belong to DirectorTransferLifecycleService. This service never touches
// director.licenses, so the departing director keeps the exact remaining
// period (V17) and no destination can open before the source closes.
using Npgsql;
using NpgsqlTypes;

namespace Pencil2.Server.DirectorLicensing;

internal sealed record DirectorTransferRecord(
    Guid Id,
    Guid DirectorId,
    Guid SourceAssignmentId,
    Guid SourceTenantId,
    Guid? TargetTenantId,
    Guid? TargetAssignmentId,
    string Status,
    long Revision,
    DateTimeOffset? CutoffUtc,
    DateTimeOffset? PurgeAtUtc,
    Guid? ArchiveId,
    long? ArchiveGeneration,
    string? Reason,
    long SourceAssignmentVersion,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

internal enum DirectorTransferWriteOutcome
{
    Created,
    NotFound,
    Validation,
    Conflict,
}

internal sealed record DirectorTransferWriteResult(
    DirectorTransferWriteOutcome Outcome,
    DirectorTransferRecord? Record,
    string? Error);

internal enum DirectorTransferDecisionOutcome
{
    Updated,
    NotFound,
    Conflict,
    ProofFailed,
}

internal sealed record DirectorTransferDecisionResult(
    DirectorTransferDecisionOutcome Outcome,
    DirectorTransferRecord? Record,
    string? Error);

internal sealed class DirectorTransferService
{
    /// <summary>Plural resource segment the owner challenge is bound to.</summary>
    internal const string ResourceSegment = "transfers";

    private const string DetailColumns = """
        t.id, t.director_id, t.source_assignment_id, t.source_tenant_id,
        t.target_tenant_id, t.target_assignment_id, t.status, t.revision,
        t.cutoff, t.purge_at, t.archive_id, t.archive_generation, t.reason,
        t.source_assignment_version, t.created_at, t.updated_at
        """;

    private readonly DirectorDatabase _database;
    private readonly IOwnerSessions _ownerSessions;
    private readonly TimeProvider _timeProvider;

    public DirectorTransferService(
        DirectorDatabase database, IOwnerSessions ownerSessions, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(ownerSessions);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _database = database;
        _ownerSessions = ownerSessions;
        _timeProvider = timeProvider;
    }

    internal async Task<DirectorTransferWriteResult> CreateAsync(
        Guid directorId,
        Guid? assignmentId,
        Guid? targetTenantId,
        string? reason,
        CancellationToken ct)
    {
        RequireDirector(directorId);
        DateTimeOffset now = _timeProvider.GetUtcNow().ToUniversalTime();

        await using NpgsqlConnection connection = await _database.Identity
            .OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection
            .BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            await LockPerDirectorAsync(connection, transaction, directorId, ct).ConfigureAwait(false);

            DirectorAssignmentRow? assignment = assignmentId is { } requestedId
                ? await LockAssignmentByIdAsync(connection, transaction, requestedId, directorId, ct)
                    .ConfigureAwait(false)
                : await LockSoleActiveAssignmentAsync(connection, transaction, directorId, ct)
                    .ConfigureAwait(false);
            if (assignment is null)
            {
                return assignmentId is { }
                    ? new DirectorTransferWriteResult(DirectorTransferWriteOutcome.NotFound, null, null)
                    : new DirectorTransferWriteResult(
                        DirectorTransferWriteOutcome.Validation, null, "assignmentId");
            }

            if (!string.Equals(
                    assignment.Status, DirectorAssignmentStatuses.Active, StringComparison.Ordinal))
            {
                return new DirectorTransferWriteResult(
                    DirectorTransferWriteOutcome.Validation, null, "assignmentId");
            }

            if (targetTenantId is { } target && target == assignment.TenantId)
            {
                return new DirectorTransferWriteResult(
                    DirectorTransferWriteOutcome.Validation, null, "targetTenantId");
            }

            if (await HasOpenTransferAsync(connection, transaction, assignment.Id, ct).ConfigureAwait(false))
            {
                return new DirectorTransferWriteResult(
                    DirectorTransferWriteOutcome.Conflict, null, "duplicate_open_transfer");
            }

            var record = new DirectorTransferRecord(
                Guid.NewGuid(),
                directorId,
                assignment.Id,
                assignment.TenantId,
                targetTenantId,
                null,
                DirectorTransferStatuses.Requested,
                1,
                null,
                null,
                null,
                null,
                DirectorTransferValidation.NormalizeReason(reason),
                assignment.Version,
                now,
                now);
            await InsertTransferAsync(connection, transaction, record, ct).ConfigureAwait(false);
            await InsertEventAsync(
                connection, transaction, directorId, record.Id, "TransferRequested", now, ct)
                .ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return new DirectorTransferWriteResult(DirectorTransferWriteOutcome.Created, record, null);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            // Partial-unique backstop: a concurrent request for the same
            // assignment won the race; never create a second open operation.
            return new DirectorTransferWriteResult(
                DirectorTransferWriteOutcome.Conflict, null, "duplicate_open_transfer");
        }
    }

    internal async Task<DirectorTransferRecord?> GetForDirectorAsync(
        Guid directorId, Guid transferId, CancellationToken ct)
    {
        RequireDirector(directorId);
        await using NpgsqlConnection connection = await _database.Identity
            .OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand command = CreateCommand(connection, null, $"""
            SELECT {DetailColumns}
            FROM director.transfer_operations t
            WHERE t.id = @id AND t.director_id = @director_id
            """);
        AddGuid(command, "id", transferId);
        AddGuid(command, "director_id", directorId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await ReadSingleAsync(reader, ct).ConfigureAwait(false);
    }

    internal async Task<DirectorTransferRecord?> GetForOwnerAsync(Guid transferId, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await _database.Owner
            .OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand command = CreateCommand(connection, null, $"""
            SELECT {DetailColumns}
            FROM director.transfer_operations t
            WHERE t.id = @id
            """);
        AddGuid(command, "id", transferId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await ReadSingleAsync(reader, ct).ConfigureAwait(false);
    }

    internal async Task<DirectorTransferDecisionResult> DecideAsync(
        Guid ownerId,
        string ownerSessionToken,
        Guid transferId,
        long revision,
        Guid challengeId,
        string proof,
        string action,
        string payload,
        DirectorTransferDecisionInput input,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (ownerId == Guid.Empty)
        {
            throw new ArgumentException("A verified owner identity is required.", nameof(ownerId));
        }

        ArgumentException.ThrowIfNullOrEmpty(ownerSessionToken);
        ArgumentException.ThrowIfNullOrEmpty(proof);
        ArgumentException.ThrowIfNullOrEmpty(action);
        ArgumentException.ThrowIfNullOrEmpty(payload);
        DateTimeOffset now = _timeProvider.GetUtcNow().ToUniversalTime();
        bool confirm = string.Equals(
            input.Action, DirectorTransferActions.Confirm, StringComparison.Ordinal);

        await using NpgsqlConnection connection = await _database.Owner
            .OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection
            .BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            DirectorTransferRecord? current = await LockTransferRowAsync(
                connection, transaction, transferId, ct).ConfigureAwait(false);
            if (current is null)
            {
                return new DirectorTransferDecisionResult(
                    DirectorTransferDecisionOutcome.NotFound, null, null);
            }

            if (current.Revision != revision
                || !string.Equals(current.Status, DirectorTransferStatuses.Requested, StringComparison.Ordinal))
            {
                return new DirectorTransferDecisionResult(
                    DirectorTransferDecisionOutcome.Conflict, null, "stale_revision_or_state");
            }

            DirectorAssignmentRow? assignment = null;
            if (confirm)
            {
                assignment = await LockAssignmentByIdAsync(
                    connection, transaction, current.SourceAssignmentId, current.DirectorId, ct)
                    .ConfigureAwait(false);
                if (assignment is null
                    || assignment.TenantId != current.SourceTenantId
                    || !string.Equals(
                        assignment.Status, DirectorAssignmentStatuses.Active, StringComparison.Ordinal)
                    || assignment.Version != current.SourceAssignmentVersion)
                {
                    return new DirectorTransferDecisionResult(
                        DirectorTransferDecisionOutcome.Conflict, null, "assignment_changed");
                }

                if (input.CutoffUtc is not { } cutoff || cutoff.ToUniversalTime() < now)
                {
                    return new DirectorTransferDecisionResult(
                        DirectorTransferDecisionOutcome.Conflict, null, "cutoff_in_past");
                }

                if (assignment.StartsAt is { } startsAt && cutoff.ToUniversalTime() < startsAt.ToUniversalTime())
                {
                    return new DirectorTransferDecisionResult(
                        DirectorTransferDecisionOutcome.Conflict, null, "cutoff_before_assignment_start");
                }
            }

            // The proof (bound by stage 04 to owner, resource, revision, the
            // exact action string and the exact payload) is consumed inside
            // this transaction, after the locked rechecks and before any
            // write: a conflict or a failed proof rolls everything back and
            // burns neither the row state nor the assignment (V27).
            bool consumed = await _ownerSessions.ConsumeAsync(
                connection, transaction, ownerId, ownerSessionToken, challengeId, proof,
                ResourceSegment, transferId, revision, action, payload, ct).ConfigureAwait(false);
            if (!consumed)
            {
                return new DirectorTransferDecisionResult(
                    DirectorTransferDecisionOutcome.ProofFailed, null, "proof_failed");
            }

            DateTimeOffset? cutoffUtc = confirm ? input.CutoffUtc!.Value.ToUniversalTime() : null;
            DateTimeOffset? purgeAtUtc = cutoffUtc is { } c ? DirectorTransferRules.ComputePurgeAt(c) : null;
            await using (NpgsqlCommand update = CreateCommand(connection, transaction, """
                UPDATE director.transfer_operations
                SET status = @status, revision = revision + 1, cutoff = @cutoff,
                    purge_at = @purge_at, reason = @reason, updated_at = @now
                WHERE id = @id AND revision = @expected_revision AND status = 'Requested'
                """))
            {
                AddText(update, "status",
                    confirm ? DirectorTransferStatuses.Scheduled : DirectorTransferStatuses.Rejected);
                AddNullableTimestamp(update, "cutoff", cutoffUtc);
                AddNullableTimestamp(update, "purge_at", purgeAtUtc);
                AddNullableText(update, "reason", input.Reason);
                AddTimestamp(update, "now", now);
                AddGuid(update, "id", transferId);
                update.Parameters.Add(new NpgsqlParameter("expected_revision", NpgsqlDbType.Bigint)
                {
                    Value = revision,
                });
                int affected = await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                if (affected != 1)
                {
                    return new DirectorTransferDecisionResult(
                        DirectorTransferDecisionOutcome.Conflict, null, "stale_revision_or_state");
                }
            }

            if (confirm && assignment is not null)
            {
                await using NpgsqlCommand endAssignment = CreateCommand(connection, transaction, """
                    UPDATE director.assignments
                    SET status = 'Ending', ends_at = @cutoff, version = version + 1
                    WHERE id = @id AND director_id = @director_id AND tenant_id = @tenant_id
                      AND status = 'Active' AND version = @expected_version
                    """);
                AddTimestamp(endAssignment, "cutoff", cutoffUtc!.Value);
                AddGuid(endAssignment, "id", assignment.Id);
                AddGuid(endAssignment, "director_id", current.DirectorId);
                AddGuid(endAssignment, "tenant_id", current.SourceTenantId);
                endAssignment.Parameters.Add(new NpgsqlParameter("expected_version", NpgsqlDbType.Bigint)
                {
                    Value = current.SourceAssignmentVersion,
                });
                int affected = await endAssignment.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                if (affected != 1)
                {
                    return new DirectorTransferDecisionResult(
                        DirectorTransferDecisionOutcome.Conflict, null, "assignment_changed");
                }
            }

            string eventKind = confirm ? "TransferConfirmed" : "TransferRejected";
            await InsertEventAsync(connection, transaction, ownerId, transferId, eventKind, now, ct)
                .ConfigureAwait(false);
            await InsertOutboxAsync(
                connection, transaction, $"{eventKind}:{transferId:D}", current.DirectorId, eventKind, now, ct)
                .ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);

            DirectorTransferRecord? fresh = await GetForOwnerAsync(transferId, ct).ConfigureAwait(false);
            return new DirectorTransferDecisionResult(
                DirectorTransferDecisionOutcome.Updated,
                fresh ?? (current with
                {
                    Status = confirm ? DirectorTransferStatuses.Scheduled : DirectorTransferStatuses.Rejected,
                    Revision = current.Revision + 1,
                    CutoffUtc = cutoffUtc,
                    PurgeAtUtc = purgeAtUtc,
                    Reason = input.Reason,
                    UpdatedAt = now,
                }),
                null);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return new DirectorTransferDecisionResult(
                DirectorTransferDecisionOutcome.Conflict, null, "duplicate_open_transfer");
        }
    }

    private static void RequireDirector(Guid directorId)
    {
        if (directorId == Guid.Empty)
        {
            throw new ArgumentException("A verified director identity is required.", nameof(directorId));
        }
    }

    private static async Task LockPerDirectorAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid directorId, CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT pg_advisory_xact_lock(hashtextextended(@lock_key, 0))
            """);
        AddText(command, "lock_key", $"director-transfer:{directorId:D}");
        _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<DirectorAssignmentRow?> LockAssignmentByIdAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid assignmentId,
        Guid directorId,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT id, director_id, tenant_id, local_user_id, status, version, starts_at, ends_at
            FROM director.assignments
            WHERE id = @id AND director_id = @director_id
            FOR UPDATE
            """);
        AddGuid(command, "id", assignmentId);
        AddGuid(command, "director_id", directorId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return ReadAssignment(reader);
    }

    private static async Task<DirectorAssignmentRow?> LockSoleActiveAssignmentAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid directorId, CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT id, director_id, tenant_id, local_user_id, status, version, starts_at, ends_at
            FROM director.assignments
            WHERE director_id = @director_id AND status = 'Active'
            ORDER BY id
            FOR UPDATE
            """);
        AddGuid(command, "director_id", directorId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        DirectorAssignmentRow? sole = null;
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            DirectorAssignmentRow candidate = ReadAssignment(reader);
            if (sole is not null)
            {
                // More than one granting assignment: the caller must name one.
                return null;
            }

            sole = candidate;
        }

        return sole;
    }

    private static async Task<bool> HasOpenTransferAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid assignmentId, CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT 1 FROM director.transfer_operations
            WHERE source_assignment_id = @assignment_id AND status = ANY(@open_statuses)
            LIMIT 1
            """);
        AddGuid(command, "assignment_id", assignmentId);
        command.Parameters.Add(new NpgsqlParameter("open_statuses", NpgsqlDbType.Array | NpgsqlDbType.Text)
        {
            Value = DirectorTransferStatuses.Open,
        });
        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return scalar is not null;
    }

    private static async Task<DirectorTransferRecord?> LockTransferRowAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid transferId, CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, $"""
            SELECT {DetailColumns}
            FROM director.transfer_operations t
            WHERE t.id = @id
            FOR UPDATE
            """);
        AddGuid(command, "id", transferId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await ReadSingleAsync(reader, ct).ConfigureAwait(false);
    }

    private static async Task InsertTransferAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, DirectorTransferRecord record, CancellationToken ct)
    {
        await using (NpgsqlCommand insert = CreateCommand(connection, transaction, """
            INSERT INTO director.transfer_operations
                (id, director_id, source_assignment_id, source_tenant_id, target_tenant_id,
                 target_assignment_id, status, revision, cutoff, purge_at, archive_id,
                 archive_generation, reason, source_assignment_version, created_at, updated_at)
            VALUES
                (@id, @director_id, @source_assignment_id, @source_tenant_id, @target_tenant_id,
                 @target_assignment_id, @status, @revision, @cutoff, @purge_at, @archive_id,
                 @archive_generation, @reason, @source_assignment_version, @created_at, @updated_at)
            """))
        {
            AddGuid(insert, "id", record.Id);
            AddGuid(insert, "director_id", record.DirectorId);
            AddGuid(insert, "source_assignment_id", record.SourceAssignmentId);
            AddGuid(insert, "source_tenant_id", record.SourceTenantId);
            AddNullableGuid(insert, "target_tenant_id", record.TargetTenantId);
            AddNullableGuid(insert, "target_assignment_id", record.TargetAssignmentId);
            AddText(insert, "status", record.Status);
            insert.Parameters.Add(new NpgsqlParameter("revision", NpgsqlDbType.Bigint)
            {
                Value = record.Revision,
            });
            AddNullableTimestamp(insert, "cutoff", record.CutoffUtc);
            AddNullableTimestamp(insert, "purge_at", record.PurgeAtUtc);
            AddNullableGuid(insert, "archive_id", record.ArchiveId);
            insert.Parameters.Add(new NpgsqlParameter("archive_generation", NpgsqlDbType.Bigint)
            {
                Value = record.ArchiveGeneration is { } generation ? (object)generation : DBNull.Value,
            });
            AddNullableText(insert, "reason", record.Reason);
            insert.Parameters.Add(new NpgsqlParameter("source_assignment_version", NpgsqlDbType.Bigint)
            {
                Value = record.SourceAssignmentVersion,
            });
            AddTimestamp(insert, "created_at", record.CreatedAt);
            AddTimestamp(insert, "updated_at", record.UpdatedAt);
            _ = await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        foreach (string step in DirectorTransferSteps.All)
        {
            await using NpgsqlCommand insertStep = CreateCommand(connection, transaction, """
                INSERT INTO director.transfer_steps
                    (transfer_operation_id, step, status, attempt_count, updated_at)
                VALUES (@operation_id, @step, 'Pending', 0, @now)
                """);
            AddGuid(insertStep, "operation_id", record.Id);
            AddText(insertStep, "step", step);
            AddTimestamp(insertStep, "now", record.CreatedAt);
            _ = await insertStep.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    private static async Task InsertEventAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction,
        Guid actorId, Guid resourceId, string kind, DateTimeOffset now, CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            INSERT INTO director.events (id, actor_id, resource_id, kind, occurred_at)
            VALUES (@id, @actor_id, @resource_id, @kind, @occurred_at)
            """);
        AddGuid(command, "id", Guid.NewGuid());
        AddGuid(command, "actor_id", actorId);
        AddGuid(command, "resource_id", resourceId);
        AddText(command, "kind", kind);
        AddTimestamp(command, "occurred_at", now);
        _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task InsertOutboxAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction,
        string dedupKey, Guid recipientId, string kind, DateTimeOffset now, CancellationToken ct)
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
        AddTimestamp(command, "due_at", now);
        _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<DirectorTransferRecord?> ReadSingleAsync(NpgsqlDataReader reader, CancellationToken ct)
    {
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new DirectorTransferRecord(
            reader.GetFieldValue<Guid>(0),
            reader.GetFieldValue<Guid>(1),
            reader.GetFieldValue<Guid>(2),
            reader.GetFieldValue<Guid>(3),
            reader.IsDBNull(4) ? null : reader.GetFieldValue<Guid>(4),
            reader.IsDBNull(5) ? null : reader.GetFieldValue<Guid>(5),
            reader.GetString(6),
            reader.GetFieldValue<long>(7),
            ReadTimestamp(reader, 8),
            ReadTimestamp(reader, 9),
            reader.IsDBNull(10) ? null : reader.GetFieldValue<Guid>(10),
            reader.IsDBNull(11) ? null : reader.GetFieldValue<long>(11),
            reader.IsDBNull(12) ? null : reader.GetString(12),
            reader.GetFieldValue<long>(13),
            ReadTimestampRequired(reader, 14),
            ReadTimestampRequired(reader, 15));
    }

    private static DirectorAssignmentRow ReadAssignment(NpgsqlDataReader reader) => new(
        reader.GetFieldValue<Guid>(0),
        reader.GetFieldValue<Guid>(1),
        reader.GetFieldValue<Guid>(2),
        reader.IsDBNull(3) ? null : reader.GetFieldValue<long>(3),
        reader.GetString(4),
        reader.GetFieldValue<long>(5),
        ReadTimestamp(reader, 6),
        ReadTimestamp(reader, 7));

    internal sealed record DirectorAssignmentRow(
        Guid Id,
        Guid DirectorId,
        Guid TenantId,
        long? LocalUserId,
        string Status,
        long Version,
        DateTimeOffset? StartsAt,
        DateTimeOffset? EndsAt);

    private static DateTimeOffset? ReadTimestamp(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : ReadTimestampRequired(reader, ordinal);

    private static DateTimeOffset ReadTimestampRequired(NpgsqlDataReader reader, int ordinal) =>
        reader.GetFieldValue<DateTimeOffset>(ordinal).ToUniversalTime();

    private static NpgsqlCommand CreateCommand(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql)
    {
        var command = new NpgsqlCommand(sql, connection, transaction);
        return command;
    }

    private static void AddGuid(NpgsqlCommand command, string name, Guid value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Uuid) { Value = value });

    private static void AddNullableGuid(NpgsqlCommand command, string name, Guid? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Uuid)
        {
            Value = value is { } guid ? (object)guid : DBNull.Value,
        });

    private static void AddText(NpgsqlCommand command, string name, string value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Text) { Value = value });

    private static void AddNullableText(NpgsqlCommand command, string name, string? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Text)
        {
            Value = value ?? (object)DBNull.Value,
        });

    private static void AddTimestamp(NpgsqlCommand command, string name, DateTimeOffset value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz)
        {
            Value = value.ToUniversalTime(),
        });

    private static void AddNullableTimestamp(NpgsqlCommand command, string name, DateTimeOffset? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz)
        {
            Value = value is { } timestamp ? (object)timestamp.ToUniversalTime() : DBNull.Value,
        });
}
