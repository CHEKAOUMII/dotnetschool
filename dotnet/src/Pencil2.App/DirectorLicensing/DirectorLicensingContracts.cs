using System.Text.Json.Serialization;

namespace Pencil2.App.DirectorLicensing;

public sealed record DirectorAssignmentItem(Guid Id, string Status, string SchoolCode, string SchoolName);
public sealed record DirectorAssignmentList
{
    public IReadOnlyList<DirectorAssignmentItem> Items { get; init; } = [];
}

/// <summary>Canonical wire kinds for <c>POST /api/v1/director/school-requests</c>.</summary>
public static class DirectorSchoolRequestKinds
{
    public const string NewSchool = "NewSchool";
    public const string JoinExisting = "JoinExisting";
    public const string Transfer = "Transfer";
}

/// <summary>
/// Wire kinds for <c>POST /api/v1/director/subscription-requests</c>
/// (<c>شراء</c> / <c>تجديد</c>): the canonical stored values of the stage-09
/// server slice, which also normalizes a few client spellings server-side.
/// </summary>
public static class DirectorSubscriptionRequestKinds
{
    public const string Purchase = "Purchase";
    public const string Renewal = "Renewal";
}

/// <summary><c>POST /api/v1/director/accounts</c> body: <c>{fullName, contact, password}</c>.</summary>
public sealed record DirectorAccountRegisterRequest(
    [property: JsonPropertyName("fullName")] string FullName,
    [property: JsonPropertyName("contact")] string Contact,
    [property: JsonPropertyName("password")] string Password);

/// <summary><c>POST /api/v1/director/verify</c> body: <c>{contact, code}</c>.</summary>
public sealed record DirectorVerifyRequest(
    [property: JsonPropertyName("contact")] string Contact,
    [property: JsonPropertyName("code")] string Code);

/// <summary>The key is scoped to the authorized server and the personal account.</summary>
public sealed record DirectorLoginRequest(
    [property: JsonPropertyName("contact")] string Contact,
    [property: JsonPropertyName("password")] string Password,
    string? DeviceKey = null, string? DisplayName = null)
{
    public override string ToString() => nameof(DirectorLoginRequest);
}

/// <summary>
/// <c>POST /api/v1/director/login</c> result. The server returns <c>token</c>
/// (plus a <c>sessionToken</c> alias with the same value); both spellings are
/// accepted so the desktop does not depend on which one a given build emits.
/// </summary>
public sealed record DirectorLoginResponse
{
    public string? DeviceKey { get; init; }
    public Guid? DeviceId { get; init; }
    public override string ToString() => nameof(DirectorLoginResponse);

    [JsonPropertyName("token")]
    public string? Token { get; init; }

    [JsonPropertyName("sessionToken")]
    public string? SessionToken { get; init; }

    [JsonPropertyName("directorId")]
    public Guid? DirectorId { get; init; }

    [JsonPropertyName("expiresAtUtc")]
    public DateTimeOffset? ExpiresAtUtc { get; init; }

    [JsonPropertyName("verified")]
    public bool? Verified { get; init; }

    [JsonPropertyName("status")]
    public string? Status { get; init; }

    /// <summary>The bearer token to send as <c>Authorization: Bearer …</c>, whichever spelling arrived.</summary>
    [JsonIgnore]
    public string? EffectiveToken =>
        !string.IsNullOrWhiteSpace(Token) ? Token
        : !string.IsNullOrWhiteSpace(SessionToken) ? SessionToken
        : null;
}

/// <summary><c>GET /api/v1/capabilities</c> result: <c>{directorLicensing: true}</c> when supported.</summary>
public sealed record DirectorCapabilitiesResponse
{
    [JsonPropertyName("directorLicensing")]
    public bool DirectorLicensing { get; init; }

    public bool TrialSchoolSessions { get; init; }
}

