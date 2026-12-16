using System.Data;
using Npgsql;
using NpgsqlTypes;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>
/// Registry persistence on the identity connection. Every conditional
/// transition is a single guarded UPDATE, so concurrent commits and
/// replays resolve by row count rather than by read-then-write races.
/// </summary>
internal sealed class NpgsqlTrialMergeStore(DirectorDatabase database) : ITrialMergeStore
{
    public async Task<ITrialMergeUnitOfWork> BeginAsync(bool write, CancellationToken ct)
    {
        NpgsqlConnection connection = database.Identity.CreateConnection();
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            _ = write;
            NpgsqlTransaction transaction = await connection
                .BeginTransactionAsync(IsolationLevel.ReadCommitted, ct)
                .ConfigureAwait(false);
            return new UnitOfWork(connection, transaction);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private sealed class UnitOfWork(NpgsqlConnection connection, NpgsqlTransaction transaction)
        : ITrialMergeUnitOfWork
    {
        private bool _committed;

        public async Task<TrialMergeBasis?> BasisAsync(
            Guid directorId, Guid workspaceId, bool locking, CancellationToken ct)
        {
            TrialRow? trial = await ReadTrialAsync(directorId, workspaceId, locking, ct)
                .ConfigureAwait(false);
            if (trial is null)
            {
                return null;
            }

            TrialDestinationApprovalRow? approval =
                await ReadApprovalForTenantAsync(trial.TenantId, locking, ct).ConfigureAwait(false);
            TrialAssignmentRow? assignment = approval is null
                ? null
                : await ReadAssignmentAsync(approval.AssignmentId, directorId, trial.TenantId, ct)
                    .ConfigureAwait(false);
            TrialLicenseRow? license = await ReadLicenseAsync(directorId, ct).ConfigureAwait(false);
            TrialArchiveRow? archive = approval?.ArchiveId is Guid archiveId
                ? await ReadArchiveAsync(archiveId, locking, ct).ConfigureAwait(false)
                : null;
            return new TrialMergeBasis(trial, assignment, license, approval, archive);
        }

        public async Task<TrialMergePreviewRecord?> PreviewAsync(
            Guid previewId, bool locking, CancellationToken ct)
        {
            string sql = PreviewSelectSql + (locking ? " for update" : string.Empty);
            await using NpgsqlCommand command = CreateCommand(sql, ct);
            command.Parameters.AddWithValue("preview_id", previewId);
            await using NpgsqlDataReader reader =
                await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            return await reader.ReadAsync(ct).ConfigureAwait(false)
                ? ReadPreview(reader)
                : null;
        }

        public async Task<Guid?> PendingOperationAsync(Guid directorId, Guid workspaceId, long revision, CancellationToken ct)
        {
            await using var command = CreateCommand("""
                SELECT operation_id FROM director.trial_merge_operations
                WHERE director_id=@director AND workspace_id=@workspace AND trial_revision_after_freeze=@revision
                  AND status IN ('Prepared','Failed')
                """, ct);
            command.Parameters.AddWithValue("director", directorId);
            command.Parameters.AddWithValue("workspace", workspaceId);
            command.Parameters.AddWithValue("revision", revision);
            return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) as Guid?;
        }

        public async Task<TrialMergeOperationRecord?> OperationAsync(
            Guid operationId, CancellationToken ct)
        {
            await using NpgsqlCommand command = CreateCommand(OperationSelectSql, ct);
            command.Parameters.AddWithValue("operation_id", operationId);
            await using NpgsqlDataReader reader =
                await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            return await reader.ReadAsync(ct).ConfigureAwait(false)
                ? ReadOperation(reader)
                : null;
        }

        public async Task<TrialDestinationApprovalRow?> ApprovalAsync(
            Guid approvalId, CancellationToken ct)
        {
            await using NpgsqlCommand command = CreateCommand(ApprovalSelectSql + " where id = @approval_id", ct);
            command.Parameters.AddWithValue("approval_id", approvalId);
            await using NpgsqlDataReader reader =
                await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            return await reader.ReadAsync(ct).ConfigureAwait(false)
                ? ReadApproval(reader)
                : null;
        }

        public async Task InsertPreviewAsync(TrialMergePreviewRecord preview, CancellationToken ct)
        {
            await using NpgsqlCommand command = CreateCommand(
                """
                insert into director.trial_merge_previews(
                    id, director_id, workspace_id, tenant_id, assignment_id, assignment_version,
                    approval_id, approval_revision, destination_version, destination_kind,
                    trial_revision, archive_revision, source_fingerprint, destination_fingerprint,
                    preview_fingerprint, plan_json, status, expires_at, consumed_operation_id, created_at)
                values(
                    @id, @director_id, @workspace_id, @tenant_id, @assignment_id, @assignment_version,
                    @approval_id, @approval_revision, @destination_version, @destination_kind,
                    @trial_revision, @archive_revision, @source_fingerprint, @destination_fingerprint,
                    @preview_fingerprint, @plan_json, @status, @expires_at, @consumed_operation_id, @created_at)
                """,
                ct);
            AddPreviewParameters(command, preview);
            _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            await InsertEventAsync(
                preview.DirectorId, preview.Id, "TrialMergePreviewCreated", preview.CreatedAt, ct)
                .ConfigureAwait(false);
        }

        public Task<bool> TryExpirePreviewAsync(Guid previewId, CancellationToken ct) =>
            UpdatePreviewStatusAsync(previewId, TrialMergePreviewStatuses.Expired, ct);

        public Task<bool> TrySupersedePreviewAsync(Guid previewId, CancellationToken ct) =>
            UpdatePreviewStatusAsync(previewId, TrialMergePreviewStatuses.Superseded, ct);

        public async Task<bool> TryConsumePreviewAsync(
            Guid previewId, Guid operationId, DateTimeOffset now, CancellationToken ct)
        {
            await using NpgsqlCommand command = CreateCommand(
                """
                update director.trial_merge_previews
                set status = @reserved_status, consumed_operation_id = @operation_id
                where id = @preview_id and status = @preview_status and expires_at > @now
                """,
                ct);
            command.Parameters.AddWithValue("reserved_status", TrialMergePreviewStatuses.Reserved);
            command.Parameters.AddWithValue("operation_id", operationId);
            command.Parameters.AddWithValue("preview_id", previewId);
            command.Parameters.AddWithValue("preview_status", TrialMergePreviewStatuses.Preview);
            command.Parameters.AddWithValue("now", now);
            return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
        }

        public async Task<long?> TryFreezeTrialAsync(
            Guid directorId, Guid workspaceId, long expectedRevision, CancellationToken ct)
        {
            await using (NpgsqlCommand command = CreateCommand(
                             """
                             update director.trials
                             set status = @pending_status, revision = revision + 1
                             where director_id = @director_id and workspace_id = @workspace_id
                               and revision = @expected_revision
                               and (status in (@active_status, @expired_status)
                                    or (status = @pending_status
                                        and not exists (
                                            select 1 from director.trial_merge_operations op
                                            where op.director_id = @director_id
                                              and op.workspace_id = @workspace_id
                                              and op.trial_revision_after_freeze = @expected_revision
                                              and op.status in (@prepared_status, @failed_status, @succeeded_status))))
                             """,
                             ct))
            {
                command.Parameters.AddWithValue("pending_status", TrialMergeTrialStatuses.ConversionPending);
                command.Parameters.AddWithValue("active_status", TrialMergeTrialStatuses.TrialActive);
                command.Parameters.AddWithValue("expired_status", TrialMergeTrialStatuses.TrialExpired);
                command.Parameters.AddWithValue("prepared_status", TrialMergeOperationStatuses.Prepared);
                command.Parameters.AddWithValue("failed_status", TrialMergeOperationStatuses.Failed);
                command.Parameters.AddWithValue("succeeded_status", TrialMergeOperationStatuses.Succeeded);
                command.Parameters.AddWithValue("director_id", directorId);
                command.Parameters.AddWithValue("workspace_id", workspaceId);
                command.Parameters.AddWithValue("expected_revision", expectedRevision);
                if (await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1)
                {
                    return expectedRevision + 1;
                }
            }

            TrialRow? trial = await ReadTrialAsync(directorId, workspaceId, locking: false, ct)
                .ConfigureAwait(false);
            if (trial is null
                || trial.Status != TrialMergeTrialStatuses.ConversionPending
                || trial.Revision != expectedRevision)
            {
                return null;
            }

            Guid? existingOp = await PendingOperationAsync(directorId, workspaceId, expectedRevision, ct)
                .ConfigureAwait(false);
            return existingOp is null ? expectedRevision : null;
        }

        public async Task InsertOperationAsync(
            TrialMergeOperationRecord operation, CancellationToken ct)
        {
            await using NpgsqlCommand command = CreateCommand(
                """
                insert into director.trial_merge_operations(
                    operation_id, preview_id, director_id, workspace_id, tenant_id, payload_hash,
                    plan_fingerprint, plan_json, status, trial_revision_after_freeze, created_at)
                values(
                    @operation_id, @preview_id, @director_id, @workspace_id, @tenant_id, @payload_hash,
                    @plan_fingerprint, @plan_json, @status, @trial_revision_after_freeze, @created_at)
                """,
                ct);
            command.Parameters.AddWithValue("operation_id", operation.OperationId);
            command.Parameters.AddWithValue("preview_id", operation.PreviewId);
            command.Parameters.AddWithValue("director_id", operation.DirectorId);
            command.Parameters.AddWithValue("workspace_id", operation.WorkspaceId);
            command.Parameters.AddWithValue("tenant_id", operation.TenantId);
            command.Parameters.AddWithValue("payload_hash", operation.PayloadHash);
            command.Parameters.AddWithValue("plan_fingerprint", operation.PlanFingerprint);
            command.Parameters.AddWithValue("plan_json", operation.PlanJson);
            command.Parameters.AddWithValue("status", operation.Status);
            command.Parameters.AddWithValue("trial_revision_after_freeze", operation.TrialRevisionAfterFreeze);
            command.Parameters.AddWithValue("created_at", operation.CreatedAt);
            _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        public async Task<bool> CompleteOperationAsync(
            Guid operationId,
            int insertedCount,
            int skippedExistingCount,
            int skippedConflictCount,
            long destinationVersionAfter,
            DateTimeOffset now,
            CancellationToken ct)
        {
            TrialMergeOperationRecord? operation =
                await OperationAsync(operationId, ct).ConfigureAwait(false);
            if (operation is null
                || operation.Status is not (TrialMergeOperationStatuses.Prepared
                    or TrialMergeOperationStatuses.Failed))
            {
                return false;
            }

            TrialMergePreviewRecord? preview =
                await PreviewAsync(operation.PreviewId, locking: false, ct).ConfigureAwait(false);
            if (preview is null)
            {
                return false;
            }

            if (!await UpdateTrialConvertedAsync(operation, ct).ConfigureAwait(false))
            {
                return false;
            }

            if (!await UpdatePreviewCommittedAsync(operation, ct).ConfigureAwait(false))
            {
                return false;
            }

            if (!await UpdateApprovalConsumedAsync(preview, operationId, ct).ConfigureAwait(false))
            {
                return false;
            }

            await using NpgsqlCommand command = CreateCommand(
                """
                update director.trial_merge_operations
                set status = @succeeded_status, inserted_count = @inserted_count,
                    skipped_existing_count = @skipped_existing_count,
                    skipped_conflict_count = @skipped_conflict_count,
                    destination_version_after = @destination_version_after,
                    failure_code = null, completed_at = @now
                where operation_id = @operation_id
                  and status in (@prepared_status, @failed_status)
                """,
                ct);
            command.Parameters.AddWithValue("succeeded_status", TrialMergeOperationStatuses.Succeeded);
            command.Parameters.AddWithValue("prepared_status", TrialMergeOperationStatuses.Prepared);
            command.Parameters.AddWithValue("failed_status", TrialMergeOperationStatuses.Failed);
            command.Parameters.AddWithValue("operation_id", operationId);
            command.Parameters.AddWithValue("inserted_count", insertedCount);
            command.Parameters.AddWithValue("skipped_existing_count", skippedExistingCount);
            command.Parameters.AddWithValue("skipped_conflict_count", skippedConflictCount);
            command.Parameters.AddWithValue("destination_version_after", destinationVersionAfter);
            command.Parameters.AddWithValue("now", now);
            if (await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) != 1)
            {
                return false;
            }

            await InsertEventAsync(
                operation.DirectorId, operation.PreviewId, "TrialMergeCommitted", now, ct)
                .ConfigureAwait(false);
            return true;
        }

        public async Task FailOperationAsync(
            Guid operationId, string failureCode, DateTimeOffset now, CancellationToken ct)
        {
            _ = now;
            await using NpgsqlCommand command = CreateCommand(
                """
                update director.trial_merge_operations
                set status = @failed_status, failure_code = @failure_code
                where operation_id = @operation_id
                  and status in (@prepared_status, @failed_status)
                """,
                ct);
            command.Parameters.AddWithValue("failed_status", TrialMergeOperationStatuses.Failed);
            command.Parameters.AddWithValue("prepared_status", TrialMergeOperationStatuses.Prepared);
            command.Parameters.AddWithValue("operation_id", operationId);
            command.Parameters.AddWithValue("failure_code", failureCode);
            _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        public async Task<bool> TryRecoverFailedOperationAsync(
            Guid directorId,
            Guid workspaceId,
            long expectedTrialRevision,
            string targetTrialStatus,
            Guid previewId,
            Guid operationId,
            DateTimeOffset now,
            CancellationToken ct)
        {
            if (targetTrialStatus is not (TrialMergeTrialStatuses.TrialActive or TrialMergeTrialStatuses.TrialExpired))
            {
                return false;
            }

            await using (NpgsqlCommand previewCmd = CreateCommand(
                             """
                             update director.trial_merge_previews
                             set status = @superseded_status
                             where id = @preview_id
                               and status = @reserved_status
                               and consumed_operation_id = @operation_id
                             """,
                             ct))
            {
                previewCmd.Parameters.AddWithValue("superseded_status", TrialMergePreviewStatuses.Superseded);
                previewCmd.Parameters.AddWithValue("reserved_status", TrialMergePreviewStatuses.Reserved);
                previewCmd.Parameters.AddWithValue("preview_id", previewId);
                previewCmd.Parameters.AddWithValue("operation_id", operationId);
                if (await previewCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) != 1)
                {
                    return false;
                }
            }

            await using (NpgsqlCommand opCmd = CreateCommand(
                             """
                             update director.trial_merge_operations
                             set status = @failed_status,
                                 failure_code = coalesce(failure_code, 'recovered_no_copy')
                             where operation_id = @operation_id
                               and status in (@prepared_status, @failed_status)
                             """,
                             ct))
            {
                opCmd.Parameters.AddWithValue("failed_status", TrialMergeOperationStatuses.Failed);
                opCmd.Parameters.AddWithValue("prepared_status", TrialMergeOperationStatuses.Prepared);
                opCmd.Parameters.AddWithValue("operation_id", operationId);
                if (await opCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) != 1)
                {
                    return false;
                }
            }

            await using (NpgsqlCommand trialCmd = CreateCommand(
                             """
                             update director.trials
                             set status = @target_status, revision = revision + 1
                             where director_id = @director_id
                               and workspace_id = @workspace_id
                               and status = @pending_status
                               and revision = @expected_revision
                             """,
                             ct))
            {
                trialCmd.Parameters.AddWithValue("target_status", targetTrialStatus);
                trialCmd.Parameters.AddWithValue("pending_status", TrialMergeTrialStatuses.ConversionPending);
                trialCmd.Parameters.AddWithValue("director_id", directorId);
                trialCmd.Parameters.AddWithValue("workspace_id", workspaceId);
                trialCmd.Parameters.AddWithValue("expected_revision", expectedTrialRevision);
                if (await trialCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) != 1)
                {
                    return false;
                }
            }

