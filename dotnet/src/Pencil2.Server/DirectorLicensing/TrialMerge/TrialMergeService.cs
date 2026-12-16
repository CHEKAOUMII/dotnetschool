using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>
/// Stage 12B orchestration: a director-session preview binds the trial
/// revision, the assignment version and the approved destination version;
/// a commit revalidates every binding, executes the dataset copy through
/// the trusted adapter outside the registry transaction, then finalizes.
/// Registry lock order is trial, approval, preview, operation throughout.
/// </summary>
internal sealed class TrialMergeService(
    ITrialMergeStore store,
    ITrialDatasetAdapter adapter,
    ITrialDatasetLocationResolver? locationResolver,
    TimeProvider clock)
{
    private static readonly TimeSpan PreviewLifetime = TimeSpan.FromMinutes(15);

    private static readonly JsonSerializerOptions PlanJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    internal async Task<TrialMergePreviewResponse> PreviewAsync(
        Guid directorId,
        Guid workspaceId,
        TrialMergePreviewRequest request,
        CancellationToken ct)
    {
        if (workspaceId == Guid.Empty)
        {
            throw new TrialMergeException(TrialMergeCodes.InvalidRequest, 422);
        }

        if (request.DestinationTenantId is Guid requestedTenant && requestedTenant == Guid.Empty)
        {
            throw new TrialMergeException(TrialMergeCodes.InvalidRequest, 422);
        }

        DateTimeOffset now = clock.GetUtcNow();
        TrialMergeBasis basis = await LoadBasisAsync(directorId, workspaceId, locking: false, ct)
            .ConfigureAwait(false);
        if (request.DestinationTenantId is Guid destinationTenant
            && destinationTenant != basis.Trial.TenantId)
        {
            throw new TrialMergeException(TrialMergeCodes.DestinationMismatch, 422);
        }

        TrialDestinationApprovalRow approval = await ValidateBasisOrRevokeAsync(basis, now, ct)
            .ConfigureAwait(false);
        if (basis.Trial.Status == TrialMergeTrialStatuses.ConversionPending)
        {
            await using var recovery = await store.BeginAsync(false, ct).ConfigureAwait(false);
            Guid? operationId = await recovery.PendingOperationAsync(directorId, workspaceId, basis.Trial.Revision, ct)
                .ConfigureAwait(false);
            if (operationId is Guid pending)
            {
                TrialMergeOperationRecord? operation = await recovery.OperationAsync(pending, ct)
                    .ConfigureAwait(false);
                TrialMergePreviewRecord? original = operation is null
                    ? null
                    : await recovery.PreviewAsync(operation.PreviewId, false, ct).ConfigureAwait(false);
                if (operation is null
                    || original is null
                    || original.DirectorId != directorId
                    || original.WorkspaceId != workspaceId
                    || original.ConsumedOperationId != pending
                    || original.Status != TrialMergePreviewStatuses.Reserved)
                {
                    throw new TrialMergeException(TrialMergeCodes.BasisChanged, 409);
                }

                (_, TrialDatasetLocation probeDestination) =
                    await ResolveLocationsAsync(basis.Trial.WorkspaceId, approval, directorId, ct).ConfigureAwait(false);
                TrialMergeOperationMarkerState marker =
                    await ProbeOperationSafeAsync(probeDestination, pending, operation.PlanFingerprint, ct)
                        .ConfigureAwait(false);
                bool matchesResume = MatchesPreviewForResume(basis, original, operation);

                if (marker == TrialMergeOperationMarkerState.Applied && matchesResume)
                {
                    TrialMergePreviewPlan plan = DeserializePlan(original.PlanJson);
                    return new TrialMergePreviewResponse(original.Id, workspaceId, original.TenantId,
                        original.DestinationKind, original.TrialRevision, original.AssignmentVersion,
                        original.DestinationVersion, now.Add(PreviewLifetime),
                        plan.Inserts.Count + plan.AlreadyPresent.Count + plan.Conflicts.Count, plan.DestinationCount,
                        plan.Inserts.Count, plan.AlreadyPresent.Count, plan.Conflicts.Count, plan.Conflicts,
                        original.PreviewFingerprint, pending);
                }

                if (marker == TrialMergeOperationMarkerState.Conflict || marker == TrialMergeOperationMarkerState.Applied)
                {
                    throw new TrialMergeException(TrialMergeCodes.BasisChanged, 409);
                }

                // Destination proved no copy happened (Absent).
                if (operation.Status == TrialMergeOperationStatuses.Prepared && matchesResume)
                {
                    TrialMergePreviewPlan plan = DeserializePlan(original.PlanJson);
                    return new TrialMergePreviewResponse(original.Id, workspaceId, original.TenantId,
                        original.DestinationKind, original.TrialRevision, original.AssignmentVersion,
                        original.DestinationVersion, now.Add(PreviewLifetime),
                        plan.Inserts.Count + plan.AlreadyPresent.Count + plan.Conflicts.Count, plan.DestinationCount,
                        plan.Inserts.Count, plan.AlreadyPresent.Count, plan.Conflicts.Count, plan.Conflicts,
                        original.PreviewFingerprint, pending);
                }

                await RecoverFailedOperationAsync(directorId, workspaceId, basis.Trial.Revision, original.Id, pending, now, ct)
                    .ConfigureAwait(false);
                basis = await LoadBasisAsync(directorId, workspaceId, locking: false, ct).ConfigureAwait(false);
                approval = await ValidateBasisOrRevokeAsync(basis, now, ct).ConfigureAwait(false);
            }
        }

        (TrialDatasetLocation source, TrialDatasetLocation destination) =
            await ResolveLocationsAsync(basis.Trial.WorkspaceId, approval, directorId, ct).ConfigureAwait(false);
        (TrialDatasetSnapshot sourceSnapshot, TrialDatasetSnapshot destinationSnapshot) =
            await DescribeAsync(source, destination, ct).ConfigureAwait(false);
        if (destinationSnapshot.DatasetVersion != approval.DestinationVersion)
        {
            throw new TrialMergeException(TrialMergeCodes.DestinationVersionMismatch, 409);
        }

        TrialMergeAnalysis.Result analysis;
        try
        {
            analysis = TrialMergeAnalysis.Analyze(
                sourceSnapshot, destinationSnapshot, approval.AllowedScopes);
        }
        catch (TrialDatasetUnavailableException)
        {
            throw new TrialMergeException(TrialMergeCodes.DatasetUnavailable, 503);
        }
        string previewFingerprint = Fingerprint(
            "v1",
            directorId.ToString(),
            basis.Trial.WorkspaceId.ToString(),
            basis.Trial.TenantId.ToString(),
            basis.Trial.Revision.ToString(CultureInfo.InvariantCulture),
            approval.AssignmentId.ToString(),
            approval.Id.ToString(),
            approval.Revision.ToString(CultureInfo.InvariantCulture),
            approval.DestinationVersion.ToString(CultureInfo.InvariantCulture),
            approval.DestinationKind,
            analysis.SourceFingerprint,
            analysis.DestinationFingerprint);
        TrialMergePreviewRecord preview = new(
            Guid.NewGuid(),
            directorId,
            basis.Trial.WorkspaceId,
            basis.Trial.TenantId,
            approval.AssignmentId,
            basis.Assignment!.Version,
            approval.Id,
            approval.Revision,
            approval.DestinationVersion,
            approval.DestinationKind,
            basis.Trial.Revision,
            approval.DestinationKind == TrialMergeDestinationKinds.RestoredArchive
                ? basis.Archive!.Revision
                : null,
            analysis.SourceFingerprint,
            analysis.DestinationFingerprint,
            previewFingerprint,
            JsonSerializer.Serialize(analysis.Plan, PlanJsonOptions),
            TrialMergePreviewStatuses.Preview,
            now.Add(PreviewLifetime),
            null,
            now);

        // Re-read the registry rows under lock so the saved bindings are the
        // ones still current when the preview is persisted.
        await using ITrialMergeUnitOfWork unitOfWork =
            await store.BeginAsync(write: true, ct).ConfigureAwait(false);
        TrialMergeBasis lockedBasis = await LoadBasisAsync(
            directorId, workspaceId, locking: true, unitOfWork, ct).ConfigureAwait(false);
        TrialDestinationApprovalRow lockedApproval = ValidateBasis(lockedBasis, now);
        if (!SameBasisBindings(basis, lockedBasis)
            || lockedApproval.Id != approval.Id
            || lockedApproval.Revision != approval.Revision
            || lockedApproval.DestinationVersion != approval.DestinationVersion)
        {
            throw new TrialMergeException(TrialMergeCodes.BasisChanged, 409);
        }

        await unitOfWork.InsertPreviewAsync(preview, ct).ConfigureAwait(false);
        await unitOfWork.CommitAsync(ct).ConfigureAwait(false);

        return new TrialMergePreviewResponse(
            preview.Id,
            preview.WorkspaceId,
            preview.TenantId,
            preview.DestinationKind,
            preview.TrialRevision,
            preview.AssignmentVersion,
            preview.DestinationVersion,
            preview.ExpiresAt,
            analysis.Plan.Inserts.Count + analysis.Plan.AlreadyPresent.Count
                + analysis.Plan.Conflicts.Count,
            destinationSnapshot.Entries.Count,
            analysis.Plan.Inserts.Count,
            analysis.Plan.AlreadyPresent.Count,
            analysis.Plan.Conflicts.Count,
            analysis.Plan.Conflicts,
            preview.PreviewFingerprint);
    }

    internal async Task<TrialMergeCommitResponse> CommitAsync(
        Guid directorId,
        Guid workspaceId,
        TrialMergeCommitRequest request,
        CancellationToken ct)
    {
        if (workspaceId == Guid.Empty
            || request.PreviewId == Guid.Empty
            || request.OperationId == Guid.Empty)
        {
            throw new TrialMergeException(TrialMergeCodes.InvalidRequest, 422);
        }

        IReadOnlyList<TrialMergeResolutionRequest> resolutions =
            request.Resolutions ?? Array.Empty<TrialMergeResolutionRequest>();
        ValidateResolutionShape(resolutions);
        DateTimeOffset now = clock.GetUtcNow();

        TrialMergeOperationRecord? existing = await LoadOperationAsync(request.OperationId, ct)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            if (existing.PreviewId != request.PreviewId && existing.DirectorId == directorId &&
                existing.WorkspaceId == workspaceId)
            {
                throw new TrialMergeException(TrialMergeCodes.OperationPayloadConflict, 409);
            }

            return await ResumeOrReplayAsync(
                directorId, workspaceId, request.OperationId, existing, resolutions, now, ct)
                .ConfigureAwait(false);
        }

        // Read and describe outside any registry transaction; the write
        // transaction below revalidates under lock, and the adapter
        // re-verifies source hashes and destination keys at execution.
        TrialMergePreviewRecord previewRead = await LoadPreviewAsync(request.PreviewId, ct)
            .ConfigureAwait(false);
        if (previewRead.DirectorId != directorId || previewRead.WorkspaceId != workspaceId)
        {
            throw new TrialMergeException(TrialMergeCodes.PreviewNotFound, 404);
        }

        if (previewRead.Status is TrialMergePreviewStatuses.Committed
            or TrialMergePreviewStatuses.Reserved)
        {
            throw new TrialMergeException(TrialMergeCodes.PreviewConsumed, 409);
        }

        if (previewRead.Status == TrialMergePreviewStatuses.Superseded)
        {
            throw new TrialMergeException(TrialMergeCodes.PreviewStale, 409);
        }

        TrialMergePreviewPlan planRead = DeserializePlan(previewRead.PlanJson);
        ValidateResolutions(resolutions, planRead.Conflicts);
        string payloadHash = PayloadHash(
            directorId, workspaceId, previewRead, request.OperationId, resolutions);
        TrialMergeBasis basisRead = await LoadBasisAsync(directorId, workspaceId, locking: false, ct)
            .ConfigureAwait(false);
        await ValidateBasisOrRevokeAsync(basisRead, now, ct).ConfigureAwait(false);
        bool destinationUnchanged =
            await DescribeDestinationUnchangedAsync(basisRead, previewRead, ct).ConfigureAwait(false);

        await using ITrialMergeUnitOfWork unitOfWork =
            await store.BeginAsync(write: true, ct).ConfigureAwait(false);
        TrialMergePreviewRecord preview = await LoadPreviewForCommitAsync(
            unitOfWork, directorId, workspaceId, request.PreviewId, now, ct).ConfigureAwait(false);
        TrialMergePreviewPlan plan = DeserializePlan(preview.PlanJson);
        TrialMergeBasis basis = await LoadBasisAsync(
            directorId, workspaceId, locking: true, unitOfWork, ct).ConfigureAwait(false);
        ValidateBasis(basis, now);
        if (!destinationUnchanged || !MatchesPreview(basis, preview))
        {
            await unitOfWork.TrySupersedePreviewAsync(preview.Id, ct).ConfigureAwait(false);
            await unitOfWork.CommitAsync(ct).ConfigureAwait(false);
            throw new TrialMergeException(TrialMergeCodes.PreviewStale, 409);
        }

        if (!await unitOfWork.TryConsumePreviewAsync(preview.Id, request.OperationId, now, ct)
            .ConfigureAwait(false))
        {
            throw new TrialMergeException(TrialMergeCodes.PreviewConsumed, 409);
        }

        long? frozenRevision = await unitOfWork.TryFreezeTrialAsync(
            directorId, workspaceId, preview.TrialRevision, ct).ConfigureAwait(false);
        if (frozenRevision is null)
        {
            throw new TrialMergeException(TrialMergeCodes.PreviewStale, 409);
        }

        StoredTrialMergeExecution storedPlan = BuildStoredPlan(preview, plan);
        TrialMergeOperationRecord operation = new(
            request.OperationId,
            preview.Id,
            directorId,
            workspaceId,
            basis.Trial.TenantId,
            payloadHash,
            storedPlan.PlanFingerprint,
            JsonSerializer.Serialize(storedPlan, PlanJsonOptions),
            TrialMergeOperationStatuses.Prepared,
            null,
            null,
            null,
            null,
            null,
            frozenRevision.Value,
            now,
            null);
        await unitOfWork.InsertOperationAsync(operation, ct).ConfigureAwait(false);
        await unitOfWork.CommitAsync(ct).ConfigureAwait(false);

        return await ExecuteAndFinalizeAsync(
            directorId, workspaceId, preview, operation, storedPlan, ct).ConfigureAwait(false);
    }

    private async Task<TrialMergeCommitResponse> ResumeOrReplayAsync(
        Guid directorId,
        Guid workspaceId,
        Guid operationId,
        TrialMergeOperationRecord existing,
        IReadOnlyList<TrialMergeResolutionRequest> resolutions,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (existing.DirectorId != directorId || existing.WorkspaceId != workspaceId)
        {
            throw new TrialMergeException(TrialMergeCodes.OperationNotFound, 404);
        }

        TrialMergePreviewRecord preview = await LoadPreviewAsync(existing.PreviewId, ct)
            .ConfigureAwait(false);
        if (preview.DirectorId != directorId || preview.WorkspaceId != workspaceId)
        {
            throw new TrialMergeException(TrialMergeCodes.OperationNotFound, 404);
        }

        string payloadHash = PayloadHash(directorId, workspaceId, preview, operationId, resolutions);
        if (!string.Equals(payloadHash, existing.PayloadHash, StringComparison.Ordinal))
        {
            throw new TrialMergeException(TrialMergeCodes.OperationPayloadConflict, 409);
        }

        if (existing.Status == TrialMergeOperationStatuses.Succeeded)
        {
            return new TrialMergeCommitResponse(
                existing.OperationId,
                existing.PreviewId,
                existing.Status,
                existing.InsertedCount ?? 0,
                existing.SkippedExistingCount ?? 0,
                existing.SkippedConflictCount ?? 0,
                existing.DestinationVersionAfter ?? 0,
                existing.CompletedAt);
        }

        if (preview.Status == TrialMergePreviewStatuses.Superseded)
        {
            throw new TrialMergeException(TrialMergeCodes.PreviewStale, 409);
        }

        // A Prepared/Failed operation resumes its stored plan. The approval
        // must still be the approved destination bound by the preview.
        TrialMergeBasis basis = await LoadBasisAsync(directorId, workspaceId, locking: false, ct)
            .ConfigureAwait(false);
        await ValidateBasisOrRevokeAsync(basis, now, ct).ConfigureAwait(false);
        if (!MatchesPreviewForResume(basis, preview, existing))
        {
            throw new TrialMergeException(TrialMergeCodes.DestinationNotApproved, 409);
        }

        StoredTrialMergeExecution storedPlan =
            DeserializeStoredPlan(existing.PlanJson);
        return await ExecuteAndFinalizeAsync(
            directorId, workspaceId, preview, existing, storedPlan, ct).ConfigureAwait(false);
    }

    private async Task<TrialMergeCommitResponse> ExecuteAndFinalizeAsync(
        Guid directorId,
        Guid workspaceId,
        TrialMergePreviewRecord preview,
        TrialMergeOperationRecord operation,
        StoredTrialMergeExecution storedPlan,
        CancellationToken ct)
    {
        TrialDestinationApprovalRow approval = await LoadApprovalAsync(preview.ApprovalId, ct)
            .ConfigureAwait(false);
        (TrialDatasetLocation source, TrialDatasetLocation destination) =
            await ResolveLocationsAsync(workspaceId, approval, directorId, ct).ConfigureAwait(false);
        async Task<bool> CanCommit(CancellationToken token)
        {
            var current = await LoadBasisAsync(directorId, workspaceId, locking: false, token).ConfigureAwait(false);
            var liveApproval = ValidateBasis(current, clock.GetUtcNow());
            if (!MatchesPreviewForResume(current, preview, operation))
            {
                return false;
            }

            var fresh = await ResolveLocationsAsync(workspaceId, liveApproval, directorId, token).ConfigureAwait(false);
            return fresh.Source.LocationId == source.LocationId && fresh.Destination.LocationId == destination.LocationId;
        }

        TrialMergeExecutionPlan plan = new(
            operation.OperationId,
            storedPlan.PlanFingerprint,
            storedPlan.Inserts, preview.SourceFingerprint, preview.DestinationFingerprint, CanCommit);
        TrialMergeExecutionResult result;
        try
        {
            result = await adapter.ExecuteAsync(source, destination, plan, ct).ConfigureAwait(false);
        }
        catch (TrialDatasetUnavailableException)
        {
            await FailOperationAsync(operation.OperationId, TrialMergeCodes.DatasetUnavailable, ct)
                .ConfigureAwait(false);
            throw new TrialMergeException(TrialMergeCodes.DatasetUnavailable, 503);
        }

        if (!result.Applied)
        {
            string failureCode = result.FailureCode ?? TrialMergeCodes.DatasetExecutionFailed;
            await FailOperationAsync(operation.OperationId, failureCode, ct).ConfigureAwait(false);
            throw FailureFor(failureCode);
        }

        DateTimeOffset completedAt = clock.GetUtcNow();
        int skippedExistingCount =
            storedPlan.AlreadyPresent.Count + result.SkippedExistingCount;
        await using ITrialMergeUnitOfWork unitOfWork =
            await store.BeginAsync(write: true, ct).ConfigureAwait(false);
        bool completed = await unitOfWork.CompleteOperationAsync(
            operation.OperationId,
            result.InsertedCount,
            skippedExistingCount,
            storedPlan.SkippedConflicts.Count,
            result.DestinationVersionAfter,
            completedAt,
            ct).ConfigureAwait(false);
        if (!completed)
        {
            // The destination marker makes a same-operation retry safe; the
            // trial stays ConversionPending until finalization succeeds.
            throw new TrialMergeException(TrialMergeCodes.DatasetChanged, 409);
        }

        await unitOfWork.CommitAsync(ct).ConfigureAwait(false);
        return new TrialMergeCommitResponse(
            operation.OperationId,
            preview.Id,
            TrialMergeOperationStatuses.Succeeded,
            result.InsertedCount,
            skippedExistingCount,
            storedPlan.SkippedConflicts.Count,
            result.DestinationVersionAfter,
            completedAt);
    }

    private async Task<bool> DescribeDestinationUnchangedAsync(
        TrialMergeBasis basis,
        TrialMergePreviewRecord preview,
        CancellationToken ct)
    {
        (TrialDatasetLocation source, TrialDatasetLocation destination) =
            await ResolveLocationsAsync(basis.Trial.WorkspaceId, basis.Approval!, basis.Trial.DirectorId, ct)
                .ConfigureAwait(false);
        (TrialDatasetSnapshot sourceSnapshot, TrialDatasetSnapshot destinationSnapshot) =
            await DescribeAsync(source, destination, ct).ConfigureAwait(false);
        if (destinationSnapshot.DatasetVersion != preview.DestinationVersion)
        {
            return false;
        }

        TrialMergeAnalysis.Result analysis;
        try
        {
            analysis = TrialMergeAnalysis.Analyze(
                sourceSnapshot, destinationSnapshot, basis.Approval!.AllowedScopes);
        }
        catch (TrialDatasetUnavailableException)
        {
            throw new TrialMergeException(TrialMergeCodes.DatasetUnavailable, 503);
        }

        return string.Equals(analysis.SourceFingerprint, preview.SourceFingerprint, StringComparison.Ordinal)
            && string.Equals(
                analysis.DestinationFingerprint, preview.DestinationFingerprint, StringComparison.Ordinal);
    }

    private static async Task<TrialMergePreviewRecord> LoadPreviewForCommitAsync(
        ITrialMergeUnitOfWork unitOfWork,
        Guid directorId,
        Guid workspaceId,
        Guid previewId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        TrialMergePreviewRecord? preview =
            await unitOfWork.PreviewAsync(previewId, locking: true, ct).ConfigureAwait(false);
        if (preview is null || preview.DirectorId != directorId || preview.WorkspaceId != workspaceId)
        {
            throw new TrialMergeException(TrialMergeCodes.PreviewNotFound, 404);
        }

        if (preview.Status == TrialMergePreviewStatuses.Committed
            || preview.Status == TrialMergePreviewStatuses.Reserved)
        {
            throw new TrialMergeException(TrialMergeCodes.PreviewConsumed, 409);
        }

        if (preview.Status == TrialMergePreviewStatuses.Superseded)
        {
            throw new TrialMergeException(TrialMergeCodes.PreviewStale, 409);
        }

        if (preview.Status == TrialMergePreviewStatuses.Expired || now >= preview.ExpiresAt)
        {
            if (preview.Status == TrialMergePreviewStatuses.Preview)
            {
                await unitOfWork.TryExpirePreviewAsync(preview.Id, ct).ConfigureAwait(false);
                await unitOfWork.CommitAsync(ct).ConfigureAwait(false);
            }

            throw new TrialMergeException(TrialMergeCodes.PreviewExpired, 409);
        }

        if (preview.Status != TrialMergePreviewStatuses.Preview)
        {
            throw new TrialMergeException(TrialMergeCodes.PreviewStale, 409);
        }

        return preview;
    }

    private static TrialDestinationApprovalRow ValidateBasis(TrialMergeBasis basis, DateTimeOffset now)
    {
        TrialRow trial = basis.Trial;
        if (trial.Status is not (TrialMergeTrialStatuses.TrialActive
            or TrialMergeTrialStatuses.TrialExpired
            or TrialMergeTrialStatuses.ConversionPending))
        {
            throw new TrialMergeException(TrialMergeCodes.TrialNotMergeable, 409);
        }

        if (basis.Approval is null || basis.Approval.AllowedScopes.Count == 0)
        {
            throw new TrialMergeException(TrialMergeCodes.DestinationNotApproved, 409);
        }

        TrialDestinationApprovalRow approval = basis.Approval;
        if (approval.AllowedScopes.Contains(SchoolWorkDataset.Scope, StringComparer.Ordinal)
            && (approval.AllowedScopes.Count != 1 || approval.ApprovalOperationId !=
                DirectorMergeApprovalService.OperationId(approval.AssignmentId, trial.WorkspaceId)
                || basis.License?.Kind != TrialMergeLicenseKinds.Paid))
        {
            throw new TrialMergeException(TrialMergeCodes.DestinationNotApproved, 409);
        }
        if (basis.Assignment is null
            || basis.Assignment.Status != TrialMergeAssignmentStatuses.Active
            || (basis.Assignment.StartsAt is DateTimeOffset starts && now < starts)
            || (basis.Assignment.EndsAt is DateTimeOffset ends && now >= ends))
        {
            throw new TrialMergeException(TrialMergeCodes.AssignmentNotValid, 409);
        }

        bool licenseKindAllowed = basis.License is not null
            && (basis.License.Kind == TrialMergeLicenseKinds.Paid
                || (basis.License.Kind == TrialMergeLicenseKinds.Grant
                    && approval.DestinationKind == TrialMergeDestinationKinds.NewGeneration));
        if (!licenseKindAllowed
            || basis.License is null
            || now < basis.License.StartsAt
            || now >= basis.License.EndsAt)
        {
            throw new TrialMergeException(TrialMergeCodes.LicenseNotValid, 409);
        }

        if (approval.DestinationKind == TrialMergeDestinationKinds.RestoredArchive)
        {
            if (basis.Archive is null
                || basis.Archive.TenantId != approval.TenantId
                || basis.Archive.Status != TrialMergeArchiveStatuses.Restored
                || basis.Archive.Generation != approval.ArchiveGeneration
                || basis.Archive.Revision != approval.ArchiveRevision)
            {
                throw new TrialMergeException(TrialMergeCodes.ArchiveNotRestored, 409);
            }
        }
        else if (approval.DestinationKind != TrialMergeDestinationKinds.NewGeneration)
        {
            throw new TrialMergeException(TrialMergeCodes.DestinationNotApproved, 409);
        }

        return approval;
    }

    private static bool SameBasisBindings(TrialMergeBasis left, TrialMergeBasis right) =>
        left.Trial.Revision == right.Trial.Revision
        && left.Trial.Status == right.Trial.Status
        && left.Assignment?.Id == right.Assignment?.Id
        && left.Assignment?.Version == right.Assignment?.Version
        && left.Approval?.Id == right.Approval?.Id
        && left.Approval?.Revision == right.Approval?.Revision
        && left.Approval?.DestinationVersion == right.Approval?.DestinationVersion
        && left.Archive?.Revision == right.Archive?.Revision;

    private static bool MatchesPreview(TrialMergeBasis basis, TrialMergePreviewRecord preview) =>
        basis.Trial.Revision == preview.TrialRevision
        && basis.Assignment is not null
        && basis.Assignment.Id == preview.AssignmentId
        && basis.Assignment.Version == preview.AssignmentVersion
        && basis.Approval is not null
        && basis.Approval.Id == preview.ApprovalId
        && basis.Approval.Revision == preview.ApprovalRevision
        && basis.Approval.DestinationVersion == preview.DestinationVersion
        && basis.Approval.DestinationKind == preview.DestinationKind
        && basis.Archive?.Revision == preview.ArchiveRevision;

    private static bool MatchesPreviewForResume(
        TrialMergeBasis basis,
        TrialMergePreviewRecord preview,
        TrialMergeOperationRecord operation) =>
        basis.Trial.Revision == operation.TrialRevisionAfterFreeze
        && basis.Trial.Status == TrialMergeTrialStatuses.ConversionPending
        && basis.Assignment is not null
        && basis.Assignment.Id == preview.AssignmentId
        && basis.Assignment.Version == preview.AssignmentVersion
        && basis.Approval is not null
        && basis.Approval.Id == preview.ApprovalId
        && basis.Approval.Revision == preview.ApprovalRevision
        && basis.Approval.DestinationVersion == preview.DestinationVersion
        && basis.Archive?.Revision == preview.ArchiveRevision;

    private static StoredTrialMergeExecution BuildStoredPlan(
        TrialMergePreviewRecord preview,
        TrialMergePreviewPlan plan)
    {
        TrialDatasetInsert[] inserts = plan.Inserts
            .Select(entry => new TrialDatasetInsert(entry.Scope, entry.NaturalKey, entry.PayloadHash))
            .ToArray();
        string fingerprint = Fingerprint(
            "plan-v1",
            preview.PreviewFingerprint,
            string.Join(";", inserts
                .OrderBy(insert => insert.Scope, StringComparer.Ordinal)
                .ThenBy(insert => insert.NaturalKey, StringComparer.Ordinal)
                .Select(insert => $"{insert.Scope}\0{insert.NaturalKey}\0{insert.ExpectedSourceHash}")),
            string.Join(";", plan.Conflicts
                .OrderBy(conflict => conflict.Scope, StringComparer.Ordinal)
                .ThenBy(conflict => conflict.NaturalKey, StringComparer.Ordinal)
                .Select(conflict => $"{conflict.Scope}\0{conflict.NaturalKey}")));
        return new StoredTrialMergeExecution(
            fingerprint, inserts, plan.Conflicts, plan.AlreadyPresent);
    }

    private static string PayloadHash(
        Guid directorId,
        Guid workspaceId,
        TrialMergePreviewRecord preview,
        Guid operationId,
        IReadOnlyList<TrialMergeResolutionRequest> resolutions)
    {
        string resolutionText = string.Join(
            ";",
            resolutions
                .OrderBy(resolution => resolution.Scope, StringComparer.Ordinal)
                .ThenBy(resolution => resolution.NaturalKey, StringComparer.Ordinal)
                .Select(resolution =>
                    $"{resolution.Scope}\0{resolution.NaturalKey}\0{resolution.Choice}"));
        return Fingerprint(
            "payload-v1",
            directorId.ToString(),
            workspaceId.ToString(),
            preview.Id.ToString(),
            operationId.ToString(),
            preview.PreviewFingerprint,
            resolutionText);
    }

    private static void ValidateResolutionShape(
        IReadOnlyList<TrialMergeResolutionRequest> resolutions)
    {
        HashSet<(string Scope, string NaturalKey)> seen = new();
        foreach (TrialMergeResolutionRequest resolution in resolutions)
        {
            if (string.IsNullOrWhiteSpace(resolution.Scope)
                || string.IsNullOrWhiteSpace(resolution.NaturalKey)
                || resolution.Choice != TrialMergeResolutionChoices.Skip
                || !seen.Add((resolution.Scope, resolution.NaturalKey)))
            {
                throw new TrialMergeException(TrialMergeCodes.InvalidResolution, 422);
            }
        }
    }

    private static void ValidateResolutions(
        IReadOnlyList<TrialMergeResolutionRequest> resolutions,
        IReadOnlyList<TrialMergeConflict> conflicts)
    {
        HashSet<(string, string)> conflictKeys = conflicts
            .Select(conflict => (conflict.Scope, conflict.NaturalKey))
            .ToHashSet();
        HashSet<(string, string)> resolutionKeys = resolutions
            .Select(resolution => (resolution.Scope, resolution.NaturalKey))
            .ToHashSet();
        if (resolutionKeys.Any(key => !conflictKeys.Contains(key)))
        {
            throw new TrialMergeException(TrialMergeCodes.InvalidResolution, 422);
        }

        if (conflictKeys.Any(key => !resolutionKeys.Contains(key)))
        {
            throw new TrialMergeException(TrialMergeCodes.UnresolvedConflicts, 422);
        }
    }

    private static TrialMergeException FailureFor(string failureCode) => failureCode switch
    {
        "source_changed" or "destination_changed" =>
            new TrialMergeException(TrialMergeCodes.DatasetChanged, 409),
        "operation_conflict" =>
            new TrialMergeException(TrialMergeCodes.OperationPayloadConflict, 409),
        TrialMergeCodes.DatasetUnavailable =>
            new TrialMergeException(TrialMergeCodes.DatasetUnavailable, 503),
        _ => new TrialMergeException(TrialMergeCodes.DatasetExecutionFailed, 503),
    };

    private static TrialMergePreviewPlan DeserializePlan(string planJson)
    {
        TrialMergePreviewPlan? plan =
            JsonSerializer.Deserialize<TrialMergePreviewPlan>(planJson, PlanJsonOptions);
        return plan ?? throw new TrialMergeException(TrialMergeCodes.DatasetUnavailable, 503);
    }

    private static StoredTrialMergeExecution DeserializeStoredPlan(string planJson)
    {
        StoredTrialMergeExecution? plan =
            JsonSerializer.Deserialize<StoredTrialMergeExecution>(planJson, PlanJsonOptions);
        return plan ?? throw new TrialMergeException(TrialMergeCodes.DatasetUnavailable, 503);
    }

    private async Task<TrialMergeBasis> LoadBasisAsync(
        Guid directorId,
        Guid workspaceId,
        bool locking,
        CancellationToken ct)
    {
        await using ITrialMergeUnitOfWork unitOfWork =
            await store.BeginAsync(write: false, ct).ConfigureAwait(false);
        return await LoadBasisAsync(directorId, workspaceId, locking, unitOfWork, ct)
            .ConfigureAwait(false);
    }

    private static async Task<TrialMergeBasis> LoadBasisAsync(
        Guid directorId,
        Guid workspaceId,
        bool locking,
        ITrialMergeUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        return await unitOfWork.BasisAsync(directorId, workspaceId, locking, ct).ConfigureAwait(false)
            ?? throw new TrialMergeException(TrialMergeCodes.TrialNotFound, 404);
    }

    private async Task<TrialDestinationApprovalRow> ValidateBasisOrRevokeAsync(
        TrialMergeBasis basis,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (basis.Approval is not null
            && basis.Assignment is not null
            && (basis.Assignment.Status is "Ended" or "Ending"
                || (basis.Assignment.EndsAt is DateTimeOffset endsAt && now >= endsAt)))
        {
            await using ITrialMergeUnitOfWork unitOfWork =
                await store.BeginAsync(write: true, ct).ConfigureAwait(false);
            if (await unitOfWork.TryRevokeExpiredApprovalAsync(basis.Approval.Id, now, ct).ConfigureAwait(false))
            {
                await unitOfWork.CommitAsync(ct).ConfigureAwait(false);
            }

            throw new TrialMergeException(TrialMergeCodes.AssignmentNotValid, 409);
        }

        return ValidateBasis(basis, now);
    }

    private async Task<TrialMergeOperationMarkerState> ProbeOperationSafeAsync(
        TrialDatasetLocation destination,
        Guid operationId,
        string expectedPlanFingerprint,
        CancellationToken ct)
    {
        try
        {
            return await adapter
                .ProbeOperationAsync(destination, operationId, expectedPlanFingerprint, ct)
                .ConfigureAwait(false);
        }
        catch (TrialDatasetUnavailableException)
        {
            throw new TrialMergeException(TrialMergeCodes.DatasetUnavailable, 503);
        }
    }

    private async Task RecoverFailedOperationAsync(
        Guid directorId,
        Guid workspaceId,
        long expectedRevision,
        Guid previewId,
        Guid operationId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await using ITrialMergeUnitOfWork unitOfWork =
            await store.BeginAsync(write: true, ct).ConfigureAwait(false);
        TrialMergeBasis locked = await LoadBasisAsync(directorId, workspaceId, locking: true, unitOfWork, ct)
            .ConfigureAwait(false);
        if (locked.Trial.Status != TrialMergeTrialStatuses.ConversionPending
            || locked.Trial.Revision != expectedRevision)
        {
            throw new TrialMergeException(TrialMergeCodes.BasisChanged, 409);
        }

        string targetStatus = locked.Trial.EndsAt is DateTimeOffset trialEnds && now >= trialEnds
            ? TrialMergeTrialStatuses.TrialExpired
            : TrialMergeTrialStatuses.TrialActive;
        bool recovered = await unitOfWork.TryRecoverFailedOperationAsync(
                directorId,
                workspaceId,
                locked.Trial.Revision,
                targetStatus,
                previewId,
                operationId,
                now,
                ct)
            .ConfigureAwait(false);
        if (!recovered)
        {
            throw new TrialMergeException(TrialMergeCodes.BasisChanged, 409);
        }

        await unitOfWork.CommitAsync(ct).ConfigureAwait(false);
    }

    private async Task<TrialMergePreviewRecord> LoadPreviewAsync(
        Guid previewId,
        CancellationToken ct)
    {
        await using ITrialMergeUnitOfWork unitOfWork =
            await store.BeginAsync(write: false, ct).ConfigureAwait(false);
        TrialMergePreviewRecord? preview =
            await unitOfWork.PreviewAsync(previewId, locking: false, ct).ConfigureAwait(false);
        return preview ?? throw new TrialMergeException(TrialMergeCodes.PreviewNotFound, 404);
    }

    private async Task<TrialMergeOperationRecord?> LoadOperationAsync(
        Guid operationId,
        CancellationToken ct)
    {
        await using ITrialMergeUnitOfWork unitOfWork =
            await store.BeginAsync(write: false, ct).ConfigureAwait(false);
        return await unitOfWork.OperationAsync(operationId, ct).ConfigureAwait(false);
    }

    private async Task<TrialDestinationApprovalRow> LoadApprovalAsync(
        Guid approvalId,
        CancellationToken ct)
    {
        await using ITrialMergeUnitOfWork unitOfWork =
            await store.BeginAsync(write: false, ct).ConfigureAwait(false);
        TrialDestinationApprovalRow? approval =
            await unitOfWork.ApprovalAsync(approvalId, ct).ConfigureAwait(false);
        if (approval is null || approval.Status != TrialMergeApprovalStatuses.Approved)
        {
            throw new TrialMergeException(TrialMergeCodes.DestinationNotApproved, 409);
        }

        return approval;
    }

    private async Task FailOperationAsync(
        Guid operationId,
        string failureCode,
        CancellationToken ct)
    {
        await using ITrialMergeUnitOfWork unitOfWork =
            await store.BeginAsync(write: true, ct).ConfigureAwait(false);
        await unitOfWork.FailOperationAsync(operationId, failureCode, clock.GetUtcNow(), ct)
            .ConfigureAwait(false);
        await unitOfWork.CommitAsync(ct).ConfigureAwait(false);
    }

    private async Task<(TrialDatasetLocation Source, TrialDatasetLocation Destination)>
        ResolveLocationsAsync(
            Guid workspaceId,
            TrialDestinationApprovalRow approval,
            Guid directorId,
            CancellationToken ct)
    {
        if (locationResolver is null)
        {
            throw new TrialMergeException(TrialMergeCodes.DatasetUnavailable, 503);
        }

        TrialDatasetLocation? source =
            await locationResolver.ResolveTrialSourceAsync(workspaceId, ct).ConfigureAwait(false);
        TrialDatasetLocation? destination =
            await locationResolver.ResolveDestinationAsync(approval.TenantId, approval, ct)
                .ConfigureAwait(false);
        if (source is null || destination is null)
        {
            throw new TrialMergeException(TrialMergeCodes.DatasetUnavailable, 503);
        }

        if (approval.AllowedScopes.Contains(SchoolWorkDataset.Scope, StringComparer.Ordinal))
        {
            return (source with { SchoolDirector = directorId }, destination with { SchoolDirector = directorId });
        }

        return (source, destination);
    }

    private async Task<(TrialDatasetSnapshot Source, TrialDatasetSnapshot Destination)>
        DescribeAsync(
            TrialDatasetLocation source,
            TrialDatasetLocation destination,
            CancellationToken ct)
    {
        try
        {
            TrialDatasetSnapshot sourceSnapshot =
                await adapter.DescribeAsync(source, ct).ConfigureAwait(false);
            TrialDatasetSnapshot destinationSnapshot =
                await adapter.DescribeAsync(destination, ct).ConfigureAwait(false);
            if (!string.Equals(sourceSnapshot.LocationId, source.LocationId, StringComparison.Ordinal)
                || !string.Equals(
                    destinationSnapshot.LocationId, destination.LocationId, StringComparison.Ordinal))
            {
                throw new TrialMergeException(TrialMergeCodes.DatasetUnavailable, 503);
            }

            return (sourceSnapshot, destinationSnapshot);
        }
        catch (TrialDatasetUnavailableException)
        {
            throw new TrialMergeException(TrialMergeCodes.DatasetUnavailable, 503);
        }
    }

    private static string Fingerprint(params string[] parts)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\0", parts)));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}