/// <summary>
/// Tolerant shape for account/verify acknowledgements: any subset of these
/// fields may be present (or the body may be empty), so every member is
/// optional and unknown server fields are ignored.
/// </summary>
public sealed record DirectorAccountAcknowledgement
{
    [JsonPropertyName("id")]
    public Guid? Id { get; init; }

    [JsonPropertyName("status")]
    public string? Status { get; init; }

    [JsonPropertyName("verified")]
    public bool? Verified { get; init; }
}

/// <summary>
/// <c>POST /api/v1/director/school-requests</c> body:
/// <c>{kind, schoolCode, schoolName, academy, directorate, commune, cycles}</c>.
/// Reviewed identity fields only — never a file path or file content.
/// </summary>
public sealed record DirectorSchoolRequestCreateRequest(
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("schoolCode")] string SchoolCode,
    [property: JsonPropertyName("schoolName")] string SchoolName,
    [property: JsonPropertyName("academy")] string Academy,
    [property: JsonPropertyName("directorate")] string Directorate,
    [property: JsonPropertyName("commune")] string Commune,
    [property: JsonPropertyName("cycles")] IReadOnlyList<string> Cycles);

/// <summary>School-request creation result (<c>{id, status, revision}</c> on the server).</summary>
public sealed record DirectorSchoolRequestCreatedResponse
{
    [JsonPropertyName("id")]
    public Guid? Id { get; init; }

    [JsonPropertyName("status")]
    public string? Status { get; init; }

    [JsonPropertyName("revision")]
    public long? Revision { get; init; }
}

/// <summary><c>POST /api/v1/director/subscription-requests</c> body: <c>{kind}</c>.</summary>
public sealed record DirectorSubscriptionRequestCreateRequest(
    [property: JsonPropertyName("kind")] string Kind);

/// <summary>Subscription-request creation result; fields are tolerant like the school response.</summary>
public sealed record DirectorSubscriptionRequestCreatedResponse
{
    [JsonPropertyName("id")]
    public Guid? Id { get; init; }

    [JsonPropertyName("kind")]
    public string? Kind { get; init; }

    [JsonPropertyName("status")]
    public string? Status { get; init; }
}

/// <summary>One row of the director's own subscription-request list.</summary>
public sealed record DirectorSubscriptionRequestItem
{
    [JsonPropertyName("id")]
    public Guid? Id { get; init; }

    [JsonPropertyName("kind")]
    public string? Kind { get; init; }

    [JsonPropertyName("status")]
    public string? Status { get; init; }

    [JsonPropertyName("message")]
    public string? Message { get; init; }

    [JsonPropertyName("createdAtUtc")]
    public DateTimeOffset? CreatedAtUtc { get; init; }

    /// <summary>Server spelling (<c>createdAt</c>) used by the stage-09 director response.</summary>
    [JsonPropertyName("createdAt")]
    public DateTimeOffset? CreatedAt { get; init; }

    [JsonPropertyName("revision")]
    public long? Revision { get; init; }

    [JsonPropertyName("licenseEndsAt")]
    public DateTimeOffset? LicenseEndsAt { get; init; }
}

/// <summary><c>GET /api/v1/director/subscription-requests</c> envelope: <c>{items}</c>.</summary>
public sealed record DirectorSubscriptionListResponse
{
    [JsonPropertyName("items")]
    public IReadOnlyList<DirectorSubscriptionRequestItem> Items { get; init; } = [];
}

/// <summary>
/// <c>POST /api/v1/director/invitations/redeem</c> body: <c>{code}</c>. The code is a
/// one-time secret bound server-side to the expected director; it is sent once, never
/// persisted, logged, or echoed back by the server.
/// </summary>
public sealed record DirectorInvitationRedeemRequest(
    [property: JsonPropertyName("code")] string Code);

/// <summary><c>POST /api/v1/director/invitations/redeem</c> result: <c>{assignmentId}</c>. Re-presenting the same code as the same director replays the same assignment.</summary>
public sealed record DirectorInvitationRedeemResponse
{
    [JsonPropertyName("assignmentId")]
    public Guid? AssignmentId { get; init; }
}

