namespace Pencil2.Application.ImportCenter.Fet;

/// <summary>
/// Shared base-class extraction for FET section source names.
/// Reuses <see cref="Pencil2.Application.Timetable.StudentGroupReference.Parse"/> subgroup
/// semantics instead of stripping everything after the last colon, so source labels such
/// as "2/1:المعهد" keep their full text while "2/1:G2" resolves to the base class "2/1".
/// </summary>
public static class FetSectionNames
{
    /// <summary>
    /// Extracts the canonical source class portion of a raw FET student-group label,
    /// preserving any non-subgroup colon content instead of dropping it.
    /// </summary>
    public static string ExtractBaseClassName(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return string.Empty;
        }

        return Pencil2.Application.Timetable.StudentGroupReference.Parse(label).ClassName;
    }
}
