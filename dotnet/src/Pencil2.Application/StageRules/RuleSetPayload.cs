// Pencil2 — M3/M4 stage rules + grades (package rules-grades-core).
// Payload shape mirrors normalizeRuleSetPayload in js/cc-rules.js.
using Pencil2.Domain.Grading;

namespace Pencil2.Application.StageRules;

/// <summary>Active rule-set payload handed to the engines (ruleSet + rows).</summary>
public sealed class RuleSetPayload
{
    public StageRuleSet? RuleSet { get; set; }
    public IReadOnlyList<CoefficientRuleRow> Coefficients { get; set; } = Array.Empty<CoefficientRuleRow>();
    public IReadOnlyList<ExamCountRuleRow> ExamCounts { get; set; } = Array.Empty<ExamCountRuleRow>();
    public IReadOnlyList<SubjectWeightRuleRow> Weights { get; set; } = Array.Empty<SubjectWeightRuleRow>();
    public CalculationPolicy? CalculationPolicy { get; set; }
    public string? ReferencePreviewLabel { get; init; }

    public bool HasActiveSet => RuleSet is not null;
    public bool HasGradingRules => HasActiveSet || ReferencePreviewLabel is not null;
}

/// <summary>Port for loading the active rule set (implemented by Infrastructure).</summary>
public interface IStageRuleSetStore
{
    Task<RuleSetPayload?> GetActiveAsync(string schoolYear, string cycleCode, CancellationToken ct = default);

    Task<RuleSetPayload?> GetForCalculationAsync(
        string schoolYear, string cycleCode, DateOnly referenceDate, CancellationToken ct = default);

    Task<RuleSetPayload?> GetForPreviewAsync(
        string schoolYear, string cycleCode, DateOnly referenceDate, CancellationToken ct = default) =>
        GetForCalculationAsync(schoolYear, cycleCode, referenceDate, ct);
}
