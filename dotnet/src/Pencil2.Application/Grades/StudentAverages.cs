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
    string Status, bool OfficialExportBlocked, IReadOnlyList<GradingContext> MissingCoefficients, string? Code = null);

public static class StudentAverages
{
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

        var subjectAverages = BuildSubjectAverages(entered, context);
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

        double? general = (result1.Value, result2.Value) switch
        {
            ({ } t1, { } t2) => GradeValues.Round2((t1 + t2) / 2),
            ({ } t1, null) => GradeValues.Round2(t1),
            (null, { } t2) => GradeValues.Round2(t2),
            _ => null,
        };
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
        var metadata = incomplete
            ? new ResultMetadata("incomplete", true, missing, code)
            : new ResultMetadata("complete", false, Array.Empty<GradingContext>());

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

    private static List<(string Subject, double Avg)> BuildSubjectAverages(
        IReadOnlyList<GradeRecord> entered, GradingContextInput? context)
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

        return groups
            .Select(pair => (pair.Key, Avg: SubjectAveraging.ComputeSubjectAverage(
                pair.Key, pair.Value.Select(g => ((string?)g.Subject, (object?)g.Grade)), context)))
            .ToList();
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
