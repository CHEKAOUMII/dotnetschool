using Npgsql;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>Stable machine-readable failure codes returned to the director client.</summary>
internal static class TrialMergeCodes
{
    internal const string TrialNotFound = "trial_not_found";
    internal const string TrialNotMergeable = "trial_not_mergeable";
    internal const string DestinationNotApproved = "destination_not_approved";
    internal const string DestinationVersionMismatch = "destination_version_mismatch";
    internal const string AssignmentNotValid = "assignment_not_valid";
    internal const string LicenseNotValid = "license_not_valid";
    internal const string ArchiveNotRestored = "archive_not_restored";
    internal const string BasisChanged = "basis_changed";
    internal const string PreviewNotFound = "preview_not_found";
    internal const string PreviewStale = "preview_stale";
    internal const string PreviewExpired = "preview_expired";
    internal const string PreviewConsumed = "preview_consumed";
    internal const string OperationNotFound = "operation_not_found";
    internal const string OperationPayloadConflict = "operation_payload_conflict";
    internal const string UnresolvedConflicts = "unresolved_conflicts";
    internal const string InvalidResolution = "invalid_resolution";
    internal const string InvalidRequest = "invalid_request";
    internal const string DestinationMismatch = "destination_mismatch";
    internal const string DatasetUnavailable = "dataset_unavailable";
    internal const string DatasetChanged = "dataset_changed";
    internal const string DatasetExecutionFailed = "dataset_execution_failed";
}

/// <summary>Trial lifecycle values owned by units 08/12A; 12B only reads and converts them.</summary>
internal static class TrialMergeTrialStatuses
{
    internal const string TrialActive = "TrialActive";
    internal const string TrialExpired = "TrialExpired";
    internal const string ConversionPending = "ConversionPending";
    internal const string Converted = "Converted";
}

internal static class TrialMergeAssignmentStatuses
{
    internal const string Active = "Active";
}

internal static class TrialMergeLicenseKinds
{
    internal const string Paid = "Paid";
    internal const string Grant = "Grant";
    internal const string Trial = "Trial";
}

internal static class TrialMergeDestinationKinds
{
    internal const string RestoredArchive = "RestoredArchive";
    internal const string NewGeneration = "NewGeneration";
}

internal static class TrialMergeApprovalStatuses
{
    internal const string Approved = "Approved";
    internal const string Revoked = "Revoked";
    internal const string Consumed = "Consumed";
}

internal static class TrialMergeArchiveStatuses
{
    internal const string Restored = "Restored";
}

internal static class TrialMergePreviewStatuses
{
    internal const string Preview = "Preview";
    internal const string Reserved = "Reserved";
    internal const string Committed = "Committed";
    internal const string Superseded = "Superseded";
    internal const string Expired = "Expired";
}

internal static class TrialMergeOperationStatuses
{
    internal const string Prepared = "Prepared";
    internal const string Succeeded = "Succeeded";
    internal const string Failed = "Failed";
}

internal enum TrialMergeOperationMarkerState
{
    Absent = 0,
    Applied = 1,
    Conflict = 2,
}

internal static class TrialMergeConflictKinds
{
    internal const string ContentMismatch = "ContentMismatch";
    internal const string ScopeMismatch = "ScopeMismatch";
}

internal static class TrialMergeResolutionChoices
{
    // v1 never overwrites an existing destination record (spec section 5):
    // a reviewed conflict can only be kept on the destination side.
    internal const string Skip = "Skip";
}

/// <summary>A merge failure with its stable code and HTTP status; messages never carry data.</summary>
internal sealed class TrialMergeException(string code, int httpStatus)
    : Exception($"Trial merge failed: {code}")
{
    internal string Code { get; } = code;

    internal int HttpStatus { get; } = httpStatus;
}

/// <summary>The trusted trial/destination dataset could not be read; callers fail closed.</summary>
internal sealed class TrialDatasetUnavailableException(string message, Exception? innerException = null)
    : Exception(message, innerException);

internal sealed record TrialMergeErrorResponse(string Code);

internal sealed record TrialMergePreviewRequest(Guid? DestinationTenantId = null);

internal sealed record TrialMergeResolutionRequest(string Scope, string NaturalKey, string Choice);

internal sealed record TrialMergeCommitRequest(
    Guid PreviewId,
    Guid OperationId,
    IReadOnlyList<TrialMergeResolutionRequest>? Resolutions = null);

internal sealed record TrialMergeConflict(
    string Scope,
    string NaturalKey,
    string Kind,
    string? SourcePayloadHash,
    string? DestinationPayloadHash);

internal sealed record TrialMergePreviewResponse(
    Guid PreviewId,
    Guid WorkspaceId,
    Guid TenantId,
    string DestinationKind,
    long TrialRevision,
    long AssignmentVersion,
    long DestinationVersion,
    DateTimeOffset ExpiresAt,
    int SourceEntryCount,
    int DestinationEntryCount,
    int InsertableCount,
    int AlreadyPresentCount,
    int ConflictCount,
    IReadOnlyList<TrialMergeConflict> Conflicts,
    string Fingerprint,
    Guid? ResumeOperationId = null);

