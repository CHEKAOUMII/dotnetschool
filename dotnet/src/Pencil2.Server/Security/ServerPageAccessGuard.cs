using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Domain.Common;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Server.Security;

/// <summary>
/// Enforces desktop-equivalent <c>page_role_access</c> read restrictions on server HTTP endpoints.
/// </summary>
public static class ServerPageAccessGuard
{
    public static async Task<ServerRequestContext> RequireAcademicPageAsync(
        ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        string schoolYear, string pageId, CancellationToken ct)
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

        await RequirePageAccessAsync(dbFactory, context.Session.Role, pageId, ct).ConfigureAwait(false);
        return context;
    }

    public static async Task RequirePageAccessAsync(
        IDbContextFactory<Pencil2DbContext> dbFactory,
        string? role,
        string pageKey,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dbFactory);
        ArgumentException.ThrowIfNullOrWhiteSpace(pageKey);

        string resolvedRole = Roles.ResolveRole(role);
        if (resolvedRole == Roles.Developer || resolvedRole == Roles.Admin)
        {
            return;
        }

        string normalizedKey = PageAccess.NormalizePageKey(pageKey);
        await using Pencil2DbContext db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        List<PageRoleAccessRow> rows = await db.PageRoleAccess
            .AsNoTracking()
            .Where(row => row.PageKey == normalizedKey)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        bool allowed = rows.Count == 0
            ? RoleCapabilities.CanViewPage(resolvedRole, normalizedKey)
            : rows.Any(row => row.Allowed && Roles.ResolveRole(row.Role) == resolvedRole);

        if (!allowed)
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden,
                $"Role '{resolvedRole}' is not authorized to access '{normalizedKey}'.");
        }
    }
}
