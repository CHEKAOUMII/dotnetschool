using Pencil2.Application.Auth;
using Pencil2.Application.Common;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Profile;
using Pencil2.Domain.Students;

namespace Pencil2.Application.Students;

public sealed record AgeRiskStudent(
    Student Student,
    StudentAgeEvaluation Evaluation);

public sealed record AgeRiskBucket(
    int Age,
    int Count,
    int Males,
    int Females,
    int RiskCount,
    int CriticalCount);

public sealed record AgeRiskCohortSnapshot(
    string SchoolYear,
    string CycleCode,
    LevelAgePolicy Policy,
    IReadOnlyList<LevelAgeSummary> ByLevel,
    IReadOnlyDictionary<string, StudentAgeEvaluation> ByStudentCode,
    IReadOnlyList<AgeRiskStudent> AtRiskStudents,
    IReadOnlyList<AgeRiskBucket> AllLevelsAgeBuckets,
    IReadOnlyDictionary<string, IReadOnlyList<AgeRiskBucket>> AgeBucketsByLevel,
    IReadOnlyList<AgeRiskStudent> Students)
{
    public IReadOnlyDictionary<string, string> SectionLevels { get; init; }
        = new Dictionary<string, string>(StringComparer.Ordinal);
}

public sealed record AgeRiskVisibleAnnotation(
    LevelAgePolicy Policy,
    string CycleCode,
    IReadOnlyDictionary<string, StudentAgeEvaluation> ByStudentCode)
{
    public static AgeRiskVisibleAnnotation Empty { get; } = new(
        LevelAgePolicy.Default,
        string.Empty,
        new Dictionary<string, StudentAgeEvaluation>(StringComparer.Ordinal));
}

public interface IStudentAgeRiskQueryService
{
    Task<AgeRiskCohortSnapshot> BuildAsync(
        string schoolYear, CancellationToken ct = default);
    Task<AgeRiskCohortSnapshot> BuildAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);

    /// <summary>
    /// Evaluates only the given rows. The default returns no evaluations so
    /// existing doubles keep their full-cohort <see cref="BuildAsync"/> path.
    /// </summary>
    Task<AgeRiskVisibleAnnotation> AnnotateAsync(
        string schoolYear,
        IReadOnlyList<StudentDto> students,
        CancellationToken ct = default) =>
        Task.FromResult(AgeRiskVisibleAnnotation.Empty);
}

