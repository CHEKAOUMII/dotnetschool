using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Importer;
using Pencil2.Infrastructure.Importer.LookupResolve;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Importer;

/// <summary>M: the hand-maintained import order must keep parents before children.</summary>
public sealed class ImportTablesOrderTests
{
    [Theory]
    [InlineData("education_levels", "sections")]
    [InlineData("education_subjects", "subject_aliases")]
    [InlineData("education_subjects", "grades")]
    [InlineData("education_subjects", "subject_coefficients")]
    [InlineData("users", "user_cycle_access")]
    [InlineData("teachers", "teacher_absences")]
    [InlineData("teachers", "teacher_teaching_assignments")]
    [InlineData("teachers", "teacher_aliases")]
    [InlineData("students", "student_files")]
    [InlineData("students", "student_movements")]
    [InlineData("students", "grades")]
    [InlineData("students", "absences")]
    [InlineData("exams", "exam_rooms")]
    [InlineData("exams", "exam_proctors")]
    [InlineData("exams", "exam_attendance")]
    [InlineData("exams", "exam_invitations")]
    public void ParentsComeBeforeChildren(string parent, string child)
    {
        int parentIndex = IndexOf(parent);
        int childIndex = IndexOf(child);

        Assert.True(parentIndex >= 0, parent);
        Assert.True(childIndex >= 0, child);
        Assert.True(parentIndex < childIndex, $"{parent} must precede {child}");
    }

    [Fact]
    public void EveryLookupPhaseTableIsPresentInTheImportOrder()
    {
        int students = IndexOf("students");
        Assert.True(students >= 0);
        foreach (string table in LookupResolveTables.LookupPhaseTables)
        {
            Assert.True(IndexOf(table) >= 0, table);
        }

        // Core catalogs must be loaded before child rows; alias tables may come
        // later because the stage reads them from the source connection.
        foreach (string table in new[] { "education_levels", "education_subjects", "sections", "teachers" })
        {
            Assert.True(IndexOf(table) < students, table);
        }
    }

    [Fact]
    public void TimetableDataCarriesItsLegacyCycleCodeColumn()
    {
        Assert.Contains("timetable_data", ImportTables.OrderedTables);
        Assert.Equal("cycle_code", ImportTables.TargetColumnFor("timetable_data", "cycle_code"));
    }

    [Theory]
    [InlineData("qualifiant", CycleCodes.Qualifiant)]
    [InlineData("collegial", CycleCodes.Collegial)]
    [InlineData("primary", CycleCodes.Primary)]
    [InlineData("primaire", CycleCodes.Primary)]
    [InlineData(" secondary_qualifiant ", CycleCodes.Qualifiant)]
    [InlineData("custom_cycle", "custom_cycle")]
    public void LegacyTimetableCycleCodesMapToCanonicalValues(string source, string expected) =>
        Assert.Equal(expected, ImportTables.MapLegacyCycleCode(source));

    private static int IndexOf(string table)
    {
        for (int i = 0; i < ImportTables.OrderedTables.Count; i++)
        {
            if (string.Equals(ImportTables.OrderedTables[i], table, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }
}