            await InsertEventAsync(directorId, previewId, "TrialMergeRecovered", now, ct)
                .ConfigureAwait(false);
            return true;
        }

        public async Task<bool> TryRevokeExpiredApprovalAsync(
            Guid approvalId,
            DateTimeOffset now,
            CancellationToken ct)
        {
            await using NpgsqlCommand command = CreateCommand(
                """
                update director.trial_destination_approvals
                set status = @revoked_status, revision = revision + 1, revoked_at = @now
                where id = @approval_id and status = @approved_status
                returning approved_by
                """,
                ct);
            command.Parameters.AddWithValue("revoked_status", TrialMergeApprovalStatuses.Revoked);
            command.Parameters.AddWithValue("approved_status", TrialMergeApprovalStatuses.Approved);
            command.Parameters.AddWithValue("approval_id", approvalId);
            command.Parameters.AddWithValue("now", now);
            object? actor = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
            if (actor is not Guid approvedBy)
            {
                return false;
            }

            await InsertEventAsync(approvedBy, approvalId, "TrialDestinationApprovalRevoked", now, ct)
                .ConfigureAwait(false);
            return true;
        }

        public async Task CommitAsync(CancellationToken ct)
        {
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            _committed = true;
        }

        public async ValueTask DisposeAsync()
        {
            if (!_committed)
            {
                await transaction.RollbackAsync().ConfigureAwait(false);
            }

            await transaction.DisposeAsync().ConfigureAwait(false);
            await connection.DisposeAsync().ConfigureAwait(false);
        }

        private async Task<bool> UpdatePreviewStatusAsync(
            Guid previewId, string status, CancellationToken ct)
        {
            await using NpgsqlCommand command = CreateCommand(
                """
                update director.trial_merge_previews
                set status = @status
                where id = @preview_id and status = @preview_status
                """,
                ct);
            command.Parameters.AddWithValue("status", status);
            command.Parameters.AddWithValue("preview_id", previewId);
            command.Parameters.AddWithValue("preview_status", TrialMergePreviewStatuses.Preview);
            return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
        }

        private async Task<bool> UpdateTrialConvertedAsync(
            TrialMergeOperationRecord operation, CancellationToken ct)
        {
            await using NpgsqlCommand command = CreateCommand(
                """
                update director.trials
                set status = @converted_status, revision = revision + 1
                where director_id = @director_id and workspace_id = @workspace_id
                  and status = @pending_status and revision = @expected_revision
                """,
                ct);
            command.Parameters.AddWithValue("converted_status", TrialMergeTrialStatuses.Converted);
            command.Parameters.AddWithValue("pending_status", TrialMergeTrialStatuses.ConversionPending);
            command.Parameters.AddWithValue("director_id", operation.DirectorId);
            command.Parameters.AddWithValue("workspace_id", operation.WorkspaceId);
            command.Parameters.AddWithValue("expected_revision", operation.TrialRevisionAfterFreeze);
            return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
        }

        private async Task<bool> UpdatePreviewCommittedAsync(
            TrialMergeOperationRecord operation, CancellationToken ct)
        {
            await using NpgsqlCommand command = CreateCommand(
                """
                update director.trial_merge_previews
                set status = @committed_status
                where id = @preview_id and status = @reserved_status
                  and consumed_operation_id = @operation_id
                """,
                ct);
            command.Parameters.AddWithValue("committed_status", TrialMergePreviewStatuses.Committed);
            command.Parameters.AddWithValue("reserved_status", TrialMergePreviewStatuses.Reserved);
            command.Parameters.AddWithValue("preview_id", operation.PreviewId);
            command.Parameters.AddWithValue("operation_id", operation.OperationId);
            return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
        }

        private async Task<bool> UpdateApprovalConsumedAsync(
            TrialMergePreviewRecord preview, Guid operationId, CancellationToken ct)
        {
            await using NpgsqlCommand command = CreateCommand(
                """
                update director.trial_destination_approvals
                set status = @consumed_status, consumed_operation_id = @operation_id,
                    revision = revision + 1
                where id = @approval_id and status = @approved_status
                  and revision = @approval_revision
                """,
                ct);
            command.Parameters.AddWithValue("consumed_status", TrialMergeApprovalStatuses.Consumed);
            command.Parameters.AddWithValue("approved_status", TrialMergeApprovalStatuses.Approved);
            command.Parameters.AddWithValue("operation_id", operationId);
            command.Parameters.AddWithValue("approval_id", preview.ApprovalId);
            command.Parameters.AddWithValue("approval_revision", preview.ApprovalRevision);
            return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
        }

        private async Task<TrialRow?> ReadTrialAsync(
            Guid directorId, Guid workspaceId, bool locking, CancellationToken ct)
        {
            string sql =
                "select director_id, tenant_id, workspace_id, status, starts_at, ends_at, revision "
                + "from director.trials where director_id = @director_id and workspace_id = @workspace_id"
                + (locking ? " for update" : string.Empty);
            await using NpgsqlCommand command = CreateCommand(sql, ct);
            command.Parameters.AddWithValue("director_id", directorId);
            command.Parameters.AddWithValue("workspace_id", workspaceId);
            await using NpgsqlDataReader reader =
                await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                return null;
            }

            return new TrialRow(
                reader.GetFieldValue<Guid>(0),
                reader.GetFieldValue<Guid>(1),
                reader.GetFieldValue<Guid>(2),
                reader.GetString(3),
                ReadNullableDateTimeOffset(reader, 4),
                ReadNullableDateTimeOffset(reader, 5),
                reader.GetFieldValue<long>(6));
        }

        private async Task<TrialDestinationApprovalRow?> ReadApprovalForTenantAsync(
            Guid tenantId, bool locking, CancellationToken ct)
        {
            string sql = ApprovalSelectSql
                + " where tenant_id = @tenant_id and status = @status"
                + " order by created_at desc limit 1"
                + (locking ? " for update" : string.Empty);
            await using NpgsqlCommand command = CreateCommand(sql, ct);
            command.Parameters.AddWithValue("tenant_id", tenantId);
            command.Parameters.AddWithValue("status", TrialMergeApprovalStatuses.Approved);
            await using NpgsqlDataReader reader =
                await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            return await reader.ReadAsync(ct).ConfigureAwait(false)
                ? ReadApproval(reader)
                : null;
        }

        private async Task<TrialAssignmentRow?> ReadAssignmentAsync(
            Guid assignmentId, Guid directorId, Guid tenantId, CancellationToken ct)
        {
            await using NpgsqlCommand command = CreateCommand(
                """
                select id, director_id, tenant_id, local_user_id, status, version, starts_at, ends_at
                from director.assignments
                where id = @assignment_id and director_id = @director_id and tenant_id = @tenant_id
                """,
                ct);
            command.Parameters.AddWithValue("assignment_id", assignmentId);
            command.Parameters.AddWithValue("director_id", directorId);
            command.Parameters.AddWithValue("tenant_id", tenantId);
            await using NpgsqlDataReader reader =
                await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                return null;
            }

            return new TrialAssignmentRow(
                reader.GetFieldValue<Guid>(0),
                reader.GetFieldValue<Guid>(1),
                reader.GetFieldValue<Guid>(2),
                ReadNullableInt64(reader, 3),
                reader.GetString(4),
                reader.GetFieldValue<long>(5),
                ReadNullableDateTimeOffset(reader, 6),
                ReadNullableDateTimeOffset(reader, 7));
        }

        private async Task<TrialLicenseRow?> ReadLicenseAsync(
            Guid directorId, CancellationToken ct)
        {
            await using NpgsqlCommand command = CreateCommand(
                """
                select director_id, kind, starts_at, ends_at, revision, operation_id
                from director.licenses where director_id = @director_id
                """,
                ct);
            command.Parameters.AddWithValue("director_id", directorId);
            await using NpgsqlDataReader reader =
                await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                return null;
            }

            return new TrialLicenseRow(
                reader.GetFieldValue<Guid>(0),
                reader.GetString(1),
                reader.GetFieldValue<DateTimeOffset>(2),
                reader.GetFieldValue<DateTimeOffset>(3),
                reader.GetFieldValue<long>(4),
                reader.GetFieldValue<Guid>(5));
        }

        private async Task<TrialArchiveRow?> ReadArchiveAsync(
            Guid archiveId, bool locking, CancellationToken ct)
        {
            string sql =
                "select id, tenant_id, generation, cutoff, purge_at, status, revision, claim_id, manifest_ref "
                + "from director.archives where id = @archive_id"
                + (locking ? " for update" : string.Empty);
            await using NpgsqlCommand command = CreateCommand(sql, ct);
            command.Parameters.AddWithValue("archive_id", archiveId);
            await using NpgsqlDataReader reader =
                await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                return null;
            }

            return new TrialArchiveRow(
                reader.GetFieldValue<Guid>(0),
                reader.GetFieldValue<Guid>(1),
                reader.GetFieldValue<long>(2),
                reader.GetFieldValue<DateTimeOffset>(3),
                reader.GetFieldValue<DateTimeOffset>(4),
                reader.GetString(5),
                reader.GetFieldValue<long>(6),
                ReadNullableGuid(reader, 7),
                ReadNullableString(reader, 8));
        }

        private async Task InsertEventAsync(
            Guid actorId, Guid resourceId, string kind, DateTimeOffset occurredAt, CancellationToken ct)
        {
            await using NpgsqlCommand command = CreateCommand(
                """
                insert into director.events(id, actor_id, resource_id, kind, occurred_at)
                values(@id, @actor_id, @resource_id, @kind, @occurred_at)
                """,
                ct);
            command.Parameters.AddWithValue("id", Guid.NewGuid());
            command.Parameters.AddWithValue("actor_id", actorId);
            command.Parameters.AddWithValue("resource_id", resourceId);
            command.Parameters.AddWithValue("kind", kind);
            command.Parameters.AddWithValue("occurred_at", occurredAt);
            _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        private NpgsqlCommand CreateCommand(string sql, CancellationToken ct)
        {
            _ = ct;
            return new NpgsqlCommand(sql, connection, transaction);
        }

        private static void AddPreviewParameters(NpgsqlCommand command, TrialMergePreviewRecord preview)
        {
            command.Parameters.AddWithValue("id", preview.Id);
            command.Parameters.AddWithValue("director_id", preview.DirectorId);
            command.Parameters.AddWithValue("workspace_id", preview.WorkspaceId);
            command.Parameters.AddWithValue("tenant_id", preview.TenantId);
            command.Parameters.AddWithValue("assignment_id", preview.AssignmentId);
            command.Parameters.AddWithValue("assignment_version", preview.AssignmentVersion);
            command.Parameters.AddWithValue("approval_id", preview.ApprovalId);
            command.Parameters.AddWithValue("approval_revision", preview.ApprovalRevision);
            command.Parameters.AddWithValue("destination_version", preview.DestinationVersion);
            command.Parameters.AddWithValue("destination_kind", preview.DestinationKind);
            command.Parameters.AddWithValue("trial_revision", preview.TrialRevision);
            command.Parameters.AddWithValue(
                "archive_revision", preview.ArchiveRevision is long value ? value : DBNull.Value);
            command.Parameters.AddWithValue("source_fingerprint", preview.SourceFingerprint);
            command.Parameters.AddWithValue("destination_fingerprint", preview.DestinationFingerprint);
            command.Parameters.AddWithValue("preview_fingerprint", preview.PreviewFingerprint);
            command.Parameters.AddWithValue("plan_json", preview.PlanJson);
            command.Parameters.AddWithValue("status", preview.Status);
            command.Parameters.AddWithValue("expires_at", preview.ExpiresAt);
            command.Parameters.AddWithValue(
                "consumed_operation_id",
                preview.ConsumedOperationId is Guid operationId ? operationId : DBNull.Value);
            command.Parameters.AddWithValue("created_at", preview.CreatedAt);
        }

        private static TrialMergePreviewRecord ReadPreview(NpgsqlDataReader reader) => new(
            reader.GetFieldValue<Guid>(0),
            reader.GetFieldValue<Guid>(1),
            reader.GetFieldValue<Guid>(2),
            reader.GetFieldValue<Guid>(3),
            reader.GetFieldValue<Guid>(4),
            reader.GetFieldValue<long>(5),
            reader.GetFieldValue<Guid>(6),
            reader.GetFieldValue<long>(7),
            reader.GetFieldValue<long>(8),
            reader.GetString(9),
            reader.GetFieldValue<long>(10),
            ReadNullableInt64(reader, 11),
            reader.GetString(12),
            reader.GetString(13),
            reader.GetString(14),
            reader.GetString(15),
            reader.GetString(16),
            reader.GetFieldValue<DateTimeOffset>(17),
            ReadNullableGuid(reader, 18),
            reader.GetFieldValue<DateTimeOffset>(19));

        private static TrialMergeOperationRecord ReadOperation(NpgsqlDataReader reader) => new(
            reader.GetFieldValue<Guid>(0),
            reader.GetFieldValue<Guid>(1),
            reader.GetFieldValue<Guid>(2),
            reader.GetFieldValue<Guid>(3),
            reader.GetFieldValue<Guid>(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.GetString(7),
            reader.GetString(8),
            ReadNullableInt32(reader, 9),
            ReadNullableInt32(reader, 10),
            ReadNullableInt32(reader, 11),
            ReadNullableInt64(reader, 12),
            ReadNullableString(reader, 13),
            reader.GetFieldValue<long>(14),
            reader.GetFieldValue<DateTimeOffset>(15),
            ReadNullableDateTimeOffset(reader, 16));

        private static TrialDestinationApprovalRow ReadApproval(NpgsqlDataReader reader) => new(
            reader.GetFieldValue<Guid>(0),
            reader.GetFieldValue<Guid>(1),
            reader.GetFieldValue<Guid>(2),
            ReadNullableGuid(reader, 3),
            ReadNullableInt64(reader, 4),
            ReadNullableInt64(reader, 5),
            reader.GetString(6),
            reader.GetFieldValue<long>(7),
            reader.GetFieldValue<string[]>(8),
            reader.GetString(9),
            reader.GetFieldValue<long>(10),
            reader.GetFieldValue<Guid>(11),
            reader.GetFieldValue<Guid>(12),
            reader.GetFieldValue<DateTimeOffset>(13),
            ReadNullableDateTimeOffset(reader, 14),
            ReadNullableGuid(reader, 15));

        private static DateTimeOffset? ReadNullableDateTimeOffset(NpgsqlDataReader reader, int ordinal) =>
            reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<DateTimeOffset>(ordinal);

        private static Guid? ReadNullableGuid(NpgsqlDataReader reader, int ordinal) =>
            reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<Guid>(ordinal);

        private static long? ReadNullableInt64(NpgsqlDataReader reader, int ordinal) =>
            reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<long>(ordinal);

        private static int? ReadNullableInt32(NpgsqlDataReader reader, int ordinal) =>
            reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<int>(ordinal);

        private static string? ReadNullableString(NpgsqlDataReader reader, int ordinal) =>
            reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

        private const string PreviewSelectSql =
            """
            select id, director_id, workspace_id, tenant_id, assignment_id, assignment_version,
                   approval_id, approval_revision, destination_version, destination_kind,
                   trial_revision, archive_revision, source_fingerprint, destination_fingerprint,
                   preview_fingerprint, plan_json, status, expires_at, consumed_operation_id, created_at
            from director.trial_merge_previews where id = @preview_id
            """;

        private const string OperationSelectSql =
            """
            select operation_id, preview_id, director_id, workspace_id, tenant_id, payload_hash,
                   plan_fingerprint, plan_json, status, inserted_count, skipped_existing_count,
                   skipped_conflict_count, destination_version_after, failure_code,
                   trial_revision_after_freeze, created_at, completed_at
            from director.trial_merge_operations where operation_id = @operation_id
            """;

        private const string ApprovalSelectSql =
            """
            select id, tenant_id, assignment_id, archive_id, archive_generation, archive_revision,
                   destination_kind, destination_version, allowed_scopes, status, revision,
                   approved_by, approval_operation_id, created_at, revoked_at, consumed_operation_id
            from director.trial_destination_approvals
            """;
    }
}
