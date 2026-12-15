namespace Pencil2.Contracts;

/// <summary>
/// Sections, subjects, and semesters that actually have roster or grade-record rows
/// for one education cycle and data school year. <see cref="DefaultSheet"/> is set only
/// when that scope has exactly one section and at least one recorded semester, so the
/// desktop can paint the overview in the same response.
/// </summary>
public sealed record GradeSheetOverviewScopeResponse(
    string CycleCode,
    string SchoolYear,
    IReadOnlyList<GradeSheetSectionOptionDto> Sections,
    IReadOnlyList<GradeSheetSubjectOptionDto> Subjects,
    IReadOnlyList<GradeSheetSemesterOptionDto> Semesters,
    GradesSheetOverviewResponse? DefaultSheet);

/// <summary>Teaching section present for the scoped cycle and data school year.</summary>
public sealed record GradeSheetSectionOptionDto(string Code, string Label, int StudentCount);

/// <summary>Subject present on at least one grade record in the scoped cycle and year.</summary>
public sealed record GradeSheetSubjectOptionDto(string Code, string Label, int RecordedMarksCount);

/// <summary>Semester 1 or 2 present on at least one grade record in the scoped cycle and year.</summary>
public sealed record GradeSheetSemesterOptionDto(int Semester, string Label, int RecordedMarksCount);

/// <summary>Headers copied from the active pilot session for one grade-sheet overview request.</summary>
public sealed record GradeSheetOverviewCallScope(
    string? SessionToken,
    string? CycleCode,
    string? SchoolYear,
    string AppVersion)
{
    /// <summary>Normalized tenant login code (<c>X-School-Code</c>); null in single-school mode.</summary>
    public string? SchoolCode { get; init; }
}
