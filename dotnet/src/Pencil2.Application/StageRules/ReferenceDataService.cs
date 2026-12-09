// Task 6: reference-data port (stage rules + lookup labels) consumed by the
// reference-data page and implemented by Infrastructure (EfReferenceDataService).
// Every write is role-gated (IRuleEditAuthorizer) and reason-gated; the service
// owns the custom-vs-official merge and the rule_change_log audit trail.
using Pencil2.Domain.Grading;

namespace Pencil2.Application.StageRules;

/// <summary>Outcome of one reference-data write; <see cref="ErrorCode"/> is a StageRuleErrorCodes value.</summary>
public sealed record RuleEditResult(bool Ok, string? ErrorCode = null, string? Message = null);

/// <summary>Coefficient rule row for display: official + custom + effective value.</summary>
public sealed record CoefficientRuleView(
    string CycleCode,
    string LevelCode,
    string StreamCode,
    string SubjectCode,
    string SubjectLabel,
    int? OfficialCoefficient,
    int? CustomCoefficient,
    int? EffectiveCoefficient,
    string? Source,
    bool IsDrifted);

/// <summary>Exam-count rule row for display: official + custom + effective value.</summary>
public sealed record ExamCountRuleView(
    string CycleCode,
    string LevelCode,
    string SubjectCode,
    string SubjectLabel,
    int? OfficialExamCount,
    int? CustomExamCount,
    int? EffectiveExamCount,
    string? Source,
    bool IsDrifted);

/// <summary>Subject-weight rule row for display (basis points), official + custom + effective.</summary>
public sealed record SubjectWeightRuleView(
    string CycleCode,
    string LevelCode,
    string SubjectCode,
    string SubjectLabel,
    int? OfficialExamWeightBps,
    int? OfficialActivityWeightBps,
    int? CustomExamWeightBps,
    int? CustomActivityWeightBps,
    int? EffectiveExamWeightBps,
    int? EffectiveActivityWeightBps,
    string? Source,
    bool IsDrifted);

/// <summary>
/// One missing-rule gap for a (level, stream) context; <see cref="Kind"/> is a
/// <see cref="MissingRuleKinds"/> value. <see cref="Subjects"/> lists the subjects
/// that lack the rule (null for a "coefficient" gap: the context has no coefficient at all).
/// </summary>
public sealed record MissingRuleView(
    string CycleCode,
    string LevelCode,
    string StreamCode,
    string Kind,
    IReadOnlyList<ReferenceDataSubjectOption>? Subjects = null);

/// <summary>Kinds of missing-rule gaps reported by <see cref="IReferenceDataService.GetMissingRulesAsync"/>.</summary>
public static class MissingRuleKinds
{
    /// <summary>No coefficient row resolves for the (level, stream) context.</summary>
    public const string Coefficient = "coefficient";

    /// <summary>A subject with a coefficient has no weight row for the level or '*'.</summary>
    public const string Weight = "weight";

    /// <summary>A subject with a coefficient has no exam count for the level or '*'.</summary>
    public const string ExamCount = "exam_count";
}

/// <summary>One lookup label with its official and custom value.</summary>
public sealed record LookupLabelView(
    string TableName,
    string Code,
    string? CycleCode,
    string OfficialLabel,
    string? CustomLabel,
    string EffectiveLabel,
    bool IsCustom);

/// <summary>One rule_change_log row.</summary>
public sealed record RuleChangeLogView(
    int Id,
    DateTime ChangedAt,
    string ChangedBy,
    string TableName,
    int? RuleSetId,
    string EntityKey,
    string Action,
    string? OldValue,
    string? NewValue,
    string? Reason,
    string? MemoRef);

/// <summary>Cycle/level/stream/subject dropdowns for one cycle (wildcards excluded).</summary>
public sealed record ReferenceDataCatalogs(
    IReadOnlyList<ReferenceDataOption> Cycles,
    IReadOnlyList<ReferenceDataOption> Levels,
    IReadOnlyList<ReferenceDataOption> Streams,
    IReadOnlyList<ReferenceDataSubjectOption> Subjects);

/// <summary>Catalog option (code + Arabic label); '*' sentinels are never returned.</summary>
public sealed record ReferenceDataOption(string Code, string Label);

/// <summary>Subject catalog option (code + Arabic label).</summary>
public sealed record ReferenceDataSubjectOption(string Code, string Label);

/// <summary>Role gate for reference-data writes (App-side implementation over SessionContext).</summary>
public interface IRuleEditAuthorizer
{
    bool CanEditRules { get; }
}

public interface IReferenceDataReader
{
    Task<ReferenceDataCatalogs> GetCatalogsAsync(string cycleCode, CancellationToken ct = default);

    Task<IReadOnlyList<CoefficientRuleView>> GetCoefficientsAsync(
        string schoolYear, string cycleCode, string? levelCode, string? streamCode, CancellationToken ct = default);

    Task<IReadOnlyList<ExamCountRuleView>> GetExamCountsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);

    Task<IReadOnlyList<SubjectWeightRuleView>> GetWeightsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);

    Task<IReadOnlyList<MissingRuleView>> GetMissingRulesAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);

    Task<IReadOnlyList<LookupLabelView>> GetLabelsAsync(string cycleCode, CancellationToken ct = default);

    Task<IReadOnlyList<RuleChangeLogView>> GetChangeLogAsync(int limit = 200, CancellationToken ct = default);
}

