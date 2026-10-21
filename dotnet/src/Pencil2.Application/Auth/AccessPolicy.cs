using System.Diagnostics.CodeAnalysis;

namespace Pencil2.Application.Auth;

/// <summary>Application-level operations that require an authorization decision.</summary>
[SuppressMessage(
    "Naming", "CA1711:Identifiers should not have incorrect suffix",
    Justification = "Permission is the domain term used by the hardening plan; the values are operations, not a type suffix pattern.")]
public enum Permission
{
    /// <summary>Any authenticated actor (Electron <c>handleRead</c>).</summary>
    Read,

    /// <summary>Any stored role except viewer-only (Electron <c>handleWrite</c>).</summary>
    Write,

    /// <summary>Admin only (settings and user administration).</summary>
    Admin,

    /// <summary>Rule editing: admin, principal or developer.</summary>
    RuleEdit,

    /// <summary>User administration: admin only.</summary>
    UserAdmin,

    /// <summary>Import commit: non-viewer (parity with <c>handleWrite</c>).</summary>
    ImportWrite,
}

public static class AuthorizationErrorCodes
{
    public const string AuthRequired = "AUTH_REQUIRED";
    public const string Forbidden = "FORBIDDEN";
    public const string CycleRequired = "CYCLE_REQUIRED";
}

public sealed class AuthorizationException : Exception
{
    public AuthorizationException(string code, string message)
        : base(message) => Code = code;

    public string Code { get; }
}

/// <summary>
/// The single implementation of every role rule. Pure: it never reads the session;
/// services pass the <see cref="ActorContext"/> resolved from <see cref="IActorProvider"/>.
/// </summary>
public static class AccessPolicy
{
    private static readonly HashSet<string> RuleEditorRoles = new(StringComparer.OrdinalIgnoreCase)
    {
        Roles.Admin, Roles.Principal, Roles.Developer,
    };

    public static bool IsAllowed(ActorContext actor, Permission permission)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return permission switch
        {
            Permission.Read => true,
            Permission.Write or Permission.ImportWrite => HasWriteRole(actor.Roles),
            Permission.Admin or Permission.UserAdmin => HasRole(actor.Roles, Roles.Admin),
            Permission.RuleEdit => HasAnyRole(actor.Roles, RuleEditorRoles),
            _ => false,
        };
    }

    public static void Require(ActorContext actor, Permission permission)
    {
        if (IsAllowed(actor, permission))
        {
            return;
        }

        string message = permission switch
        {
            Permission.Admin or Permission.UserAdmin => "This operation requires the admin role.",
            Permission.RuleEdit => "This operation requires a rule-edit role.",
            _ => "This operation requires a non-viewer role.",
        };
        throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, message);
    }

    /// <summary>
    /// Electron <c>handleWrite</c>: any stored role except a viewer-only session.
    /// A mixed role set that includes viewer is still writable.
    /// </summary>
    public static bool HasWriteRole(IReadOnlySet<string>? roles)
    {
        if (roles is null || roles.Count == 0)
        {
            return false;
        }

        bool onlyViewer = roles.Count == 1
            && roles.Any(role => string.Equals(
                Roles.ResolveRole(role), Roles.Viewer, StringComparison.OrdinalIgnoreCase));
        return !onlyViewer;
    }

    public static string RequireCycle(ActorContext actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (string.IsNullOrWhiteSpace(actor.CycleCode))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.CycleRequired,
                "السلك التعليمي غير محدد لهذه العملية");
        }

        return actor.CycleCode.Trim();
    }

    private static bool HasRole(IReadOnlySet<string> roles, string role) =>
        roles.Any(candidate => string.Equals(
            Roles.ResolveRole(candidate), role, StringComparison.OrdinalIgnoreCase));

    private static bool HasAnyRole(IReadOnlySet<string> roles, HashSet<string> allowed) =>
        roles.Any(candidate => allowed.Contains(Roles.ResolveRole(candidate)));
}
