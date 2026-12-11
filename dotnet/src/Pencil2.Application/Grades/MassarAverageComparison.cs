using Pencil2.Application.StageRules;
using Pencil2.Domain.Common;

namespace Pencil2.Application.Grades;

public interface IMassarAverageWorkbookReader
{
    Task<MassarAverageWorkbook> ReadAsync(string path, CancellationToken ct = default);
}

public sealed record MassarAverageWorkbook(
    string SchoolYear, string CycleCode, int Semester, IReadOnlyList<MassarAverageSheet> Sheets);

public sealed record MassarAverageSheet(
    string Name, string Section, string LevelCode, IReadOnlyList<MassarAverageReferenceRow> Rows);

public sealed record MassarAverageReferenceRow(
    int RowNumber, string StudentCode, string StudentName, double? Average,
    IReadOnlyDictionary<string, double?> SubjectAverages);

public sealed class MassarAverageWorkbookException(string message, Exception? innerException = null)
    : UserFacingException(message, innerException);

public interface IMassarAverageComparisonService
{
    Task<MassarAverageComparisonReport> CompareAsync(
        MassarAverageComparisonRequest request, CancellationToken ct = default);
}

public sealed record MassarAverageComparisonRequest(
    string Path, string SchoolYear, string CycleCode, DateOnly? ReferenceDate = null,
    string? ReferenceDateText = null);

public sealed record MassarAverageComparisonReport(
    string FileName, string SchoolYear, string CycleCode, int Semester,
    string? ReferenceDateLabel, IReadOnlyList<MassarAverageComparisonRow> Rows);

public enum MassarAverageComparisonStatus
{
    Match,
    Difference,
    MissingReference,
    MissingMarks,
    MissingRule,
    StudentNotFound,
    SectionMismatch,
}

public sealed record MassarAverageComparisonRow(
    string StudentCode, string StudentName, string Section, string? LocalSection,
    string? SourceSheet, int? SourceRow, double? AppAverage, double? MassarAverage,
    double? ReconstructedAverage, MassarAverageComparisonStatus Status,
    IReadOnlyList<MassarAverageSubjectComparison> Subjects);

public sealed record MassarAverageSubjectComparison(
    string? SubjectCode, string Subject, double? AppAverage, double? MassarAverage,
    MassarAverageComparisonStatus Status, ClassResultSubjectDetails? Calculation);

public sealed record ClassResultAssessmentDetails(
    GradingContextInput Context, ClassResultTermDetails FirstTerm, ClassResultTermDetails SecondTerm);

public sealed record ClassResultTermDetails(TermAverageResult Result, IReadOnlyList<ClassResultSubjectDetails> Subjects);

public sealed record ClassResultSubjectDetails(
    string? SubjectCode, string Subject, double? Average, string? RuleError,
    IReadOnlyList<ClassResultAssessmentMark> Assessments, int? ExpectedExamCount,
    SubjectWeights? Weights, CoefficientResolution? Coefficient);

public sealed record ClassResultAssessmentMark(string Assessment, double? Mark, bool IsJustifiedAbsence);

public sealed record MassarComparisonRosterStudent(string StudentCode, string StudentName, string? Section, string? LevelCode);
