// Stage 14 cutover pipeline (outside HTTP; the parent host's lifecycle
// worker/supervisor invokes it, never a web request). Each step commits
// independently in director.transfer_steps, so any database failure leaves
// the operation resumable from the last succeeded step (V30):
//   CloseSourceRegistry -> SuspendOffices -> RevokeSessions ->
//   StopBackgroundWork -> InsertArchive (SourceClosed) -> EvaluateDestination
// Registry closure is step one and is sufficient to deny every routed
// request (assignment Ended + access_generation raised + tenant no longer
// Active); school-database steps only complete the physical revocation and
// may fail/retry without reopening access. The director.archives row is
// inserted here exactly once per (tenant, generation) in status Archiving;
// unit 15 owns sealing, claiming and purge from that row onward. This
// service never deletes school data, never provisions a destination and
// never touches director.licenses.
using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using NpgsqlTypes;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>Resolves the source school database for one tenant during cutover. Returns null when that database is unavailable; registry closure has then already denied access and the school steps retry later.</summary>
internal delegate Task<NpgsqlDataSource?> DirectorTransferSchoolSourceResolver(
    Guid tenantId, CancellationToken ct);

internal sealed class DirectorTransferLifecycleService
{
    private const string DetailColumns = """
        t.id, t.director_id, t.source_assignment_id, t.source_tenant_id,
        t.target_tenant_id, t.target_assignment_id, t.status, t.revision,
        t.cutoff, t.purge_at, t.archive_id, t.archive_generation, t.reason,
        t.source_assignment_version, t.created_at, t.updated_at
        """;

    private const string DeviceKeyPrefix = "office_binding.device.";
    private const string EnrollmentKeyPrefix = "office_binding.enrollment.";
    private const string SessionPinKeyPrefix = "office_binding.pin.";
    private const string StaffSuspensionKeyPrefix = "office_binding.staff_suspension.";
    private const string TransferSuspensionReason = "DirectorTransferCutoff";

    private readonly TimeProvider _clock;

    public DirectorTransferLifecycleService(TimeProvider clock)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    /// <summary>Processes every due Scheduled operation and resumes every in-flight cutover, oldest cutoff first.</summary>
    public async Task<IReadOnlyList<DirectorTransferRecord>> RunDueAsync(
        NpgsqlDataSource registrySource,
        DirectorTransferSchoolSourceResolver resolveSchoolSource,
        CancellationToken ct,
        int maxOperations = 100)
    {
        ArgumentNullException.ThrowIfNull(registrySource);
        ArgumentNullException.ThrowIfNull(resolveSchoolSource);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxOperations);
        DateTimeOffset now = Now();

