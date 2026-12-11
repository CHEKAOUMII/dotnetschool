// Pencil2 — M3/M4 stage rules + grades (package rules-grades-core).
// Resolution precedence mirrors specs/029 contracts/resolver.md + js/cc-rules.js:
// coefficients 4-step (exact → stream '*' → level '*' → level '*' + stream '*'),
// exam counts 2-step (exact level → level '*'), weights exact (cycle, subject).
// Deleted Slice-2 cycle '*' fallback is NOT implemented. Custom beats official
// within one key. Missing cycle or rule set → RULES_UNAVAILABLE; no row at any
// step → MISSING_RULE. No silent fallback to constants, ever.
using Pencil2.Application.Grades;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.StageRules;

public sealed record CoefficientResolution(
    bool Ok, string? Code, int Coefficient, string? Source, GradingContext Details, StageRuleError? Error = null);

public sealed record ExamCountResolution(
    bool Ok, string? Code, int ExamCount, string? Source, GradingContext Details, StageRuleError? Error = null);

public sealed record WeightsResolution(
    bool Ok, string? Code, double ExamWeight, double ActivityWeight, string? Source);

/// <summary>Pure stage-rule resolution engines (golden-testable, no I/O).</summary>
public static class StageRuleResolver
{
    public static CoefficientResolution ResolveCoefficient(
        string? subjectName, string? branch, GradingContextInput? input)
    {
        string normalized = SubjectAveraging.NormalizeSubjectName(subjectName);
        var details = GradingContextBuilder.Build(subjectName, normalized, branch, input);
        var payload = input?.RuleSet;
        if (details.CycleCode is null || payload is not { HasGradingRules: true })
        {
            return FailCoefficient(details);
        }

        string? subjectCode = details.SubjectCode ?? SubjectCatalog.ResolveCode(normalized);
        details = details with { SubjectCode = subjectCode };
        if (subjectCode is null)
        {
            return MissingCoefficient(details);
        }

        var key = (Cycle: details.CycleCode, Level: details.LevelCode, Stream: details.StreamCode, Subject: subjectCode);
        var steps = new (string? Level, string? Stream)[]
        {
            (key.Level, key.Stream),
            (key.Level, "*"),
            ("*", key.Stream),
            ("*", "*"),
        };

        foreach (var step in steps)
        {
            var hit = Best(payload.Coefficients.Where(row =>
                Eq(row.CycleCode, key.Cycle, ignoreCase: false)
                && Eq(row.LevelCode, step.Level, ignoreCase: false)
                && Eq(row.StreamCode, step.Stream, ignoreCase: true)
                && Eq(row.SubjectCode, key.Subject, ignoreCase: true)), row => row.Source);
            if (hit is not null)
            {
                return new CoefficientResolution(true, null, hit.Coefficient,
                    payload.ReferencePreviewLabel ?? hit.Source.ToResultLabel(), details);
            }
        }

        return MissingCoefficient(details);
    }

    public static ExamCountResolution ResolveExamCount(
        string? subjectName, string? branch, GradingContextInput? input)
    {
        string normalized = SubjectAveraging.NormalizeSubjectName(subjectName);
        var details = GradingContextBuilder.Build(subjectName, normalized, branch, input);
        var payload = input?.RuleSet;
        if (details.CycleCode is null || payload is not { HasGradingRules: true })
        {
            var error = Unavailable(details);
            return new ExamCountResolution(false, error.Code, 0, null, details, error);
        }

        string? subjectCode = details.SubjectCode ?? SubjectCatalog.ResolveCode(normalized);
        details = details with { SubjectCode = subjectCode };
        if (subjectCode is null)
        {
            var missing = Missing(details);
            return new ExamCountResolution(false, missing.Code, 0, null, details, missing);
        }

        foreach (string? level in new[] { details.LevelCode, "*" })
        {
            var hit = Best(payload.ExamCounts.Where(row =>
                Eq(row.CycleCode, details.CycleCode, ignoreCase: false)
                && Eq(row.LevelCode, level, ignoreCase: false)
                && Eq(row.SubjectCode, subjectCode, ignoreCase: true)), row => row.Source);
            if (hit is not null)
            {
                return new ExamCountResolution(true, null, hit.ExamCount,
                    payload.ReferencePreviewLabel ?? hit.Source.ToResultLabel(), details);
            }
        }

        var error2 = Missing(details);
        return new ExamCountResolution(false, error2.Code, 0, null, details, error2);
    }