/// <summary>
/// <c>GET /api/v1/director/school-requests/{id}</c> result (director-visible detail,
/// own requests only). Tolerant like the other director responses: fields the server
/// omits stay null and the caller fails closed instead of assuming a status.
/// </summary>
public sealed record DirectorSchoolRequestDetailResponse
{
    [JsonPropertyName("id")]
    public Guid? Id { get; init; }

    [JsonPropertyName("directorId")]
    public Guid? DirectorId { get; init; }

    [JsonPropertyName("tenantId")]
    public Guid? TenantId { get; init; }

    [JsonPropertyName("kind")]
    public string? Kind { get; init; }

    [JsonPropertyName("schoolCode")]
    public string? SchoolCode { get; init; }

    [JsonPropertyName("schoolName")]
    public string? SchoolName { get; init; }

    [JsonPropertyName("academy")]
    public string? Academy { get; init; }

    [JsonPropertyName("directorate")]
    public string? Directorate { get; init; }

    [JsonPropertyName("commune")]
    public string? Commune { get; init; }

    [JsonPropertyName("cycles")]
    public IReadOnlyList<string> Cycles { get; init; } = [];

    [JsonPropertyName("status")]
    public string? Status { get; init; }

    [JsonPropertyName("revision")]
    public long? Revision { get; init; }

    [JsonPropertyName("message")]
    public string? Message { get; init; }

    [JsonPropertyName("createdAt")]
    public DateTimeOffset? CreatedAt { get; init; }
}

/// <summary>
/// <c>POST /api/v1/director/assignments/{id}/open</c> result: the opaque school-session
/// token (also aliased as <c>sessionToken</c>) plus the server-proven steering facts.
/// The token is a school session, never a director bearer: it may only be presented to
/// the returned tenant, together with the returned <c>schoolCode</c>, and it stays in
/// memory only (handed to the normal pilot session setup, never persisted by this layer).
/// </summary>
public sealed record DirectorAssignmentOpenResponse
{
    [JsonPropertyName("token")]
    public string? Token { get; init; }

    [JsonPropertyName("sessionToken")]
    public string? SessionToken { get; init; }

    [JsonPropertyName("expiresAtUtc")]
    public DateTimeOffset? ExpiresAtUtc { get; init; }

    [JsonPropertyName("tenantId")]
    public Guid? TenantId { get; init; }

    [JsonPropertyName("schoolCode")]
    public string? SchoolCode { get; init; }

    [JsonPropertyName("assignmentId")]
    public Guid? AssignmentId { get; init; }

    [JsonPropertyName("assignmentVersion")]
    public long? AssignmentVersion { get; init; }

    [JsonPropertyName("accessGeneration")]
    public long? AccessGeneration { get; init; }

    [JsonPropertyName("localUserId")]
    public long? LocalUserId { get; init; }

    [JsonPropertyName("configVersion")]
    public long? ConfigVersion { get; init; }

    /// <summary>The school-session token to present to the pilot endpoints, whichever spelling arrived.</summary>
    [JsonIgnore]
    public string? EffectiveToken =>
        !string.IsNullOrWhiteSpace(Token) ? Token
        : !string.IsNullOrWhiteSpace(SessionToken) ? SessionToken
        : null;
}

/// <summary>
/// <c>POST /api/v1/director/transfers</c> body: <c>{assignmentId, targetTenantId, reason}</c>.
/// The source assignment is required (the server rejects an empty one); the destination
/// tenant and reason are optional — an empty destination is sent as null, never as an
/// empty Guid, and no cutoff instant is ever chosen by the client.
/// </summary>
public sealed record DirectorTransferCreateRequest(
    [property: JsonPropertyName("assignmentId")] Guid? AssignmentId,
    [property: JsonPropertyName("targetTenantId")] Guid? TargetTenantId,
    [property: JsonPropertyName("reason")] string? Reason);

