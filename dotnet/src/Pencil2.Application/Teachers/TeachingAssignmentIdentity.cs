using Pencil2.Domain.Lookups;

namespace Pencil2.Application.Teachers;

/// <summary>
/// Six-field teaching-assignment identity. Comparison is exact and ordinal:
/// null level, section, and subject match null, and blanks, whitespace, and case
/// stay distinct.
/// </summary>
public readonly record struct TeachingAssignmentIdentity(
    int TeacherId,
    string SchoolYear,
    string CycleCode,
    string? LevelCode,
    string? Section,
    string? SubjectCode)
{
    /// <summary>Upper bound for one teacher-id lookup. Reads grow with these batches.</summary>
    public const int ReadBatchSize = 100;

    public static TeachingAssignmentIdentity From(TeacherTeachingAssignment assignment)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        return new(
            assignment.TeacherId,
            assignment.SchoolYear,
            assignment.CycleCode,
            assignment.LevelCode,
            assignment.Section,
            assignment.SubjectCode);
    }

    /// <summary>Keeps the first row for each identity. Later source labels are not stored.</summary>
    public static List<TeacherTeachingAssignment> Dedupe(
        IReadOnlyList<TeacherTeachingAssignment> suggestions)
    {
        ArgumentNullException.ThrowIfNull(suggestions);
        var seen = new HashSet<TeachingAssignmentIdentity>();
        var unique = new List<TeacherTeachingAssignment>(suggestions.Count);
        foreach (TeacherTeachingAssignment suggestion in suggestions)
        {
            ArgumentNullException.ThrowIfNull(suggestion);
            if (seen.Add(From(suggestion)))
            {
                unique.Add(suggestion);
            }
        }

        return unique;
    }
}
