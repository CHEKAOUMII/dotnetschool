namespace Pencil2.Domain.Absences;

/// <summary>
/// Absence justification, mirroring the Electron <c>absences.absence_type</c>
/// column (<c>'justified' | 'unjustified'</c>, default unjustified).
/// </summary>
public enum AbsenceType
{
    Unjustified = 0,
    Justified = 1,
}

public static class AbsenceTypeText
{
    public const string Justified = "justified";
    public const string Unjustified = "unjustified";

    public static AbsenceType Parse(string? value) =>
        string.Equals(value?.Trim(), Justified, StringComparison.OrdinalIgnoreCase)
            ? AbsenceType.Justified
            : AbsenceType.Unjustified;

    public static string ToText(AbsenceType type) =>
        type == AbsenceType.Justified ? Justified : Unjustified;
}