/// <summary>Reference-data read/write port (custom overrides and resets).</summary>
public interface IReferenceDataService : IReferenceDataReader
{
    Task<RuleEditResult> UpsertCustomCoefficientAsync(
        string schoolYear, CoefficientEdit edit, string? reason, string? memoRef, CancellationToken ct = default);

    Task<RuleEditResult> UpsertCustomExamCountAsync(
        string schoolYear, ExamCountEdit edit, string? reason, string? memoRef, CancellationToken ct = default);

    Task<RuleEditResult> UpsertCustomWeightAsync(
        string schoolYear, SubjectWeightEdit edit, string? reason, string? memoRef, CancellationToken ct = default);

    Task<RuleEditResult> ResetCoefficientToOfficialAsync(
        string schoolYear, string cycleCode, string levelCode, string streamCode, string subjectCode,
        string? reason, string? memoRef, CancellationToken ct = default);

    Task<RuleEditResult> ResetExamCountToOfficialAsync(
        string schoolYear, string cycleCode, string levelCode, string subjectCode,
        string? reason, string? memoRef, CancellationToken ct = default);

    Task<RuleEditResult> ResetWeightToOfficialAsync(
        string schoolYear, string cycleCode, string levelCode, string subjectCode,
        string? reason, string? memoRef, CancellationToken ct = default);

    Task<RuleEditResult> UpdateLabelAsync(
        string schoolYear, string tableName, string code, string? cycleCode, string labelAr,
        string? reason, string? memoRef, CancellationToken ct = default);

    Task<RuleEditResult> ResetLabelAsync(
        string schoolYear, string tableName, string code, string? cycleCode,
        string? reason, string? memoRef, CancellationToken ct = default);
}

/// <summary>Canonical table names used by the port and rule_change_log.</summary>
public static class ReferenceDataTables
{
    public const string Coefficients = "subject_coefficients";
    public const string ExamCounts = "exam_count_rules";
    public const string Weights = "subject_weight_rules";
    public const string Levels = "education_levels";
    public const string Streams = "stream_master";
    public const string Subjects = "education_subjects";

    public static readonly IReadOnlyList<string> CatalogTables = [Levels, Streams, Subjects];

    public static bool IsCatalogTable(string? tableName) =>
        tableName is not null && CatalogTables.Contains(tableName, StringComparer.Ordinal);
}

/// <summary>
/// Canonical reference-data education levels belonging to each education cycle.
/// Keeps section-derived track rows (e.g. TCSF, 1BACSH, 2BACSPF created for the
/// sections.level_code FK) and cross-cycle level codes out of reference-data
/// catalogs, grids, missing-rule contexts, and rule-package validation.
/// </summary>
public static class ReferenceDataCycleLevels
{
    private static readonly Dictionary<string, HashSet<string>> LevelsByCycle =
        new(StringComparer.Ordinal)
        {
            [CycleCodes.Primary] = new(["1AP", "2AP", "3AP", "4AP", "5AP", "6AP"], StringComparer.OrdinalIgnoreCase),
            [CycleCodes.Collegial] = new(["1APIC", "2APIC", "3APIC"], StringComparer.OrdinalIgnoreCase),
            [CycleCodes.Qualifiant] = new(["TC", "1BAC", "2BAC"], StringComparer.OrdinalIgnoreCase),
        };

    public static bool BelongsToCycle(string? cycleCode, string? levelCode, bool allowWildcard = false)
    {
        if (string.IsNullOrWhiteSpace(cycleCode) || string.IsNullOrWhiteSpace(levelCode))
        {
            return false;
        }

        string cycle = cycleCode.Trim();
        string level = levelCode.Trim();
        if (allowWildcard && string.Equals(level, "*", StringComparison.Ordinal))
        {
            return CycleCodes.IsKnown(cycle);
        }

        return LevelsByCycle.TryGetValue(cycle, out HashSet<string>? allowed)
            && allowed.Contains(level);
    }

    public static bool StreamBelongsToLevel(string? cycleCode, string? levelCode, string? streamCode)
    {
        if (string.IsNullOrWhiteSpace(cycleCode) || string.IsNullOrWhiteSpace(streamCode))
        {
            return false;
        }

        string cycle = cycleCode.Trim();
        string stream = streamCode.Trim();
        if (string.Equals(stream, "*", StringComparison.Ordinal))
        {
            return CycleCodes.IsKnown(cycle);
        }

        if (!string.Equals(cycle, CycleCodes.Qualifiant, StringComparison.Ordinal))
        {
            return false;
        }

        string level = (levelCode ?? string.Empty).Trim();
        if (level.Length == 0 || string.Equals(level, "*", StringComparison.Ordinal))
        {
            return LevelsByCycle[CycleCodes.Qualifiant]
                .Any(prefix => stream.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        }

        return BelongsToCycle(cycle, level)
            && stream.StartsWith(level, StringComparison.OrdinalIgnoreCase);
    }
}
