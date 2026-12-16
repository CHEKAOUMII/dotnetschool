namespace Pencil2.Server.DirectorLicensing;

/// <summary>Archive lifecycle statuses stored in <c>director.archives.status</c> (case-sensitive, contracts section 7).</summary>
internal static class DirectorArchiveStatuses
{
    internal const string Archiving = "Archiving";
    internal const string Sealed = "Sealed";
    internal const string Reserved = "Reserved";
    internal const string Restoring = "Restoring";
    internal const string Restored = "Restored";
    internal const string PurgePending = "PurgePending";
    internal const string PurgeOverdue = "PurgeOverdue";
    internal const string Purging = "Purging";
    internal const string OperationallyDeleted = "OperationallyDeleted";
    internal const string BackupExpiryVerified = "BackupExpiryVerified";
    internal const string Hold = "Hold";
}

/// <summary>Owner-decision actions for the archive endpoints (the JSON <c>action</c> field, case-sensitive).</summary>
internal static class DirectorArchiveActions
{
    internal const string Hold = "hold";
    internal const string Release = "release";
    internal const string Claim = "claim";
    internal const string PurgePlan = "purge-plan";
}

/// <summary>Stable machine-readable outcome codes returned by the lifecycle service (never echoed user secrets).</summary>
internal static class DirectorArchiveReasonCodes
{
    internal const string Applied = "Applied";
    internal const string ArchiveNotFound = "ArchiveNotFound";
    internal const string RevisionConflict = "RevisionConflict";
    internal const string InvalidStatusTransition = "InvalidStatusTransition";
    internal const string AlreadyHeld = "AlreadyHeld";
    internal const string ProofAtOrAfterDeadline = "ProofAtOrAfterDeadline";
    internal const string AssignmentNotVerifiedAtProof = "AssignmentNotVerifiedAtProof";
    internal const string LicenseNotPaidActiveAtProof = "LicenseNotPaidActiveAtProof";
    internal const string LicenseRevisionMismatch = "LicenseRevisionMismatch";
    internal const string ManifestOrGenerationMismatch = "ManifestOrGenerationMismatch";
    internal const string EntitlementConflictAtRestore = "EntitlementConflictAtRestore";
    internal const string ExternalProofMissingOrRejected = "ExternalProofMissingOrRejected";
    internal const string PurgeExecutionDisabled = "PurgeExecutionDisabled";
    internal const string IntegrityCheckFailed = "IntegrityCheckFailed";
    internal const string UnsettledPayment = "UnsettledPayment";
    internal const string PartialPurgeFailure = "PartialPurgeFailure";
    internal const string OwnerProofRejected = "OwnerProofRejected";
    internal const string InvalidPayload = "InvalidPayload";
    internal const string PendingPreDeadlineRequest = "PendingPreDeadlineRequest";
    internal const string PreDeadlineRightRequiresReview = "PreDeadlineRightRequiresReview";
    internal const string PurgeDeadlineNotReached = "PurgeDeadlineNotReached";
}

/// <summary>Options for unit 15. Purge execution is disabled unless explicitly switched on; this unit registers no executor either way.</summary>
internal sealed record DirectorArchiveOptions(bool PurgeExecutionEnabled = false);

/// <summary>One archive row as stored by unit 14 (<c>director.archives</c>, Archiving at hand-off).</summary>
internal sealed record DirectorArchiveSnapshot(
    Guid Id,
    Guid TenantId,
    long Generation,
    DateTimeOffset CutoffUtc,
    DateTimeOffset PurgeAtUtc,
    string Status,
    long Revision,
    Guid? ClaimId,
    string? ManifestRef);

/// <summary>Assignment + licence facts read server-side for claim/restore eligibility. Caller-supplied claim data is never trusted on its own.</summary>
internal sealed record DirectorArchiveEligibilitySnapshot(
    Guid AssignmentId,
    Guid DirectorId,
    Guid TenantId,
    string AssignmentStatus,
    DateTimeOffset? AssignmentStartsAtUtc,
    DateTimeOffset? AssignmentEndsAtUtc,
    string? LicenseKind,
    DateTimeOffset? LicenseStartsAtUtc,
    DateTimeOffset? LicenseEndsAtUtc,
    long? LicenseRevision);

/// <summary>Business inputs of a claim, carried inside the owner-decision payload string.</summary>
internal sealed record DirectorArchiveClaimInput(
    Guid DirectorId,
    Guid AssignmentId,
    long LicenseRevision,
    DateTimeOffset AssignmentProvenAtUtc,
    DateTimeOffset LicenseProvenAtUtc);

/// <summary>Outcome of one lifecycle transition attempt. <see cref="ReasonCode"/> is a stable code, never a secret.</summary>
internal sealed record DirectorArchiveTransitionResult(
    bool Applied,
    string ReasonCode,
    string? Status,
    long? Revision,
    Guid? ClaimId = null);

/// <summary>Counts produced by one due-sweep pass.</summary>
internal sealed record DirectorArchiveSweepResult(
    int BecamePurgePending,
    int BecamePurgeOverdue,
    int BecameReserved = 0,
    int BecameHold = 0);

