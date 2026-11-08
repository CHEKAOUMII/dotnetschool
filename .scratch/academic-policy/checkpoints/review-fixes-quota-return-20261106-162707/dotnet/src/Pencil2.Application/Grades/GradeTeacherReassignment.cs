namespace Pencil2.Application.Grades;

/// <summary>
/// Scoped teacher-identity update request for grade records during timetable redistribution (Ticket 08).
/// Updates ONLY teacher metadata (teacher ID, teacher name, teacher resolution) for matching
/// records. NEVER touches student grades, marks, absence values, student IDs, or unselected records.
/// </summary>
public sealed record ReassignGradeTeacherRequest(
    string SchoolYear,
    string CycleCode,
    string ClassName,
    string Subject,
    IReadOnlyCollection<string> Semesters,
    int? ExpectedOldTeacherId,
    string? ExpectedOldTeacherName,
    int? NewTeacherId,
    string? NewTeacherName,
    string? NewTeacherResolution = "resolved",
    IReadOnlyCollection<int>? ExpectedGradeIds = null,
    IReadOnlyCollection<string>? AttributableStudentCodes = null);

/// <summary>
/// Result of a scoped grade teacher reassignment.
/// </summary>
public sealed record ReassignGradeTeacherResult(
    int TotalMatched,
    int UpdatedCount,
    IReadOnlyList<int> UpdatedGradeIds);
