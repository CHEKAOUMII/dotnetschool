// Detects active students that are absent from an imported Massar list (Attadbir: "تلميذ تم حذفه من مسار").
// Pure function so the rule is unit-testable.
using Pencil2.Domain.Students;

namespace Pencil2.Application.ImportCenter;

public sealed record StudentRosterCoverage(
    IReadOnlyCollection<string> FileCodes,
    IReadOnlyCollection<string> CoveredSections);

public static class DepartedStudentsDetector
{
    public static StudentRosterCoverage ExtractCoverage(IEnumerable<ImportRow> fileRows)
    {
        var fileCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fileSections = new HashSet<string>(StringComparer.Ordinal);

        foreach (ImportRow row in fileRows)
        {
            string code = ImportNormalizer.NormalizeStudentCode(row.Values.GetValueOrDefault("code"));
            if (code.Length > 0)
            {
                fileCodes.Add(code);
            }

            string section = ImportNormalizer.NormalizeKey(row.Values.GetValueOrDefault("section"));
            if (section.Length > 0)
            {
                fileSections.Add(section);
            }
        }

        return new StudentRosterCoverage(fileCodes.ToArray(), fileSections.ToArray());
    }

    /// <summary>
    /// Active students whose section appears in the file but whose code does not.
    /// <para>
    /// Uses every code present in the file (including rows later rejected) so a student with a
    /// bad row is never reported as departed, and only considers sections covered by the file so a
    /// per-class file does not flag the rest of the school.
    /// </para>
    /// </summary>
    public static IReadOnlyList<Student> Find(
        StudentRosterCoverage? coverage,
        IEnumerable<Student> activeStudents)
    {
        if (coverage is null || coverage.FileCodes.Count == 0)
        {
            return Array.Empty<Student>();
        }

        var fileCodes = new HashSet<string>(coverage.FileCodes, StringComparer.OrdinalIgnoreCase);
        var fileSections = new HashSet<string>(coverage.CoveredSections, StringComparer.Ordinal);

        return activeStudents
            .Where(student =>
            {
                if (fileCodes.Contains(ImportNormalizer.NormalizeStudentCode(student.Code)))
                {
                    return false;
                }

                string section = ImportNormalizer.NormalizeKey(student.Section);
                return section.Length > 0 && fileSections.Contains(section);
            })
            .ToList();
    }

    public static IReadOnlyList<Student> Find(
        IEnumerable<ImportRow> fileRows,
        IEnumerable<Student> activeStudents) =>
        Find(ExtractCoverage(fileRows), activeStudents);
}
