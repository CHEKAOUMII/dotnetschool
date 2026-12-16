using Pencil2.Contracts;

namespace Pencil2.App.DirectorLicensing;

/// <summary>
/// Director-personal-license HTTP surface used by the desktop login window
/// (stage 13). Account endpoints are public; school and subscription calls
/// carry the director bearer token returned by login. Implementations must
/// never log passwords, verification codes, or tokens.
/// </summary>
public interface IDirectorLicensingClient
{
    Task RequestRecoveryAsync(Uri serverUri, string contact, bool manual, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task CompleteRecoveryAsync(Uri serverUri, string contact, string code, string newPassword, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<IReadOnlyList<DirectorPersonalDevice>> ListDevicesAsync(Uri serverUri, string directorToken, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task RevokeDeviceAsync(Uri serverUri, string directorToken, Guid deviceId, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task RequestClosureAsync(Uri serverUri, string directorToken, string password, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task LogoutAsync(Uri serverUri, string directorToken, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<DirectorSchoolRequestCreatedResponse> ResubmitSchoolAsync(Uri serverUri, string directorToken,
        Guid id, long revision, DirectorSchoolRequestCreateRequest request, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<DirectorSubscriptionRequestCreatedResponse> ResubmitSubscriptionAsync(Uri serverUri, string directorToken,
        Guid id, long revision, CancellationToken ct = default) => throw new NotSupportedException();

    /// <summary><c>GET /api/v1/capabilities</c> — true only when the server reports <c>directorLicensing: true</c>.</summary>
    Task<DirectorCapabilitiesResponse> GetCapabilitiesAsync(Uri serverUri, CancellationToken ct = default);

    /// <summary><c>POST /api/v1/director/accounts</c> with <c>{fullName, contact, password}</c>.</summary>
    Task<DirectorAccountAcknowledgement> RegisterAccountAsync(
        Uri serverUri, string fullName, string contact, string password, CancellationToken ct = default);

    /// <summary><c>POST /api/v1/director/verify</c> with <c>{contact, code}</c>.</summary>
    Task<DirectorAccountAcknowledgement> VerifyContactAsync(
        Uri serverUri, string contact, string code, CancellationToken ct = default);

    /// <summary><c>POST /api/v1/director/login</c> with <c>{contact, password}</c>; result carries the bearer token.</summary>
    Task<DirectorLoginResponse> LoginAsync(
        Uri serverUri, string contact, string password, CancellationToken ct = default);

    /// <summary>
    /// <c>POST /api/v1/director/school-requests</c> (bearer). Only reviewed
    /// identity fields are sent — never a local file path or file content.
    /// </summary>
    Task<DirectorSchoolRequestCreatedResponse> CreateSchoolRequestAsync(
        Uri serverUri, string directorToken, DirectorSchoolRequestCreateRequest request, CancellationToken ct = default);

    /// <summary>
    /// <c>POST /api/v1/director/subscription-requests</c> (bearer) with
    /// <c>{kind}</c> and an <c>Idempotency-Key</c> header so a retry after a
    /// lost response replays the same logical request instead of duplicating it.
    /// </summary>
    Task<DirectorSubscriptionRequestCreatedResponse> CreateSubscriptionRequestAsync(
        Uri serverUri, string directorToken, string kind, string idempotencyKey, CancellationToken ct = default);

    /// <summary><c>GET /api/v1/director/subscription-requests</c> (bearer) — the caller's own requests only.</summary>
    Task<DirectorSubscriptionListResponse> ListSubscriptionRequestsAsync(
        Uri serverUri, string directorToken, CancellationToken ct = default);

    // ---- Unit 13: invitation, assignment status/open, transfer, trial ----
    // Default implementations throw <see cref="NotSupportedException"/> so existing
    // test doubles that predate these journeys keep compiling unchanged; the HTTP
    // implementation overrides every one. Callers treat NotSupported as unavailable.

    /// <summary>
    /// <c>POST /api/v1/director/invitations/redeem</c> (director bearer) with
    /// <c>{code}</c>. Consumes the one-time invitation bound to this director and
    /// returns the created assignment id. The code must never be logged.
    /// </summary>
    Task<DirectorInvitationRedeemResponse> RedeemInvitationAsync(
        Uri serverUri, string directorToken, string code, CancellationToken ct = default) =>
        throw new NotSupportedException("Invitation redemption is not available in this client.");

    /// <summary><c>GET /api/v1/director/school-requests/{id}</c> (director bearer) — the caller's own request detail, including status, revision and tenant id when known.</summary>
    Task<DirectorAssignmentList> ListAssignmentsAsync(Uri serverUri, string directorToken, CancellationToken ct = default)
        => throw new NotSupportedException();

    Task<DirectorSchoolRequestDetailResponse> GetSchoolRequestAsync(
        Uri serverUri, string directorToken, Guid schoolRequestId, CancellationToken ct = default) =>
        throw new NotSupportedException("School-request status is not available in this client.");

    /// <summary>
    /// <c>POST /api/v1/director/assignments/{id}/open</c> (director bearer, empty body).
    /// The tenant is taken only from the server-side assignment row; the client never
    /// sends <c>X-School-Code</c> here. An optional office-binding header may be
    /// forwarded for a bound workstation — the server validates it against the
    /// assignment tenant and refuses mismatches before minting anything.
    /// </summary>
    Task<DirectorAssignmentOpenResponse> OpenAssignmentAsync(
        Uri serverUri, string directorToken, Guid assignmentId, string? officeBindingHeader = null, CancellationToken ct = default) =>
        throw new NotSupportedException("Assignment open is not available in this client.");

    /// <summary>
    /// <c>GET /api/v1/auth/me</c> presented with the just-issued school-session token
    /// (<c>X-Session-Token</c>) and the server-returned school code
    /// (<c>X-School-Code</c>), plus the office binding when one was pinned at open.
    /// This is the normal pilot identity endpoint — the returned <see cref="SessionInfoDto"/>
    /// is server-proven and is what the pilot session setup consumes; nothing is fabricated locally.
    /// </summary>
    Task<SessionInfoDto> GetSchoolSessionInfoAsync(
        Uri serverUri, string schoolSessionToken, string schoolCode, string? officeBindingHeader = null, CancellationToken ct = default) =>
        throw new NotSupportedException("School-session info is not available in this client.");

    /// <summary><c>POST /api/v1/director/transfers</c> (director bearer): records a departure/transfer request. No cutoff is chosen by the client.</summary>
    Task<DirectorTransferCreatedResponse> CreateTransferAsync(
        Uri serverUri, string directorToken, DirectorTransferCreateRequest request, CancellationToken ct = default) =>
        throw new NotSupportedException("Transfer creation is not available in this client.");

    /// <summary><c>GET /api/v1/director/transfers/{id}</c> (director bearer) — the caller's own transfer operation.</summary>
    Task<DirectorTransferDetailResponse> GetTransferAsync(
        Uri serverUri, string directorToken, Guid transferId, CancellationToken ct = default) =>
        throw new NotSupportedException("Transfer status is not available in this client.");

    /// <summary>
    /// <c>POST /api/v1/director/trial-workspaces/{id}/open</c> (director bearer, empty body).
    /// First use starts the single per-person trial server-side. The current server
    /// returns state only (no school token); a 409 surfaces as an API exception whose
    /// code is <c>TRIAL_EXPIRED</c> / <c>TRIAL_NOT_OPENABLE</c>.
    /// </summary>
    Task<DirectorTrialWorkspaceOpenResponse> AllocateTrialAsync(
        Uri serverUri, string directorToken, Guid assignmentId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<DirectorTrialWorkspaceOpenResponse> OpenTrialWorkspaceAsync(
        Uri serverUri, string directorToken, Guid workspaceId, CancellationToken ct = default) =>
        throw new NotSupportedException("Trial workspace open is not available in this client.");

    /// <summary><c>POST /api/v1/director/trial-reviews</c> (director bearer): asks the owner to review a suspected prior benefit.</summary>
    Task<DirectorTrialReviewResponse> CreateTrialReviewAsync(
        Uri serverUri, string directorToken, Guid? tenantId, string reason, CancellationToken ct = default) =>
        throw new NotSupportedException("Trial review creation is not available in this client.");

    /// <summary><c>GET /api/v1/director/trial-reviews/{id}</c> (director bearer) — the caller's own review, including the owner message declared to them.</summary>
    Task<DirectorTrialReviewResponse> GetTrialReviewAsync(
        Uri serverUri, string directorToken, Guid reviewId, CancellationToken ct = default) =>
        throw new NotSupportedException("Trial review status is not available in this client.");

    /// <summary>
    /// <c>GET /api/v1/director/trial-workspace</c> (director bearer) — discovery of the
    /// caller's own trial workspace so the desktop can offer migration after sign-in,
    /// before school entry. A 404 means the director has no trial workspace.
    /// </summary>
    Task<DirectorTrialWorkspaceDiscoveryResponse> GetTrialWorkspaceAsync(
        Uri serverUri, string directorToken, CancellationToken ct = default) =>
        throw new NotSupportedException("Trial workspace discovery is not available in this client.");

    /// <summary>
    /// <c>POST /api/v1/director/trial-workspaces/{id}/merge-preview</c> (director bearer).
    /// Builds the exact source/destination comparison; copies nothing.
    /// </summary>
    Task<DirectorTrialMergePreviewResponse> PreviewTrialMergeAsync(
        Uri serverUri, string directorToken, Guid workspaceId, Guid? destinationTenantId, CancellationToken ct = default) =>
        throw new NotSupportedException("Trial merge preview is not available in this client.");

    /// <summary>
    /// <c>POST /api/v1/director/trial-workspaces/{id}/merge-commit</c> (director bearer) with
    /// the reviewed per-conflict resolutions. The caller owns the operation id and reuses
    /// the same one when retrying an unknown result, so a lost response cannot copy twice.
    /// </summary>
    Task<DirectorTrialMergeCommitResponse> CommitTrialMergeAsync(
        Uri serverUri, string directorToken, Guid workspaceId, DirectorTrialMergeCommitRequest request, CancellationToken ct = default) =>
        throw new NotSupportedException("Trial merge commit is not available in this client.");
}
