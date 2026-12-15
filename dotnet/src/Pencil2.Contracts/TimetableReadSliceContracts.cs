namespace Pencil2.Contracts;

/// <summary>Canonical scope kinds accepted by the read-only timetable screen slice.</summary>
public static class TimetableReadScopeKinds
{
    public const string Section = "section";
    public const string Teacher = "teacher";
    public const string Room = "room";
}

/// <summary>
/// Single-round-trip read-only timetable screen payload scoped to the active education cycle,
/// session school year, and optional selected section, teacher, or room.
/// </summary>
public sealed record TimetableReadScreenResponse(
    string CycleCode,
    string SchoolYear,
    string ViewKind,
    string? RequestedKey,
    string? ResolvedKey,
    bool HasTimetable,
    int Revision,
    string? GenerationId,
    int TotalTeacherCount,
    int TotalSubjectCount,
    int TotalClassCount,
    IReadOnlyList<string> AvailableSubjects,
    IReadOnlyList<TimetableSectionOptionDto> AvailableSections,
    IReadOnlyList<TimetableTeacherOptionDto> AvailableTeachers,
    IReadOnlyList<ScopedTimetableActivityDto> Activities)
{
    public IReadOnlyList<TimetableRoomOptionDto> AvailableRooms { get; init; } = [];
}

/// <summary>Teaching section available in the scoped cycle and session school year.</summary>
public sealed record TimetableSectionOptionDto(
    string Code,
    string Level);

/// <summary>Teacher available in the scoped timetable document for the active cycle and session school year.</summary>
public sealed record TimetableTeacherOptionDto(
    string Key,
    string SafeDisplayName,
    string DisplayName,
    int? TeacherId,
    string AssignedSections,
    IReadOnlyList<string> SubjectNames,
    IReadOnlyList<string> SubjectCodes);

/// <summary>Room available in the scoped timetable document for the active cycle and session school year.</summary>
public sealed record TimetableRoomOptionDto(
    string Key,
    string Label);

/// <summary>Scoped timetable activity connecting a teacher, subject, student groups, optional room, and span.</summary>
public sealed record ScopedTimetableActivityDto(
    string ActivityId,
    string TeacherKey,
    int? TeacherId,
    string TeacherDisplayName,
    string? SubjectCode,
    string SubjectName,
    string StudentsLabel,
    IReadOnlyList<ScopedStudentGroupDto> StudentGroups,
    IReadOnlyList<ScopedStudentGroupDto> MatchedStudentGroups,
    IReadOnlyList<string>? JointSections,
    string? RoomLabel,
    string Day,
    int DayIndex,
    string Period,
    string StartSlot,
    int StartPeriodIndex,
    int Duration,
    string? SourceActivityId);

/// <summary>Canonical and source-evidenced student group participating in a timetable activity.</summary>
public sealed record ScopedStudentGroupDto(
    string ClassName,
    string? Subgroup,
    string FormattedLabel,
    string OriginalLabel);

/// <summary>Explicit per-request session headers copied from the active pilot session.</summary>
public sealed record TimetableReadSliceCallScope(
    string? SessionToken,
    string? CycleCode,
    string? SchoolYear,
    string AppVersion)
{
    /// <summary>Normalized tenant login code (<c>X-School-Code</c>); null in single-school mode.</summary>
    public string? SchoolCode { get; init; }
}
