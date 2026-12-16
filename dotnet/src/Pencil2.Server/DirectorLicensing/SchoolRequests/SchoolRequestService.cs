// Stage 06 persistence for director school requests, against the supplied
// director.school_requests / school_profiles tables (parent-owned core DDL;
// this unit adds only its indexes in SchoolRequests.sql). Director writes go
// through the Identity connection, owner reads/decisions through Owner.
// Approval never writes a licence or ledger row and never provisions a
// school: a new-school approval rests in Approved for the stage-07 worker,
// an existing-school approval rests in AwaitingHandover linked to the
// existing tenant. Competing requests for one normalized code may coexist
// as Pending; approval is serialized per code (advisory lock + reserved-status
// recheck + partial unique index) so exactly one approval reserves a code.
using Npgsql;
using NpgsqlTypes;

namespace Pencil2.Server.DirectorLicensing;

internal sealed record SchoolRequestRecord(
    Guid Id,
    Guid DirectorId,
    Guid? TenantId,
    string Kind,
    string SchoolCode,
    string SchoolName,
    string Academy,
    string Directorate,
    string Commune,
    IReadOnlyList<string> Cycles,
    string Status,
    long Revision,
    string? Message,
    DateTimeOffset CreatedAt)
{
    internal string FullName { get; init; } = string.Empty;
}

internal enum SchoolRequestWriteOutcome
{
    Created,
    Updated,
    NotFound,
    Conflict,
    RateLimited,
}

internal sealed record SchoolRequestWriteResult(
    SchoolRequestWriteOutcome Outcome,
    SchoolRequestRecord? Record,
    string? Error);

internal enum SchoolRequestDecisionOutcome
{
    Updated,
    NotFound,
    Conflict,
    ProofFailed,
}

internal sealed record SchoolRequestDecisionResult(
    SchoolRequestDecisionOutcome Outcome,
    SchoolRequestRecord? Record,
    string? Error);

internal sealed class SchoolRequestService
{
    /// <summary>Plural resource segment the owner challenge is bound to.</summary>
    internal const string ResourceSegment = "school-requests";

    private const string DetailColumns = """
        r.id, r.director_id, r.tenant_id, r.kind, r.school_code, r.school_name,
        r.academy, r.directorate, r.commune, coalesce(r.cycles, ARRAY[]::text[]),
        r.status, r.revision, r.message, r.created_at
        """;

    private readonly DirectorDatabase _database;
    private readonly IOwnerSessions _ownerSessions;
    private readonly TimeProvider _timeProvider;

    public SchoolRequestService(
        DirectorDatabase database, IOwnerSessions ownerSessions, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(ownerSessions);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _database = database;
        _ownerSessions = ownerSessions;
        _timeProvider = timeProvider;
    }

    internal async Task<SchoolRequestWriteResult> CreateAsync(
        Guid directorId, SchoolRequestValidatedInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        RequireDirector(directorId);

        await using NpgsqlConnection connection = await _database.Identity
            .OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection
            .BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            // Serialize submissions across all school codes for the same account.
            await LockPerCodeAsync(connection, transaction, directorId.ToString("N"), ct)
                .ConfigureAwait(false);
            await LockPerCodeAsync(connection, transaction, DirectorCodeLockKey(directorId, input.SchoolCode), ct)
                .ConfigureAwait(false);
            if (await HasOpenDirectorRequestAsync(
                    connection, transaction, directorId, input.SchoolCode, excludeId: null, ct).ConfigureAwait(false))
            {
                return new SchoolRequestWriteResult(
                    SchoolRequestWriteOutcome.Conflict, null, "duplicate_open_request");
            }

            await using (NpgsqlCommand quota = CreateCommand(connection, transaction, """
                SELECT count(*) FILTER (WHERE status IN ('Pending','NeedsInfo')) >= 3
                    OR count(*) FILTER (WHERE created_at > @window_start) >= 10
                FROM director.school_requests WHERE director_id = @director_id
                """))
            {
                AddGuid(quota, "director_id", directorId);
                quota.Parameters.AddWithValue("window_start", _timeProvider.GetUtcNow().AddDays(-1));
                if (await quota.ExecuteScalarAsync(ct).ConfigureAwait(false) is true)
                {
                    return new SchoolRequestWriteResult(SchoolRequestWriteOutcome.RateLimited, null, "request_limit");
                }
            }

            Guid? existingTenantId = await FindExistingTenantAsync(
                connection, transaction, input.SchoolCode, ct).ConfigureAwait(false);
            var record = new SchoolRequestRecord(
                Guid.NewGuid(),
                directorId,
                existingTenantId,
                input.Kind,
                input.SchoolCode,
                input.SchoolName,
                input.Academy,
                input.Directorate,
                input.Commune,
                input.Cycles,
                SchoolRequestStatuses.Pending,
                1,
                null,
                _timeProvider.GetUtcNow());
            await InsertRequestAsync(connection, transaction, record, ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return new SchoolRequestWriteResult(SchoolRequestWriteOutcome.Created, record, null);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return new SchoolRequestWriteResult(
                SchoolRequestWriteOutcome.Conflict, null, "duplicate_open_request");
        }
    }