/// <summary>Outcome of verifying and building an archive's integrity manifest before sealing.</summary>
internal sealed record DirectorArchiveSealVerificationResult(
    bool IsReady,
    bool IntegrityVerified,
    string? ManifestRef,
    string? FailureReasonCode = null);

/// <summary>Counts produced by one sealing pass over <c>Archiving</c> rows.</summary>
internal sealed record DirectorArchiveSealPassResult(
    int SealedCount,
    int HeldCount,
    int DeferredCount,
    IReadOnlyList<Guid> SealedTenantIds);

/// <summary>Trusted archive-sealing integrity verifier (outside HTTP). Reports transient unavailability separately from explicit integrity failure.</summary>
internal interface IDirectorArchiveSealVerifier
{
    Task<DirectorArchiveSealVerificationResult> VerifyAndBuildManifestAsync(
        DirectorArchiveSnapshot archive,
        CancellationToken ct);
}

/// <summary>Result of one external purge-executor item attempt (the physical deletion belongs to the executor, outside this unit).</summary>
internal sealed record DirectorArchivePurgeItemOutcome(bool Deleted, string? Error = null);

/// <summary>One logical, generation-scoped purge plan item.</summary>
internal sealed record DirectorArchivePurgeItem(string Kind, string ItemRef, string Status);

/// <summary>External proofs owned by other units (revocation ledger / purge decision / backup expiry). This unit stores only references and fails closed when no verifier is composed.</summary>
internal interface IDirectorArchiveExternalProof
{
    Task<bool> VerifyRevocationCheckpointAsync(Guid tenantId, long generation, string checkpointRef, CancellationToken ct);

    Task<bool> VerifyPurgeDecisionAsync(Guid archiveId, Guid tenantId, long generation, string proofRef, CancellationToken ct);

    Task<bool> VerifyBackupExpiryAsync(Guid archiveId, Guid tenantId, long generation, string proofRef, CancellationToken ct);

    Task<bool> VerifyDeletionAsync(Guid archiveId, Guid tenantId, long generation, long accessGeneration,
        string proofRef, CancellationToken ct) => Task.FromResult(false);
}

/// <summary>Physical purge executor port. Deliberately NOT registered by this unit: production purge execution stays disabled until a separate lifecycle worker is composed by the parent.</summary>
internal interface IDirectorArchivePurgeExecutor
{
    Task<DirectorArchivePurgeItemOutcome> ExecuteItemAsync(DirectorArchivePurgeItem item, CancellationToken ct);
}

/// <summary>POST owner-decision envelope. JSON: revision, challengeId, proof, action, payload (payload is the exact JSON string of all business inputs).</summary>
internal sealed record DirectorArchiveOwnerDecisionRequest(
    long Revision,
    Guid ChallengeId,
    string? Proof,
    string? Action,
    string? Payload);

/// <summary>Stable error body for archive endpoints. Contains codes only, never secrets or school content.</summary>
internal sealed record DirectorArchiveErrorResponse(string Code, string Message);

/// <summary>Open hold as exposed to the owner.</summary>
internal sealed record DirectorArchiveHoldResponse(
    string Reason,
    string PreviousStatus,
    DateTimeOffset ReviewDueAtUtc,
    bool ReviewOverdue,
    DateTimeOffset CreatedAtUtc);

/// <summary>Active claim as exposed to the owner.</summary>
internal sealed record DirectorArchiveClaimResponse(
    Guid ClaimId,
    Guid DirectorId,
    DateTimeOffset AssignmentProvenAtUtc,
    DateTimeOffset LicenseProvenAtUtc,
    DateTimeOffset ReservedAtUtc,
    string Status);

/// <summary>Archive detail returned by GET and by decision endpoints. <see cref="Status"/> is stored; <see cref="EffectiveStatus"/> adds the computed overdue display (contracts section 8).</summary>
internal sealed record DirectorArchiveResponse(
    Guid Id,
    Guid TenantId,
    long Generation,
    DateTimeOffset CutoffUtc,
    DateTimeOffset PurgeAtUtc,
    string Status,
    string EffectiveStatus,
    long Revision,
    Guid? ClaimId,
    string? ManifestRef,
    DirectorArchiveHoldResponse? OpenHold,
    DirectorArchiveClaimResponse? ActiveClaim);

/// <summary>Decision receipt shared by hold/release/claim.</summary>
internal sealed record DirectorArchiveDecisionResponse(
    Guid ArchiveId,
    string Action,
    string Status,
    string EffectiveStatus,
    long Revision,
    string ReasonCode,
    Guid? ClaimId = null);

/// <summary>One purge plan item as exposed in a dry-run plan.</summary>
internal sealed record DirectorArchivePurgeItemResponse(string Kind, string ItemRef, string Status);

/// <summary>
/// Dry-run purge plan. Via HTTP this is always a simulation: <see cref="DryRun"/> is true and
/// <see cref="Executable"/> is false regardless of blockers; no item is deleted and the archive
/// status is not changed by building a plan.
/// </summary>
internal sealed record DirectorArchivePurgePlanResponse(
    Guid ArchiveId,
    Guid TenantId,
    long Generation,
    string PlanId,
    bool DryRun,
    bool Executable,
    IReadOnlyList<string> Blockers,
    IReadOnlyList<DirectorArchivePurgeItemResponse> Items,
    string ManifestRef,
    string Status,
    string EffectiveStatus);
