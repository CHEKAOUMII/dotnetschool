// Pencil2 — M3/M4 stage rules + grades (package rules-grades-core).
// Term/student averaging mirrors js/student-averages.js:
// dedup by subject||semester → group by base subject → per-subject averages →
// weighted general average Σ(avg×coef)/Σ(coef). Partition rule: semester == 1
// → term 1, semester == 2 → term 2, everything else excluded from both.
// General rule: both terms → mean, one term → that term, none → null; then
// any general outside [0,20] is nulled.
using Pencil2.Application.StageRules;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.Grades;

public sealed record TermAverageResult(
    bool Ok, double? Value, bool Incomplete, string? Code = null,
    IReadOnlyList<GradingContext>? MissingCoefficients = null, ResultMetadata? Metadata = null);

public sealed record StudentAveragesResult(
    double? Term1, double? Term2, double? General, bool Incomplete, ResultMetadata Metadata);

public sealed record ResultMetadata(
    string Status, bool OfficialExportBlocked, IReadOnlyList<GradingContext> MissingCoefficients, string? Code = null,
    CalculationPolicy? Policy = null, DateOnly? ReferenceDate = null);

public sealed record TermSubjectAverages(
    IReadOnlyDictionary<string, double> Values, bool Incomplete, string? Code);

public static class StudentAverages
{
    public static TermSubjectAverages ComputeTermSubjectAverages(
        IEnumerable<GradeRecord> grades, int semester, string? branch, GradingContextInput? context)
    {
        if (semester is not (1 or 2))
        {
            throw new ArgumentOutOfRangeException(nameof(semester));
        }
        List<GradeRecord> entered = grades.Where(g => TrySemester(g.Semester) == semester && GradeValues.IsGradeEntered(g.Grade)).ToList();
        var (averages, _, code) = BuildSubjectAverages(entered, branch, context);
        return new TermSubjectAverages(averages.ToDictionary(x => x.Subject, x => x.Avg, StringComparer.Ordinal),
            code is not null, code);
    }

    /// <summary>
    /// Combines already computed semester averages: rounded mean of two,
    /// the single available semester, or null when neither has a result.
    /// </summary>
    public static double? ComputeSemesterFirstAnnualAverage(double? term1, double? term2) =>
        (term1, term2) switch
        {
            ({ } t1, { } t2) => GradeValues.Round2((t1 + t2) / 2),
            ({ } t1, null) => GradeValues.Round2(t1),
            (null, { } t2) => GradeValues.Round2(t2),
            _ => null,
        };

    /// <summary>
    /// Computes annual per-subject averages using the shared semester-first
    /// annual averaging policy (<see cref="ComputeSemesterFirstAnnualAverage"/>),
    /// avoiding pooled cross-semester exam/activity weight discrepancies.
    /// </summary>
    public static IReadOnlyDictionary<string, double> ComputeAnnualSubjectAverages(
        IEnumerable<GradeRecord> grades, string? branch, GradingContextInput? context)
    {
        ArgumentNullException.ThrowIfNull(grades);
        IReadOnlyList<GradeRecord> material = grades as IReadOnlyList<GradeRecord> ?? grades.ToList();
        TermSubjectAverages first = ComputeTermSubjectAverages(material, 1, branch, context);
        TermSubjectAverages second = ComputeTermSubjectAverages(material, 2, branch, context);
        var annual = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (string subject in first.Values.Keys.Union(second.Values.Keys, StringComparer.Ordinal))
        {
            double? term1 = first.Values.TryGetValue(subject, out double a) ? a : null;
            double? term2 = second.Values.TryGetValue(subject, out double b) ? b : null;
            if (ComputeSemesterFirstAnnualAverage(term1, term2) is { } combined)
            {
                annual[subject] = combined;
            }
        }

        return annual;
    }

    public static TermAverageResult ComputeTermAverage(
        IEnumerable<GradeRecord> termGrades, string? branch, GradingContextInput? context)
    {
        var entered = (termGrades ?? Enumerable.Empty<GradeRecord>())
            .Where(g => GradeValues.IsGradeEntered(g.Grade))
            .ToList();
        if (entered.Count == 0)
        {
            return new TermAverageResult(true, null, false);
        }

        var (subjectAverages, weightGaps, gapCode) = BuildSubjectAverages(entered, branch, context);
        if (gapCode is not null)
        {
            // A subject with exams AND activities but no official weight split: the
            // term average is incomplete (fail closed), never computed from 75/25.
            return new TermAverageResult(false, null, true, gapCode, weightGaps,
                new ResultMetadata("incomplete", true, weightGaps, gapCode));
        }

        if (subjectAverages.Count == 0)
        {
            return new TermAverageResult(true, null, false);
        }

        var result = ComputeWeightedGeneralAverage(subjectAverages, branch, context);
        return result is { Ok: true, Value: { } value }
            ? result with { Value = GradeValues.Round2(value) }
            : result;
    }

