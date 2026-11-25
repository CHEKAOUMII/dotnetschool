using Pencil2.Application.Timetable;

namespace Pencil2.App.Timetable;

public sealed record SubjectTeacherAssignment(string Subject, string Teacher);

internal static class TimetableAssignmentRoster
{
    public const string ClassHeading = "لائحة الأساتذة المسندين حسب المواد";
    public const string TeacherHeading = "لائحة الأقسام المسندة للأستاذ(ة)";
    public const int ColumnPairCount = 3;

    public static string AssignedClasses(IEnumerable<TimetableActivity> lessons) =>
        string.Join(" + ", lessons.SelectMany(lesson => lesson.Classes)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase));

    public static IReadOnlyList<IReadOnlyList<SubjectTeacherAssignment>> ClassRows(
        IEnumerable<TimetableActivity> lessons, TimetableDocument document) =>
        ArrangeColumns(ClassAssignments(lessons, document));

    public static IReadOnlyList<SubjectTeacherAssignment> ClassAssignments(
        IEnumerable<TimetableActivity> lessons, TimetableDocument document) =>
        lessons
            .DistinctBy(lesson => (
                Subject: (lesson.Subject.SubjectCode ?? lesson.Subject.SubjectName).ToUpperInvariant(),
                Teacher: lesson.TeacherKey.ToUpperInvariant()))
            .Select(lesson => new SubjectTeacherAssignment(lesson.Subject.SubjectName,
                (lesson.Teacher ?? document.ResolveTeacher(lesson.TeacherKey)).GetSafeDisplayName()))
            .OrderBy(assignment => assignment.Subject, StringComparer.OrdinalIgnoreCase)
            .ThenBy(assignment => assignment.Teacher, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static IReadOnlyList<IReadOnlyList<SubjectTeacherAssignment>> ArrangeColumns(
        IReadOnlyList<SubjectTeacherAssignment> assignments)
    {
        int rowCount = (assignments.Count + ColumnPairCount - 1) / ColumnPairCount;
        var rows = new List<IReadOnlyList<SubjectTeacherAssignment>>(rowCount);
        // Read down each subject/teacher column before continuing to the next pair.
        for (int row = 0; row < rowCount; row++)
        {
            var cells = new List<SubjectTeacherAssignment>(ColumnPairCount);
            for (int column = 0; column < ColumnPairCount; column++)
            {
                int index = column * rowCount + row;
                cells.Add(index < assignments.Count ? assignments[index] : new SubjectTeacherAssignment("", ""));
            }
            rows.Add(cells);
        }
        return rows;
    }
}
