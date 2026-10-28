// M5 students-list — student card (بطاقة التلميذ): identity + absence hours by
// type + grade KPIs + per-subject/per-semester breakdown. Ports the viewStudent
// modal in js/pages/students-list.js; averages reuse Application.Grades
// (StudentAverages + SubjectAveraging). Grade/absence stores may be unavailable
// (fail-closed ports) — the card degrades to identity-only instead of failing.

using System.Globalization;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.Students;

public sealed record StudentCardGradeChip(string Label, double Grade, bool IsActivity);

public sealed record StudentCardSemesterGroup(
    string Key, string Label, IReadOnlyList<StudentCardGradeChip> Chips, bool ShowHeader);

public sealed record StudentCardSubject(
    string Subject,
    double? Average,
    IReadOnlyList<StudentCardSemesterGroup> Semesters,
    bool ShowSemesterHeaders);

public sealed record StudentCardGradeKpis(
    double? GeneralAverage,
    bool GeneralIncomplete,
    int SubjectCount,
    int GradeCount,
    double? Max,
    double? Min);

public sealed record StudentCardDto(
    StudentDto Student,
    double JustifiedHours,
    double UnjustifiedHours,
    bool AbsencesAvailable,
    StudentCardGradeKpis Kpis,
    IReadOnlyList<StudentCardSubject> Subjects,
    bool GradesAvailable,
    string? GradesNote);

public interface IStudentCardQuery
{
    Task<StudentCardDto> BuildAsync(
        StudentDto student, string schoolYear, CancellationToken ct = default);
}

/// <summary>Builds the student card; missing stores degrade gracefully (never throw).</summary>
public sealed class StudentCardQuery : IStudentCardQuery
{
    private static readonly CultureInfo ArabicCulture = CultureInfo.GetCultureInfo("ar");

    private readonly IActorProvider _actor;
    private readonly IAbsenceRepository? _absences;
    private readonly IGradeStore? _grades;
    private readonly IStageRuleSetStore? _rules;

    public StudentCardQuery(
        IActorProvider actor,
        IAbsenceRepository? absences = null,
        IGradeStore? grades = null,
        IStageRuleSetStore? rules = null)
    {
        ArgumentNullException.ThrowIfNull(actor);
        _actor = actor;
        _absences = absences;
        _grades = grades;
        _rules = rules;
    }