/// <summary><c>POST /api/v1/director/transfers</c> result: <c>{id, status, revision}</c>.</summary>
public sealed record DirectorTransferCreatedResponse
{
    [JsonPropertyName("id")]
    public Guid? Id { get; init; }

    [JsonPropertyName("status")]
    public string? Status { get; init; }

    [JsonPropertyName("revision")]
    public long? Revision { get; init; }
}

/// <summary><c>GET /api/v1/director/transfers/{id}</c> result (own operations only; <c>effectiveStatus</c> applies the time-driven cutoff).</summary>
public sealed record DirectorTransferDetailResponse
{
    [JsonPropertyName("id")]
    public Guid? Id { get; init; }

    [JsonPropertyName("directorId")]
    public Guid? DirectorId { get; init; }

    [JsonPropertyName("sourceAssignmentId")]
    public Guid? SourceAssignmentId { get; init; }

    [JsonPropertyName("sourceTenantId")]
    public Guid? SourceTenantId { get; init; }

    [JsonPropertyName("targetTenantId")]
    public Guid? TargetTenantId { get; init; }

    [JsonPropertyName("targetAssignmentId")]
    public Guid? TargetAssignmentId { get; init; }

    [JsonPropertyName("status")]
    public string? Status { get; init; }

    [JsonPropertyName("effectiveStatus")]
    public string? EffectiveStatus { get; init; }

    [JsonPropertyName("revision")]
    public long? Revision { get; init; }

    [JsonPropertyName("cutoffUtc")]
    public DateTimeOffset? CutoffUtc { get; init; }

    [JsonPropertyName("purgeAtUtc")]
    public DateTimeOffset? PurgeAtUtc { get; init; }

    [JsonPropertyName("archiveId")]
    public Guid? ArchiveId { get; init; }

    [JsonPropertyName("archiveGeneration")]
    public long? ArchiveGeneration { get; init; }

    [JsonPropertyName("reason")]
    public string? Reason { get; init; }

    [JsonPropertyName("createdAt")]
    public DateTimeOffset? CreatedAt { get; init; }

    [JsonPropertyName("updatedAt")]
    public DateTimeOffset? UpdatedAt { get; init; }
}

/// <summary>
/// <c>POST /api/v1/director/trial-workspaces/{id}/open</c> result. The current server
/// returns workspace state only — no school-session token and no school code — so a
/// successful open proves the trial window but cannot by itself enter the WPF shell.
/// A 409 body carries the same fields plus a <c>code</c> (<c>TRIAL_EXPIRED</c> /
/// <c>TRIAL_NOT_OPENABLE</c>), surfaced to the caller as an API exception code.
/// </summary>
public sealed record DirectorTrialWorkspaceOpenResponse
{
    public DirectorAssignmentOpenResponse? Session { get; init; }

    [JsonPropertyName("code")]
    public string? Code { get; init; }

    [JsonPropertyName("workspaceId")]
    public Guid? WorkspaceId { get; init; }

    [JsonPropertyName("tenantId")]
    public Guid? TenantId { get; init; }

    [JsonPropertyName("status")]
    public string? Status { get; init; }

    [JsonPropertyName("startsAt")]
    public DateTimeOffset? StartsAt { get; init; }

    [JsonPropertyName("endsAt")]
    public DateTimeOffset? EndsAt { get; init; }

    [JsonPropertyName("revision")]
    public long? Revision { get; init; }

    [JsonPropertyName("generation")]
    public long? Generation { get; init; }
}

/// <summary><c>POST /api/v1/director/trial-reviews</c> body: <c>{tenantId, reason}</c>. Tenant is required only when the director has no trial row yet.</summary>
public sealed record DirectorTrialReviewCreateRequest(
    [property: JsonPropertyName("tenantId")] Guid? TenantId,
    [property: JsonPropertyName("reason")] string? Reason);

