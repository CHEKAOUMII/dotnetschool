using System.Globalization;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.StageRules;
using Pencil2.Application.Students;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;

namespace Pencil2.Application.Profile;

public sealed record ProfileAbsenceMonth(string Key, double JustifiedHours, double UnjustifiedHours);
public sealed record ProfileEnrollment(string SchoolYear, string? Section, string Level);
public sealed record StudentProfileDto(
    StudentDto? Student, bool IdentityAvailable,
    StudentAveragesResult? Averages, IReadOnlyList<StudentCardSubject> Subjects,
    IReadOnlyDictionary<string, double> SubjectAverages, bool GradesAvailable, bool RulesAvailable, bool Preliminary,
    double JustifiedHours, double UnjustifiedHours, IReadOnlyList<ProfileAbsenceMonth> AbsenceMonths,
    bool AbsencesAvailable, IReadOnlyList<ProfileEnrollment> History, bool HistoryAvailable,
    CalculationReferenceDateSelection? ReferenceDate = null)
{
    public int SubjectCount => Subjects.Count;
    public double TotalAbsenceHours => JustifiedHours + UnjustifiedHours;
    public string? PassingText => Averages is { General: { } average, Metadata.Policy: { } policy }
        ? policy.IsPassing(average) ? "ناجح" : "غير ناجح" : null;
    public string? Mention => Averages is { General: { } average, Metadata.Policy: { } policy }
        && policy.Mention(average) is { Ok: true } band ? band.Label : null;
    public string? ReferenceDateLabel => ReferenceDate?.DisplayText;
}

public interface IStudentProfileQuery
{
    Task<StudentProfileDto> BuildAsync(string studentCode, string schoolYear, CancellationToken ct = default);
    Task<StudentProfileDto> BuildAsync(string studentCode, string schoolYear, DateOnly? referenceDate, CancellationToken ct = default) =>
        BuildAsync(studentCode, schoolYear, ct);
}