        var ids = new List<Guid>();
        await using (NpgsqlConnection connection = await registrySource.OpenConnectionAsync(ct).ConfigureAwait(false))
        await using (NpgsqlCommand command = CreateCommand(connection, null, """
            SELECT t.id
            FROM director.transfer_operations t
            WHERE (t.status = 'Scheduled' AND t.cutoff IS NOT NULL AND t.cutoff <= @now)
               OR t.status IN ('CutoffEffective', 'SourceClosed', 'AwaitingDestination')
            ORDER BY t.cutoff NULLS LAST, t.id
            LIMIT @max_operations
            """))
        {
            AddTimestamp(command, "now", now);
            command.Parameters.Add(new NpgsqlParameter("max_operations", NpgsqlDbType.Integer)
            {
                Value = maxOperations,
            });
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                ids.Add(reader.GetFieldValue<Guid>(0));
            }
        }

        var processed = new List<DirectorTransferRecord>(ids.Count);
        foreach (Guid id in ids)
        {
            DirectorTransferRecord? record = await ResumeAsync(registrySource, id, resolveSchoolSource, ct)
                .ConfigureAwait(false);
            if (record is not null)
            {
                processed.Add(record);
            }
        }

        return processed;
    }

    /// <summary>Convenience overload for a host-composed <see cref="DirectorDatabase"/>: lifecycle writes use the Owner source.</summary>
    public Task<IReadOnlyList<DirectorTransferRecord>> RunDueAsync(
        DirectorDatabase database,
        DirectorTransferSchoolSourceResolver resolveSchoolSource,
        CancellationToken ct,
        int maxOperations = 100)
    {
        ArgumentNullException.ThrowIfNull(database);
        return RunDueAsync(database.Owner, resolveSchoolSource, ct, maxOperations);
    }

    /// <summary>Resumes one operation from its last succeeded step. Requested, Rejected and Completed operations are returned unchanged.</summary>
    public async Task<DirectorTransferRecord?> ResumeAsync(
        NpgsqlDataSource registrySource,
        Guid transferId,
        DirectorTransferSchoolSourceResolver resolveSchoolSource,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(registrySource);
        ArgumentNullException.ThrowIfNull(resolveSchoolSource);

        DirectorTransferRecord? record = await LoadAsync(registrySource, transferId, ct).ConfigureAwait(false);
        if (record is null)
        {
            return null;
        }

        if (string.Equals(record.Status, DirectorTransferStatuses.Scheduled, StringComparison.Ordinal))
        {
            if (!DirectorTransferRules.IsDue(record.Status, record.CutoffUtc, Now()))
            {
                return record;
            }

            if (!await ExecuteStepAsync(
                    registrySource, transferId, DirectorTransferSteps.CloseSourceRegistry,
                    stepCt => CloseSourceRegistryAsync(registrySource, transferId, stepCt), ct)
                .ConfigureAwait(false))
            {
                return await LoadAsync(registrySource, transferId, ct).ConfigureAwait(false);
            }

            record = await LoadAsync(registrySource, transferId, ct).ConfigureAwait(false) ?? record;
        }

        if (record.Status is DirectorTransferStatuses.CutoffEffective
            or DirectorTransferStatuses.SourceClosed
            or DirectorTransferStatuses.AwaitingDestination)
        {
            long? localUserId = await LoadLocalUserIdAsync(
                registrySource, record.SourceAssignmentId, ct).ConfigureAwait(false);
            foreach (string step in new[]
                     {
                         DirectorTransferSteps.SuspendOffices,
                         DirectorTransferSteps.RevokeSessions,
                         DirectorTransferSteps.StopBackgroundWork,
                     })
            {
                if (string.Equals(await GetStepStatusAsync(registrySource, transferId, step, ct)
                        .ConfigureAwait(false), DirectorTransferStepStatuses.Succeeded, StringComparison.Ordinal))
                {
                    continue;
                }

                NpgsqlDataSource? schoolSource = await resolveSchoolSource(record.SourceTenantId, ct)
                    .ConfigureAwait(false);
                if (schoolSource is null)
                {
                    await MarkStepAsync(
                        registrySource, transferId, step,
                        DirectorTransferStepStatuses.Failed, "SchoolSourceUnavailable", ct).ConfigureAwait(false);
                    return await LoadAsync(registrySource, transferId, ct).ConfigureAwait(false);
                }

                string capturedStep = step;
                bool ok = await ExecuteStepAsync(
                    registrySource, transferId, step,
                    stepCt => RunSchoolStepCoreAsync(schoolSource, capturedStep, record, localUserId, stepCt), ct)
                    .ConfigureAwait(false);
                if (!ok)
                {
                    return await LoadAsync(registrySource, transferId, ct).ConfigureAwait(false);
                }
            }

            if (!await ExecuteStepAsync(
                    registrySource, transferId, DirectorTransferSteps.InsertArchive,
                    stepCt => InsertArchiveAsync(registrySource, transferId, stepCt), ct)
                .ConfigureAwait(false))
            {
                return await LoadAsync(registrySource, transferId, ct).ConfigureAwait(false);
            }

            record = await LoadAsync(registrySource, transferId, ct).ConfigureAwait(false) ?? record;
        }

        if (record.Status is DirectorTransferStatuses.SourceClosed or DirectorTransferStatuses.AwaitingDestination)
        {
            return await EvaluateDestinationAsync(registrySource, transferId, ct).ConfigureAwait(false);
        }

        return record;
    }

    /// <summary>
    /// Re-evaluates destination completion (registry reads/writes only): completes
    /// the operation only when the source assignment is Ended and the director's
    /// single Active assignment is the destination assignment, so a completed
    /// transfer can never leave two granting assignments alive.
    /// </summary>
    public async Task<DirectorTransferRecord?> EvaluateDestinationAsync(
        NpgsqlDataSource registrySource, Guid transferId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(registrySource);
        DateTimeOffset now = Now();

        await using NpgsqlConnection connection = await registrySource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        DirectorTransferRecord? current = await LockTransferRowAsync(connection, transaction, transferId, ct)
            .ConfigureAwait(false);
        if (current is null)
        {
            return null;
        }

        if (current.Status is not (DirectorTransferStatuses.SourceClosed or DirectorTransferStatuses.AwaitingDestination))
        {
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return current;
        }

        Guid? completedTargetAssignmentId = null;
        if (current.TargetTenantId is { } targetTenantId)
        {
            string sourceStatus = await LockAssignmentStatusAsync(
                connection, transaction, current.SourceAssignmentId, ct).ConfigureAwait(false) ?? string.Empty;
            (Guid? targetAssignmentId, string? targetStatus) = await LockActiveTargetAssignmentAsync(
                connection, transaction, current.DirectorId, targetTenantId, ct).ConfigureAwait(false);
            long otherGranting = await CountOtherGrantingAssignmentsAsync(
                connection, transaction, current.DirectorId, current.SourceAssignmentId, targetAssignmentId, ct)
                .ConfigureAwait(false);
            if (DirectorTransferRules.DestinationCanComplete(
                    string.Equals(sourceStatus, DirectorAssignmentStatuses.Ended, StringComparison.Ordinal),
                    targetStatus,
                    otherGranting))
            {
                completedTargetAssignmentId = targetAssignmentId;
            }
        }

        if (completedTargetAssignmentId is { } targetAssignment)
        {
            await using (NpgsqlCommand update = CreateCommand(connection, transaction, """
                UPDATE director.transfer_operations
                SET status = 'Completed', target_assignment_id = @target_assignment_id,
                    revision = revision + 1, updated_at = @now
                WHERE id = @id AND status IN ('SourceClosed', 'AwaitingDestination')
                """))
            {
                AddGuid(update, "target_assignment_id", targetAssignment);
                AddTimestamp(update, "now", now);
                AddGuid(update, "id", transferId);
                int affected = await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                if (affected != 1)
                {
                    throw new InvalidOperationException("Transfer destination state changed concurrently.");
                }
            }

            await UpsertStepAsync(
                connection, transaction, transferId, DirectorTransferSteps.EvaluateDestination,
                DirectorTransferStepStatuses.Succeeded, null, now, ct).ConfigureAwait(false);
            await InsertEventAsync(
                connection, transaction, current.DirectorId, transferId, "TransferCompleted", now, ct)
                .ConfigureAwait(false);
            await InsertOutboxAsync(
                connection, transaction, $"TransferCompleted:{transferId:D}", current.DirectorId, "TransferCompleted", now, ct)
                .ConfigureAwait(false);
        }
        else
        {
            if (string.Equals(current.Status, DirectorTransferStatuses.SourceClosed, StringComparison.Ordinal))
            {
                await using NpgsqlCommand update = CreateCommand(connection, transaction, """
                    UPDATE director.transfer_operations
                    SET status = 'AwaitingDestination', revision = revision + 1, updated_at = @now
                    WHERE id = @id AND status = 'SourceClosed'
                    """);
                AddTimestamp(update, "now", now);
                AddGuid(update, "id", transferId);
                _ = await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await UpsertStepAsync(
                connection, transaction, transferId, DirectorTransferSteps.EvaluateDestination,
                DirectorTransferStepStatuses.Pending, "AwaitingDestination", now, ct).ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return await LoadAsync(registrySource, transferId, ct).ConfigureAwait(false);
    }

    private async Task CloseSourceRegistryAsync(
        NpgsqlDataSource registrySource, Guid transferId, CancellationToken ct)
    {
        // Prefer the contracts-section-2 tenant status Archiving. Registries
        // whose ck_tenants_status predates that value reject it (23514); the
        // fallback Suspended closes routing identically and the registry
        // trigger has always raised access_generation on Suspended entry.
        // Either way this unit raises access_generation exactly once together
        // with the first closing update, and retries find the tenant already
        // closed and change nothing.
        foreach (string candidateStatus in new[] { "Archiving", "Suspended" })
        {
            try
            {
                DateTimeOffset now = Now();
                await using NpgsqlConnection connection = await registrySource.OpenConnectionAsync(ct)
                    .ConfigureAwait(false);
                await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct)
                    .ConfigureAwait(false);
                DirectorTransferRecord? current = await LockTransferRowAsync(
                    connection, transaction, transferId, ct).ConfigureAwait(false);
                if (current?.CutoffUtc is not { } cutoff)
                {
                    throw new InvalidOperationException("Transfer has no confirmed cutoff.");
                }

                string? assignmentStatus = await LockAssignmentStatusAsync(
                    connection, transaction, current.SourceAssignmentId, ct).ConfigureAwait(false);
                DateTimeOffset? assignmentEndsAt = await LoadAssignmentEndsAtAsync(
                    connection, transaction, current.SourceAssignmentId, ct).ConfigureAwait(false);
                if (string.Equals(assignmentStatus, DirectorAssignmentStatuses.Ending, StringComparison.Ordinal))
                {
                    await using NpgsqlCommand endAssignment = CreateCommand(connection, transaction, """
                        UPDATE director.assignments
                        SET status = 'Ended', ends_at = @cutoff, version = version + 1
                        WHERE id = @id AND status = 'Ending'
                        """);
                    AddTimestamp(endAssignment, "cutoff", cutoff);
                    AddGuid(endAssignment, "id", current.SourceAssignmentId);
                    int affected = await endAssignment.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    if (affected != 1)
                    {
                        throw new InvalidOperationException("Source assignment changed concurrently.");
                    }
                }
                else if (!(string.Equals(assignmentStatus, DirectorAssignmentStatuses.Ended, StringComparison.Ordinal)
                    && assignmentEndsAt is { } endsAt
                    && endsAt.ToUniversalTime() == cutoff.ToUniversalTime()))
                {
                    throw new InvalidOperationException("Source assignment is not in an ending state.");
                }

                await using (NpgsqlCommand closeTenant = CreateCommand(connection, transaction, """
                    UPDATE registry.tenants
                    SET status = @candidate_status,
                        access_generation = access_generation + 1,
                        updated_at_utc = @now
                    WHERE tenant_id = @tenant_id AND status = 'Active'
                    """))
                {
                    AddText(closeTenant, "candidate_status", candidateStatus);
                    AddTimestamp(closeTenant, "now", now);
                    AddGuid(closeTenant, "tenant_id", current.SourceTenantId);
                    _ = await closeTenant.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }

                await using (NpgsqlCommand advance = CreateCommand(connection, transaction, """
                    UPDATE director.transfer_operations
                    SET status = 'CutoffEffective', revision = revision + 1, updated_at = @now
                    WHERE id = @id AND status = 'Scheduled'
                    """))
                {
                    AddTimestamp(advance, "now", now);
                    AddGuid(advance, "id", transferId);
                    int affected = await advance.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    if (affected == 1)
                    {
                        await InsertEventAsync(
                            connection, transaction, current.DirectorId, transferId,
                            "TransferCutoffEffective", now, ct).ConfigureAwait(false);
                    }
                }

                await transaction.CommitAsync(ct).ConfigureAwait(false);
                return;
            }
            catch (PostgresException ex) when (
                string.Equals(candidateStatus, "Archiving", StringComparison.Ordinal)
                && ex.SqlState == PostgresErrorCodes.CheckViolation)
            {
                // Registry predates the Archiving tenant status: retry as
                // Suspended in a fresh transaction (see method comment).
                continue;
            }
        }

        throw new InvalidOperationException("Source registry closure failed.");
    }

    private async Task InsertArchiveAsync(
        NpgsqlDataSource registrySource, Guid transferId, CancellationToken ct)
    {
        DateTimeOffset now = Now();
        await using NpgsqlConnection connection = await registrySource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        DirectorTransferRecord? current = await LockTransferRowAsync(connection, transaction, transferId, ct)
            .ConfigureAwait(false);
        if (current?.CutoffUtc is not { } cutoff || current.PurgeAtUtc is not { } purgeAt)
        {
            throw new InvalidOperationException("Transfer has no confirmed cutoff.");
        }

        await using (NpgsqlCommand lockTenant = CreateCommand(connection, transaction, """
            SELECT pg_advisory_xact_lock(hashtextextended(@lock_key, 0))
            """))
        {
            AddText(lockTenant, "lock_key", $"director-archive:{current.SourceTenantId:D}");
            _ = await lockTenant.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        Guid archiveId;
        long generation;
        if (current.ArchiveId is { } existingArchiveId && current.ArchiveGeneration is { } existingGeneration)
        {
            archiveId = existingArchiveId;
            generation = existingGeneration;
            bool matches = await ArchiveRowMatchesAsync(
                connection, transaction, archiveId, current.SourceTenantId, generation, cutoff, purgeAt, ct)
                .ConfigureAwait(false);
            if (!matches)
            {
                throw new InvalidOperationException("Existing archive row does not match this transfer cutoff.");
            }
        }
        else
        {
            await using NpgsqlCommand nextGeneration = CreateCommand(connection, transaction, """
                SELECT coalesce(max(generation), 0) + 1
                FROM director.archives
                WHERE tenant_id = @tenant_id
                """);
            AddGuid(nextGeneration, "tenant_id", current.SourceTenantId);
            object? scalar = await nextGeneration.ExecuteScalarAsync(ct).ConfigureAwait(false);
            generation = Convert.ToInt64(scalar, CultureInfo.InvariantCulture);

            Guid candidateId = Guid.NewGuid();
            await using NpgsqlCommand insert = CreateCommand(connection, transaction, """
                INSERT INTO director.archives
                    (id, tenant_id, generation, cutoff, purge_at, status, revision, claim_id, manifest_ref)
                VALUES (@id, @tenant_id, @generation, @cutoff, @purge_at, 'Archiving', 1, NULL, NULL)
                ON CONFLICT (tenant_id, generation) DO NOTHING
                RETURNING id
                """);
            AddGuid(insert, "id", candidateId);
            AddGuid(insert, "tenant_id", current.SourceTenantId);
            insert.Parameters.Add(new NpgsqlParameter("generation", NpgsqlDbType.Bigint) { Value = generation });
            AddTimestamp(insert, "cutoff", cutoff);
            AddTimestamp(insert, "purge_at", purgeAt);
            object? inserted = await insert.ExecuteScalarAsync(ct).ConfigureAwait(false);
            archiveId = inserted is Guid insertedId ? insertedId : await LoadArchiveIdAsync(
                connection, transaction, current.SourceTenantId, generation, ct).ConfigureAwait(false);
            if (!await ArchiveRowMatchesAsync(
                    connection, transaction, archiveId, current.SourceTenantId, generation, cutoff, purgeAt, ct)
                .ConfigureAwait(false))
            {
                throw new InvalidOperationException("Existing archive row does not match this transfer cutoff.");
            }

            await using NpgsqlCommand link = CreateCommand(connection, transaction, """
                UPDATE director.transfer_operations
                SET archive_id = @archive_id, archive_generation = @generation, updated_at = @now
                WHERE id = @id
                """);
            AddGuid(link, "archive_id", archiveId);
            link.Parameters.Add(new NpgsqlParameter("generation", NpgsqlDbType.Bigint) { Value = generation });
            AddTimestamp(link, "now", now);
            AddGuid(link, "id", transferId);
            _ = await link.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (NpgsqlCommand advance = CreateCommand(connection, transaction, """
            UPDATE director.transfer_operations
            SET status = 'SourceClosed', revision = revision + 1, updated_at = @now
            WHERE id = @id AND status = 'CutoffEffective'
            """))
        {
            AddTimestamp(advance, "now", now);
            AddGuid(advance, "id", transferId);
            int affected = await advance.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            if (affected == 1)
            {
                await InsertEventAsync(
                    connection, transaction, current.DirectorId, transferId, "TransferSourceClosed", now, ct)
                    .ConfigureAwait(false);
            }
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    private async Task<bool> ExecuteStepAsync(
        NpgsqlDataSource registrySource,
        Guid transferId,
        string step,
        Func<CancellationToken, Task> body,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (string.Equals(
                await GetStepStatusAsync(registrySource, transferId, step, ct).ConfigureAwait(false),
                DirectorTransferStepStatuses.Succeeded, StringComparison.Ordinal))
        {
            return true;
        }

        await MarkStepAsync(
            registrySource, transferId, step, DirectorTransferStepStatuses.Running, null, ct)
            .ConfigureAwait(false);
        try
        {
            await body(ct).ConfigureAwait(false);
            await MarkStepAsync(
                registrySource, transferId, step, DirectorTransferStepStatuses.Succeeded, null, ct)
                .ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            try
            {
                await MarkStepAsync(
                    registrySource, transferId, step, DirectorTransferStepStatuses.Failed, SanitizeErrorCode(ex), ct)
                    .ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The step stays Running and is retried by the next resume;
                // a failed bookkeeping write must not mask the real failure.
            }

            return false;
        }
    }

    private async Task SuspendOfficesAsync(
        NpgsqlDataSource schoolSource, DirectorTransferRecord record, long? localUserId, CancellationToken ct)
    {
        _ = localUserId;
        DateTimeOffset now = Now();
        string nowText = FormatUtc(now);
        await using NpgsqlConnection connection = await schoolSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        await AcquireAccountLockAsync(connection, transaction, ct).ConfigureAwait(false);
        bool hasSuspensionsTable = await TableExistsAsync(
            connection, transaction, "public.office_binding_suspensions", ct).ConfigureAwait(false);
        bool hasUsersTable = await TableExistsAsync(
            connection, transaction, "public.users", ct).ConfigureAwait(false);

        foreach (SettingUpdate update in await ReadSettingsAsync(
                     connection, transaction, DeviceKeyPrefix, ct).ConfigureAwait(false))
        {
            if (update.Json is null || !BelongsToTenant(update.Json, record.SourceTenantId))
            {
                continue;
            }

            Guid? bindingId = GetGuid(update.Json, "bindingId");
            string? status = GetString(update.Json, "status");
            if (string.Equals(status, "Active", StringComparison.Ordinal))
            {
                update.Json["status"] = "Suspended";
                update.Json["suspendedByAssignmentId"] = record.SourceAssignmentId;
                update.Json["previousStatus"] ??= "Active";
                update.Json["suspendedAtUtc"] = nowText;
                update.Json["suspensionReason"] = TransferSuspensionReason;
                await UpdateSettingAsync(connection, transaction, update.Key, update.Json.ToJsonString(), ct)
                    .ConfigureAwait(false);
                if (hasSuspensionsTable && bindingId is { } activeBindingId)
                {
                    await InsertOfficeSuspensionAsync(
                        connection, transaction, activeBindingId, record.SourceAssignmentId,
                        record.SourceAssignmentVersion, now, TransferSuspensionReason, "Active", ct)
                        .ConfigureAwait(false);
                }
            }
            else if (string.Equals(status, "Revoked", StringComparison.Ordinal))
            {
                if (hasSuspensionsTable && bindingId is { } revokedBindingId)
                {
                    await InsertOfficeSuspensionAsync(
                        connection, transaction, revokedBindingId, record.SourceAssignmentId,
                        record.SourceAssignmentVersion, now, TransferSuspensionReason, "Revoked", ct)
                        .ConfigureAwait(false);
                }
            }
            else if (string.Equals(status, "Suspended", StringComparison.Ordinal))
            {
                string previousStatus = string.Equals(GetString(update.Json, "previousStatus"), "Revoked", StringComparison.Ordinal)
                    ? "Revoked"
                    : "Active";
                if (hasSuspensionsTable && bindingId is { } suspendedBindingId)
                {
                    await InsertOfficeSuspensionAsync(
                        connection, transaction, suspendedBindingId, record.SourceAssignmentId,
                        record.SourceAssignmentVersion, now, TransferSuspensionReason, previousStatus, ct)
                        .ConfigureAwait(false);
                }
            }
        }

        // Unspent one-time office enrollment tokens die with the assignment,
        // regardless of which prior director issued them (V17). Consumed and
        // already-revoked rows stay untouched.
        foreach (SettingUpdate update in await ReadSettingsAsync(
                     connection, transaction, EnrollmentKeyPrefix, ct).ConfigureAwait(false))
        {
            if (update.Json is null
                || !BelongsToTenant(update.Json, record.SourceTenantId)
                || !string.Equals(GetString(update.Json, "status"), "Issued", StringComparison.Ordinal))
            {
                continue;
            }

            update.Json["status"] = "Revoked";
            update.Json["revokedAtUtc"] = nowText;
            update.Json["revocationReason"] = TransferSuspensionReason;
            await UpdateSettingAsync(connection, transaction, update.Key, update.Json.ToJsonString(), ct)
                .ConfigureAwait(false);
        }

        // Suspend all currently enabled local accounts (including staff created
        // under older assignments) while preserving previously disabled accounts.
        if (hasUsersTable)
        {
            var usersToSuspend = new List<(long Id, string Role)>();
            await using (NpgsqlCommand loadUsers = CreateCommand(connection, transaction, """
                SELECT id, role, disabled
                FROM public.users
                ORDER BY id
                FOR UPDATE
                """))
            await using (NpgsqlDataReader reader = await loadUsers.ExecuteReaderAsync(ct).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    long userId = reader.GetFieldValue<long>(0);
                    string role = reader.GetString(1);
                    bool disabled = reader.GetFieldValue<bool>(2);
                    if (!disabled)
                    {
                        usersToSuspend.Add((userId, role));
                    }
                }
            }

            if (usersToSuspend.Count > 0)
            {
                long[] userIds = usersToSuspend.Select(u => u.Id).ToArray();
                await using (NpgsqlCommand disableUsers = CreateCommand(connection, transaction, """
                    UPDATE public.users
                    SET disabled = TRUE,
                        revision = revision + 1
                    WHERE id = ANY(@user_ids) AND disabled = FALSE
                    """))
                {
                    disableUsers.Parameters.Add(new NpgsqlParameter("user_ids", NpgsqlDbType.Array | NpgsqlDbType.Bigint)
                    {
                        Value = userIds,
                    });
                    _ = await disableUsers.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }

                foreach ((long userId, string role) in usersToSuspend)
                {
                    if (string.Equals(role, "directeur", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string markerKey = StaffSuspensionKeyPrefix
                        + record.SourceAssignmentId.ToString("N", CultureInfo.InvariantCulture)
                        + "." + userId.ToString(CultureInfo.InvariantCulture);
                    string markerJson = JsonSerializer.Serialize(new
                    {
                        userId,
                        assignmentId = record.SourceAssignmentId,
                        assignmentVersion = record.SourceAssignmentVersion,
                        previousDisabled = false,
                        suspendedAtUtc = nowText,
                        reason = TransferSuspensionReason,
                    });
                    await InsertSettingIfMissingAsync(connection, transaction, markerKey, markerJson, ct)
                        .ConfigureAwait(false);
                }
            }
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    private async Task RevokeSessionsAsync(
        NpgsqlDataSource schoolSource, DirectorTransferRecord record, long? localUserId, CancellationToken ct)
    {
        DateTimeOffset now = Now();
        await using NpgsqlConnection connection = await schoolSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        bool hasUsersTable = await TableExistsAsync(
            connection, transaction, "public.users", ct).ConfigureAwait(false);

        var suspendedBindingIds = new HashSet<Guid>();
        foreach (SettingUpdate update in await ReadSettingsAsync(
                     connection, transaction, DeviceKeyPrefix, ct).ConfigureAwait(false))
        {
            if (update.Json is null || !BelongsToTenant(update.Json, record.SourceTenantId))
            {
                continue;
            }

            if (GetGuid(update.Json, "bindingId") is { } bindingId)
            {
                suspendedBindingIds.Add(bindingId);
            }
        }

        var pinKeysToDelete = new List<string>();
        var tokenHashes = new List<string>();
        foreach (SettingUpdate update in await ReadSettingsAsync(
                     connection, transaction, SessionPinKeyPrefix, ct).ConfigureAwait(false))
        {
            Guid? pinTenantId = update.Json is null ? null : GetGuid(update.Json, "tenantId");
            Guid? pinBindingId = update.Json is null ? null : GetGuid(update.Json, "bindingId");
            bool belongs = pinTenantId == record.SourceTenantId
                || (pinBindingId is { } bindingId && suspendedBindingIds.Contains(bindingId));
            if (!belongs)
            {
                continue;
            }

            pinKeysToDelete.Add(update.Key);
            string suffix = update.Key[SessionPinKeyPrefix.Length..];
            try
            {
                byte[] hashBytes = Convert.FromBase64String(suffix);
                tokenHashes.Add(Convert.ToHexString(hashBytes));
            }
            catch (FormatException)
            {
                // A malformed pin key still loses its pin row below; its
                // session (if any) is covered by the tenant deletes.
            }
        }

        foreach (string key in pinKeysToDelete)
        {
            await using NpgsqlCommand deletePin = CreateCommand(connection, transaction, """
                DELETE FROM settings WHERE key = @key
                """);
            AddText(deletePin, "key", key);
            _ = await deletePin.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (NpgsqlCommand deleteSessions = CreateCommand(connection, transaction, """
            DELETE FROM server_sessions
            WHERE token_hash = ANY(@token_hashes)
               OR tenant_id = @tenant_id
               OR tenant_id IS NULL
            """))
        {
            deleteSessions.Parameters.Add(new NpgsqlParameter("token_hashes", NpgsqlDbType.Array | NpgsqlDbType.Text)
            {
                Value = tokenHashes.ToArray(),
            });
            AddGuid(deleteSessions, "tenant_id", record.SourceTenantId);
            _ = await deleteSessions.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        var userIdsToBump = new HashSet<long>();
        if (localUserId is { } explicitLocalId && explicitLocalId > 0)
        {
            userIdsToBump.Add(explicitLocalId);
        }

        if (hasUsersTable)
        {
            await using NpgsqlCommand loadUsers = CreateCommand(connection, transaction, """
                SELECT id FROM public.users ORDER BY id
                """);
            await using NpgsqlDataReader reader = await loadUsers.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                long id = reader.GetFieldValue<long>(0);
                if (id > 0)
                {
                    userIdsToBump.Add(id);
                }
            }
        }

        foreach (long userId in userIdsToBump)
        {
            // Mirror DbOpaqueSessionStore's revocation generation bump so any
            // session row restored from an old copy still fails validation.
            await using NpgsqlCommand bump = CreateCommand(connection, transaction, """
                INSERT INTO server_user_session_generations
                    (user_id, latest_generation, min_valid_generation, updated_at_utc)
                VALUES (@user_id, 1, 2, @now_text)
                ON CONFLICT (user_id) DO UPDATE SET
                    latest_generation = server_user_session_generations.latest_generation + 1,
                    min_valid_generation = CASE
                        WHEN server_user_session_generations.min_valid_generation
                             > server_user_session_generations.latest_generation + 2
                        THEN server_user_session_generations.min_valid_generation
                        ELSE server_user_session_generations.latest_generation + 2
                    END,
                    updated_at_utc = @now_text
                """);
            bump.Parameters.Add(new NpgsqlParameter("user_id", NpgsqlDbType.Bigint) { Value = userId });
            AddText(bump, "now_text", FormatUtc(now));
            _ = await bump.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    private async Task StopBackgroundWorkAsync(
        NpgsqlDataSource schoolSource, long? localUserId, CancellationToken ct)
    {
        _ = localUserId;
        DateTimeOffset now = Now();
        string nowText = FormatUtc(now);
        await using NpgsqlConnection connection = await schoolSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        // Fence first: raising the fencing token and marking every active attempt
        // interrupted invalidates all outstanding heartbeat/commit tokens at cutoff.
        await using (NpgsqlCommand fence = CreateCommand(connection, transaction, """
            INSERT INTO server_import_attempt_fences
                (attempt_id, highest_fencing_token, marked_interrupted, updated_at_utc)
            SELECT attempt_id, MAX(fencing_token) + 1, TRUE, @now_text
            FROM server_import_leases
            WHERE status = 'Active'
            GROUP BY attempt_id
            ON CONFLICT (attempt_id) DO UPDATE
            SET marked_interrupted = TRUE,
                highest_fencing_token = GREATEST(server_import_attempt_fences.highest_fencing_token + 1,
                                                 EXCLUDED.highest_fencing_token),
                updated_at_utc = EXCLUDED.updated_at_utc
            """))
        {
            AddText(fence, "now_text", nowText);
            _ = await fence.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (NpgsqlCommand leases = CreateCommand(connection, transaction, """
            UPDATE server_import_leases
            SET status = 'Expired', released_at_utc = @now_text, expires_at_utc = @now_text
            WHERE status = 'Active'
            """))
        {
            AddText(leases, "now_text", nowText);
            _ = await leases.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    private async Task RunSchoolStepCoreAsync(
        NpgsqlDataSource schoolSource, string step, DirectorTransferRecord record, long? localUserId, CancellationToken ct)
    {
        switch (step)
        {
            case DirectorTransferSteps.SuspendOffices:
                await SuspendOfficesAsync(schoolSource, record, localUserId, ct).ConfigureAwait(false);
                return;
            case DirectorTransferSteps.RevokeSessions:
                await RevokeSessionsAsync(schoolSource, record, localUserId, ct).ConfigureAwait(false);
                return;
            case DirectorTransferSteps.StopBackgroundWork:
                await StopBackgroundWorkAsync(schoolSource, localUserId, ct).ConfigureAwait(false);
                return;
            default:
                throw new InvalidOperationException($"Unknown school step '{step}'.");
        }
    }

    // Materialized on purpose: callers UPDATE the same settings table on the
    // same connection/transaction, which Npgsql forbids while a reader is open.
    private static async Task<List<SettingUpdate>> ReadSettingsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string keyPrefix, CancellationToken ct)
    {
        var rows = new List<SettingUpdate>();
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT key, value FROM settings WHERE key LIKE @prefix
            ORDER BY key
            """);
        AddText(command, "prefix", keyPrefix + "%");
        await using (NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                string key = reader.GetString(0);
                string value = reader.GetString(1);
                JsonObject? json = null;
                try
                {
                    json = JsonNode.Parse(value) as JsonObject;
                }
                catch (JsonException)
                {
                    // Unparseable rows are left untouched: only rows this unit can
                    // prove belong to the assignment are ever suspended/revoked.
                }

                rows.Add(new SettingUpdate(key, json));
            }
        }

        return rows;
    }

    private static async Task UpdateSettingAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string key, string value, CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            UPDATE settings SET value = @value WHERE key = @key
            """);
        AddText(command, "value", value);
        AddText(command, "key", key);
        _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task InsertSettingIfMissingAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string key, string value, CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            INSERT INTO settings (key, value) VALUES (@key, @value)
            ON CONFLICT (key) DO NOTHING
            """);
        AddText(command, "key", key);
        AddText(command, "value", value);
        _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task InsertOfficeSuspensionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid bindingId,
        Guid assignmentId,
        long assignmentVersion,
        DateTimeOffset suspendedAtUtc,
        string reason,
        string previousStatus,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            INSERT INTO public.office_binding_suspensions
                (binding_id, assignment_id, assignment_version, suspended_at_utc, suspension_reason, previous_status)
            VALUES (@binding_id, @assignment_id, @assignment_version, @suspended_at_utc, @reason, @previous_status)
            ON CONFLICT (binding_id, assignment_id) DO NOTHING
            """);
        AddGuid(command, "binding_id", bindingId);
        AddGuid(command, "assignment_id", assignmentId);
        command.Parameters.Add(new NpgsqlParameter("assignment_version", NpgsqlDbType.Bigint) { Value = assignmentVersion });
        AddTimestamp(command, "suspended_at_utc", suspendedAtUtc);
        AddText(command, "reason", reason);
        AddText(command, "previous_status", previousStatus);
        _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<bool> TableExistsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tableName, CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT to_regclass(@table_name) IS NOT NULL
            """);
        AddText(command, "table_name", tableName);
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) is true;
    }

    private static async Task AcquireAccountLockAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(Encoding.UTF8.GetBytes("pencil2:user-accounts"), hash);
        long key = BinaryPrimitives.ReadInt64LittleEndian(hash);
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT pg_advisory_xact_lock(@key)
            """);
        command.Parameters.Add(new NpgsqlParameter("key", NpgsqlDbType.Bigint) { Value = key });
        _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static bool BelongsToTenant(JsonObject json, Guid tenantId) =>
        GetGuid(json, "tenantId") is { } rowTenantId && rowTenantId == tenantId;

    private static string? GetString(JsonObject json, string name) =>
        json.TryGetPropertyValue(name, out JsonNode? node) && node is JsonValue value
        && value.TryGetValue<string>(out string? text)
            ? text
            : null;

    private static Guid? GetGuid(JsonObject json, string name)
    {
        string? text = GetString(json, name);
        return text is not null && Guid.TryParse(text, out Guid parsed) ? parsed : null;
    }

    private static long? GetLong(JsonObject json, string name)
    {
        if (!json.TryGetPropertyValue(name, out JsonNode? node) || node is not JsonValue value)
        {
            return null;
        }

        return value.TryGetValue<long>(out long number) ? number : null;
    }

    private sealed record SettingUpdate(string Key, JsonObject? Json);

    private static async Task<string?> GetStepStatusAsync(
        NpgsqlDataSource registrySource, Guid transferId, string step, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await registrySource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand command = CreateCommand(connection, null, """
            SELECT status FROM director.transfer_steps
            WHERE transfer_operation_id = @operation_id AND step = @step
            """);
        AddGuid(command, "operation_id", transferId);
        AddText(command, "step", step);
        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return scalar as string;
    }

    private async Task MarkStepAsync(
        NpgsqlDataSource registrySource, Guid transferId, string step, string status, string? errorCode, CancellationToken ct)
    {
        await UpsertStepInOwnTransactionAsync(registrySource, transferId, step, status, errorCode, ct)
            .ConfigureAwait(false);
    }

    private async Task UpsertStepInOwnTransactionAsync(
        NpgsqlDataSource registrySource, Guid transferId, string step, string status, string? errorCode, CancellationToken ct)
    {
        DateTimeOffset now = Now();
        await using NpgsqlConnection connection = await registrySource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await UpsertStepAsync(connection, transaction, transferId, step, status, errorCode, now, ct)
            .ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    private static async Task UpsertStepAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid transferId,
        string step,
        string status,
        string? errorCode,
        DateTimeOffset now,
        CancellationToken ct)
    {
        bool isRunning = string.Equals(status, DirectorTransferStepStatuses.Running, StringComparison.Ordinal);
        bool isSucceeded = string.Equals(status, DirectorTransferStepStatuses.Succeeded, StringComparison.Ordinal);
        // Not an interpolated statement: every value is a bound parameter.
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            INSERT INTO director.transfer_steps
                (transfer_operation_id, step, status, attempt_count, last_error_code, started_at, completed_at, updated_at)
            VALUES (@operation_id, @step, @status, @initial_attempts, @error_code,
                    CASE WHEN @is_running THEN @now ELSE NULL END,
                    CASE WHEN @is_succeeded THEN @now ELSE NULL END,
                    @now)
            ON CONFLICT (transfer_operation_id, step) DO UPDATE SET
                status = EXCLUDED.status,
                attempt_count = director.transfer_steps.attempt_count + @running_increment,
                last_error_code = EXCLUDED.last_error_code,
                started_at = CASE WHEN @is_running THEN EXCLUDED.started_at
                                  ELSE director.transfer_steps.started_at END,
                completed_at = CASE WHEN @is_succeeded THEN EXCLUDED.completed_at
                                    ELSE director.transfer_steps.completed_at END,
                updated_at = EXCLUDED.updated_at
            """);
        AddGuid(command, "operation_id", transferId);
        AddText(command, "step", step);
        AddText(command, "status", status);
        command.Parameters.Add(new NpgsqlParameter("initial_attempts", NpgsqlDbType.Integer)
        {
            Value = isRunning ? 1 : 0,
        });
        command.Parameters.Add(new NpgsqlParameter("running_increment", NpgsqlDbType.Integer)
        {
            Value = isRunning ? 1 : 0,
        });
        command.Parameters.Add(new NpgsqlParameter("is_running", NpgsqlDbType.Boolean) { Value = isRunning });
        command.Parameters.Add(new NpgsqlParameter("is_succeeded", NpgsqlDbType.Boolean) { Value = isSucceeded });
        command.Parameters.Add(new NpgsqlParameter("error_code", NpgsqlDbType.Text)
        {
            Value = errorCode is null ? (object)DBNull.Value : errorCode,
        });
        AddTimestamp(command, "now", now);
        _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<DirectorTransferRecord?> LoadAsync(
        NpgsqlDataSource registrySource, Guid transferId, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await registrySource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand command = CreateCommand(connection, null, $"""
            SELECT {DetailColumns}
            FROM director.transfer_operations t
            WHERE t.id = @id
            """);
        AddGuid(command, "id", transferId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await ReadSingleAsync(reader, ct).ConfigureAwait(false);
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

    private static async Task<string?> LockAssignmentStatusAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid assignmentId, CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT status FROM director.assignments WHERE id = @id FOR UPDATE
            """);
        AddGuid(command, "id", assignmentId);
        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return scalar as string;
    }

    private static async Task<DateTimeOffset?> LoadAssignmentEndsAtAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid assignmentId, CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT ends_at FROM director.assignments WHERE id = @id
            """);
        AddGuid(command, "id", assignmentId);
        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return scalar is DateTimeOffset timestamp ? timestamp.ToUniversalTime() : null;
    }

    private static async Task<(Guid? AssignmentId, string? Status)> LockActiveTargetAssignmentAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid directorId, Guid tenantId, CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT id, status FROM director.assignments
            WHERE director_id = @director_id AND tenant_id = @tenant_id AND status = 'Active'
            ORDER BY id
            FOR UPDATE
            LIMIT 1
            """);
        AddGuid(command, "director_id", directorId);
        AddGuid(command, "tenant_id", tenantId);
        // Block-scoped readers: each query's reader is disposed before the
        // next command runs on this connection.
        (Guid? AssignmentId, string? Status) active = (null, null);
        await using (NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                active = (reader.GetFieldValue<Guid>(0), reader.GetString(1));
            }
        }

        if (active.AssignmentId is not null)
        {
            return active;
        }

        // No Active destination assignment: distinguish Verified (known
        // but not granting) from absent for the pure predicate.
        await using NpgsqlCommand verified = CreateCommand(connection, transaction, """
            SELECT id, status FROM director.assignments
            WHERE director_id = @director_id AND tenant_id = @tenant_id
              AND status NOT IN ('Ended')
            ORDER BY id
            LIMIT 1
            """);
        AddGuid(verified, "director_id", directorId);
        AddGuid(verified, "tenant_id", tenantId);
        await using (NpgsqlDataReader verifiedReader = await verified.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (await verifiedReader.ReadAsync(ct).ConfigureAwait(false))
            {
                return (verifiedReader.GetFieldValue<Guid>(0), verifiedReader.GetString(1));
            }
        }

        return (null, null);
    }

    private static async Task<long> CountOtherGrantingAssignmentsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid directorId,
        Guid sourceAssignmentId,
        Guid? targetAssignmentId,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT count(*)
            FROM director.assignments
            WHERE director_id = @director_id
              AND status IN ('Active', 'Ending')
              AND id <> @source_assignment_id
              AND (@target_assignment_id IS NULL OR id <> @target_assignment_id)
            """);
        AddGuid(command, "director_id", directorId);
        AddGuid(command, "source_assignment_id", sourceAssignmentId);
        command.Parameters.Add(new NpgsqlParameter("target_assignment_id", NpgsqlDbType.Uuid)
        {
            Value = targetAssignmentId is { } target ? (object)target : DBNull.Value,
        });
        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
    }

    private static async Task<long?> LoadLocalUserIdAsync(
        NpgsqlDataSource registrySource, Guid assignmentId, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await registrySource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand command = CreateCommand(connection, null, """
            SELECT local_user_id FROM director.assignments WHERE id = @id
            """);
        AddGuid(command, "id", assignmentId);
        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return scalar is long local ? local : null;
    }

    private static async Task<bool> ArchiveRowMatchesAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid archiveId,
        Guid tenantId,
        long generation,
        DateTimeOffset cutoff,
        DateTimeOffset purgeAt,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT cutoff, purge_at FROM director.archives
            WHERE id = @id AND tenant_id = @tenant_id AND generation = @generation
            """);
        AddGuid(command, "id", archiveId);
        AddGuid(command, "tenant_id", tenantId);
        command.Parameters.Add(new NpgsqlParameter("generation", NpgsqlDbType.Bigint) { Value = generation });
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return false;
        }

        DateTimeOffset storedCutoff = reader.GetFieldValue<DateTimeOffset>(0).ToUniversalTime();
        DateTimeOffset storedPurgeAt = reader.GetFieldValue<DateTimeOffset>(1).ToUniversalTime();
        return storedCutoff == cutoff.ToUniversalTime() && storedPurgeAt == purgeAt.ToUniversalTime();
    }

    private static async Task<Guid> LoadArchiveIdAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tenantId, long generation, CancellationToken ct)
    {
        await using NpgsqlCommand command = CreateCommand(connection, transaction, """
            SELECT id FROM director.archives WHERE tenant_id = @tenant_id AND generation = @generation
            """);
        AddGuid(command, "tenant_id", tenantId);
        command.Parameters.Add(new NpgsqlParameter("generation", NpgsqlDbType.Bigint) { Value = generation });
        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return scalar is Guid id
            ? id
            : throw new InvalidOperationException("Archive row vanished during insert.");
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

    private static DateTimeOffset? ReadTimestamp(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : ReadTimestampRequired(reader, ordinal);

    private static DateTimeOffset ReadTimestampRequired(NpgsqlDataReader reader, int ordinal) =>
        reader.GetFieldValue<DateTimeOffset>(ordinal).ToUniversalTime();

    private DateTimeOffset Now() => _clock.GetUtcNow().ToUniversalTime();

    private static string FormatUtc(DateTimeOffset timestamp) =>
        timestamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static string SanitizeErrorCode(Exception exception)
    {
        string code = exception is PostgresException postgres ? postgres.SqlState : exception.GetType().Name;
        return code.Length > 64 ? code[..64] : code;
    }

    private static NpgsqlCommand CreateCommand(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql) =>
        new(sql, connection, transaction);

    private static void AddGuid(NpgsqlCommand command, string name, Guid value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Uuid) { Value = value });

    private static void AddText(NpgsqlCommand command, string name, string value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Text) { Value = value });

    private static void AddTimestamp(NpgsqlCommand command, string name, DateTimeOffset value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz)
        {
            Value = value.ToUniversalTime(),
        });
}
