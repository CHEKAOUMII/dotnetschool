using System.Collections.ObjectModel;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;

namespace Pencil2.Application.Grades;

public sealed record ClassResultsQuery(
    string SchoolYear,
    string CycleCode,
    string? ClassName = null,
    DateOnly? ReferenceDate = null,
    string? ReferenceDateText = null)
{
    public bool IncludeAssessmentDetails { get; init; }
}

public sealed record ZeroAssessment(string Subject, string Semester);

public sealed record AnnualSubjectAverage(string Key, string Subject, string? SubjectCode, double? Average);

public sealed record ComputedStudentResult(
    long? StudentId,
    string StudentCode,
    string StudentName,
    string? Section,
    string? LevelCode,
    StudentStatus? Status,
    double? Term1Average,
    double? Term2Average,
    double? GeneralAverage,
    string Term1Text,
    string Term2Text,
    string GeneralText,
    string? Mention,
    string? Comment,
    string? PassingText,
    ResultMetadata Metadata,
    bool IsIncomplete,
    bool HasGrades,
    IReadOnlyList<string> MissingReasons,
    string InputSnapshotHash)
{
    public IReadOnlyList<ZeroAssessment> ZeroAssessments { get; init; } = [];

    public ClassResultAssessmentDetails? AssessmentDetails { get; init; }
    public IReadOnlyList<AnnualSubjectAverage> AnnualSubjectAverages { get; init; } = [];
}

public sealed record ClassResultsOutput(
    IReadOnlyList<ComputedStudentResult> Rows,
    CalculationReferenceDateSelection? ReferenceDateSelection,
    string? ReferenceDateLabel,
    bool IsInvalidReferenceDate,
    bool RulesAvailable,
    bool PolicyAvailable,
    bool OfficialExportBlocked,
    RuleSetPayload? RuleSet,
    Exception? StudentLookupException,
    Exception? GradeReadException = null)
{
    public IReadOnlyDictionary<string, string> SectionLevels { get; init; } =
        ReadOnlyDictionary<string, string>.Empty;

    public IReadOnlyList<MassarComparisonRosterStudent> ComparisonRoster { get; init; } = [];
    public Exception? SectionLevelReadException { get; init; }
}

public sealed record ClassCohortResultsQuery(
    string SchoolYear,
    string CycleCode,
    string TermCode,
    string? SectionCode = null,
    DateOnly? ReferenceDate = null,
    string? ReferenceDateText = null);

public sealed record ComputedCohortStudentResult(
    ComputedStudentResult Student,
    bool Term1Incomplete,
    bool Term2Incomplete,
    bool HasTerm1Grades,
    bool HasTerm2Grades,
    int GradeCount,
    int? ClassRank,
    int ClassCohortSize,
    bool IsClassTie,
    int? LevelRank,
    int LevelCohortSize,
    bool IsLevelTie,
    bool IsEligibleForOfficialDecision,
    string? IneligibilityReason,
    IReadOnlyList<string> TermMissingReasons,
    string TermInputSnapshotHash);

public sealed record ClassCohortResultsOutput(
    IReadOnlyList<ComputedCohortStudentResult> Rows,
    CalculationReferenceDateSelection? ReferenceDateSelection,
    string? ReferenceDateLabel,
    bool IsInvalidReferenceDate,
    bool RulesAvailable,
    bool PolicyAvailable,
    bool OfficialExportBlocked,
    RuleSetPayload? RuleSet);

/// <summary>
/// Shared results calculation service extracted from GradesResultsViewModel so
/// GradesResults and ClassCouncil consume the exact same averaging, policy,
/// reference-date, export-gate, and unified-exam exclusion rules.
/// </summary>
public interface IGradeGroupedResultsQuery
{
    Task<ClassResultsOutput> ComputeGradeGroupedResultsAsync(
        ClassResultsQuery query,
        CancellationToken ct = default);
}

public interface IClassResultsCalculationService : IGradeGroupedResultsQuery
{
    Task<ClassCohortResultsOutput> ComputeCohortCouncilResultsAsync(
        ClassCohortResultsQuery query,
        CancellationToken ct = default);
}
