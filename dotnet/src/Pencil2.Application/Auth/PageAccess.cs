namespace Pencil2.Application.Auth;

/// <summary>
/// Page-level access helpers over the fixed matrix. The role lists live in
/// <see cref="RoleCapabilities"/>; this type only normalizes page keys and answers
/// visibility for navigation and deep links. No database row can override the result.
/// </summary>
public static class PageAccess
{
    public static string NormalizePageKey(string? pageKey)
    {
        string key = (pageKey ?? string.Empty).Trim();
        if (key.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
        {
            key = key[..^5];
        }

        return key.ToLowerInvariant();
    }

    /// <summary>Roles that may see a page. Unknown pages have no grants.</summary>
    public static IReadOnlyList<string> GetEffectivePageRoles(string? pageKey) =>
        RoleCapabilities.RolesForPage(pageKey).OrderBy(static role => role, StringComparer.Ordinal).ToArray();

    public static bool CanAccessPage(string? role, string? pageKey) =>
        RoleCapabilities.CanViewPage(role, pageKey);

    /// <summary>Every catalog page a stored role may see, or an empty list for any other value.</summary>
    public static IReadOnlyList<string> GetAllowedPages(string? role) =>
        RoleCapabilities.AllowedPages(role);
}
