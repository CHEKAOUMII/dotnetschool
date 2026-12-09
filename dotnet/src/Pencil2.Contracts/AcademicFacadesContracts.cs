namespace Pencil2.Contracts;

/// <summary>Coarse paged teachers list response scoped to the active cycle and school year.</summary>
public sealed record TeachersListPageResponse(
    string CycleCode,
    string SchoolYear,
    int Page,
    int PageSize,
    int TotalCount,
    IReadOnlyList<TeacherListItemDto> Items);

/// <summary>Teacher summary row projected for the teachers list facade.</summary>
public sealed record TeacherListItemDto(
    long Id,
    string FullName,
    string? Ppr,
    string? SubjectName,
    string? FunctionName,
    bool IsActive,
    int AssignmentCount);

/// <summary>Coarse daily staff attendance screen payload scoped to the active cycle, school year, and date.</summary>
public sealed record StaffAttendanceScreenResponse(
    string CycleCode,
    string SchoolYear,
    DateOnly Date,
    IReadOnlyList<StaffAttendanceEntryDto> Entries,
    int TotalTeachers,
    int RecordedCount);

/// <summary>Single daily staff attendance entry aligned with <c>StaffAttendanceRecord</c>.</summary>
public sealed record StaffAttendanceEntryDto(
    long Id,
    long? TeacherId,
    string TeacherName,
    string? Status,
    string? Reason,
    double? Hours,
    string? Notes);

/// <summary>Coarse grades sheet overview payload scoped to the active cycle, school year, section, and semester.</summary>
public sealed record GradesSheetOverviewResponse(
    string CycleCode,
    string SchoolYear,
    string Section,
    int Semester,
    IReadOnlyList<GradeSheetRowDto> Rows,
    int TotalStudents,
    int RecordedMarksCount);

/// <summary>Single student assessment cell aligned with <c>GradeRecord</c> and <c>Student</c>.</summary>
public sealed record GradeSheetRowDto(
    long StudentId,
    string StudentCode,
    string StudentFullName,
    string SubjectName,
    string AssessmentKey,
    double? Score,
    bool IsAbsent,
    bool IsJustifiedAbsence);
