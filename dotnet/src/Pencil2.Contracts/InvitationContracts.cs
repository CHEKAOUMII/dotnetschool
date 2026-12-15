namespace Pencil2.Contracts;

using System.Globalization;
using Pencil2.Contracts.Tenancy;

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

/// <summary>Shared constants for invitation activation and optional document identity.</summary>
public static class InvitationConstants
{
    /// <summary>
    /// UI-only placeholder displayed when the director leaves the optional
    /// document school name blank. Never saved as an actual school name and
    /// never printed on issued documents.
    /// </summary>
    public const string UnspecifiedDocumentSchoolName = "اسم المؤسسة غير محدد";

    /// <summary>Sanitizes an optional document school name, stripping blanks and the UI placeholder.</summary>
    public static string? NormalizeOptionalDocumentSchoolName(string? value)
    {
        string trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0
            || string.Equals(trimmed, UnspecifiedDocumentSchoolName, StringComparison.Ordinal))
        {
            return null;
        }

        return trimmed;
    }
}

/// <summary>
/// Parsed secret-free activation link payload. Carries only routing metadata
/// (<see cref="LoginCode"/> and optional <see cref="InvitationId"/>), never
/// the one-time secret token.
/// </summary>
public sealed record ParsedInvitationActivationLink(string LoginCode, Guid? InvitationId);

/// <summary>
/// Secret-free activation link builder and parser. Allows opening the
/// first-setup activation flow for one school without manual typing of the
/// login code, while rejecting any link that attempts to embed a secret token,
/// password or session token in query parameters or URI fragments.
/// </summary>
public static class InvitationActivationLink
{
    public const string DefaultScheme = "pencil2";
    public const string DefaultHost = "activate";

    private static readonly HashSet<string> ForbiddenSecretKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "token",
        "invitationtoken",
        "invitation_token",
        "secret",
        "password",
        "newpassword",
        "new_password",
        "session",
        "sessiontoken",
        "session_token",
        "key",
        "auth",
        "code_secret",
    };

    /// <summary>Builds a secret-free activation link containing only the normalized school code and optional invitation id.</summary>
    public static string Create(string loginCode, Guid? invitationId = null, Uri? baseUri = null)
    {
        string normalized = Tenancy.LoginCode.Normalize(loginCode);
        if (invitationId is { } id && id == Guid.Empty)
        {
            throw new ArgumentException("InvitationId must not be empty when supplied.", nameof(invitationId));
        }

        string query = invitationId is { } validId
            ? string.Create(CultureInfo.InvariantCulture, $"school={Uri.EscapeDataString(normalized)}&invitation={validId:D}")
            : $"school={Uri.EscapeDataString(normalized)}";

        if (baseUri is null)
        {
            return $"{DefaultScheme}://{DefaultHost}?{query}";
        }

        string root = baseUri.GetLeftPart(UriPartial.Authority).TrimEnd('/');
        return $"{root}/{DefaultHost}?{query}";
    }

    /// <summary>
    /// Parses a secret-free activation link. Rejects malformed URIs, non-empty
    /// fragments, any secret-bearing query key, missing/invalid school codes,
    /// or empty/malformed invitation GUIDs without echoing input secrets.
    /// </summary>
    public static bool TryParse(
        string? rawLink,
        out ParsedInvitationActivationLink? parsed,
        out string? errorCode)
    {
        parsed = null;
        errorCode = null;
        if (string.IsNullOrWhiteSpace(rawLink))
        {
            errorCode = "ACTIVATION_LINK_INVALID";
            return false;
        }

        if (!Uri.TryCreate(rawLink.Trim(), UriKind.Absolute, out Uri? uri))
        {
            errorCode = "ACTIVATION_LINK_INVALID";
            return false;
        }

        if (!string.Equals(uri.Scheme, DefaultScheme, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            errorCode = "ACTIVATION_LINK_INVALID";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.Fragment))
        {
            errorCode = "ACTIVATION_LINK_SECRET_FORBIDDEN";
            return false;
        }

        string? rawSchool = null;
        Guid? invitationId = null;
        string query = uri.Query.TrimStart('?');
        if (query.Length > 0)
        {
            foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = pair.IndexOf('=');
                string key = Uri.UnescapeDataString(eq >= 0 ? pair[..eq] : pair).Trim();
                string value = eq >= 0 ? Uri.UnescapeDataString(pair[(eq + 1)..]).Trim() : string.Empty;
                if (ForbiddenSecretKeys.Contains(key))
                {
                    errorCode = "ACTIVATION_LINK_SECRET_FORBIDDEN";
                    return false;
                }

                if (string.Equals(key, "school", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(key, "code", StringComparison.OrdinalIgnoreCase))
                {
                    if (rawSchool is not null)
                    {
                        errorCode = "ACTIVATION_LINK_INVALID";
                        return false;
                    }

                    rawSchool = value;
                }
                else if (string.Equals(key, "invitation", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(key, "invitationId", StringComparison.OrdinalIgnoreCase))
                {
                    if (invitationId is not null
                        || !Guid.TryParse(value, out Guid parsedGuid)
                        || parsedGuid == Guid.Empty)
                    {
                        errorCode = "ACTIVATION_LINK_INVALID";
                        return false;
                    }

                    invitationId = parsedGuid;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(rawSchool))
        {
            errorCode = "ACTIVATION_LINK_INVALID";
            return false;
        }

        try
        {
            string normalized = Tenancy.LoginCode.Normalize(rawSchool);
            parsed = new ParsedInvitationActivationLink(normalized, invitationId);
            return true;
        }
        catch (ArgumentException)
        {
            errorCode = "ACTIVATION_LINK_INVALID";
            return false;
        }
    }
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
/// <see cref="DocumentSchoolName"/> is optional and may remain null/blank.
/// </summary>
public sealed record InvitationActivationRequest(
    string InvitationToken,
    string OperationId,
    string UserName,
    string? FullName,
    string? Email,
    string NewPassword,
    string? DocumentSchoolName = null)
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