public sealed class StudentProfileQuery(
    IActorProvider actor, IStudentRepository students, IGradeStore? grades = null,
    IAbsenceRepository? absences = null, IStageRuleSetStore? rules = null,
    TimeProvider? clock = null) : IStudentProfileQuery
{
    [ReadOnlyOperation]
    public Task<StudentProfileDto> BuildAsync(string studentCode, string schoolYear, CancellationToken ct = default) =>
        BuildAsync(studentCode, schoolYear, referenceDate: null, ct);

    [ReadOnlyOperation]
    public async Task<StudentProfileDto> BuildAsync(string studentCode, string schoolYear, DateOnly? referenceDate, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(studentCode);
        string cycle = AccessPolicy.RequireCycle(actor.Current);
        string year = StudentValidation.NormalizeYear(schoolYear);
        StudentDto? student = null;
        bool identityAvailable = true;
        try
        {
            Student? row = await students.GetByCodeAsync(studentCode, year, cycle, ct).ConfigureAwait(false);
            student = row is null ? null : StudentMapper.ToDto(row);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            identityAvailable = false;
        }
        IReadOnlyList<ProfileEnrollment> history = [];
        bool historyAvailable = true;
        try
        {
            var rows = await students.ListEnrollmentsByCodeAsync(studentCode, cycle, ct).ConfigureAwait(false);
            history = rows.OrderByDescending(x => x.SchoolYear, StringComparer.Ordinal)
                .Select(x => new ProfileEnrollment(x.SchoolYear, x.Section, x.Level)).ToArray();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            historyAvailable = false;
        }
        CalculationReferenceDateSelection? selection =
            CalculationReferenceDate.Resolve(year, referenceDate, clock ?? TimeProvider.System);
        var gradeData = await LoadGradesAsync(studentCode, year, cycle, student?.Section, selection, ct).ConfigureAwait(false);
        var absenceData = await LoadAbsencesAsync(studentCode, year, cycle, ct).ConfigureAwait(false);
        return new StudentProfileDto(student, identityAvailable, gradeData.Averages, gradeData.Subjects,
            gradeData.SubjectAverages, gradeData.Available, gradeData.RulesAvailable, gradeData.Preliminary,
            absenceData.Justified, absenceData.Unjustified, absenceData.Months, absenceData.Available,
            history, historyAvailable, selection);
    }

    private async Task<GradeData> LoadGradesAsync(string code, string year, string cycle, string? section, CalculationReferenceDateSelection? selection, CancellationToken ct)
    {
        if (grades is null)
        {
            return GradeData.Unavailable;
        }
        try
        {
            var rows = await grades.ListByStudentAsync(code, year, cycle, ct).ConfigureAwait(false);
            var entered = rows.Where(x => x.Grade is { } grade && double.IsFinite(grade)).ToList();
            var dedup = StudentGradeGrouping.Deduplicate(entered);
            var groups = StudentGradeGrouping.GroupBySubject(dedup);
            RuleSetPayload? ruleSet = null;
            if (rules is not null && selection is { Date: { } date })
            {
                try { ruleSet = await rules.GetForCalculationAsync(year, cycle, date, ct).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException) { }
            }
            string? branch = BranchDetection.DetectBranch(section);
            GradingContextInput context = new() { CycleCode = cycle, SchoolYear = year, StreamCode = branch, RuleSet = ruleSet };
            StudentAveragesResult averages = StudentAverages.ComputeStudentAverages(dedup, branch, context);
            if (ruleSet?.CalculationPolicy is null)
            {
                averages = averages with
                {
                    Incomplete = true,
                    Metadata = averages.Metadata with
                    {
                        Status = "incomplete", OfficialExportBlocked = true, Code = StageRuleErrorCodes.RulesUnavailable,
                    },
                };
            }
            TermSubjectAverages first = StudentAverages.ComputeTermSubjectAverages(dedup, 1, branch, context);
            TermSubjectAverages second = StudentAverages.ComputeTermSubjectAverages(dedup, 2, branch, context);
            var annual = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (string subject in first.Values.Keys.Union(second.Values.Keys, StringComparer.Ordinal))
            {
                bool hasFirst = first.Values.TryGetValue(subject, out double a);
                bool hasSecond = second.Values.TryGetValue(subject, out double b);
                annual[subject] = GradeValues.Round2(hasFirst && hasSecond ? (a + b) / 2 : hasFirst ? a : b);
            }
            var subjects = groups.OrderBy(x => x.Key, StringComparer.Create(CultureInfo.GetCultureInfo("ar"), true))
                .Select(x => new StudentCardSubject(x.Key, annual.TryGetValue(x.Key, out double average) ? average : null,
                    StudentGradeGrouping.BuildSemesterGroups(x.Value), StudentGradeGrouping.ShowSemesterHeaders(x.Value))).ToArray();
            bool preliminary = dedup.Any(x => IsSemester(x, 1)) && !dedup.Any(x => IsSemester(x, 2));
            return new GradeData(averages, subjects, annual, true,
                ruleSet is { HasActiveSet: true, CalculationPolicy: not null }, preliminary);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return GradeData.Unavailable;
        }
    }

    private async Task<AbsenceData> LoadAbsencesAsync(string code, string year, string cycle, CancellationToken ct)
    {
        if (absences is null)
        {
            return AbsenceData.Unavailable;
        }
        try
        {
            var rows = await absences.GetByStudentCodeAsync(code, year, cycle, ct).ConfigureAwait(false);
            var months = rows.GroupBy(x => MonthKey(x, year), StringComparer.Ordinal)
                .Select(group => new ProfileAbsenceMonth(group.Key,
                    group.Where(x => x.AbsenceType == AbsenceType.Justified).Sum(x => x.Hours),
                    group.Where(x => x.AbsenceType == AbsenceType.Unjustified).Sum(x => x.Hours)))
                .OrderBy(x => x.Key, StringComparer.Ordinal).ToArray();
            return new AbsenceData(months.Sum(x => x.JustifiedHours), months.Sum(x => x.UnjustifiedHours), months, true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return AbsenceData.Unavailable;
        }
    }

    private static bool IsSemester(GradeRecord grade, int semester) =>
        double.TryParse(grade.Semester, NumberStyles.Float, CultureInfo.InvariantCulture, out double term) && term == semester;

    internal static string MonthKey(AbsenceDto row, string schoolYear)
    {
        if (row.AbsenceDate is { } date)
        {
            return date.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        }
        string raw = row.Month?.Trim() ?? string.Empty;
        if (raw.Length == 7 && raw[4] == '-' && AbsenceMonth.IsValid(raw))
        {
            return raw;
        }
        string[] parts = raw.Split('/', '-');
        if (parts.Length == 2 && parts[1].Length == 4
            && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int statedMonth)
            && statedMonth is >= 1 and <= 12
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int statedYear))
        {
            return $"{statedYear:D4}-{statedMonth:D2}";
        }
        string[] names = ["يناير", "فبراير", "مارس", "أبريل", "ماي", "يونيو", "يوليوز", "غشت", "شتنبر", "أكتوبر", "نونبر", "دجنبر"];
        int namedMonth = Array.FindIndex(names, name => raw.Contains(name, StringComparison.Ordinal)) + 1;
        string monthText = namedMonth > 0 ? namedMonth.ToString(CultureInfo.InvariantCulture) : AbsenceMonth.Canonicalize(raw);
        if (int.TryParse(monthText, NumberStyles.None, CultureInfo.InvariantCulture, out int month) && month is >= 1 and <= 12)
        {
            string start = schoolYear.Split('/', '-')[0];
            if (int.TryParse(start, NumberStyles.None, CultureInfo.InvariantCulture, out int year) && year >= 2000)
            {
                return $"{(month >= 9 ? year : year + 1):D4}-{month:D2}";
            }
            return namedMonth > 0 ? raw : $"m-{month:D2}";
        }
        return raw.Length == 0 ? "غير محدد" : raw;
    }

    private sealed record GradeData(StudentAveragesResult? Averages, IReadOnlyList<StudentCardSubject> Subjects,
        IReadOnlyDictionary<string, double> SubjectAverages, bool Available, bool RulesAvailable, bool Preliminary)
    {
        public static GradeData Unavailable => new(null, [], new Dictionary<string, double>(), false, false, false);
    }
    private sealed record AbsenceData(double Justified, double Unjustified, IReadOnlyList<ProfileAbsenceMonth> Months, bool Available)
    {
        public static AbsenceData Unavailable => new(0, 0, [], false);
    }
}
