namespace Pencil2.Application.Grades;

public static class ContinuousAssessmentMarksPage
{
    public const string Id = "grades-continuous-assessment-marks";
}

public enum ContinuousAssessmentCellKind
{
    Mark,
    JustifiedAbsence,
    Empty,
}

public sealed record ContinuousAssessmentFilterOption(
    string Key,
    string Label,
    string? LevelCode = null)
{
    public string Value => Key;
}

public sealed record ContinuousAssessmentColumn(string Key, string Header);

public sealed record ContinuousAssessmentCell(
    string ColumnKey,
    ContinuousAssessmentCellKind Kind,
    double? Mark,
    string Text);

public sealed record ContinuousAssessmentMarksRow(
    string StudentCode,
    string StudentName,
    IReadOnlyList<ContinuousAssessmentCell> Cells,
    string AverageText,
    double? Average,
    ContinuousAssessmentCellKind AverageKind,
    string? Mention = null,
    string? PassingText = null);

public sealed record ContinuousAssessmentMarksCatalog(
    string SchoolYear,
    string CycleCode,
    IReadOnlyList<ContinuousAssessmentFilterOption> Sections,
    IReadOnlyList<ContinuousAssessmentFilterOption> Subjects,
    bool GradeReadFailed);

public sealed record ContinuousAssessmentMarksSheet(
    bool ReadFailed,
    string StatusText,
    bool RulesAvailable,
    bool ExpectedExamCountAvailable,
    bool ReferenceDateIsDefault,
    string? ReferenceDateText,
    string? LevelNotice,
    IReadOnlyList<ContinuousAssessmentColumn> Columns,
    IReadOnlyList<ContinuousAssessmentMarksRow> Rows)
{
    public string? ReferencePreviewLabel { get; init; }
}

public sealed record ContinuousAssessmentMarksRequest(
    string SchoolYear,
    string SectionKey,
    string Semester,
    string SubjectKey,
    string? RequestedCycleCode = null);

/// <summary>
/// Read-only continuous-assessment marks for one section, term, and subject.
/// The session education cycle is the only cycle the query will read.
/// </summary>
public interface IContinuousAssessmentMarksQuery
{
    Task<ContinuousAssessmentMarksCatalog> GetCatalogAsync(
        string schoolYear, string? sectionKey, CancellationToken ct = default);

    Task<ContinuousAssessmentMarksSheet> GetSheetAsync(
        ContinuousAssessmentMarksRequest request, CancellationToken ct = default);
}

/// <summary>
/// Sort key for the marks grid. Marks stay ahead of justified absence, and
/// justified absence stays ahead of an empty cell, in both directions.
/// </summary>
public static class ContinuousAssessmentMarkOrdering
{
    public const string StudentCodeColumnKey = "StudentCode";
    public const string StudentNameColumnKey = "StudentName";
    public const string AverageColumnKey = "subject-average";

    public static int Compare(
        ContinuousAssessmentCellKind leftKind,
        double? leftMark,
        ContinuousAssessmentCellKind rightKind,
        double? rightMark,
        bool descending)
    {
        int byKind = Rank(leftKind).CompareTo(Rank(rightKind));
        if (byKind != 0 || leftKind != ContinuousAssessmentCellKind.Mark)
        {
            return byKind;
        }

        int byMark = (leftMark ?? double.NegativeInfinity).CompareTo(rightMark ?? double.NegativeInfinity);
        return descending ? -byMark : byMark;
    }

    private static int Rank(ContinuousAssessmentCellKind kind) => kind switch
    {
        ContinuousAssessmentCellKind.Mark => 0,
        ContinuousAssessmentCellKind.JustifiedAbsence => 1,
        _ => 2,
    };
}
