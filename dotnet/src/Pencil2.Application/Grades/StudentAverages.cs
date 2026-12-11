// Pencil2 — M3/M4 stage rules + grades (package rules-grades-core).
// Term/student averaging mirrors js/student-averages.js:
// dedup by canonical subject + assessment + normalized semester → group by
// canonical subject (legacy display fallback) → per-subject averages →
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
        List<GradeRecord> candidates = grades
            .Where(g => StudentGradeIdentity.TrySemester(g.Semester) == semester && IsEnteredOrJustified(g))
            .ToList();
        var (averages, _, code, _) = BuildSubjectAverages(candidates, branch, context);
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
        IEnumerable<GradeRecord> termGrades, string? branch, GradingContextInput? context) =>
        ComputeTerm(termGrades, branch, context, includeDetails: false).Result;

    public static StudentAveragesResult ComputeStudentAverages(
        IEnumerable<GradeRecord> grades, string? branch, GradingContextInput? context)
    {
        var (term1, term2) = PartitionBySemester(grades);

        var result1 = ComputeTermAverage(term1, branch, context);
        var result2 = ComputeTermAverage(term2, branch, context);

        return ComposeStudentAverages(result1, result2, context);
    }

    /// <summary>
    /// Reuses the subject averages from the term calculation for the results grid.
    /// Detailed assessment and rule information is resolved only when requested.
    /// </summary>
    internal static (StudentAveragesResult Averages, IReadOnlyList<AnnualSubjectAverage> AnnualSubjects,
        ClassResultAssessmentDetails? Details) ComputeStudentAveragesForResults(
        IEnumerable<GradeRecord> grades,
        string? branch,
        GradingContextInput context,
        bool includeDetails)
    {
        var (term1, term2) = PartitionBySemester(grades);

        var first = ComputeTerm(term1, branch, context, includeDetails);
        var second = ComputeTerm(term2, branch, context, includeDetails);

        ClassResultAssessmentDetails? details = includeDetails
            ? new ClassResultAssessmentDetails(context,
                new ClassResultTermDetails(first.Result, first.SubjectDetails!),
                new ClassResultTermDetails(second.Result, second.SubjectDetails!))
            : null;

        return (ComposeStudentAverages(first.Result, second.Result, context),
            CombineAnnualSubjects(first.Subjects, second.Subjects), details);
    }

    private static AnnualSubjectAverage[] CombineAnnualSubjects(
        IReadOnlyList<SubjectAverageBuild> first, IReadOnlyList<SubjectAverageBuild> second)
    {
        var firstBySubject = first.ToDictionary(subject => subject.Key, StringComparer.Ordinal);
        var secondBySubject = second.ToDictionary(subject => subject.Key, StringComparer.Ordinal);
        return first.Concat(second).DistinctBy(subject => subject.Key, StringComparer.Ordinal)
            .Select(subject => new AnnualSubjectAverage(
                subject.Key, subject.Subject, subject.SubjectCode,
                ComputeSemesterFirstAnnualAverage(
                    firstBySubject.GetValueOrDefault(subject.Key)?.Average,
                    secondBySubject.GetValueOrDefault(subject.Key)?.Average)))
            .ToArray();
    }

    private static (List<GradeRecord> Term1, List<GradeRecord> Term2) PartitionBySemester(
        IEnumerable<GradeRecord>? grades)
    {
        var term1 = new List<GradeRecord>();
        var term2 = new List<GradeRecord>();
        foreach (var grade in grades ?? Enumerable.Empty<GradeRecord>())
        {
            if (StudentGradeIdentity.TrySemester(grade.Semester) is { } semester)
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

        return (term1, term2);
    }

    private static (TermAverageResult Result, IReadOnlyList<SubjectAverageBuild> Subjects,
        IReadOnlyList<ClassResultSubjectDetails>? SubjectDetails) ComputeTerm(
        IEnumerable<GradeRecord>? termGrades,
        string? branch,
        GradingContextInput? context,
        bool includeDetails)
    {
        // Choose the winning entered-or-justified record per canonical
        // assessment first; a winning justified absence (no mark) then
        // contributes nothing numeric instead of falling back to a stale
        // legacy mark for the same assessment.
        var candidates = (termGrades ?? Enumerable.Empty<GradeRecord>())
            .Where(IsEnteredOrJustified)
            .ToList();
        if (candidates.Count == 0)
        {
            return (new TermAverageResult(true, null, false), [],
                includeDetails ? [] : null);
        }

        var (subjectAverages, weightGaps, gapCode, builds) =
            BuildSubjectAverages(candidates, branch, context);
        IReadOnlyList<ClassResultSubjectDetails>? subjectDetails = includeDetails
            ? BuildSubjectDetails(builds, branch, context)
            : null;
        if (gapCode is not null)
        {
            // A subject with exams AND activities but no official weight split: the
            // term average is incomplete (fail closed), never computed from 75/25.
            return (new TermAverageResult(false, null, true, gapCode, weightGaps,
                new ResultMetadata("incomplete", true, weightGaps, gapCode)), builds, subjectDetails);
        }

        if (subjectAverages.Count == 0)
        {
            return (new TermAverageResult(true, null, false), builds, subjectDetails);
        }

        var result = ComputeWeightedGeneralAverage(subjectAverages, branch, context);
        TermAverageResult termResult = result is { Ok: true, Value: { } value }
            ? result with { Value = GradeValues.Round2(value) }
            : result;
        return (termResult, builds, subjectDetails);
    }

    internal static bool IsEnteredOrJustified(GradeRecord grade) =>
        GradeValues.IsGradeEntered(grade.Grade) || IsJustifiedAbsence(grade);

    internal static bool IsJustifiedAbsence(GradeRecord grade) =>
        string.Equals(grade.Absence?.Trim(), GradeValues.JustifiedAbsence, StringComparison.OrdinalIgnoreCase);

    internal static StudentAveragesResult ComposeStudentAverages(
        TermAverageResult result1, TermAverageResult result2, GradingContextInput? context)
    {
        double? general = ComputeSemesterFirstAnnualAverage(result1.Value, result2.Value);
        if (general is { } g && !GradeValues.IsInRange(g, context?.CycleCode))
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
        if (details.CycleCode is null || payload is not { HasGradingRules: true })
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
    private static (List<(string Subject, double Avg)> Averages, List<GradingContext> Gaps, string? Code,
            List<SubjectAverageBuild> Builds)
        BuildSubjectAverages(IReadOnlyList<GradeRecord> candidates, string? branch, GradingContextInput? context)
    {
        List<GradeRecord> dedup = StudentGradeIdentity.Deduplicate(candidates);
        IReadOnlyList<StudentGradeSubjectGroup> groups = StudentGradeIdentity.GroupBySubject(dedup);

        var averages = new List<(string Subject, double Avg)>(groups.Count);
        var builds = new List<SubjectAverageBuild>(groups.Count);
        var gaps = new List<GradingContext>();
        string? code = null;
        foreach (StudentGradeSubjectGroup group in groups)
        {
            if (!group.Grades.Any(g => GradeValues.IsGradeEntered(g.Grade)))
            {
                // Only justified absences survived dedup for this subject:
                // no subject average (never a spurious zero).
                builds.Add(new SubjectAverageBuild(
                    group.Subject, group.SubjectCode, null, null, group.Grades));
                continue;
            }

            SubjectAverageResult result = SubjectAveraging.ComputeOfficialSubjectAverage(
                group.Subject,
                group.Grades.Select(g => ((string?)g.Subject, (string?)g.Assessment, (object?)g.Grade)),
                context,
                branch);
            if (result is { Ok: true, Value: { } value })
            {
                averages.Add((group.Subject, value));
                builds.Add(new SubjectAverageBuild(
                    group.Subject, group.SubjectCode, value, null, group.Grades));
                continue;
            }

            builds.Add(new SubjectAverageBuild(
                group.Subject, group.SubjectCode, null, result.Code, group.Grades));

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
                    group.Subject, SubjectAveraging.NormalizeSubjectName(group.Subject), branch, context));
            }
        }

        return (averages, gaps, code, builds);
    }

    private static List<ClassResultSubjectDetails> BuildSubjectDetails(
        IReadOnlyList<SubjectAverageBuild> builds, string? branch, GradingContextInput? context)
    {
        var details = new List<ClassResultSubjectDetails>(builds.Count);
        foreach (SubjectAverageBuild build in builds)
        {
            CoefficientResolution coefficient =
                StageRuleResolver.ResolveCoefficient(build.Subject, branch, context);
            SubjectWeights weights = SubjectAveraging.GetWeights(build.Subject, context, branch);
            ExamCountResolution examCount =
                StageRuleResolver.ResolveExamCount(build.Subject, branch, context);

            var assessments = build.Winners
                .Select(g => new ClassResultAssessmentMark(
                    StudentGradeIdentity.ResolveAssessment(g) ?? (g.Subject ?? string.Empty).Trim(),
                    GradeValues.CoerceEntered(g.Grade),
                    IsJustifiedAbsence(g)))
                .ToList();

            details.Add(new ClassResultSubjectDetails(
                build.SubjectCode,
                build.Subject,
                build.Average,
                build.RuleError,
                assessments,
                examCount.Ok ? examCount.ExamCount : null,
                weights,
                coefficient));
        }

        return details;
    }

    private sealed record SubjectAverageBuild(
        string Subject,
        string? SubjectCode,
        double? Average,
        string? RuleError,
        IReadOnlyList<GradeRecord> Winners)
    {
        public string Key => SubjectCode is null ? "LEGACY:" + Subject : "CODE:" + SubjectCode;
    }
}