public sealed class StudentAgeRiskQueryService(
    IStudentRepository students,
    IActorProvider actor,
    ISectionLevelProvider sections,
    LevelAgePolicyService? policies = null) : IStudentAgeRiskQueryService
{
    [ReadOnlyOperation]
    public async Task<AgeRiskCohortSnapshot> BuildAsync(
        string schoolYear, CancellationToken ct = default)
    {
        string cycle = AccessPolicy.RequireCycle(actor.Current);
        return await BuildAsync(schoolYear, cycle, ct).ConfigureAwait(false);
    }

    [ReadOnlyOperation]
    public async Task<AgeRiskCohortSnapshot> BuildAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        string actorCycle = AccessPolicy.RequireCycle(actor.Current);
        if (!string.Equals(actorCycle, cycleCode, StringComparison.Ordinal))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden, string.Empty);
        }

        string year = StudentValidation.NormalizeYear(schoolYear);
        DateOnly referenceDate = StudentAge.ReferenceDateForSchoolYear(year);
        LevelAgePolicy policy = policies is null
            ? LevelAgePolicy.Default
            : await policies.GetForCycleAsync(cycleCode, ct).ConfigureAwait(false);
        Student[] active = (await students.ListByYearAsync(year, cycleCode, ct).ConfigureAwait(false))
            .Where(student => student.Status == StudentStatus.Active)
            .ToArray();
        IReadOnlyDictionary<string, string> currentSections =
            await sections.GetLevelsAsync(year, cycleCode, ct).ConfigureAwait(false);
        List<AgeRiskStudent> rows = await EvaluateActiveAsync(
            year, cycleCode, referenceDate, policy, currentSections, active, ct).ConfigureAwait(false);

        var byStudent = rows
            .GroupBy(row => row.Student.Code, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Evaluation, StringComparer.Ordinal);
        string[] levels = rows.Select(row => row.Evaluation.CanonicalLevelKey)
            .Where(level => level is not null)
            .Select(level => level!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(LevelOrder)
            .ToArray();
        LevelAgeSummary[] summaries = levels.Select(level =>
            StudentAgeRiskEvaluator.Summarize(level, policy,
                rows.Select(row => row.Evaluation))).ToArray();
        AgeRiskStudent[] atRisk = rows
            .Where(row => row.Evaluation.FinalRiskLevel is RiskLevel.Risk or RiskLevel.Critical)
            .OrderByDescending(row => row.Evaluation.FinalRiskLevel)
            .ThenByDescending(row => row.Evaluation.AgeGap ?? int.MinValue)
            .ThenByDescending(row => row.Evaluation.TotalObservedRepetitions)
            .ThenByDescending(row =>
                row.Evaluation.CompulsoryStatus == CompulsorySchoolingStatus.WithinCompulsoryAge)
            .ThenBy(row => row.Student.FullName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var bucketsByLevel = new Dictionary<string, IReadOnlyList<AgeRiskBucket>>(
            StringComparer.OrdinalIgnoreCase);
        foreach (string level in levels)
        {
            bucketsByLevel[level] = BuildBuckets(rows.Where(row =>
                string.Equals(row.Evaluation.CanonicalLevelKey, level, StringComparison.OrdinalIgnoreCase)));
        }

        return new(
            year,
            cycleCode,
            policy,
            summaries,
            byStudent,
            atRisk,
            BuildBuckets(rows),
            bucketsByLevel,
            rows)
        {
            SectionLevels = currentSections,
        };
    }

    [ReadOnlyOperation]
    public async Task<AgeRiskVisibleAnnotation> AnnotateAsync(
        string schoolYear,
        IReadOnlyList<StudentDto> students,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(students);
        string cycle = AccessPolicy.RequireCycle(actor.Current);
        string year = StudentValidation.NormalizeYear(schoolYear);
        DateOnly referenceDate = StudentAge.ReferenceDateForSchoolYear(year);
        LevelAgePolicy policy = policies is null
            ? LevelAgePolicy.Default
            : await policies.GetForCycleAsync(cycle, ct).ConfigureAwait(false);
        Student[] active = students
            .Select(ToEvaluationStudent)
            .Where(student => student is not null && student.Status == StudentStatus.Active)
            .Select(student => student!)
            .ToArray();
        IReadOnlyDictionary<string, string> currentSections =
            await sections.GetLevelsAsync(year, cycle, ct).ConfigureAwait(false);
        List<AgeRiskStudent> rows = await EvaluateActiveAsync(
            year, cycle, referenceDate, policy, currentSections, active, ct).ConfigureAwait(false);
        var byStudent = rows
            .GroupBy(row => row.Student.Code, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Evaluation, StringComparer.Ordinal);
        return new AgeRiskVisibleAnnotation(policy, cycle, byStudent);
    }

    private async Task<List<AgeRiskStudent>> EvaluateActiveAsync(
        string year,
        string cycleCode,
        DateOnly referenceDate,
        LevelAgePolicy policy,
        IReadOnlyDictionary<string, string> currentSections,
        Student[] active,
        CancellationToken ct)
    {
        HashSet<string> activeCodes = active.Select(student => student.Code).ToHashSet(StringComparer.Ordinal);
        IReadOnlyList<StudentHistoricalEnrollment>? history =
            await LoadHistoricalEnrollmentsAsync(activeCodes, year, cycleCode, ct).ConfigureAwait(false);
        StudentHistoricalEnrollment[] eligibleHistory = (history ?? [])
            .Where(row => activeCodes.Contains(row.Code)
                && row.Status == StudentStatus.Active
                && StudentAge.TryParseStartYear(row.SchoolYear, out int startYear)
                && startYear < referenceDate.Year)
            .ToArray();
        var historyByCode = eligibleHistory.ToLookup(row => row.Code, StringComparer.Ordinal);
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> levelsByYear =
            await LoadHistoricalSectionLevelsAsync(
                eligibleHistory.Select(row => row.SchoolYear).Distinct(StringComparer.Ordinal),
                cycleCode, ct).ConfigureAwait(false);

        var rows = new List<AgeRiskStudent>(active.Length);
        foreach (Student student in active)
        {
            string? canonical = EducationLevelStageResolver.ResolveFromSections(
                cycleCode, currentSections, student.Section, student.Level);
            IEnumerable<StudentHistoricalEnrollment> prior = historyByCode[student.Code];
            bool historyAvailable = history is not null && prior.All(row => levelsByYear.ContainsKey(row.SchoolYear));
            PriorEnrollmentRecord[] resolvedPrior = historyAvailable
                ? prior.Select(row => new PriorEnrollmentRecord(row.SchoolYear,
                    EducationLevelStageResolver.ResolveFromSections(
                        cycleCode, levelsByYear[row.SchoolYear], row.Section, row.Level),
                    row.Status)).ToArray()
                : [];
            StudentAgeEvaluation evaluation = StudentAgeRiskEvaluator.Evaluate(
                student.Status,
                student.BirthDate,
                referenceDate,
                canonical,
                resolvedPrior,
                historyAvailable,
                policy,
                year);
            rows.Add(new AgeRiskStudent(student, evaluation));
        }

        return rows;
    }

    private static Student? ToEvaluationStudent(StudentDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Code))
        {
            return null;
        }

        StudentStatus status;
        try
        {
            status = StudentStatusCodes.Parse(dto.Status);
        }
        catch (StudentValidationException)
        {
            return null;
        }

        DateOnly? birthDate = DateOnly.TryParseExact(
            dto.BirthDate,
            "yyyy-MM-dd",
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None,
            out DateOnly parsed)
            ? parsed
            : null;
        return new Student
        {
            Code = dto.Code,
            FullName = dto.FullName,
            Gender = dto.Gender,
            BirthDate = birthDate,
            Section = dto.Section,
            Level = dto.Level,
            SchoolYear = dto.SchoolYear,
            CycleCode = dto.CycleCode,
            Status = status,
        };
    }

    private async Task<IReadOnlyList<StudentHistoricalEnrollment>?> LoadHistoricalEnrollmentsAsync(
        IReadOnlyCollection<string> codes, string year, string cycleCode, CancellationToken ct)
    {
        try
        {
            return await students.ListPriorEnrollmentsByCodesAsync(codes, year, cycleCode, ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Age-gap evaluation can proceed even if the repository cannot load history.
            return null;
        }
    }

    private async Task<IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>> LoadHistoricalSectionLevelsAsync(
        IEnumerable<string> years, string cycleCode, CancellationToken ct)
    {
        var levelsByYear = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        foreach (string year in years)
        {
            try
            {
                levelsByYear.Add(year, await sections.GetLevelsAsync(year, cycleCode, ct).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Only students with eligible history in this year lose their repetition signal.
            }
        }

        return levelsByYear;
    }

    private static AgeRiskBucket[] BuildBuckets(IEnumerable<AgeRiskStudent> rows) =>
        rows.Where(row => row.Evaluation.Age.HasValue)
            .GroupBy(row => row.Evaluation.Age!.Value)
            .OrderBy(group => group.Key)
            .Select(group =>
            {
                int males = group.Count(row => IsMale(row.Student.Gender));
                return new AgeRiskBucket(
                    group.Key,
                    group.Count(),
                    males,
                    group.Count() - males,
                    group.Count(row => row.Evaluation.FinalRiskLevel == RiskLevel.Risk),
                    group.Count(row => row.Evaluation.FinalRiskLevel == RiskLevel.Critical));
            })
            .ToArray();

    private static bool IsMale(string? gender) =>
        gender?.Trim() is "ذكر" or "M" or "m"
        || string.Equals(gender?.Trim(), "male", StringComparison.OrdinalIgnoreCase);

    private static int LevelOrder(string level) => level.ToUpperInvariant() switch
    {
        "1AP" => 1, "2AP" => 2, "3AP" => 3, "4AP" => 4, "5AP" => 5, "6AP" => 6,
        "1AC" => 7, "2AC" => 8, "3AC" => 9,
        "TC" => 10, "1BAC" => 11, "2BAC" => 12,
        _ => 99,
    };
}
