// Pencil2 — M3/M4 stage rules + grades (package rules-grades-core).
// Subject averaging mirrors computeSubjectAverage + ccBaseSubject + ccIsActivity
// in js/cc-rules.js. Weights resolve against the active rule set; when the
// resolver fails, the legacy table below is explicitly PROVISIONAL
// (non-authoritative) for display only — authoritative paths fail closed.
using Pencil2.Application.Grading;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.Grades;

public sealed record SubjectWeights(double ExamWeight, double ActivityWeight, bool IsAuthoritative, string? Code = null);

/// <summary>Per-subject continuous-assessment averaging (exam/activity split).</summary>
public static class SubjectAveraging
{
    public const string ActivityMarker = "الأنشطة المندمجة";

    /// <summary>Strips فرض/أنشطة suffixes to the base subject name (ccBaseSubject).</summary>
    public static string BaseSubject(string? subject)
    {
        string value = (subject ?? string.Empty).Trim();
        value = System.Text.RegularExpressions.Regex.Replace(
            value, @"\s*\(\s*فرض\s*[\d٠-٩]+\s*\)\s*$", string.Empty, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        value = System.Text.RegularExpressions.Regex.Replace(
            value, @"\s*\(\s*الفرض\s*الشفهي\s*\)\s*$", string.Empty,
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        value = System.Text.RegularExpressions.Regex.Replace(
            value, @"\s*\(الأنشطة المندمجة\)\s*$", string.Empty);
        value = System.Text.RegularExpressions.Regex.Replace(
            value, @"\s*[—–-]\s*(?:الفرض\s*(?:الأول|الاول|الثاني|الثالث|[\d٠-٩]+)|الأنشطة\s*المندمجة|التقييم(?:\s*[\d٠-٩]+)?)\s*$",
            string.Empty, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return value.Trim();
    }

    public static bool IsActivity(string? subject) =>
        (subject ?? string.Empty).Contains(ActivityMarker, StringComparison.Ordinal);

    public static bool IsActivity(string? subject, string? assessment)
    {
        if (!string.IsNullOrWhiteSpace(assessment))
        {
            return string.Equals(assessment.Trim(), "ACTIVITIES", StringComparison.OrdinalIgnoreCase);
        }

        return LegacyAssessmentSuffix.Parse(subject) == "ACTIVITIES" || IsActivity(subject);
    }

    /// <summary>
    /// Local stand-in for normalizeSubjectName (utils.js): base-subject trim.
    /// Full alias-table normalization belongs to the shared text package (see needs).
    /// </summary>
    public static string NormalizeSubjectName(string? subject) => BaseSubject(subject);

    public static SubjectWeights GetWeights(string? baseSubjectName, GradingContextInput? context, string? branch = null)
    {
        var resolution = StageRuleResolver.ResolveWeights(baseSubjectName, branch, context);
        if (resolution.Ok)
        {
            return new SubjectWeights(resolution.ExamWeight, resolution.ActivityWeight,
                context?.RuleSet?.ReferencePreviewLabel is null);
        }

        var legacy = LegacyWeights.Lookup(baseSubjectName);
        return new SubjectWeights(legacy.ExamWeight, legacy.ActivityWeight, false, resolution.Code);
    }

    /// <summary>
    /// PROVISIONAL weighted subject average (Electron computeSubjectAverage parity).
    /// When the active rule set has no weight for the subject this falls back to the
    /// legacy 75/25 table, so the number may be a guess: never use it for an
    /// official result. Official paths use <see cref="ComputeOfficialSubjectAverage"/>.
    /// Only entered grades count; no activities → exam mean; no exams → activity mean.
    /// </summary>
    public static double ComputeSubjectAverage(
        string? baseSubjectName, IEnumerable<(string? Subject, object? Grade)> grades, GradingContextInput? context)
    {
        var (exams, activities) = SplitEntered(grades);
        if (exams.Count == 0 && activities.Count == 0)
        {
            return 0;
        }

        if (activities.Count == 0)
        {
            return exams.Average();
        }

        if (exams.Count == 0)
        {
            return activities.Average();
        }

        var weights = GetWeights(baseSubjectName, context);
        return exams.Average() * weights.ExamWeight + activities.Average() * weights.ActivityWeight;
    }

    /// <summary>
    /// Fail-closed subject average for official results. Identical to
    /// <see cref="ComputeSubjectAverage"/> whenever no exam/activity split is needed
    /// (only exams, or only activities). When both sides are present, the split must
    /// come from the active rule set: a missing weight returns Ok = false with the
    /// resolver code (MISSING_RULE / RULES_UNAVAILABLE) and no value, never 75/25.
    /// </summary>
    public static SubjectAverageResult ComputeOfficialSubjectAverage(
        string? baseSubjectName, IEnumerable<(string? Subject, object? Grade)>? grades, GradingContextInput? context)
        => ComputeOfficialSubjectAverage(
            baseSubjectName,
            grades?.Select(grade => (grade.Subject, (string?)null, grade.Grade)),
            context);

    /// <summary>
    /// Official subject average with canonical assessment identity. An explicit
    /// assessment wins; absent identity falls back to the legacy subject suffix.
    /// </summary>
    public static SubjectAverageResult ComputeOfficialSubjectAverage(
        string? baseSubjectName,
        IEnumerable<(string? Subject, string? Assessment, object? Grade)>? grades,
        GradingContextInput? context,
        string? branch = null)
    {
        var (exams, activities) = SplitEntered(grades);
        if (exams.Count == 0 && activities.Count == 0)
        {
            return new SubjectAverageResult(true, 0);
        }

        if (activities.Count == 0)
        {
            return new SubjectAverageResult(true, exams.Average());
        }

        if (exams.Count == 0)
        {
            return new SubjectAverageResult(true, activities.Average());
        }

        var resolution = StageRuleResolver.ResolveWeights(baseSubjectName, branch, context);
        if (!resolution.Ok)
        {
            return new SubjectAverageResult(false, null, resolution.Code ?? StageRuleErrorCodes.MissingRule);
        }

        return new SubjectAverageResult(
            true, exams.Average() * resolution.ExamWeight + activities.Average() * resolution.ActivityWeight);
    }

    private static (List<double> Exams, List<double> Activities) SplitEntered(
        IEnumerable<(string? Subject, object? Grade)>? grades)
        => SplitEntered(grades?.Select(grade => (grade.Subject, (string?)null, grade.Grade)));

    private static (List<double> Exams, List<double> Activities) SplitEntered(
        IEnumerable<(string? Subject, string? Assessment, object? Grade)>? grades)
    {
        var exams = new List<double>();
        var activities = new List<double>();
        foreach (var (subject, assessment, grade)
                 in grades ?? Enumerable.Empty<(string?, string?, object?)>())
        {
            double? entered = GradeValues.CoerceEntered(grade);
            if (entered is null)
            {
                continue;
            }

            if (IsActivity(subject, assessment))
            {
                activities.Add(entered.Value);
            }
            else
            {
                exams.Add(entered.Value);
            }
        }

        return (exams, activities);
    }
}

/// <summary>Fail-closed subject average: <see cref="Value"/> is null whenever <see cref="Ok"/> is false.</summary>
public sealed record SubjectAverageResult(bool Ok, double? Value, string? Code = null);

/// <summary>
/// Legacy per-subject exam/activity fallback weights (CC_SUBJECT_WEIGHTS +
/// CC_DEFAULT_WEIGHTS). PROVISIONAL display fallback only: authoritative
/// results must come from ResolveWeights against the active rule set.
/// </summary>
public static class LegacyWeights
{
    public const double DefaultExam = 0.75;
    public const double DefaultActivity = 0.25;

    private static readonly Dictionary<string, (double Exam, double Activity)> Table =
        new Dictionary<string, (double, double)>(StringComparer.OrdinalIgnoreCase)
        {
            ["الفلسفة"] = (0.75, 0.25),
            ["philosophie"] = (0.75, 0.25),
            ["التاريخ والجغرافيا"] = (0.75, 0.25),
            ["الرياضيات"] = (1.0, 0.0),
            ["mathematiques"] = (1.0, 0.0),
            ["maths"] = (1.0, 0.0),
            ["math"] = (1.0, 0.0),
            ["اللغة الفرنسية"] = (0.8, 0.2),
            ["الفرنسية"] = (0.8, 0.2),
            ["francais"] = (0.8, 0.2),
            ["الفيزياء والكيمياء"] = (0.75, 0.25),
            ["الفيزياء"] = (0.75, 0.25),
            ["physique"] = (0.75, 0.25),
            ["اللغة العربية"] = (0.75, 0.25),
            ["العربية"] = (0.75, 0.25),
            ["علوم الحياة والأرض"] = (0.75, 0.25),
            ["svt"] = (0.75, 0.25),
            ["اللغة الأجنبية الثانية"] = (0.6, 0.4),
            ["الإنجليزية"] = (0.6, 0.4),
            ["الانجليزية"] = (0.6, 0.4),
            ["anglais"] = (0.6, 0.4),
            ["english"] = (0.6, 0.4),
            ["الإسبانية"] = (0.6, 0.4),
            ["espagnol"] = (0.6, 0.4),
            ["الألمانية"] = (0.6, 0.4),
            ["allemand"] = (0.6, 0.4),
            ["الإيطالية"] = (0.6, 0.4),
            ["italien"] = (0.6, 0.4),
            ["التربية الإسلامية"] = (0.75, 0.25),
            ["التربية الاسلامية"] = (0.75, 0.25),
            ["الاجتماعيات"] = (0.75, 0.25),
            ["التربية البدنية"] = (0.75, 0.25),
            ["التربية البدنية والرياضية"] = (0.75, 0.25),
            ["eps"] = (0.75, 0.25),
            ["المعلوميات"] = (0.75, 0.25),
            ["الإعلاميات"] = (0.75, 0.25),
            ["informatique"] = (0.75, 0.25),
            ["علوم المهندس"] = (0.75, 0.25),
            ["الاقتصاد والتدبير"] = (0.75, 0.25),
            ["الاقتصاد"] = (0.75, 0.25),
            ["المحاسبة والرياضيات المالية"] = (0.75, 0.25),
            ["القانون"] = (0.75, 0.25),
            ["traduction"] = (0.75, 0.25),
            ["المواظبة والسلوك"] = (1.0, 0.0),
            ["المواظبة و السلوك"] = (1.0, 0.0),
        };

    public static (double ExamWeight, double ActivityWeight) Lookup(string? baseSubjectName)
    {
        string key = (baseSubjectName ?? string.Empty).Trim();
        return Table.TryGetValue(key, out var weights)
            ? (weights.Exam, weights.Activity)
            : (DefaultExam, DefaultActivity);
    }
}
