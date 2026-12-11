using System.Globalization;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.StageRules;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;

namespace Pencil2.Application.Profile;

public sealed record ProfileAbsenceMonth(string Key, double JustifiedHours, double UnjustifiedHours);
public sealed record ProfileEnrollment(
    string SchoolYear,
    string? Section,
    string Level,
    StudentStatus Status = StudentStatus.Active);
public sealed record CalculationPreview(string Token, DateTimeOffset ExpiresAtUtc);
public sealed record StudentProfileDto(
    StudentDto? Student, bool IdentityAvailable,
    StudentAveragesResult? Averages, IReadOnlyList<StudentCardSubject> Subjects,
    IReadOnlyDictionary<string, double> SubjectAverages, bool GradesAvailable, bool RulesAvailable, bool Preliminary,
    double JustifiedHours, double UnjustifiedHours, IReadOnlyList<ProfileAbsenceMonth> AbsenceMonths,
    bool AbsencesAvailable, IReadOnlyList<ProfileEnrollment> History, bool HistoryAvailable,
    CalculationReferenceDateSelection? ReferenceDate = null,
    StudentAgeEvaluation? AgeEvaluation = null,
    CalculationPreview? CalculationPreview = null)
{
    public int SubjectCount => Subjects.Count;
    public bool HasSubjects => Subjects.Count > 0;
    public bool HasHistory => History.Count > 0;
    public bool HasAbsenceMonths => AbsenceMonths.Count > 0;
    public bool ShowIncompleteRulesWarning => HasSubjects && Averages?.Incomplete == true;
    public bool ShowLegacyPolicyWarning => HasSubjects && Averages?.Metadata.Policy?.IsLegacy == true;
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
    TimeProvider? clock = null,
    ISectionLevelProvider? sectionLevels = null,
    LevelAgePolicyService? agePolicies = null) : IStudentProfileQuery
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
        Student? currentRow = null;
        bool identityAvailable = true;
        try
        {
            currentRow = await students.GetByCodeAsync(studentCode, year, cycle, ct).ConfigureAwait(false);
            student = currentRow is null ? null : StudentMapper.ToDto(currentRow);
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
                .Select(x => new ProfileEnrollment(x.SchoolYear, x.Section, x.Level, x.Status)).ToArray();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            historyAvailable = false;
        }
        CalculationReferenceDateSelection? selection =
            CalculationReferenceDate.Resolve(year, referenceDate, clock ?? TimeProvider.System);
        ProfileEnrollment? yearEnrollment = student is null
            ? history.FirstOrDefault(x => string.Equals(x.SchoolYear, year, StringComparison.Ordinal))
            : null;
        var gradeData = await LoadGradesAsync(
            studentCode,
            year,
            cycle,
            student?.Section ?? yearEnrollment?.Section,
            student?.Level ?? yearEnrollment?.Level,
            selection,
            ct).ConfigureAwait(false);
        var absenceData = await LoadAbsencesAsync(studentCode, year, cycle, ct).ConfigureAwait(false);
        StudentAgeEvaluation? ageEvaluation = await BuildAgeEvaluationAsync(
            currentRow, year, cycle, historyAvailable, history, gradeData.CurrentLevels, ct).ConfigureAwait(false);
        return new StudentProfileDto(student, identityAvailable, gradeData.Averages, gradeData.Subjects,
            gradeData.SubjectAverages, gradeData.Available, gradeData.RulesAvailable, gradeData.Preliminary,
            absenceData.Justified, absenceData.Unjustified, absenceData.Months, absenceData.Available,
            history, historyAvailable, selection, ageEvaluation);
    }

    private async Task<StudentAgeEvaluation?> BuildAgeEvaluationAsync(
        Student? current,
        string year,
        string cycle,
        bool historyAvailable,
        IReadOnlyList<ProfileEnrollment> history,
        IReadOnlyDictionary<string, string>? preloadedCurrentLevels,
        CancellationToken ct)
    {
        if (current is null || sectionLevels is null)
        {
            return null;
        }

        LevelAgePolicy policy = agePolicies is null
            ? LevelAgePolicy.Default
            : await agePolicies.GetForCycleAsync(cycle, ct).ConfigureAwait(false);
        IReadOnlyDictionary<string, string> currentLevels = preloadedCurrentLevels
            ?? await sectionLevels.GetLevelsAsync(year, cycle, ct).ConfigureAwait(false);
        string? canonical = EducationLevelStageResolver.ResolveFromSections(
            cycle, currentLevels, current.Section, current.Level);
        var prior = new List<PriorEnrollmentRecord>();
        bool effectiveHistoryAvailable = historyAvailable;
        if (historyAvailable && StudentAge.TryParseStartYear(year, out int targetStartYear))
        {
            var historyByYear = history
                .Where(row => row.Status == StudentStatus.Active
                    && StudentAge.TryParseStartYear(row.SchoolYear, out int startYear)
                    && startYear < targetStartYear)
                .GroupBy(row => row.SchoolYear, StringComparer.Ordinal);
            foreach (IGrouping<string, ProfileEnrollment> historyYear in historyByYear)
            {
                IReadOnlyDictionary<string, string> derived;
                try
                {
                    derived = await sectionLevels.GetLevelsAsync(historyYear.Key, cycle, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    effectiveHistoryAvailable = false;
                    prior.Clear();
                    break;
                }

                foreach (ProfileEnrollment row in historyYear)
                {
                    prior.Add(new(
                        row.SchoolYear,
                        EducationLevelStageResolver.ResolveFromSections(
                            cycle, derived, row.Section, row.Level),
                        row.Status));
                }
            }
        }

        return StudentAgeRiskEvaluator.Evaluate(
            current.Status,
            current.BirthDate,
            StudentAge.ReferenceDateForSchoolYear(year),
            canonical,
            prior,
            effectiveHistoryAvailable,
            policy,
            year);
    }

    private async Task<GradeData> LoadGradesAsync(
        string code,
        string year,
        string cycle,
        string? studentSection,
        string? studentLevel,
        CalculationReferenceDateSelection? selection,
        CancellationToken ct)
    {
        if (grades is null)
        {
            return GradeData.Unavailable;
        }
        try
        {
            var rows = await grades.ListByStudentAsync(code, year, cycle, ct).ConfigureAwait(false);
            var dedup = StudentGradeGrouping.Deduplicate(rows.Where(StudentAverages.IsEnteredOrJustified))
                .Where(grade => GradeValues.IsGradeEntered(grade.Grade))
                .ToList();
            var groups = StudentGradeGrouping.GroupBySubject(dedup);
            RuleSetPayload? ruleSet = null;
            if (rules is not null && selection is { Date: { } date })
            {
                try { ruleSet = await rules.GetForCalculationAsync(year, cycle, date, ct).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException) { }
            }
            string section = !string.IsNullOrWhiteSpace(studentSection)
                ? studentSection.Trim()
                : GradingContextBuilder.ResolveGradeSection(dedup);
            IReadOnlyDictionary<string, string>? currentLevels = null;
            if (sectionLevels is not null && dedup.Count > 0 && section.Length > 0)
            {
                try { currentLevels = await sectionLevels.GetLevelsAsync(year, cycle, ct).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException) { }
            }
            string levelCode = GradingContextBuilder.ResolveLevelCode(studentLevel, section, cycle, currentLevels);
            string? branch = BranchDetection.DetectBranch(section);
            GradingContextInput context = new()
            {
                CycleCode = cycle,
                SchoolYear = year,
                Section = section,
                LevelCode = levelCode,
                StreamCode = branch,
                RuleSet = ruleSet,
            };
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
            IReadOnlyDictionary<string, double> annual =
                StudentAverages.ComputeAnnualSubjectAverages(dedup, branch, context);
            var subjects = groups.OrderBy(x => x.Key, StringComparer.Create(CultureInfo.GetCultureInfo("ar"), true))
                .Select(x => new StudentCardSubject(x.Key, annual.TryGetValue(x.Key, out double average) ? average : null,
                    StudentGradeGrouping.BuildSemesterGroups(x.Value), StudentGradeGrouping.ShowSemesterHeaders(x.Value))).ToArray();
            bool preliminary = dedup.Any(x => IsSemester(x, 1)) && !dedup.Any(x => IsSemester(x, 2));
            return new GradeData(averages, subjects, annual, true,
                ruleSet is { HasActiveSet: true, CalculationPolicy: not null }, preliminary, currentLevels);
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
            if (SchoolYearCalendar.TryToYearMonth(schoolYear, month, out string? yearMonth))
            {
                return yearMonth;
            }
            return namedMonth > 0 ? raw : $"m-{month:D2}";
        }
        return raw.Length == 0 ? "غير محدد" : raw;
    }

    private sealed record GradeData(StudentAveragesResult? Averages, IReadOnlyList<StudentCardSubject> Subjects,
        IReadOnlyDictionary<string, double> SubjectAverages, bool Available, bool RulesAvailable, bool Preliminary,
        IReadOnlyDictionary<string, string>? CurrentLevels = null)
    {
        public static GradeData Unavailable => new(null, [], new Dictionary<string, double>(), false, false, false);
    }
    private sealed record AbsenceData(double Justified, double Unjustified, IReadOnlyList<ProfileAbsenceMonth> Months, bool Available)
    {
        public static AbsenceData Unavailable => new(0, 0, [], false);
    }
}
