namespace Pencil2.Application.Timetable;

/// <summary>
/// Model representing a pending grade synchronization intention to be held in workspace
/// until commit or cancel/undo.
/// </summary>
public sealed record TimetableGradeSyncIntent(
    string Id,
    string ClassName,
    string SubjectCode,
    string OldTeacherKey,
    string NewTeacherKey,
    IReadOnlyList<int> Semesters,
    int RecordsCount,
    DateTimeOffset Timestamp,
    string? SubjectName = null,
    string? OldTeacherName = null,
    string? NewTeacherName = null,
    string? Details = null,
    int? OldTeacherId = null,
    int? NewTeacherId = null,
    IReadOnlyList<int>? PreviewedGradeIds = null,
    IReadOnlyList<string>? AttributableStudentCodes = null,
    bool IsSubgroupExcluded = false,
    string? ExclusionReason = null)
{
    public static TimetableGradeSyncIntent Create(
        string className,
        string subjectCode,
        string oldTeacherKey,
        string newTeacherKey,
        IReadOnlyList<int> semesters,
        int recordsCount,
        string? subjectName = null,
        string? oldTeacherName = null,
        string? newTeacherName = null,
        string? details = null,
        int? oldTeacherId = null,
        int? newTeacherId = null,
        IReadOnlyList<int>? previewedGradeIds = null,
        IReadOnlyList<string>? attributableStudentCodes = null,
        bool isSubgroupExcluded = false,
        string? exclusionReason = null) =>
        new(
            Guid.NewGuid().ToString("N"),
            className ?? string.Empty,
            subjectCode ?? string.Empty,
            oldTeacherKey ?? string.Empty,
            newTeacherKey ?? string.Empty,
            semesters ?? [],
            recordsCount,
            DateTimeOffset.UtcNow,
            subjectName,
            oldTeacherName,
            newTeacherName,
            details,
            oldTeacherId,
            newTeacherId,
            previewedGradeIds,
            attributableStudentCodes,
            isSubgroupExcluded,
            exclusionReason);
}