    internal async Task<SchoolRequestRecord?> GetForDirectorAsync(
        Guid directorId, Guid requestId, CancellationToken ct)
    {
        RequireDirector(directorId);
        await using NpgsqlConnection connection = await _database.Identity
            .OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand command = CreateCommand(connection, null, $"""
            SELECT {DetailColumns}
            FROM director.school_requests r
            WHERE r.id = @id AND r.director_id = @director_id
            """);
        AddGuid(command, "id", requestId);
        AddGuid(command, "director_id", directorId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await ReadSingleAsync(reader, ct).ConfigureAwait(false);
    }

    internal async Task<SchoolRequestWriteResult> ResubmitAsync(
        Guid directorId, Guid requestId, long expectedRevision, SchoolRequestValidatedInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        RequireDirector(directorId);

        await using NpgsqlConnection connection = await _database.Identity
            .OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection
            .BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            await LockPerCodeAsync(connection, transaction, DirectorCodeLockKey(directorId, input.SchoolCode), ct)
                .ConfigureAwait(false);
            SchoolRequestRecord? current = await LockRequestRowAsync(connection, transaction, requestId, ct)
                .ConfigureAwait(false);
            if (current is null || current.DirectorId != directorId)
            {
                // Another director's request is indistinguishable from a missing one.
                return new SchoolRequestWriteResult(SchoolRequestWriteOutcome.NotFound, null, null);
            }

            if (!string.Equals(current.Status, SchoolRequestStatuses.NeedsInfo, StringComparison.Ordinal)
                || current.Revision != expectedRevision)
            {
                return new SchoolRequestWriteResult(
                    SchoolRequestWriteOutcome.Conflict, null, "stale_revision_or_state");
            }

            if (await HasOpenDirectorRequestAsync(
                    connection, transaction, directorId, input.SchoolCode, excludeId: requestId, ct).ConfigureAwait(false))
            {
                return new SchoolRequestWriteResult(
                    SchoolRequestWriteOutcome.Conflict, null, "duplicate_open_request");
            }

            Guid? existingTenantId = await FindExistingTenantAsync(
                connection, transaction, input.SchoolCode, ct).ConfigureAwait(false);
            await using (NpgsqlCommand update = CreateCommand(connection, transaction, """
                UPDATE director.school_requests
                SET tenant_id = @tenant_id, kind = @kind, school_code = @school_code,
                    school_name = @school_name, academy = @academy, directorate = @directorate,
                    commune = @commune, cycles = @cycles, status = @status,
                    revision = revision + 1, message = NULL
                WHERE id = @id AND revision = @expected_revision AND status = @needs_info_status
                """))
            {
                AddNullableGuid(update, "tenant_id", existingTenantId);
                AddText(update, "kind", input.Kind);
                AddText(update, "school_code", input.SchoolCode);
                AddText(update, "school_name", input.SchoolName);
                AddText(update, "academy", input.Academy);
                AddText(update, "directorate", input.Directorate);
                AddText(update, "commune", input.Commune);
                AddCycles(update, input.Cycles);
                AddText(update, "status", SchoolRequestStatuses.Pending);
                AddGuid(update, "id", requestId);
                update.Parameters.Add(new NpgsqlParameter("expected_revision", NpgsqlDbType.Bigint)
                {
                    Value = expectedRevision,
                });
                AddText(update, "needs_info_status", SchoolRequestStatuses.NeedsInfo);
                int affected = await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                if (affected != 1)
                {
                    return new SchoolRequestWriteResult(
                        SchoolRequestWriteOutcome.Conflict, null, "stale_revision_or_state");
                }
            }

            await transaction.CommitAsync(ct).ConfigureAwait(false);
            var updated = current with
            {
                TenantId = existingTenantId,
                Kind = input.Kind,
                SchoolCode = input.SchoolCode,
                SchoolName = input.SchoolName,
                Academy = input.Academy,
                Directorate = input.Directorate,
                Commune = input.Commune,
                Cycles = input.Cycles,
                Status = SchoolRequestStatuses.Pending,
                Revision = current.Revision + 1,
                Message = null,
            };
            return new SchoolRequestWriteResult(SchoolRequestWriteOutcome.Updated, updated, null);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return new SchoolRequestWriteResult(
                SchoolRequestWriteOutcome.Conflict, null, "duplicate_open_request");
        }
    }