/// <summary>Pure source/destination comparison used by preview and rechecked at commit.</summary>
internal static class TrialMergeAnalysis
{
    internal sealed record Result(
        TrialMergePreviewPlan Plan,
        string SourceFingerprint,
        string DestinationFingerprint);

    internal static Result Analyze(
        TrialDatasetSnapshot source,
        TrialDatasetSnapshot destination,
        IReadOnlyList<string> allowedScopes)
    {
        Dictionary<(string Scope, string NaturalKey), TrialDatasetEntryMeta> sourceByKey =
            Index(source.Entries);
        Dictionary<(string Scope, string NaturalKey), TrialDatasetEntryMeta> destinationByKey =
            Index(destination.Entries);
        HashSet<string> scopes = allowedScopes.ToHashSet(StringComparer.Ordinal);
        List<TrialDatasetEntryMeta> inserts = [];
        List<TrialDatasetEntryMeta> alreadyPresent = [];
        List<TrialMergeConflict> conflicts = [];

        foreach (TrialDatasetEntryMeta entry in source.Entries)
        {
            if (!scopes.Contains(entry.Scope))
            {
                conflicts.Add(new TrialMergeConflict(
                    entry.Scope,
                    entry.NaturalKey,
                    TrialMergeConflictKinds.ScopeMismatch,
                    entry.PayloadHash,
                    destinationByKey.TryGetValue((entry.Scope, entry.NaturalKey), out TrialDatasetEntryMeta? existing)
                        ? existing.PayloadHash
                        : null));
            }
            else if (destinationByKey.TryGetValue(
                         (entry.Scope, entry.NaturalKey), out TrialDatasetEntryMeta? destinationEntry))
            {
                if (string.Equals(entry.PayloadHash, destinationEntry.PayloadHash, StringComparison.Ordinal))
                {
                    alreadyPresent.Add(entry);
                }
                else
                {
                    conflicts.Add(new TrialMergeConflict(
                        entry.Scope,
                        entry.NaturalKey,
                        TrialMergeConflictKinds.ContentMismatch,
                        entry.PayloadHash,
                        destinationEntry.PayloadHash));
                }
            }
            else
            {
                inserts.Add(entry);
            }
        }

        SchoolWorkDataset.CheckDependencies(source.Entries, destination.Entries, inserts, conflicts);
        TrialMergePreviewPlan plan = new(inserts, alreadyPresent, conflicts, destination.Entries.Count);
        return new Result(
            plan,
            SnapshotFingerprint(source),
            SnapshotFingerprint(destination));
    }

    private static Dictionary<(string, string), TrialDatasetEntryMeta> Index(
        IReadOnlyList<TrialDatasetEntryMeta> entries)
    {
        Dictionary<(string, string), TrialDatasetEntryMeta> byKey = new();
        foreach (TrialDatasetEntryMeta entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Scope)
                || string.IsNullOrWhiteSpace(entry.NaturalKey)
                || string.IsNullOrWhiteSpace(entry.PayloadHash)
                || !byKey.TryAdd((entry.Scope, entry.NaturalKey), entry))
            {
                throw new TrialDatasetUnavailableException(
                    "Trial dataset contains an invalid or duplicate entry key.");
            }
        }

        return byKey;
    }

    internal static string SnapshotFingerprint(TrialDatasetSnapshot snapshot)
    {
        var entries = snapshot.Entries;
        string text = snapshot.LocationId + "\0" + string.Join(
            ";",
            entries
                .OrderBy(entry => entry.Scope, StringComparer.Ordinal)
                .ThenBy(entry => entry.NaturalKey, StringComparer.Ordinal)
                .Select(entry =>
                    $"{entry.Scope}\0{entry.NaturalKey}\0{entry.PayloadHash}\0{entry.Revision}"));
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
