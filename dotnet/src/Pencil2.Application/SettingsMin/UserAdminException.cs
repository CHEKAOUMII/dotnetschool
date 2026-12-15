using Pencil2.Domain.Common;

namespace Pencil2.Application.SettingsMin;

/// <summary>
/// User administration refusal with a stable machine code. The server maps the
/// code to a distinct HTTP status: missing target, stale revision, last Directeur,
/// self-disablement and reserved identifiers are never reported as generic input errors.
/// </summary>
public sealed class UserAdminException : UserFacingException
{
    public const string UserNotFoundCode = "USER_NOT_FOUND";

    /// <summary>The account changed since the Directeur loaded it; the save must not overwrite newer data.</summary>
    public const string RevisionConflictCode = "REVISION_CONFLICT";

    /// <summary>The operation would leave no active Directeur.</summary>
    public const string LastDirecteurCode = "LAST_DIRECTEUR";

    /// <summary>The signed-in Directeur tried to disable their own account.</summary>
    public const string SelfDisableCode = "SELF_DISABLE";

    /// <summary>The username or email is already reserved by another account, including a disabled one.</summary>
    public const string IdentifierTakenCode = "IDENTIFIER_TAKEN";

    /// <summary>Sign-in would match more than one account through username or email.</summary>
    public const string AmbiguousIdentifierCode = "AMBIGUOUS_IDENTIFIER";

    /// <summary>Reactivation needs a role chosen in the same request.</summary>
    public const string RoleRequiredCode = "ROLE_REQUIRED";

    /// <summary>The role is blank, unknown, retired or internal.</summary>
    public const string InvalidRoleCode = "INVALID_ROLE";

    public UserAdminException(string code, string message)
        : base(message) => Code = code;

    public override string? Code { get; }
}