internal sealed record TrialMergeCommitResponse(
    Guid OperationId,
    Guid PreviewId,
    string Status,
    int InsertedCount,
    int SkippedExistingCount,
    int SkippedConflictCount,
    long DestinationVersionAfter,
    DateTimeOffset? CompletedAt);

internal sealed record TrialRow(
    Guid DirectorId,
    Guid TenantId,
    Guid WorkspaceId,
    string Status,
    DateTimeOffset? StartsAt,
    DateTimeOffset? EndsAt,
    long Revision);

internal sealed record TrialAssignmentRow(
    Guid Id,
    Guid DirectorId,
    Guid TenantId,
    long? LocalUserId,
    string Status,
    long Version,
    DateTimeOffset? StartsAt,
    DateTimeOffset? EndsAt);

internal sealed record TrialLicenseRow(
    Guid DirectorId,
    string Kind,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    long Revision,
    Guid OperationId);

internal sealed record TrialArchiveRow(
    Guid Id,
    Guid TenantId,
    long Generation,
    DateTimeOffset Cutoff,
    DateTimeOffset PurgeAt,
    string Status,
    long Revision,
    Guid? ClaimId,
    string? ManifestRef);

/// <summary>Server-side destination approval recorded by the lifecycle/owner flow, never by the client.</summary>
internal sealed record TrialDestinationApprovalRow(
    Guid Id,
    Guid TenantId,
    Guid AssignmentId,
    Guid? ArchiveId,
    long? ArchiveGeneration,
    long? ArchiveRevision,
    string DestinationKind,
    long DestinationVersion,
    IReadOnlyList<string> AllowedScopes,
    string Status,
    long Revision,
    Guid ApprovedBy,
    Guid ApprovalOperationId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? RevokedAt,
    Guid? ConsumedOperationId);

/// <summary>Registry rows needed to judge one merge; null members mean the row is absent or not scoped.</summary>
internal sealed record TrialMergeBasis(
    TrialRow Trial,
    TrialAssignmentRow? Assignment,
    TrialLicenseRow? License,
    TrialDestinationApprovalRow? Approval,
    TrialArchiveRow? Archive);

internal sealed record TrialMergePreviewRecord(
    Guid Id,
    Guid DirectorId,
    Guid WorkspaceId,
    Guid TenantId,
    Guid AssignmentId,
    long AssignmentVersion,
    Guid ApprovalId,
    long ApprovalRevision,
    long DestinationVersion,
    string DestinationKind,
    long TrialRevision,
    long? ArchiveRevision,
    string SourceFingerprint,
    string DestinationFingerprint,
    string PreviewFingerprint,
    string PlanJson,
    string Status,
    DateTimeOffset ExpiresAt,
    Guid? ConsumedOperationId,
    DateTimeOffset CreatedAt);

internal sealed record TrialMergeOperationRecord(
    Guid OperationId,
    Guid PreviewId,
    Guid DirectorId,
    Guid WorkspaceId,
    Guid TenantId,
    string PayloadHash,
    string PlanFingerprint,
    string PlanJson,
    string Status,
    int? InsertedCount,
    int? SkippedExistingCount,
    int? SkippedConflictCount,
    long? DestinationVersionAfter,
    string? FailureCode,
    long TrialRevisionAfterFreeze,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt);

