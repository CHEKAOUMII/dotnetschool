namespace Pencil2.Application.Auth;

/// <summary>
/// Role slugs ported from <c>main/auth/permissions.js</c>.
/// <c>Developer</c> is never stored in the DB.
/// </summary>
public static class Roles
{
    public const string Developer = "developer";
    public const string Admin = "admin";
    public const string Principal = "principal";
    public const string Supervisor = "supervisor";
    public const string ExternalGuardian = "external-guardian";
    public const string InternalGuardian = "internal-guardian";
    public const string AdminAssistant = "admin-assistant";
    public const string EducationalSpecialist = "educational-specialist";
    public const string SocialSpecialist = "social-specialist";
    public const string Teacher = "teacher";
    public const string Viewer = "viewer";

    /// <summary>All role slugs that may be stored in the DB (excludes developer).</summary>
    public static readonly IReadOnlyList<string> AllowedRoles = new[]
    {
        Admin, Principal, Supervisor, ExternalGuardian, InternalGuardian,
        AdminAssistant, EducationalSpecialist, SocialSpecialist, Teacher, Viewer,
    };

    public static readonly IReadOnlyDictionary<string, string> Labels =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [Developer] = "مطوّر التطبيق",
            [Admin] = "مدير التطبيق",
            [Principal] = "مدير المؤسسة",
            [Supervisor] = "الناظر",
            [ExternalGuardian] = "الحارس العام للخارجية",
            [InternalGuardian] = "الحارس العام للداخلية",
            [AdminAssistant] = "مساعد إداري",
            [EducationalSpecialist] = "مختص تربوي",
            [SocialSpecialist] = "مختص اجتماعي",
            [Teacher] = "أستاذ",
            [Viewer] = "مشاهد فقط",
        };

    /// <summary>Legacy slugs stored in old DB rows resolve to current slugs.</summary>
    public static readonly IReadOnlyDictionary<string, string> Aliases =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["director"] = Principal,
            ["staff"] = Principal,
        };

    public static string ResolveRole(string? role)
    {
        string r = (role ?? string.Empty).Trim();
        return Aliases.TryGetValue(r, out string? mapped) ? mapped : r;
    }

    public static bool IsAllowed(string? role) =>
        AllowedRoles.Contains(ResolveRole(role), StringComparer.Ordinal);
}
