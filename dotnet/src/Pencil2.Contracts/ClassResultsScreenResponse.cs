using Pencil2.Application.Grades;
using Pencil2.Application.StageRules;

namespace Pencil2.Contracts;

public sealed record ClassResultsScreenResponse(
    string SchoolYear,
    string CycleCode,
    IReadOnlyList<ComputedStudentResult> Rows,
    CalculationReferenceDateSelection? ReferenceDateSelection,
    string? ReferenceDateLabel,
    bool IsInvalidReferenceDate,
    bool RulesAvailable,
    bool PolicyAvailable,
    bool OfficialExportBlocked,
    RuleSetPayload? RuleSet,
    bool StudentLookupIncomplete,
    bool GradeReadIncomplete,
    bool SectionLevelReadIncomplete,
    IReadOnlyDictionary<string, string> SectionLevels,
    IReadOnlyList<MassarComparisonRosterStudent> ComparisonRoster);