/// <summary>Hash-only view of one trusted dataset entry; payloads never reach the registry.</summary>
internal sealed record TrialDatasetEntryMeta(
    string Scope,
    string NaturalKey,
    string PayloadHash,
    long Revision)
{
    // Hashes used only during comparison. Persist neither row contents nor join keys.
    [System.Text.Json.Serialization.JsonIgnore]
    internal string[] Keys { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    internal string[] References { get; init; } = [];
}

internal sealed record TrialDatasetSnapshot(
    string LocationId,
    long DatasetVersion,
    IReadOnlyList<TrialDatasetEntryMeta> Entries);

/// <summary>
/// A server-resolved dataset location. The data source comes from trusted
/// deployment configuration through the resolver, never from request JSON.
/// </summary>
internal sealed record TrialDatasetLocation(string LocationId, NpgsqlDataSource? DataSource,
    Guid? SchoolDirector = null);

internal sealed record TrialDatasetInsert(string Scope, string NaturalKey, string ExpectedSourceHash);

internal sealed record TrialMergeExecutionPlan(
    Guid OperationId,
    string PlanFingerprint,
    IReadOnlyList<TrialDatasetInsert> Inserts,
    string? SourceFingerprint = null,
    string? DestinationFingerprint = null,
    Func<CancellationToken, Task<bool>>? CanCommit = null);

internal sealed record TrialMergeExecutionResult(
    bool Applied,
    bool AlreadyApplied,
    int InsertedCount,
    int SkippedExistingCount,
    long DestinationVersionAfter,
    string? FailureCode)
{
    internal static TrialMergeExecutionResult Failed(string failureCode) =>
        new(false, false, 0, 0, 0, failureCode);
}

/// <summary>Outcome of comparing the trial snapshot against the destination snapshot.</summary>
internal sealed record TrialMergePreviewPlan(
    IReadOnlyList<TrialDatasetEntryMeta> Inserts,
    IReadOnlyList<TrialDatasetEntryMeta> AlreadyPresent,
    IReadOnlyList<TrialMergeConflict> Conflicts,
    int DestinationCount = 0);

/// <summary>Execution plan persisted with the operation so a retry resumes the same plan.</summary>
internal sealed record StoredTrialMergeExecution(
    string PlanFingerprint,
    IReadOnlyList<TrialDatasetInsert> Inserts,
    IReadOnlyList<TrialMergeConflict> SkippedConflicts,
    IReadOnlyList<TrialDatasetEntryMeta> AlreadyPresent);

/// <summary>
/// Registry persistence for trial merge. Implementations run on the identity
/// connection only; dataset payloads are never written through this surface.
/// </summary>
internal interface ITrialMergeStore
{
    Task<ITrialMergeUnitOfWork> BeginAsync(bool write, CancellationToken ct);
}

internal interface ITrialMergeUnitOfWork : IAsyncDisposable
{
    Task<Guid?> PendingOperationAsync(Guid directorId, Guid workspaceId, long revision, CancellationToken ct) =>
        Task.FromResult<Guid?>(null);

    Task<TrialMergeBasis?> BasisAsync(
        Guid directorId, Guid workspaceId, bool locking, CancellationToken ct);

    Task<TrialMergePreviewRecord?> PreviewAsync(Guid previewId, bool locking, CancellationToken ct);

    Task<TrialMergeOperationRecord?> OperationAsync(Guid operationId, CancellationToken ct);

    Task<TrialDestinationApprovalRow?> ApprovalAsync(Guid approvalId, CancellationToken ct);

    Task InsertPreviewAsync(TrialMergePreviewRecord preview, CancellationToken ct);

    Task<bool> TryExpirePreviewAsync(Guid previewId, CancellationToken ct);

    Task<bool> TrySupersedePreviewAsync(Guid previewId, CancellationToken ct);

    Task<bool> TryConsumePreviewAsync(
        Guid previewId, Guid operationId, DateTimeOffset now, CancellationToken ct);

    /// <summary>Moves an active/expired trial to ConversionPending; returns the frozen revision.</summary>
    Task<long?> TryFreezeTrialAsync(
        Guid directorId, Guid workspaceId, long expectedRevision, CancellationToken ct);

    Task InsertOperationAsync(TrialMergeOperationRecord operation, CancellationToken ct);

    /// <summary>
    /// Atomically converts the trial, commits the preview, consumes the
    /// approval and succeeds the operation. False means a guard changed.
    /// </summary>
    Task<bool> CompleteOperationAsync(
        Guid operationId,
        int insertedCount,
        int skippedExistingCount,
        int skippedConflictCount,
        long destinationVersionAfter,
        DateTimeOffset now,
        CancellationToken ct);

    Task FailOperationAsync(
        Guid operationId, string failureCode, DateTimeOffset now, CancellationToken ct);

    /// <summary>
    /// Restores previewability after an operation is proven absent from the
    /// destination by superseding the reserved preview, ensuring the operation
    /// is Failed and moving ConversionPending back to TrialActive/TrialExpired.
    /// </summary>
    Task<bool> TryRecoverFailedOperationAsync(
        Guid directorId,
        Guid workspaceId,
        long expectedTrialRevision,
        string targetTrialStatus,
        Guid previewId,
        Guid operationId,
        DateTimeOffset now,
        CancellationToken ct) =>
        Task.FromResult(false);

    /// <summary>Revokes an approved destination approval whose assignment has ended.</summary>
    Task<bool> TryRevokeExpiredApprovalAsync(
        Guid approvalId,
        DateTimeOffset now,
        CancellationToken ct) =>
        Task.FromResult(false);

    Task CommitAsync(CancellationToken ct);
}

/// <summary>
/// Trusted-dataset execution surface. Implementations address the source and
/// destination databases independently and must not write to the source.
/// </summary>
internal interface ITrialDatasetAdapter
{
    Task<TrialDatasetSnapshot> DescribeAsync(TrialDatasetLocation location, CancellationToken ct);

    Task<TrialMergeOperationMarkerState> ProbeOperationAsync(
        TrialDatasetLocation destination,
        Guid operationId,
        string expectedPlanFingerprint,
        CancellationToken ct) =>
        Task.FromResult(TrialMergeOperationMarkerState.Absent);

    Task<TrialMergeExecutionResult> ExecuteAsync(
        TrialDatasetLocation source,
        TrialDatasetLocation destination,
        TrialMergeExecutionPlan plan,
        CancellationToken ct);
}

/// <summary>
/// Resolves server-side dataset locations. Registered by the parent host;
/// when absent the merge endpoints fail closed with 503.
/// </summary>
internal interface ITrialDatasetLocationResolver
{
    Task<TrialDatasetLocation?> ResolveTrialSourceAsync(Guid workspaceId, CancellationToken ct);

    Task<TrialDatasetLocation?> ResolveDestinationAsync(
        Guid tenantId, TrialDestinationApprovalRow approval, CancellationToken ct);
}
