using System.Text.Json;

namespace Pencil2.Application.Timetable;

/// <summary>
/// Typed application-level timetable activity.
/// Encapsulates stable internal identity, teacher identity, subject identity, class/subgroup resources,
/// room identity, explicit span, and external source metadata.
/// </summary>
public sealed record TimetableActivity
{
    public string Id { get; }
    public string TeacherKey { get; }
    public TeacherIdentity? Teacher { get; }
    public SubjectIdentity Subject { get; }
    public string StudentsLabel { get; }
    public IReadOnlyList<StudentGroupReference> StudentGroups { get; }
    public IReadOnlyList<string> Classes { get; }
    public RoomIdentity Room { get; }
    public TimetableSpan Span { get; }
    public ActivitySourceMetadata SourceMetadata { get; }
    public Dictionary<string, JsonElement>? ExtensionData { get; }
    public Dictionary<string, JsonElement>? LegacyLessonExtensionData { get; }

    public TimetableActivity(
        string id,
        string teacherKey,
        SubjectIdentity subject,
        string studentsLabel,
        RoomIdentity room,
        TimetableSpan span,
        TeacherIdentity? teacher = null,
        IReadOnlyList<StudentGroupReference>? studentGroups = null,
        ActivitySourceMetadata? sourceMetadata = null,
        Dictionary<string, JsonElement>? extensionData = null,
        Dictionary<string, JsonElement>? legacyLessonExtensionData = null)
    {
        Id = string.IsNullOrWhiteSpace(id) ? Guid.NewGuid().ToString("N") : id.Trim();
        TeacherKey = (teacherKey ?? string.Empty).Trim();
        Subject = subject ?? throw new ArgumentNullException(nameof(subject));
        StudentsLabel = (studentsLabel ?? string.Empty).Trim();
        Room = room ?? RoomIdentity.Unassigned;
        Span = span ?? throw new ArgumentNullException(nameof(span));
        Teacher = teacher;
        SourceMetadata = sourceMetadata ?? ActivitySourceMetadata.None;
        ExtensionData = extensionData;
        LegacyLessonExtensionData = legacyLessonExtensionData;

        var groups = studentGroups ?? StudentGroupReference.ParseAll(StudentsLabel);
        StudentGroups = groups;
        Classes = groups.Select(g => g.ClassName).Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Checks whether this activity and another activity are proven to belong to the same joint activity.
    /// Returns true if and only if both share a confirmed external source activity ID.
    /// Visual adjacency or label equality alone is NEVER considered proof of a joint activity.
    /// </summary>
    public bool IsSameJointActivity(TimetableActivity other)
    {
        ArgumentNullException.ThrowIfNull(other);

        if (SourceMetadata.HasSourceActivityId
            && other.SourceMetadata.HasSourceActivityId
            && string.Equals(SourceMetadata.SourceActivityId, other.SourceMetadata.SourceActivityId, StringComparison.Ordinal))
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// Checks whether this activity shares any student group resource with another activity.
    /// Respects whole-class vs subgroup distinctions: G1 and G2 do not overlap.
    /// </summary>
    public bool OverlapsStudentGroups(TimetableActivity other)
    {
        ArgumentNullException.ThrowIfNull(other);

        foreach (StudentGroupReference thisGroup in StudentGroups)
        {
            foreach (StudentGroupReference otherGroup in other.StudentGroups)
            {
                if (thisGroup.Overlaps(otherGroup))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Creates a copy of this activity with a new span.
    /// </summary>
    public TimetableActivity WithSpan(TimetableSpan newSpan) =>
        new(Id, TeacherKey, Subject, StudentsLabel, Room, newSpan, Teacher, StudentGroups, SourceMetadata, ExtensionData, LegacyLessonExtensionData);

    /// <summary>
    /// Creates a copy of this activity with a new teacher.
    /// </summary>
    public TimetableActivity WithTeacher(string newTeacherKey, TeacherIdentity? newTeacher = null) =>
        new(Id, newTeacherKey, Subject, StudentsLabel, Room, Span, newTeacher, StudentGroups, SourceMetadata, ExtensionData, LegacyLessonExtensionData);

    /// <summary>
    /// Creates a copy of this activity with a new room.
    /// </summary>
    public TimetableActivity WithRoom(RoomIdentity newRoom) =>
        new(Id, TeacherKey, Subject, StudentsLabel, newRoom, Span, Teacher, StudentGroups, SourceMetadata, ExtensionData, LegacyLessonExtensionData);

    public override string ToString() =>
        $"Activity[{Id}]: {TeacherKey} | {Subject.SubjectName} | {StudentsLabel} | {Room} | {Span}";
}
