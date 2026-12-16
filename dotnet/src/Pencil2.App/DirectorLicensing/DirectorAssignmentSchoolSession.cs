using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Tenancy;

namespace Pencil2.App.DirectorLicensing;

/// <summary>
/// Handoff payload raised after an entitled assignment was opened and its
/// server-proven pilot identity was verified. The login window feeds
/// <see cref="LoginResponse"/> into the normal pilot session setup
/// (<c>PilotSessionState.CompleteLoginAsync</c>) — the same establishment path
/// as an ordinary school sign-in. Nothing here is persisted by this layer; the
/// school token lives only in the pilot session's memory like any other sign-in.
/// </summary>
public sealed record DirectorAssignmentSchoolSessionReady(
    Uri ServerUri,
    LoginResponse LoginResponse,
    Guid TenantId,
    string SchoolCode,
    Guid AssignmentId,
    bool IsTrialWorkspace = false);

/// <summary>
/// Pure fail-closed checks bridging <c>POST /api/v1/director/assignments/{id}/open</c>
/// into the normal WPF pilot sign-in. The open response alone is not enough to
/// establish a shell session (it carries no user name, role or default year), and
/// the pilot identity alone is not enough either (it must describe the very tenant,
/// school code, access generation and local user the open minted the token for).
/// Both server statements must agree exactly; any missing, stale or mismatched
/// fact aborts the handoff and the minted token is discarded unused — there is no
/// locally fabricated session and no fallback to a local-password sign-in.
/// </summary>
public static class DirectorAssignmentSchoolSessionGuard
{
    /// <summary>
    /// Validates the assignment-open response against the assignment the director
    /// asked to open. On success returns the school token and the normalized
    /// (server) school code to present to the pilot endpoints.
    /// </summary>
    public static bool TryValidateOpen(
        DirectorAssignmentOpenResponse? open,
        Guid requestedAssignmentId,
        out string schoolToken,
        out string normalizedSchoolCode)
    {
        schoolToken = string.Empty;
        normalizedSchoolCode = string.Empty;

        string? token = open?.EffectiveToken;
        if (open is null
            || string.IsNullOrWhiteSpace(token)
            || open.TenantId is not { } tenantId
            || tenantId == Guid.Empty
            || string.IsNullOrWhiteSpace(open.SchoolCode)
            || open.ExpiresAtUtc is null
            || open.AssignmentVersion is not (>= 1)
            || open.AccessGeneration is not (>= 1)
            || open.LocalUserId is not (> 0))
        {
            return false;
        }

        if (open.AssignmentId is { } returnedAssignmentId
            && requestedAssignmentId != Guid.Empty
            && returnedAssignmentId != requestedAssignmentId)
        {
            return false;
        }

        try
        {
            normalizedSchoolCode = LoginCode.Normalize(open.SchoolCode!);
        }
        catch (ArgumentException)
        {
            normalizedSchoolCode = string.Empty;
            return false;
        }

        schoolToken = token!.Trim();
        return true;
    }

    /// <summary>
    /// Validates the <c>GET /api/v1/auth/me</c> identity (presented with the opened
    /// school token) against the assignment-open facts: same tenant, same normalized
    /// school code, same access generation, same local user, directeur role, and no
    /// forced password change pending. Any drift means the token no longer (or never
    /// did) describe this assignment's school, so the handoff must abort.
    /// </summary>
    public static bool TryValidateSessionInfo(
        DirectorAssignmentOpenResponse open,
        SessionInfoDto? sessionInfo,
        string normalizedSchoolCode)
    {
        ArgumentNullException.ThrowIfNull(open);
        if (sessionInfo is null
            || sessionInfo.School is not { } school
            || school.TenantId == Guid.Empty
            || open.TenantId is not { } tenantId
            || school.TenantId != tenantId
            || open.AccessGeneration is not { } accessGeneration
            || school.AccessGeneration != accessGeneration
            || open.LocalUserId is not { } localUserId
            || sessionInfo.UserId != localUserId
            || sessionInfo.MustChangePassword
            || !string.Equals(
                Roles.Normalize(sessionInfo.Role), Roles.Directeur, StringComparison.Ordinal))
        {
            return false;
        }

        string actualCode;
        try
        {
            actualCode = LoginCode.Normalize(school.LoginCode);
        }
        catch (ArgumentException)
        {
            return false;
        }

        return string.Equals(actualCode, normalizedSchoolCode, StringComparison.Ordinal);
    }

    /// <summary>Normalizes a school code for comparison, returning null when it cannot be a tenant login code.</summary>
    public static string? TryNormalizeSchoolCode(string? schoolCode)
    {
        if (string.IsNullOrWhiteSpace(schoolCode))
        {
            return null;
        }

        try
        {
            return LoginCode.Normalize(schoolCode);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