    public static WeightsResolution ResolveWeights(string? subjectName, GradingContextInput? input) =>
        ResolveWeights(subjectName, branch: null, input);

    public static WeightsResolution ResolveWeights(string? subjectName, string? branch, GradingContextInput? input)
    {
        var payload = input?.RuleSet;
        if (payload is not { HasGradingRules: true })
        {
            return new WeightsResolution(false, StageRuleErrorCodes.RulesUnavailable, 0, 0, null);
        }

        string normalized = SubjectAveraging.NormalizeSubjectName(subjectName);
        var details = GradingContextBuilder.Build(
            subjectName,
            normalized,
            branch ?? input?.StreamCode ?? input?.Stream,
            input);
        string? cycleCode = details.CycleCode;
        if (string.IsNullOrEmpty(cycleCode))
        {
            return new WeightsResolution(false, StageRuleErrorCodes.RulesUnavailable, 0, 0, null);
        }

        string? subjectCode = details.SubjectCode ?? SubjectCatalog.ResolveCode(normalized);
        if (subjectCode is null)
        {
            return new WeightsResolution(false, StageRuleErrorCodes.MissingRule, 0, 0, null);
        }

        IEnumerable<string> steps = string.IsNullOrWhiteSpace(details.LevelCode)
            ? ["*"]
            : [details.LevelCode.Trim(), "*"];

        SubjectWeightRuleRow? hit = null;
        foreach (string level in steps)
        {
            hit = Best(payload.Weights.Where(row =>
                string.Equals(row.SubjectCode, subjectCode, StringComparison.OrdinalIgnoreCase)
                && string.Equals(row.CycleCode, cycleCode, StringComparison.Ordinal)
                && Eq(string.IsNullOrWhiteSpace(row.LevelCode) ? "*" : row.LevelCode, level, ignoreCase: false)),
                row => row.Source);
            if (hit is not null)
            {
                break;
            }
        }

        if (hit is null)
        {
            return new WeightsResolution(false, StageRuleErrorCodes.MissingRule, 0, 0, null);
        }

        string source = payload.ReferencePreviewLabel ?? hit.Source.ToResultLabel();
        return new WeightsResolution(true, null, hit.ExamWeightBps / 10000.0, hit.ActivityWeightBps / 10000.0, source);
    }

    private static T? Best<T>(IEnumerable<T> matches, Func<T, RuleSource> sourceOf) where T : class
    {
        T? first = null;
        foreach (var match in matches)
        {
            first ??= match;
            if (sourceOf(match) == RuleSource.Custom)
            {
                return match;
            }
        }

        return first;
    }

    private static bool Eq(string? row, string? dim, bool ignoreCase) =>
        string.Equals((row ?? string.Empty).Trim(), (dim ?? string.Empty).Trim(),
            ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static CoefficientResolution FailCoefficient(GradingContext details)
    {
        var error = Unavailable(details);
        return new CoefficientResolution(false, error.Code, 0, null, details, error);
    }

    private static CoefficientResolution MissingCoefficient(GradingContext details)
    {
        var error = Missing(details);
        return new CoefficientResolution(false, error.Code, 0, null, details, error);
    }

    private static StageRuleError Unavailable(GradingContext details) =>
        new(StageRuleErrorCodes.RulesUnavailable,
            $"لا تتوفر نسخة قواعد فعالة للسنة الدراسية «{OrUnset(details.SchoolYear)}».",
            details);

    private static StageRuleError Missing(GradingContext details) =>
        new(StageRuleErrorCodes.MissingRule,
            $"لا توجد قاعدة معتمدة للمادة «{OrUnset(details.Subject)}» ضمن السلك «{OrUnset(details.CycleLabel)}»، المستوى «{OrUnset(details.LevelLabel)}»، المسلك «{OrUnset(details.StreamLabel)}»، للسنة الدراسية «{OrUnset(details.SchoolYear)}».",
            details);

    private static string OrUnset(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "غير محدد" : value;
}