    public static StudentAveragesResult ComputeStudentAverages(
        IEnumerable<GradeRecord> grades, string? branch, GradingContextInput? context)
    {
        var term1 = new List<GradeRecord>();
        var term2 = new List<GradeRecord>();
        foreach (var grade in grades ?? Enumerable.Empty<GradeRecord>())
        {
            if (TrySemester(grade.Semester) is { } semester)
            {
                if (semester == 1)
                {
                    term1.Add(grade);
                }
                else if (semester == 2)
                {
                    term2.Add(grade);
                }
            }
        }

        var result1 = ComputeTermAverage(term1, branch, context);
        var result2 = ComputeTermAverage(term2, branch, context);

        double? general = ComputeSemesterFirstAnnualAverage(result1.Value, result2.Value);
        if (general is { } g && (double.IsNaN(g) || double.IsInfinity(g) || !GradeValues.IsInRange(g)))
        {
            general = null;
        }

        var missing = (result1.MissingCoefficients ?? Array.Empty<GradingContext>())
            .Concat(result2.MissingCoefficients ?? Array.Empty<GradingContext>())
            .ToList();
        bool incomplete = result1.Incomplete || result2.Incomplete || missing.Count > 0;
        string? code = missing.Count > 0
            ? StageRuleErrorCodes.MissingRule
            : (result1.Code ?? result2.Code);
        var policy = context?.RuleSet?.CalculationPolicy;
        DateOnly? refDate = policy?.ReferenceDate;
        var metadata = incomplete
            ? new ResultMetadata("incomplete", true, missing, code, policy, refDate)
            : new ResultMetadata(policy?.IsLegacy == true ? "legacy" : "complete",
                false, Array.Empty<GradingContext>(),
                Policy: policy, ReferenceDate: refDate);

        return new StudentAveragesResult(result1.Value, result2.Value, general, incomplete, metadata);
    }

    public static TermAverageResult ComputeWeightedGeneralAverage(
        IReadOnlyList<(string Subject, double Avg)> subjectAverages, string? branch, GradingContextInput? context)
    {
        if (subjectAverages is null || subjectAverages.Count == 0)
        {
            return new TermAverageResult(true, 0, false, null, Array.Empty<GradingContext>(),
                new ResultMetadata("complete", false, Array.Empty<GradingContext>()));
        }

        var details = GradingContextBuilder.Build(null, null, branch, context);
        var payload = context?.RuleSet;
        if (details.CycleCode is null || payload is not { HasActiveSet: true })
        {
            return new TermAverageResult(false, null, true, StageRuleErrorCodes.RulesUnavailable,
                Array.Empty<GradingContext>(),
                new ResultMetadata("incomplete", true, Array.Empty<GradingContext>(), StageRuleErrorCodes.RulesUnavailable));
        }

        double weighted = 0.0;
        int coeffs = 0;
        var missing = new List<GradingContext>();
        foreach (var (subject, avg) in subjectAverages)
        {
            var resolution = StageRuleResolver.ResolveCoefficient(subject, branch, context);
            if (!resolution.Ok)
            {
                missing.Add(resolution.Details);
                continue;
            }

            weighted += avg * resolution.Coefficient;
            coeffs += resolution.Coefficient;
        }

        if (missing.Count > 0)
        {
            return new TermAverageResult(false, null, true, StageRuleErrorCodes.MissingRule, missing,
                new ResultMetadata("incomplete", true, missing, StageRuleErrorCodes.MissingRule));
        }

        return new TermAverageResult(true, coeffs > 0 ? weighted / coeffs : 0, false,
            null, Array.Empty<GradingContext>(),
            new ResultMetadata("complete", false, Array.Empty<GradingContext>()));
    }

    /// <summary>
    /// Per-subject official averages. A subject whose exam/activity split has no rule
    /// is reported in <c>Gaps</c> (with the resolver code) instead of being averaged.
    /// RULES_UNAVAILABLE wins over MISSING_RULE and carries no per-subject gap list,
    /// matching <see cref="ComputeWeightedGeneralAverage"/>.
    /// </summary>
    private static (List<(string Subject, double Avg)> Averages, List<GradingContext> Gaps, string? Code)
        BuildSubjectAverages(IReadOnlyList<GradeRecord> entered, string? branch, GradingContextInput? context)
    {
        var dedup = new Dictionary<string, GradeRecord>(StringComparer.Ordinal);
        foreach (var grade in entered)
        {
            dedup[$"{(grade.Subject ?? string.Empty).Trim()}||{grade.Semester ?? string.Empty}"] = grade;
        }

        var groups = new Dictionary<string, List<GradeRecord>>(StringComparer.Ordinal);
        foreach (var grade in dedup.Values)
        {
            string subject = SubjectAveraging.NormalizeSubjectName(grade.Subject);
            if (string.IsNullOrEmpty(subject))
            {
                subject = "غير محدد";
            }

            if (!groups.TryGetValue(subject, out var list))
            {
                list = new List<GradeRecord>();
                groups[subject] = list;
            }

            list.Add(grade);
        }

        var averages = new List<(string Subject, double Avg)>(groups.Count);
        var gaps = new List<GradingContext>();
        string? code = null;
        foreach (var (subject, list) in groups)
        {
            SubjectAverageResult result = SubjectAveraging.ComputeOfficialSubjectAverage(
                subject, list.Select(g => ((string?)g.Subject, (object?)g.Grade)), context);
            if (result is { Ok: true, Value: { } value })
            {
                averages.Add((subject, value));
                continue;
            }

            if (result.Code == StageRuleErrorCodes.RulesUnavailable)
            {
                code = StageRuleErrorCodes.RulesUnavailable;
                gaps.Clear();
                continue;
            }

            if (code != StageRuleErrorCodes.RulesUnavailable)
            {
                code = StageRuleErrorCodes.MissingRule;
                gaps.Add(GradingContextBuilder.Build(
                    subject, SubjectAveraging.NormalizeSubjectName(subject), branch, context));
            }
        }

        return (averages, gaps, code);
    }

    private static int? TrySemester(string? semester)
    {
        if (double.TryParse((semester ?? string.Empty).Trim(),
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double value)
            && value is 1 or 2)
        {
            return (int)value;
        }

        return null;
    }
}
