using Pencil2.Application.StageRules;

namespace Pencil2.Application.Grades;

public static class PeriodicGradeSheetConstants
{
    public const string PageId = "periodic-grade-sheets";
    public const int MinExamCount = StageRuleEditing.MinExamCount;
    public const int MaxExamCount = StageRuleEditing.MaxExamCount;
    public const string Semester1 = "1";
    public const string Semester2 = "2";
}

public sealed record PeriodicSectionOption(
    string SectionCode,
    string Label,
    string? LevelCode,
    string? StreamCode)
{
    public string? LevelLabel { get; init; }
}

public sealed record PeriodicTimetableOption(int TeacherId, string SectionCode, string? SubjectCode);

public sealed record PeriodicSubjectOption(
    string SubjectCode,
    string Label);

public sealed record PeriodicTeacherOption(
    int TeacherId,
    string FullName,
    string? Ppr,
    string? Subject);

public sealed record PeriodicTeachingAssignmentOption(
    int AssignmentId,
    int TeacherId,
    string TeacherName,
    string? TeacherPpr,
    string Section,
    string? LevelCode,
    string? SubjectCode,
    string SubjectLabel,
    string Confidence)
{
    public string DisplayLabel => $"{SubjectLabel} — {TeacherName}";
}

public sealed record PeriodicExamCountSuggestion(
    bool HasRule,
    int? SuggestedExamCount,
    string? Source,
    string? ErrorCode,
    string? Message);

public sealed record PeriodicGradeSheetStudentRow(
    int OrderNumber,
    string StudentCode,
    string FullName,
    string? FamilyName,
    string Section);

public sealed record PeriodicGradeSheetColumn(
    string Key,
    string Header,
    bool IsActivityColumn);

public sealed record PeriodicGradeSheetOptions(
    string SchoolYear,
    string CycleCode,
    string CycleLabel,
    IReadOnlyList<PeriodicSectionOption> Sections,
    IReadOnlyList<PeriodicSubjectOption> Subjects,
    IReadOnlyList<PeriodicTeacherOption> Teachers,
    IReadOnlyList<PeriodicTeachingAssignmentOption> Assignments)
{
    public IReadOnlyList<PeriodicTimetableOption> TimetableOptions { get; init; } = [];
}

public sealed record PeriodicGradeSheetRequest
{
    public string SchoolYear { get; init; } = string.Empty;
    public string? CycleCode { get; init; }
    public string Section { get; init; } = string.Empty;
    public string Semester { get; init; } = PeriodicGradeSheetConstants.Semester1;
    public string? SubjectCode { get; init; }
    public string? SubjectLabel { get; init; }
    public int? TeacherId { get; init; }
    public string? TeacherName { get; init; }
    public int? ExamCount { get; init; }
    public bool IncludeIntegratedActivities { get; init; }
    public bool IncludeGuardianSignature { get; init; }
}

public sealed record PeriodicGradeSheetDocumentData
{
    public required string SchoolYear { get; init; }
    public required string CycleCode { get; init; }
    public required string CycleLabel { get; init; }
    public required string Section { get; init; }
    public string? LevelCode { get; init; }
    public string? LevelLabel { get; init; }
    public required string SemesterCode { get; init; }
    public required string SemesterLabel { get; init; }
    public string? SubjectCode { get; init; }
    public string? SubjectLabel { get; init; }
    public int? TeacherId { get; init; }
    public string? TeacherName { get; init; }
    public required int ExamCount { get; init; }
    public required bool IncludeIntegratedActivities { get; init; }
    public required bool IncludeGuardianSignature { get; init; }
    public required bool IsGeneralSheet { get; init; }
    public required PeriodicExamCountSuggestion ExamCountSuggestion { get; init; }
    public string? AssignmentWarning { get; init; }
    public required IReadOnlyList<PeriodicGradeSheetColumn> Columns { get; init; }
    public required IReadOnlyList<PeriodicGradeSheetStudentRow> Students { get; init; }
    public required DateTimeOffset GeneratedAt { get; init; }

    public bool IsEmptyClass => Students.Count == 0;
}

public interface IPeriodicGradeSheetQuery
{
    Task<PeriodicGradeSheetOptions> LoadOptionsAsync(string schoolYear, CancellationToken ct = default);

    Task<PeriodicExamCountSuggestion> SuggestExamCountAsync(
        string schoolYear, string section, string? subjectCodeOrLabel, CancellationToken ct = default);

    Task<PeriodicGradeSheetDocumentData> BuildSheetAsync(
        PeriodicGradeSheetRequest request, CancellationToken ct = default);
}

/// <summary>
/// Read-only port for active teaching assignments in a school year and cycle.
/// </summary>
public interface IPeriodicTeachingAssignmentReader
{
    Task<IReadOnlyList<PeriodicTeachingAssignmentOption>> ListActiveByYearAndCycleAsync(
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default);
}

/// <summary>
/// Exports a blank periodic grade worksheet template to Excel (.xlsx),
/// preserving Massar codes strictly as text.
/// </summary>
public interface IPeriodicGradeSheetExcelExporter
{
    Task ExportAsync(
        PeriodicGradeSheetDocumentData sheet,
        string filePath,
        string? schoolName = null,
        CancellationToken ct = default);
}
