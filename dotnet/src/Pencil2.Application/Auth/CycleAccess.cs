using Pencil2.Domain.Common;

namespace Pencil2.Application.Auth;

/// <summary>
/// Cycle-access guards ported from <c>main/auth/cycle-access.js</c>.
/// Developer, admin and principal bypass <c>user_cycle_access</c> entirely.
/// </summary>
public static class CycleAccess
{
    public static class ErrorCodes
    {
        public const string Forbidden = "FORBIDDEN";
        public const string UserNotFound = "USER_NOT_FOUND";
        public const string UnknownCycle = "UNKNOWN_CYCLE";
        public const string CycleNotInInstitution = "CYCLE_NOT_IN_INSTITUTION";
        public const string LastUsableCycle = "LAST_USABLE_CYCLE";
        public const string CycleAccessSchemaRequired = "CYCLE_ACCESS_SCHEMA_REQUIRED";
    }

    public sealed class CycleAccessException : UserFacingException
    {
        public override string Code { get; }

        public CycleAccessException(string code, string message)
            : base(message) => Code = code;
    }

    private static readonly HashSet<string> FullAccessRoles = new(StringComparer.Ordinal)
    {
        Roles.Developer, Roles.Admin, Roles.Principal,
    };

    public static bool HasFullCycleAccess(string? role) =>
        FullAccessRoles.Contains(Roles.ResolveRole(role));

    public static void RequireActorCycle(ActorContext actor, string cycleCode)
    {
        string activeCycle = AccessPolicy.RequireCycle(actor);
        if (string.IsNullOrWhiteSpace(cycleCode)
            || (!actor.Roles.Any(HasFullCycleAccess) && !string.Equals(activeCycle, cycleCode, StringComparison.Ordinal)))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        }
    }

    /// <summary>
    /// Row-129 guard: a change must never leave a user without at least one
    /// usable supported cycle when they had one before.
    /// </summary>
    /// <exception cref="CycleAccessException">With <c>LAST_USABLE_CYCLE</c>.</exception>
    public static void AssertKeepsLastUsableCycle(
        IEnumerable<string> usableBefore, IEnumerable<string> usableAfter)
    {
        var before = new HashSet<string>(usableBefore.Where(c => !string.IsNullOrWhiteSpace(c)));
        var after = new HashSet<string>(usableAfter.Where(c => !string.IsNullOrWhiteSpace(c)));
        if (before.Count >= 1 && after.Count == 0)
        {
            throw new CycleAccessException(
                ErrorCodes.LastUsableCycle,
                "لا يمكن سحب آخر سلك مفعل جاهز للعمل لهذا المستخدم");
        }
    }

    public static void AssertModifiableUser(string? targetRole, bool userExists)
    {
        if (!userExists)
        {
            throw new CycleAccessException(ErrorCodes.UserNotFound, "المستخدم غير موجود");
        }

        if (HasFullCycleAccess(targetRole))
        {
            throw new CycleAccessException(
                ErrorCodes.Forbidden,
                "لا يمكن تعديل صلاحيات الأسلاك لمستخدم بدور مدير التطبيق أو مدير المؤسسة — يتمتع بصلاحية كاملة");
        }
    }

    public static string AssertCycleAuthorized(
        string? sessionRole, ISet<string>? authorizedCodes, string? cycleCode)
    {
        string normalized = (cycleCode ?? string.Empty).Trim();
        if (HasFullCycleAccess(sessionRole))
        {
            return normalized;
        }

        // M2: a null set means "rows were not loaded". Treating that as "all
        // cycles allowed" granted access on every partial load; fail closed.
        if (authorizedCodes is null || !authorizedCodes.Contains(normalized))
        {
            throw new CycleAccessException(ErrorCodes.Forbidden, "ليس لديك صلاحية للعمل داخل هذا السلك");
        }

        return normalized;
    }
}