/// <summary>Director-visible trial review (create result and <c>GET /api/v1/director/trial-reviews/{id}</c>).</summary>
public sealed record DirectorTrialReviewResponse
{
    [JsonPropertyName("reviewId")]
    public Guid? ReviewId { get; init; }

    [JsonPropertyName("id")]
    public Guid? Id { get; init; }

    [JsonPropertyName("directorId")]
    public Guid? DirectorId { get; init; }

    [JsonPropertyName("tenantId")]
    public Guid? TenantId { get; init; }

    [JsonPropertyName("status")]
    public string? Status { get; init; }

    [JsonPropertyName("reason")]
    public string? Reason { get; init; }

    [JsonPropertyName("ownerMessage")]
    public string? OwnerMessage { get; init; }

    [JsonPropertyName("revision")]
    public long? Revision { get; init; }

    [JsonPropertyName("createdAt")]
    public DateTimeOffset? CreatedAt { get; init; }

    [JsonPropertyName("decidedAt")]
    public DateTimeOffset? DecidedAt { get; init; }

    /// <summary>The review id under whichever spelling the server emitted.</summary>
    [JsonIgnore]
    public Guid EffectiveId => ReviewId ?? Id ?? Guid.Empty;
}

/// <summary>
/// <c>GET /api/v1/director/trial-workspace</c> result (director bearer): the caller's own
/// trial workspace when one exists. A director with no trial workspace gets 404, which the
/// desktop surfaces as "no trial work to migrate" — never as a fabricated workspace.
/// </summary>
public sealed record DirectorTrialWorkspaceDiscoveryResponse
{
    [JsonPropertyName("workspaceId")]
    public Guid? WorkspaceId { get; init; }

    [JsonPropertyName("tenantId")]
    public Guid? TenantId { get; init; }

    [JsonPropertyName("status")]
    public string? Status { get; init; }

    [JsonPropertyName("revision")]
    public long? Revision { get; init; }
}

/// <summary>
/// Canonical trial-merge values mirroring the stage-12B server slice
/// (<c>TrialMergeModels</c>): destination kinds, conflict kinds, statuses and the single
/// v1 resolution choice. V1 never overwrites an existing destination record: a reviewed
/// conflict can only be kept on the destination side (<see cref="Skip"/>).
/// </summary>
public static class DirectorTrialMergeKinds
{
    public const string RestoredArchive = "RestoredArchive";
    public const string NewGeneration = "NewGeneration";
    public const string ContentMismatch = "ContentMismatch";
    public const string ScopeMismatch = "ScopeMismatch";
    public const string Succeeded = "Succeeded";
    public const string TrialActive = "TrialActive";
    public const string TrialExpired = "TrialExpired";
    public const string ConversionPending = "ConversionPending";
    public const string Converted = "Converted";
}

/// <summary>The only v1 trial-merge resolution: keep the existing destination record untouched.</summary>
public static class DirectorTrialMergeResolutionChoices
{
    public const string Skip = "Skip";
}

/// <summary><c>POST /api/v1/director/trial-workspaces/{id}/merge-preview</c> body: <c>{destinationTenantId}</c> (null lets the server bind the approved destination).</summary>
public sealed record DirectorTrialMergePreviewRequest(
    [property: JsonPropertyName("destinationTenantId")] Guid? DestinationTenantId);

/// <summary>One source/destination disagreement returned inside a trial-merge preview. Hashes only — payloads never travel.</summary>
public sealed record DirectorTrialMergeConflict
{
    [JsonPropertyName("scope")]
    public string? Scope { get; init; }

    [JsonPropertyName("naturalKey")]
    public string? NaturalKey { get; init; }

    [JsonPropertyName("kind")]
    public string? Kind { get; init; }

    [JsonPropertyName("sourcePayloadHash")]
    public string? SourcePayloadHash { get; init; }

    [JsonPropertyName("destinationPayloadHash")]
    public string? DestinationPayloadHash { get; init; }
}

