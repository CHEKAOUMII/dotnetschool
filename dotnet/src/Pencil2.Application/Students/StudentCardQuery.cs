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
    private readonly ISectionLevelProvider? _sectionLevels;

    public StudentCardQuery(
        IActorProvider actor,
        IAbsenceRepository? absences = null,
        IGradeStore? grades = null,
        IStageRuleSetStore? rules = null,
        TimeProvider? clock = null,
        ISectionLevelProvider? sectionLevels = null)
    {
        ArgumentNullException.ThrowIfNull(actor);
        _actor = actor;
        _absences = absences;
        _grades = grades;
        _rules = rules;
        _clock = clock ?? TimeProvider.System;
        _sectionLevels = sectionLevels;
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
            List<GradeRecord> grades = StudentGradeGrouping.Deduplicate(raw.Where(StudentAverages.IsEnteredOrJustified))
                .Where(grade => GradeValues.IsGradeEntered(grade.Grade))
                .ToList();
            if (grades.Count == 0)
            {
                return new StudentCardDto(student, justified, unjustified, absencesAvailable,
                    EmptyKpis(), [], true, "لا توجد نقط مسجلة لهذا التلميذ");
            }

            Dictionary<string, List<GradeRecord>> groups = StudentGradeGrouping.GroupBySubject(grades);

            string section = !string.IsNullOrWhiteSpace(student.Section)
                ? student.Section.Trim()
                : GradingContextBuilder.ResolveGradeSection(grades);
            IReadOnlyDictionary<string, string>? sectionLevelMap = section.Length > 0
                ? await LoadSectionLevelsAsync(year, cycle, ct).ConfigureAwait(false)
                : null;
            string levelCode = GradingContextBuilder.ResolveLevelCode(
                student.Level, section, cycle, sectionLevelMap);
            string? branch = BranchDetection.DetectBranch(section);
            // H3: without the active rule set every average fails closed, so the
            // card always reported "incomplete" and never a general average.
            RuleSetPayload? ruleSet = await LoadRuleSetAsync(year, cycle, ct).ConfigureAwait(false);
            GradingContextInput context = new()
            {
                CycleCode = cycle,
                SchoolYear = year,
                Section = section,
                LevelCode = levelCode,
                StreamCode = branch,
                RuleSet = ruleSet,
            };

            CompareInfo compare = ArabicCulture.CompareInfo;
            Comparer<string> arabicOrder = Comparer<string>.Create(
                (a, b) => compare.Compare(a, b, CompareOptions.IgnoreCase));

            StudentAveragesResult averages = StudentAverages.ComputeStudentAverages(grades, branch, context);
            IReadOnlyDictionary<string, double> annualSubjects =
                StudentAverages.ComputeAnnualSubjectAverages(grades, branch, context);

            List<StudentCardSubject> subjects = [];
            foreach (string name in groups.Keys.OrderBy(n => n, arabicOrder))
            {
                List<GradeRecord> group = groups[name];
                subjects.Add(new StudentCardSubject(
                    name,
                    annualSubjects.TryGetValue(name, out double subjectAverage) ? subjectAverage : null,
                    StudentGradeGrouping.BuildSemesterGroups(group),
                    StudentGradeGrouping.ShowSemesterHeaders(group)));
            }

            StudentCardGradeKpis kpis = new(
                averages.General,
                averages.Incomplete || averages.Metadata.OfficialExportBlocked,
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

    private async Task<IReadOnlyDictionary<string, string>?> LoadSectionLevelsAsync(
        string year, string cycle, CancellationToken ct)
    {
        if (_sectionLevels is null)
        {
            return null;
        }

        try
        {
            return await _sectionLevels.GetLevelsAsync(year, cycle, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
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
