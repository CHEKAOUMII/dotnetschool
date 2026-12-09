// Pencil2 — M3/M4 stage rules + grades (package rules-grades-core).
// Edit validation mirrors main/repos/stage-rules.js normalization guards:
// coefficient 1–20, exam count 1–12, weights sum to 10000 bps, reason required,
// writes target the active revision only (INVALID_RULE_VERSION otherwise).
using Pencil2.Domain.Grading;

namespace Pencil2.Application.StageRules;

public sealed class CoefficientEdit
{
    public string CycleCode { get; set; } = string.Empty;
    public string? LevelCode { get; set; }
    public string? StreamCode { get; set; }
    public string? SubjectCode { get; set; }
    public int Coefficient { get; set; }
}

public sealed class ExamCountEdit
{
    public string CycleCode { get; set; } = string.Empty;
    public string? LevelCode { get; set; }
    public string? SubjectCode { get; set; }
    public int ExamCount { get; set; }
}

public sealed class SubjectWeightEdit
{
    public string CycleCode { get; set; } = string.Empty;
    public string? LevelCode { get; set; }
    public string? SubjectCode { get; set; }
    public int ExamWeightBps { get; set; }
    public int ActivityWeightBps { get; set; }
}

public sealed class RuleSaveRequest
{
    public string SchoolYear { get; set; } = string.Empty;
    public string? Reason { get; set; }
    public string? Actor { get; set; }
    public List<CoefficientEdit> Coefficients { get; } = new();
    public List<ExamCountEdit> ExamCounts { get; } = new();
    public List<SubjectWeightEdit> Weights { get; } = new();
}

/// <summary>Validation for rule-set edits (ported guards; persistence via IStageRuleSetStore).</summary>
public static class StageRuleEditing
{
    public const int MinCoefficient = 1;
    public const int MaxCoefficient = 20;
    public const int MinExamCount = 1;
    public const int MaxExamCount = 12;
    public const int WeightTotalBps = 10000;

    /// <summary>Default exam counts seeded with level '*' (main/db/exam-count-defaults.js).</summary>
    public static readonly IReadOnlyList<(string Subject, int Count)> DefaultExamCounts =
        new (string, int)[]
        {
            ("الرياضيات", 3),
            ("الفيزياء والكيمياء", 3),
            ("علوم الحياة والأرض", 2),
            ("اللغة العربية", 2),
            ("اللغة الفرنسية", 4),
            ("الفلسفة", 2),
            ("التاريخ والجغرافيا", 2),
            ("التربية الإسلامية", 2),
            ("الاجتماعيات", 2),
            ("اللغة الإنجليزية", 2),
            ("اللغة الأجنبية الثانية", 2),
            ("المعلوميات", 2),
            ("التربية البدنية", 2),
            ("الاقتصاد العام والإحصاء", 2),
            ("المحاسبة والرياضيات المالية", 2),
        };

    /// <summary>Returns the first blocking error code, or null when the request is valid.</summary>
    public static string? Validate(RuleSaveRequest request, StageRuleSet? target)
    {
        if (request is null
            || string.IsNullOrWhiteSpace(request.SchoolYear)
            || (request.Coefficients.Count == 0 && request.ExamCounts.Count == 0 && request.Weights.Count == 0))
        {
            return StageRuleErrorCodes.RulesInputInvalid;
        }

        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            return StageRuleErrorCodes.ReasonRequired;
        }

        if (target is not { IsActive: true })
        {
            return StageRuleErrorCodes.InvalidRuleVersion;
        }

        foreach (var edit in request.Coefficients)
        {
            if (!CycleCodes.IsKnown(edit.CycleCode?.Trim())
                || string.IsNullOrWhiteSpace(edit.SubjectCode))
            {
                return StageRuleErrorCodes.RulesInputInvalid;
            }

            if (edit.Coefficient is < MinCoefficient or > MaxCoefficient)
            {
                return StageRuleErrorCodes.CoefficientOutOfRange;
            }
        }

        foreach (var edit in request.ExamCounts)
        {
            if (!CycleCodes.IsKnown(edit.CycleCode?.Trim())
                || string.IsNullOrWhiteSpace(edit.SubjectCode))
            {
                return StageRuleErrorCodes.RulesInputInvalid;
            }

            if (edit.ExamCount is < MinExamCount or > MaxExamCount)
            {
                return StageRuleErrorCodes.ExamCountOutOfRange;
            }
        }

        foreach (var edit in request.Weights)
        {
            if (!CycleCodes.IsKnown(edit.CycleCode?.Trim())
                || string.IsNullOrWhiteSpace(edit.SubjectCode))
            {
                return StageRuleErrorCodes.RulesInputInvalid;
            }

            if (edit.ExamWeightBps < 0 || edit.ActivityWeightBps < 0
                || edit.ExamWeightBps + edit.ActivityWeightBps != WeightTotalBps)
            {
                return StageRuleErrorCodes.SubjectWeightOutOfRange;
            }
        }

        return null;
    }
}