/// <summary>
/// <c>POST /api/v1/director/trial-workspaces/{id}/merge-preview</c> result. The counts are
/// exact server statements: source entries split into insertable + already-present +
/// conflicts, and the destination count is reported separately. Nothing is copied yet.
/// </summary>
public sealed record DirectorTrialMergePreviewResponse
{
    [JsonPropertyName("resumeOperationId")]
    public Guid? ResumeOperationId { get; init; }

    [JsonPropertyName("previewId")]
    public Guid? PreviewId { get; init; }

    [JsonPropertyName("workspaceId")]
    public Guid? WorkspaceId { get; init; }

    [JsonPropertyName("tenantId")]
    public Guid? TenantId { get; init; }

    [JsonPropertyName("destinationKind")]
    public string? DestinationKind { get; init; }

    [JsonPropertyName("trialRevision")]
    public long? TrialRevision { get; init; }

    [JsonPropertyName("assignmentVersion")]
    public long? AssignmentVersion { get; init; }

    [JsonPropertyName("destinationVersion")]
    public long? DestinationVersion { get; init; }

    [JsonPropertyName("expiresAt")]
    public DateTimeOffset? ExpiresAt { get; init; }

    [JsonPropertyName("sourceEntryCount")]
    public int? SourceEntryCount { get; init; }

    [JsonPropertyName("destinationEntryCount")]
    public int? DestinationEntryCount { get; init; }

    [JsonPropertyName("insertableCount")]
    public int? InsertableCount { get; init; }

    [JsonPropertyName("alreadyPresentCount")]
    public int? AlreadyPresentCount { get; init; }

    [JsonPropertyName("conflictCount")]
    public int? ConflictCount { get; init; }

    [JsonPropertyName("conflicts")]
    public IReadOnlyList<DirectorTrialMergeConflict> Conflicts { get; init; } = [];

    [JsonPropertyName("fingerprint")]
    public string? Fingerprint { get; init; }
}

/// <summary>One reviewed conflict resolution: <c>{scope, naturalKey, choice}</c>. The choice is always <see cref="DirectorTrialMergeResolutionChoices.Skip"/> in v1.</summary>
public sealed record DirectorTrialMergeResolutionRequest(
    [property: JsonPropertyName("scope")] string Scope,
    [property: JsonPropertyName("naturalKey")] string NaturalKey,
    [property: JsonPropertyName("choice")] string Choice);

/// <summary><c>POST /api/v1/director/trial-workspaces/{id}/merge-commit</c> body: <c>{previewId, operationId, resolutions}</c>.</summary>
public sealed record DirectorTrialMergeCommitRequest(
    [property: JsonPropertyName("previewId")] Guid PreviewId,
    [property: JsonPropertyName("operationId")] Guid OperationId,
    [property: JsonPropertyName("resolutions")] IReadOnlyList<DirectorTrialMergeResolutionRequest> Resolutions);

/// <summary><c>POST /api/v1/director/trial-workspaces/{id}/merge-commit</c> result: exact inserted/skipped counts for the committed operation.</summary>
public sealed record DirectorTrialMergeCommitResponse
{
    [JsonPropertyName("operationId")]
    public Guid? OperationId { get; init; }

    [JsonPropertyName("previewId")]
    public Guid? PreviewId { get; init; }

    [JsonPropertyName("status")]
    public string? Status { get; init; }

    [JsonPropertyName("insertedCount")]
    public int? InsertedCount { get; init; }

    [JsonPropertyName("skippedExistingCount")]
    public int? SkippedExistingCount { get; init; }

    [JsonPropertyName("skippedConflictCount")]
    public int? SkippedConflictCount { get; init; }

    [JsonPropertyName("destinationVersionAfter")]
    public long? DestinationVersionAfter { get; init; }

    [JsonPropertyName("completedAt")]
    public DateTimeOffset? CompletedAt { get; init; }
}
