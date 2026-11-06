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
    private readonly TimeProvider _clock;

    public StudentCardQuery(
        IActorProvider actor,
        IAbsenceRepository? absences = null,
        IGradeStore? grades = null,
        IStageRuleSetStore? rules = null,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(actor);
        _actor = actor;
        _absences = absences;
        _grades = grades;
        _rules = rules;
        _clock = clock ?? TimeProvider.System;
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

            List<GradeRecord> grades = StudentGradeGrouping.Deduplicate(entered);
            Dictionary<string, List<GradeRecord>> groups = StudentGradeGrouping.GroupBySubject(grades);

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
                    name, average.Ok ? average.Value : null, StudentGradeGrouping.BuildSemesterGroups(group), StudentGradeGrouping.ShowSemesterHeaders(group)));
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
        DateOnly? referenceDate = CalculationReferenceDate.ResolveDate(year, clock: _clock);
        if (_rules is null || referenceDate is not { } date)
        {
            return null;
        }

        try
        {
            return await _rules.GetForCalculationAsync(year, cycle, date, ct).ConfigureAwait(false);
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

}