    internal async Task<IReadOnlyList<SchoolRequestRecord>> ListForOwnerAsync(CancellationToken ct)
    {
        await using NpgsqlConnection connection = await _database.Owner
            .OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand command = CreateCommand(connection, null, $"""
            SELECT {DetailColumns}, coalesce(a.full_name, '')
            FROM director.school_requests r
            LEFT JOIN director.accounts a ON a.id = r.director_id
            ORDER BY r.created_at DESC, r.id DESC
            """);
        var records = new List<SchoolRequestRecord>();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            records.Add(ReadRecord(reader, includeFullName: true));
        }

        return records;
    }

    internal async Task<SchoolRequestRecord?> GetForOwnerAsync(Guid requestId, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await _database.Owner
            .OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand command = CreateCommand(connection, null, $"""
            SELECT {DetailColumns}, coalesce(a.full_name, '')
            FROM director.school_requests r
            LEFT JOIN director.accounts a ON a.id = r.director_id
            WHERE r.id = @id
            """);
        AddGuid(command, "id", requestId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await ReadSingleAsync(reader, includeFullName: true, ct).ConfigureAwait(false);
    }

    internal async Task<SchoolRequestDecisionResult> DecideAsync(
        Guid ownerId,
        string ownerSessionToken,
        Guid requestId,
        long revision,
        Guid challengeId,
        string proof,
        string action,
        string payload,
        string? message,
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

        await using NpgsqlConnection connection = await _database.Owner
            .OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection
            .BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            SchoolRequestRecord? current = await LockRequestRowAsync(connection, transaction, requestId, ct)
                .ConfigureAwait(false);
            if (current is null)
            {
                return new SchoolRequestDecisionResult(SchoolRequestDecisionOutcome.NotFound, null, null);
            }

            if (current.Revision != revision
                || !string.Equals(current.Status, SchoolRequestStatuses.Pending, StringComparison.Ordinal))
            {
                return new SchoolRequestDecisionResult(
                    SchoolRequestDecisionOutcome.Conflict, null, "stale_revision_or_state");
            }

            string newStatus;
            Guid? tenantIdToSet = current.TenantId;
            if (string.Equals(action, SchoolRequestActions.Approve, StringComparison.Ordinal))
            {
                await LockPerCodeAsync(connection, transaction, CodeLockKey(current.SchoolCode), ct)
                    .ConfigureAwait(false);
                if (await HasReservedCompetingRequestAsync(
                        connection, transaction, current.SchoolCode, excludeId: requestId, ct).ConfigureAwait(false))
                {
                    return new SchoolRequestDecisionResult(
                        SchoolRequestDecisionOutcome.Conflict, null, "competing_request_reserved");
                }

                Guid? existingTenantId = await FindExistingTenantAsync(
                    connection, transaction, current.SchoolCode, ct).ConfigureAwait(false);
                if (!SchoolRequestValidation.TryResolveApproval(
                        current.Kind, existingTenantId, out newStatus, out Guid? resolvedTenantId))
                {
                    return new SchoolRequestDecisionResult(
                        SchoolRequestDecisionOutcome.Conflict, null, "existing_school_not_found");
                }

                tenantIdToSet = resolvedTenantId;
                // A school may have appeared since submission. A request to create a
                // new school is never implicit proof of succession for an existing one.
                if (newStatus == SchoolRequestStatuses.AwaitingHandover &&
                    (current.Kind == SchoolRequestKinds.NewSchool || current.TenantId != resolvedTenantId))
                {
                    return new SchoolRequestDecisionResult(
                        SchoolRequestDecisionOutcome.Conflict, null, "existing_school_requires_explicit_join");
                }
            }
            else if (string.Equals(action, SchoolRequestActions.Reject, StringComparison.Ordinal))
            {
                newStatus = SchoolRequestStatuses.Rejected;
            }
            else
            {
                newStatus = SchoolRequestStatuses.NeedsInfo;
            }

            // The proof (bound by stage 04 to owner, resource, revision, action
            // and the exact payload) is consumed inside this transaction, after
            // the locked rechecks and before the transition write: a conflict
            // or a failed proof rolls everything back and never burns the row
            // state. School approval deliberately writes no licence/ledger row.
            bool consumed = await _ownerSessions.ConsumeAsync(
                connection, transaction, ownerId, ownerSessionToken, challengeId, proof,
                ResourceSegment, requestId, revision, action, payload, ct).ConfigureAwait(false);
            if (!consumed)
            {
                return new SchoolRequestDecisionResult(SchoolRequestDecisionOutcome.ProofFailed, null, "proof_failed");
            }

            if (newStatus == SchoolRequestStatuses.AwaitingHandover && tenantIdToSet is Guid existing)
            {
                // The request id also identifies the resulting designation. Verified
                // is sufficient to request an isolated trial but never opens the school.
                await using var designation = CreateCommand(connection, transaction, """
                    INSERT INTO director.assignments (id,director_id,tenant_id,status,starts_at)
                    SELECT @request,d.id,@tenant,'Verified',@now
                    FROM director.accounts d
                    WHERE d.id=@director AND d.status='Active' AND d.verified_at IS NOT NULL
                      AND NOT EXISTS (SELECT 1 FROM director.assignments a
                         WHERE a.tenant_id=@tenant AND (a.status='Verified' OR
                            (a.director_id=d.id AND a.status IN ('Active','Ending'))))
                    """);
                AddGuid(designation, "request", requestId);
                AddGuid(designation, "director", current.DirectorId);
                AddGuid(designation, "tenant", existing);
                designation.Parameters.AddWithValue("now", _timeProvider.GetUtcNow());
                if (await designation.ExecuteNonQueryAsync(ct).ConfigureAwait(false) != 1)
                {
                    return new SchoolRequestDecisionResult(
                        SchoolRequestDecisionOutcome.Conflict, null, "designation_not_available");
                }
            }

            await using (NpgsqlCommand update = CreateCommand(connection, transaction, """
                UPDATE director.school_requests
                SET status = @status, revision = revision + 1, message = @message,
                    tenant_id = @tenant_id
                WHERE id = @id AND revision = @expected_revision AND status = @pending_status
                """))
            {
                AddText(update, "status", newStatus);
                AddNullableText(update, "message", message);
                AddNullableGuid(update, "tenant_id", tenantIdToSet);
                AddGuid(update, "id", requestId);
                update.Parameters.Add(new NpgsqlParameter("expected_revision", NpgsqlDbType.Bigint)
                {
                    Value = revision,
                });
                AddText(update, "pending_status", SchoolRequestStatuses.Pending);
                int affected = await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                if (affected != 1)
                {
                    return new SchoolRequestDecisionResult(
                        SchoolRequestDecisionOutcome.Conflict, null, "stale_revision_or_state");
                }
            }

            await using (NpgsqlCommand audit = CreateCommand(connection, transaction, """
                INSERT INTO director.events (id, actor_id, resource_id, kind)
                VALUES (@id, @actor, @request, @kind)
                """))
            {
                AddGuid(audit, "id", Guid.NewGuid());
                AddGuid(audit, "actor", ownerId);
                AddGuid(audit, "request", requestId);
                AddText(audit, "kind", "SchoolRequest." + newStatus);
                await audit.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await transaction.CommitAsync(ct).ConfigureAwait(false);
            SchoolRequestRecord updated = current with
            {
                TenantId = tenantIdToSet,
                Status = newStatus,
                Revision = current.Revision + 1,
                Message = message,
            };
            SchoolRequestRecord? fresh = await GetForOwnerAsync(requestId, ct).ConfigureAwait(false);
            return new SchoolRequestDecisionResult(
                SchoolRequestDecisionOutcome.Updated, fresh ?? updated, null);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return new SchoolRequestDecisionResult(
                SchoolRequestDecisionOutcome.Conflict, null, "competing_request_reserved");
        }
    }

    private static void RequireDirector(Guid directorId)
    {
        if (directorId == Guid.Empty)
        {
            throw new ArgumentException("A verified director identity is required.", nameof(directorId));
        }
    }

    private static string DirectorCodeLockKey(Guid directorId, string schoolCode) =>
        FormattableString.Invariant($"school-request-director:{directorId:D}:{schoolCode}");

    private static string CodeLockKey(string schoolCode) =>
        FormattableString.Invariant($"school-request-code:{schoolCode}");

    private static async Task LockPerCodeAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string lockKey, CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT pg_advisory_xact_lock(hashtextextended(@lock_key, 0))
            """);
        AddText(command, "lock_key", lockKey);
        _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<SchoolRequestRecord?> LockRequestRowAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid requestId, CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, $"""
            SELECT {DetailColumns}
            FROM director.school_requests r
            WHERE r.id = @id
            FOR UPDATE
            """);
        AddGuid(command, "id", requestId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await ReadSingleAsync(reader, ct).ConfigureAwait(false);
    }

    private static async Task<bool> HasOpenDirectorRequestAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        Guid directorId,
        string schoolCode,
        Guid? excludeId,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT 1 FROM director.school_requests
            WHERE director_id = @director_id AND school_code = @school_code
              AND status IN (@pending_status, @needs_info_status)
              AND (@exclude_id IS NULL OR id <> @exclude_id)
            LIMIT 1
            """);
        AddGuid(command, "director_id", directorId);
        AddText(command, "school_code", schoolCode);
        AddText(command, "pending_status", SchoolRequestStatuses.Pending);
        AddText(command, "needs_info_status", SchoolRequestStatuses.NeedsInfo);
        AddNullableGuid(command, "exclude_id", excludeId);
        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return scalar is not null;
    }

    private static async Task<bool> HasReservedCompetingRequestAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string schoolCode,
        Guid excludeId,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT 1 FROM director.school_requests
            WHERE school_code = @school_code AND id <> @exclude_id
              AND status = ANY(@reserved_statuses)
            LIMIT 1
            """);
        AddText(command, "school_code", schoolCode);
        AddGuid(command, "exclude_id", excludeId);
        command.Parameters.Add(new NpgsqlParameter("reserved_statuses", NpgsqlDbType.Array | NpgsqlDbType.Text)
        {
            Value = SchoolRequestStatuses.Reserved,
        });
        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return scalar is not null;
    }

    private static async Task<Guid?> FindExistingTenantAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        string normalizedSchoolCode,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT tenant_id FROM director.school_profiles
            WHERE school_code = @school_code
            """);
        AddText(command, "school_code", normalizedSchoolCode);
        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return scalar is Guid tenantId ? tenantId : null;
    }

    private static async Task InsertRequestAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        SchoolRequestRecord record,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            INSERT INTO director.school_requests
                (id, director_id, tenant_id, kind, school_code, school_name, academy,
                 directorate, commune, cycles, status, revision, message, created_at)
            VALUES
                (@id, @director_id, @tenant_id, @kind, @school_code, @school_name, @academy,
                 @directorate, @commune, @cycles, @status, @revision, @message, @created_at)
            """);
        AddGuid(command, "id", record.Id);
        AddGuid(command, "director_id", record.DirectorId);
        AddNullableGuid(command, "tenant_id", record.TenantId);
        AddText(command, "kind", record.Kind);
        AddText(command, "school_code", record.SchoolCode);
        AddText(command, "school_name", record.SchoolName);
        AddText(command, "academy", record.Academy);
        AddText(command, "directorate", record.Directorate);
        AddText(command, "commune", record.Commune);
        AddCycles(command, record.Cycles);
        AddText(command, "status", record.Status);
        command.Parameters.Add(new NpgsqlParameter("revision", NpgsqlDbType.Bigint) { Value = record.Revision });
        AddNullableText(command, "message", record.Message);
        command.Parameters.Add(new NpgsqlParameter("created_at", NpgsqlDbType.TimestampTz)
        {
            Value = record.CreatedAt,
        });
        _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<SchoolRequestRecord?> ReadSingleAsync(
        NpgsqlDataReader reader, CancellationToken ct) =>
        await ReadSingleAsync(reader, includeFullName: false, ct).ConfigureAwait(false);

    private static async Task<SchoolRequestRecord?> ReadSingleAsync(
        NpgsqlDataReader reader, bool includeFullName, CancellationToken ct)
    {
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return ReadRecord(reader, includeFullName);
    }

    private static SchoolRequestRecord ReadRecord(NpgsqlDataReader reader, bool includeFullName = false)
    {
        var record = new SchoolRequestRecord(
            reader.GetGuid(0),
            reader.GetGuid(1),
            reader.IsDBNull(2) ? null : reader.GetGuid(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.IsDBNull(6) ? string.Empty : reader.GetString(6),
            reader.IsDBNull(7) ? string.Empty : reader.GetString(7),
            reader.IsDBNull(8) ? string.Empty : reader.GetString(8),
            reader.GetFieldValue<string[]>(9),
            reader.GetString(10),
            reader.GetInt64(11),
            reader.IsDBNull(12) ? null : reader.GetString(12),
            reader.GetFieldValue<DateTimeOffset>(13));
        return includeFullName
            ? record with { FullName = reader.GetString(14) }
            : record;
    }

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

    private static void AddCycles(NpgsqlCommand command, IEnumerable<string> cycles) =>
        command.Parameters.Add(new NpgsqlParameter("cycles", NpgsqlDbType.Array | NpgsqlDbType.Text)
        {
            Value = cycles.ToArray(),
        });
}