    [ReadOnlyOperation]
    public async Task<StudentCardDto> BuildAsync(
        StudentDto student, string schoolYear, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(student);
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        string year = StudentValidation.NormalizeYear(schoolYear);

        (double justified, double unjustified, bool absencesAvailable) =
            await LoadAbsenceHoursAsync(student.Code, year, cycle, ct).ConfigureAwait(false);

        if (_grades is null)
        {
            return new StudentCardDto(student, justified, unjustified, absencesAvailable,
                EmptyKpis(), [], false, null);
        }

        try
        {
            IReadOnlyList<GradeRecord> raw =
                await _grades.ListByStudentAsync(student.Code, year, cycle, ct).ConfigureAwait(false);
            List<GradeRecord> entered = raw
                .Where(g => g.Grade is { } value && !double.IsNaN(value) && !double.IsInfinity(value))
                .ToList();
            if (entered.Count == 0)
            {
                return new StudentCardDto(student, justified, unjustified, absencesAvailable,
                    EmptyKpis(), [], true, "لا توجد نقط مسجلة لهذا التلميذ");
            }

            // Dedup: keep the latest entry per subject + semester (legacy behavior).
            Dictionary<string, GradeRecord> dedup = new(StringComparer.Ordinal);
            foreach (GradeRecord grade in entered)
            {
                dedup[$"{(grade.Subject ?? string.Empty).Trim()}||{grade.Semester ?? string.Empty}"] = grade;
            }

            List<GradeRecord> grades = dedup.Values.ToList();

            // Group by base subject (merging exams + activities).
            Dictionary<string, List<GradeRecord>> groups = new(StringComparer.Ordinal);
            foreach (GradeRecord grade in grades)
            {
                string subject = SubjectAveraging.NormalizeSubjectName(grade.Subject);
                if (subject.Length == 0)
                {
                    subject = "غير محدد";
                }

                if (!groups.TryGetValue(subject, out List<GradeRecord>? list))
                {
                    list = [];
                    groups[subject] = list;
                }

                list.Add(grade);
            }

            string? branch = BranchDetection.DetectBranch(student.Section);
            // H3: without the active rule set every average fails closed, so the
            // card always reported "incomplete" and never a general average.
            RuleSetPayload? ruleSet = await LoadRuleSetAsync(year, cycle, ct).ConfigureAwait(false);
            GradingContextInput context = new()
            {
                CycleCode = cycle,
                SchoolYear = year,
                StreamCode = branch,
                RuleSet = ruleSet,
            };

            CompareInfo compare = ArabicCulture.CompareInfo;
            Comparer<string> arabicOrder = Comparer<string>.Create(
                (a, b) => compare.Compare(a, b, CompareOptions.IgnoreCase));

            List<(string Subject, double Avg)> subjectAvgs = [];
            List<StudentCardSubject> subjects = [];
            bool weightMissing = false;
            foreach (string name in groups.Keys.OrderBy(n => n, arabicOrder))
            {
                List<GradeRecord> group = groups[name];
                // Fail closed: a subject whose exam/activity split has no rule shows no
                // average (and blocks the general one) instead of a 75/25 guess.
                SubjectAverageResult average = SubjectAveraging.ComputeOfficialSubjectAverage(
                    name, group.Select(g => ((string?)g.Subject, (object?)g.Grade)), context);
                if (average is { Ok: true, Value: { } value })
                {
                    subjectAvgs.Add((name, value));
                }
                else
                {
                    weightMissing = true;
                }

                subjects.Add(new StudentCardSubject(
                    name, average.Ok ? average.Value : null, BuildSemesterGroups(group), ShowSemesterHeaders(group)));
            }

            TermAverageResult resolution =
                StudentAverages.ComputeWeightedGeneralAverage(subjectAvgs, branch, context);
            double? general = !weightMissing && resolution is { Ok: true, Value: { } generalValue }
                ? GradeValues.Round2(generalValue)
                : null;

            StudentCardGradeKpis kpis = new(
                general,
                weightMissing || !resolution.Ok,
                groups.Count,
                grades.Count,
                grades.Max(g => g.Grade!.Value),
                grades.Min(g => g.Grade!.Value));
            return new StudentCardDto(student, justified, unjustified, absencesAvailable,
                kpis, subjects, true, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new StudentCardDto(student, justified, unjustified, absencesAvailable,
                EmptyKpis(), [], false, "تعذر تحميل النقط");
        }
    }

    private async Task<RuleSetPayload?> LoadRuleSetAsync(string year, string cycle, CancellationToken ct)
    {
        if (_rules is null)
        {
            return null;
        }

        try
        {
            return await _rules.GetActiveAsync(year, cycle, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null; // degrade to "rules unavailable", like the other stores
        }
    }

    private async Task<(double Justified, double Unjustified, bool Available)> LoadAbsenceHoursAsync(
        string studentCode, string year, string cycle, CancellationToken ct)
    {
        if (_absences is null)
        {
            return (0, 0, false);
        }

        try
        {
            double justified = 0;
            double unjustified = 0;
            IReadOnlyList<AbsenceDto> rows =
                await _absences.GetByStudentCodeAsync(studentCode, year, cycle, ct).ConfigureAwait(false);
            foreach (AbsenceDto row in rows)
            {
                if (row.AbsenceType == AbsenceType.Justified)
                {
                    justified += row.Hours;
                }
                else if (row.AbsenceType == AbsenceType.Unjustified)
                {
                    unjustified += row.Hours;
                }
            }

            return (justified, unjustified, true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (0, 0, false);
        }
    }

    private static StudentCardGradeKpis EmptyKpis() => new(null, false, 0, 0, null, null);

    /// <summary>
    /// Legacy semester layout: one column per semester, chips ordered as stored,
    /// exams numbered (فرض N), activities labeled (أنشطة مندمجة).
    /// </summary>
    private static List<StudentCardSemesterGroup> BuildSemesterGroups(List<GradeRecord> grades)
    {
        bool showHeader = ShowSemesterHeaders(grades);
        List<StudentCardSemesterGroup> semesters = [];
        foreach (IGrouping<string, GradeRecord> semester in grades
                     .GroupBy(g => (g.Semester ?? string.Empty).Trim(), StringComparer.Ordinal)
                     .OrderBy(g => SemesterOrder(g.Key), StringComparer.Ordinal))
        {
            int exam = 0;
            List<StudentCardGradeChip> chips = [];
            foreach (GradeRecord grade in semester)
            {
                bool activity = SubjectAveraging.IsActivity(grade.Subject);
                string label = activity ? "أنشطة مندمجة" : $"فرض {++exam}";
                chips.Add(new StudentCardGradeChip(label, grade.Grade!.Value, activity));
            }

            semesters.Add(new StudentCardSemesterGroup(semester.Key, SemesterLabel(semester.Key), chips, showHeader));
        }

        return semesters;
    }

    /// <summary>
    /// Legacy flat layout: a single unlabeled semester renders without headers.
    /// </summary>
    private static bool ShowSemesterHeaders(List<GradeRecord> grades)
    {
        List<string> keys = grades
            .Select(g => (g.Semester ?? string.Empty).Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return keys.Count > 1 || (keys.Count == 1 && keys[0] is not "" and not "0");
    }

    private static string SemesterOrder(string key) =>
        key switch
        {
            "" or "0" => "0",
            "1" => "1",
            "2" => "2",
            _ => "9" + key,
        };

    private static string SemesterLabel(string key) => key switch
    {
        "1" => "الدورة الأولى",
        "2" => "الدورة الثانية",
        "" or "0" => "غير محددة",
        _ => $"الدورة {key}",
    };
}
