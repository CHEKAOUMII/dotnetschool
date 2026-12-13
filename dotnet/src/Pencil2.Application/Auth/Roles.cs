namespace Pencil2.Application.Auth;

/// <summary>
/// The four stored staff roles (ADR 0004). An account holds exactly one role, and
/// only these slugs may be stored, signed in or administered. Earlier role names
/// (<c>admin</c>, <c>principal</c>, <c>supervisor</c>, the guardians, the specialists,
/// <c>teacher</c>, <c>viewer</c>) are migration inputs and historical evidence only:
/// the runtime has no aliases, and the internal <c>developer</c> identity is never an account.
/// </summary>
public static class Roles
{
    public const string Directeur = "directeur";
    public const string Censeur = "censeur";
    public const string Surveillant = "surveillant";
    public const string Specialiste = "specialiste";

    /// <summary>Every stored role, most to least privileged.</summary>
    public static IReadOnlyList<string> All { get; } = [Directeur, Censeur, Surveillant, Specialiste];

    /// <summary>Arabic label of each stored role, keyed by canonical slug.</summary>
    public static IReadOnlyDictionary<string, string> Labels { get; } =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [Directeur] = "مدير المؤسسة",
            [Censeur] = "الناظر",
            [Surveillant] = "الحارس العام",
            [Specialiste] = "المختص",
        };

    /// <summary>
    /// Resolves a role value to its canonical slug. The match is trimmed and
    /// case-insensitive so <c>Directeur</c> and <c>directeur</c> are one role.
    /// Returns null for blank, unknown, retired and internal values.
    /// </summary>
    public static string? Normalize(string? role)
    {
        string trimmed = (role ?? string.Empty).Trim();
        return All.FirstOrDefault(known => string.Equals(known, trimmed, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>True when the value is one of the four stored roles.</summary>
    public static bool IsStored(string? role) => Normalize(role) is not null;

    /// <summary>Arabic label of a stored role, or null for any other value.</summary>
    public static string? LabelFor(string? role) =>
        Normalize(role) is { } canonical ? Labels[canonical] : null;
}
