namespace Pencil2.Contracts;

/// <summary>
/// Batch 14 invitation wire contracts (feature 14, <c>Invitations</c> server
/// option, disabled by default). These DTOs are the binding surface for the
/// first-director activation flow: the desktop activation entry that the
/// track-5 UI work binds to, and the server endpoints under
/// <c>/api/v1/auth/invitations</c>. The tenant is never carried in a body: it
/// is selected only by the normalized <c>X-School-Code</c> header (login
/// code), exactly like every other school route. No DTO carries a session
/// token — activation must not open a work session before the tenant is
/// <c>Active</c> (parallel-acceptance P14-I03/I05/I08).
/// </summary>
/// <remarks>
/// Secret hygiene: <see cref="InvitationPreviewRequest"/> and
/// <see cref="InvitationActivationRequest"/> override <see cref="object.ToString"/>
/// with redaction, because the synthesized record form prints every property
/// and would leak the invitation token or the chosen password into any log
/// line that formats the request. Neither secret may ever be logged, audited
/// or echoed back; the server stores only the token fingerprint.
/// </remarks>
public static class InvitationErrorCodes
{
    /// <summary>Uniform refusal for unknown, expired, revoked, superseded, consumed or foreign invitations.</summary>
    public const string InvalidInvitation = "INVITATION_INVALID";

    /// <summary>Malformed request shape (missing fields, short password). Distinct from invitation validity.</summary>
    public const string InvalidInput = "INVALID_INPUT";

    /// <summary>Feature enabled but the activation port/registry is not wired by the host composition.</summary>
    public const string InvitationUnavailable = "INVITATION_UNAVAILABLE";
}

/// <summary>Tenant lifecycle texts echoed by activation. Mirrors the registry status constraint.</summary>
public static class InvitationTenantStatuses
{
    public const string AwaitingActivation = "AwaitingActivation";
    public const string Active = "Active";
}

/// <summary>
/// Identity-preview request: present the invitation token for the school
/// selected by <c>X-School-Code</c>. Preview reveals only the school identity
/// for review; it reserves and consumes nothing (P14-I03).
/// </summary>
public sealed record InvitationPreviewRequest(string InvitationToken)
{
    public override string ToString() => "InvitationPreviewRequest(InvitationToken=<redacted>)";
}

/// <summary>
/// School identity shown for review before any account exists. Carries no
/// secret and no session: the caller still has to activate explicitly.
/// </summary>
public sealed record InvitationPreviewResponse(
    Guid TenantId,
    string LoginCode,
    string SchoolDisplayName,
    Guid InvitationId,
    DateTimeOffset ExpiresAtUtc);

/// <summary>
/// First-director activation request. <see cref="OperationId"/> is the
/// caller's stable idempotency identity: the same operation id resumes after
/// an interruption without a second account or a password reset, while a
/// different operation id is rejected without touching the winner's password
/// (P14-I04/I05). <see cref="NewPassword"/> is the password the first
/// <see cref="Pencil2.Domain.Identity.UserAccount"/> (Directeur role slug
/// <c>directeur</c>) chooses during activation; a correct activation therefore
/// never imposes a second temporary-password prompt (P14-I08).
/// </summary>
public sealed record InvitationActivationRequest(
    string InvitationToken,
    string OperationId,
    string UserName,
    string? FullName,
    string? Email,
    string NewPassword)
{
    public override string ToString() =>
        "InvitationActivationRequest(InvitationToken=<redacted>, NewPassword=<redacted>)";
}

/// <summary>
/// Successful activation receipt. <see cref="Status"/> is
/// <see cref="InvitationTenantStatuses.Active"/>: the tenant became routable
/// only after the school-database account effect matched the registry
/// consumption. No session token is issued here; the director signs in
/// through the ordinary login path afterwards.
/// </summary>
public sealed record InvitationActivationResponse(
    Guid TenantId,
    string LoginCode,
    string Status,
    long UserId,
    string UserName);

