using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Domain.Common;
using Pencil2.Server.Security;

namespace Pencil2.Server.Security;

/// <summary>
/// Enforces the fixed page matrix on server HTTP endpoints. Page access comes only
/// from <see cref="RoleCapabilities"/>: no database row can grant or remove it.
/// </summary>
public static class ServerPageAccessGuard
{
    /// <summary>
    /// Requires an authenticated session with a selected education cycle, a school
    /// year equal to the session school year, and access to the page.
    /// </summary>
    public static Task<ServerRequestContext> RequireAcademicPageAsync(
        ServerRequestContextAccessor accessor, string schoolYear, string pageId, CancellationToken ct)
    {
        ServerRequestContext context = accessor.Current
            ?? throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, "Authentication is required.");
        if (string.IsNullOrWhiteSpace(context.ActiveCycleCode))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, "An active education cycle is required.");
        }

        string year = StudentValidation.RequireSchoolYear(schoolYear);
        if (!string.Equals(context.SelectedSchoolYear, year, StringComparison.Ordinal))
        {
            throw new BusinessRuleException("السنة المطلوبة لا تطابق سنة الجلسة.", "SESSION_SCHOOL_YEAR_MISMATCH");
        }

        RequirePageAccess(context.Session.Role, pageId);
        return Task.FromResult(context);
    }

    /// <summary>Throws <see cref="AuthorizationException"/> (forbidden) unless the role may see the page.</summary>
    public static void RequirePageAccess(string? role, string pageKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pageKey);

        string canonical = Roles.Normalize(role) ?? string.Empty;
        if (!RoleCapabilities.CanViewPage(canonical, pageKey))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden,
                $"Role '{canonical}' is not authorized to access '{PageAccess.NormalizePageKey(pageKey)}'.");
        }
    }
}
