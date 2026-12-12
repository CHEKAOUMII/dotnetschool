using System.Reflection;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.Profile;
using Pencil2.Application.StageRules;
using Pencil2.Application.Students;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Application.Tests.Profile;

public sealed class StudentProfileQueryTests
{
    [Fact]
    public async Task HistoryAndAbsencesUseTheSelectedCycleAndSchoolYear()
    {
        var proxy = DispatchProxy.Create<IStudentRepository, StudentRepositoryProxy>();
        var students = (StudentRepositoryProxy)proxy;
        students.Rows =
        [
            Student("2024/2025", "C"), Student("2025/2026", "C"), Student("2023/2024", "Q"),
        ];
        var absences = new AbsenceStore([
            Absence("9", AbsenceType.Justified, 2), Absence("1", AbsenceType.Unjustified, 3),
        ]);
        var query = new StudentProfileQuery(Actor(), proxy, absences: absences);
        StudentProfileDto result = await query.BuildAsync("M1", "2025/2026");
        Assert.True(result.IdentityAvailable);
        Assert.Equal(["2025/2026", "2024/2025"], result.History.Select(x => x.SchoolYear));
        Assert.Equal(["2025-09", "2026-01"], result.AbsenceMonths.Select(x => x.Key));
        Assert.Equal(2, result.JustifiedHours);
        Assert.Equal(3, result.UnjustifiedHours);
        Assert.False(result.GradesAvailable);
    }

    [Fact]
    public async Task MonthlyAbsenceGroupingRespectsAugustThroughJulyBoundariesInChronologicalOrder()
    {
        var proxy = DispatchProxy.Create<IStudentRepository, StudentRepositoryProxy>();
        ((StudentRepositoryProxy)proxy).Rows = [Student("2026/2027", "C")];
        var absences = new AbsenceStore(
        [
            new(1, null, "M1", null, null, null, "7", AbsenceType.Justified, 1, 0, null, "2026/2027", "C"),
            new(2, null, "M1", null, null, null, "1", AbsenceType.Unjustified, 2, 0, null, "2026/2027", "C"),
            new(3, null, "M1", null, null, null, "9", AbsenceType.Justified, 3, 0, null, "2026/2027", "C"),
            new(4, null, "M1", null, null, null, "8", AbsenceType.Unjustified, 4, 0, null, "2026/2027", "C"),
            new(5, null, "M1", null, null, null, "غشت", AbsenceType.Justified, 1.5, 0, null, "2026/2027", "C"),
            new(6, null, "M1", null, null, null, "يوليوز", AbsenceType.Unjustified, 2.5, 0, null, "2026/2027", "C"),
            new(7, null, "M1", null, null, null, "شتنبر", AbsenceType.Unjustified, 0.5, 0, null, "2026/2027", "C"),
            new(8, null, "M1", null, null, null, "يناير", AbsenceType.Justified, 1, 0, null, "2026/2027", "C"),
        ]);
        var query = new StudentProfileQuery(Actor(), proxy, absences: absences);

        StudentProfileDto result = await query.BuildAsync("M1", "2026/2027");

        Assert.Equal(["2026-08", "2026-09", "2027-01", "2027-07"], result.AbsenceMonths.Select(x => x.Key));
        Assert.Equal(new ProfileAbsenceMonth("2026-08", 1.5, 4), result.AbsenceMonths[0]);
        Assert.Equal(new ProfileAbsenceMonth("2026-09", 3, 0.5), result.AbsenceMonths[1]);
        Assert.Equal(new ProfileAbsenceMonth("2027-01", 1, 2), result.AbsenceMonths[2]);
        Assert.Equal(new ProfileAbsenceMonth("2027-07", 1, 2.5), result.AbsenceMonths[3]);
    }

    [Fact]
    public async Task MonthlyAbsenceGroupingPreservesExplicitDatedAndYearQualifiedMonthsAndInvalidFallbacks()
    {
        var proxy = DispatchProxy.Create<IStudentRepository, StudentRepositoryProxy>();
        ((StudentRepositoryProxy)proxy).Rows = [Student("2026/2027", "C")];
        var absences = new AbsenceStore(
        [
            new(1, null, "M1", null, null, new DateOnly(2026, 8, 15), "8", AbsenceType.Justified, 2, 0, null, "2026/2027", "C"),
            new(2, null, "M1", null, null, null, "2026-08", AbsenceType.Unjustified, 1, 0, null, "2026/2027", "C"),
            new(3, null, "M1", null, null, null, "08/2026", AbsenceType.Justified, 3, 0, null, "2026/2027", "C"),
            new(4, null, "M1", null, null, null, "2026-13", AbsenceType.Unjustified, 1, 0, null, "2026/2027", "C"),
            new(5, null, "M1", null, null, null, "", AbsenceType.Justified, 0.5, 0, null, "2026/2027", "C"),
        ]);
        var query = new StudentProfileQuery(Actor(), proxy, absences: absences);

        StudentProfileDto result = await query.BuildAsync("M1", "2026/2027");

        Assert.Contains(new ProfileAbsenceMonth("2026-08", 5, 1), result.AbsenceMonths);
        Assert.Contains(new ProfileAbsenceMonth("2026-13", 0, 1), result.AbsenceMonths);
        Assert.Contains(new ProfileAbsenceMonth("غير محدد", 0.5, 0), result.AbsenceMonths);

        Assert.Equal("m-08", StudentProfileQuery.MonthKey(Absence("8", AbsenceType.Justified, 1), "invalid-year"));
        Assert.Equal("غشت", StudentProfileQuery.MonthKey(Absence("غشت", AbsenceType.Justified, 1), "invalid-year"));
    }

    [Fact]
    public async Task MissingRulesKeepGradesAndMarkAverageIncomplete()
    {
        var proxy = DispatchProxy.Create<IStudentRepository, StudentRepositoryProxy>();
        ((StudentRepositoryProxy)proxy).Rows = [Student("2025/2026", "C")];
        var query = new StudentProfileQuery(Actor(), proxy, new GradeStore([Grade("الرياضيات", 10, "1")]));
        StudentProfileDto result = await query.BuildAsync("M1", "2025/2026");
        Assert.True(result.GradesAvailable);
        Assert.True(result.Averages!.Incomplete);
        Assert.False(result.RulesAvailable);
        Assert.True(result.Preliminary);
        Assert.Single(result.Subjects);
        Assert.Equal(10, result.Subjects[0].Average);
    }

    [Fact]
    public async Task SubjectAndGeneralAnnualAveragesUseSemesterMeans()
    {
        var proxy = DispatchProxy.Create<IStudentRepository, StudentRepositoryProxy>();
        ((StudentRepositoryProxy)proxy).Rows = [Student("2025/2026", "C")];
        GradeRecord previousYear = Grade("الرياضيات", 1, "1");
        previousYear.SchoolYear = "2024/2025";
        GradeRecord otherCycle = Grade("الرياضيات", 2, "1");
        otherCycle.CycleCode = "Q";
        var grades = new GradeStore([Grade("الرياضيات", 10, "1"), Grade("الرياضيات", 10, "2"), Grade("اللغة العربية", 20, "1"), previousYear, otherCycle]);
        var query = new StudentProfileQuery(Actor(), proxy, grades, rules: new RuleStore(), clock: new FixedClock());
        StudentProfileDto result = await query.BuildAsync("M1", "2025/2026");
        Assert.Equal(15, result.Averages!.Term1);
        Assert.Equal(10, result.Averages.Term2);
        Assert.Equal(12.5, result.Averages.General);
        Assert.True(result.RulesAvailable);
        Assert.Equal(10, result.SubjectAverages["الرياضيات"]);
        Assert.Equal(20, result.SubjectAverages["اللغة العربية"]);
        Assert.False(result.Preliminary);
    }

    [Fact]
    public async Task HistoricalSchoolYearLoadsRulesWithResolvedReferenceDate()
    {
        var proxy = DispatchProxy.Create<IStudentRepository, StudentRepositoryProxy>();
        ((StudentRepositoryProxy)proxy).Rows = [Student("2024/2025", "C")];
        GradeRecord mathT1 = Grade("الرياضيات", 14, "1");
        mathT1.SchoolYear = "2024/2025";
        var grades = new GradeStore([mathT1]);
        var query = new StudentProfileQuery(Actor(), proxy, grades, rules: new RuleStore(), clock: new FixedClock());

        // Default historical reference date (July 31, 2025)
        StudentProfileDto result = await query.BuildAsync("M1", "2024/2025");

        Assert.True(result.RulesAvailable);
        Assert.NotNull(result.Averages);
        Assert.Equal(14, result.Averages.General);
        Assert.NotNull(result.ReferenceDate);
        Assert.True(result.ReferenceDate.IsHistoricalDefault);
        Assert.Equal(new DateOnly(2025, 7, 31), result.ReferenceDate.Date);
        Assert.Equal("ناجح", result.PassingText);
    }

    private sealed class RuleStore : IStageRuleSetStore
    {
        public Task<RuleSetPayload?> GetForCalculationAsync(string schoolYear, string cycleCode, DateOnly referenceDate, CancellationToken ct = default) =>
            GetActiveAsync(schoolYear, cycleCode, ct);

        public Task<RuleSetPayload?> GetActiveAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<RuleSetPayload?>(new RuleSetPayload
            {
                RuleSet = new StageRuleSet { Id = 1, Status = RuleSetStatuses.Active },
                CalculationPolicy = CalculationPolicy.Legacy(1, 1, cycleCode),
                Coefficients =
                [
                    new CoefficientRuleRow { RuleSetId = 1, CycleCode = "C", LevelCode = "*", StreamCode = "*", SubjectCode = "MATH", Coefficient = 1, Source = RuleSource.Official },
                    new CoefficientRuleRow { RuleSetId = 1, CycleCode = "C", LevelCode = "*", StreamCode = "*", SubjectCode = "ARABIC", Coefficient = 1, Source = RuleSource.Official },
                ],
            });
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2025, 10, 1, 0, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private static StubActorProvider Actor() => new(new ActorContext(1, "C", new HashSet<string> { Roles.Directeur }));
    private static Student Student(string year, string cycle) => new() { Code = "M1", FullName = "A", SchoolYear = year, CycleCode = cycle, Level = "1", SchoolName = "S" };
    private static GradeRecord Grade(string subject, double grade, string semester) => new() { StudentCode = "M1", SchoolYear = "2025/2026", CycleCode = "C", Subject = subject, Grade = grade, Semester = semester };
    private static AbsenceDto Absence(string month, AbsenceType type, double hours) => new(1, null, "M1", null, null, null, month, type, hours, 0, null, "2025/2026", "C");

    public class StudentRepositoryProxy : DispatchProxy
    {
        public IReadOnlyList<Student> Rows { get; set; } = [];
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
        {
            nameof(IStudentRepository.GetByCodeAsync) => Task.FromResult(Rows.SingleOrDefault(x => x.Code == (string)args![0]! && x.SchoolYear == (string)args[1]! && x.CycleCode == (string)args[2]!)),
            nameof(IStudentRepository.ListEnrollmentsByCodeAsync) => Task.FromResult<IReadOnlyList<Student>>(Rows.Where(x => x.Code == (string)args![0]! && x.CycleCode == (string)args[1]!).ToArray()),
            _ => throw new NotSupportedException(),
        };
    }

    private sealed class GradeStore(IReadOnlyList<GradeRecord> rows) : IGradeStore
    {
        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(string code, string year, string cycle, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>(rows.Where(x => x.StudentCode == code && x.SchoolYear == year && x.CycleCode == cycle).ToArray());
        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(string year, string cycle, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(GradeFilter filter, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveManyAsync(IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAsync(int id, string? actor, string? reason, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class AbsenceStore(IReadOnlyList<AbsenceDto> rows) : IAbsenceRepository
    {
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentCodeAsync(string code, string year, string cycle, CancellationToken ct = default) => Task.FromResult(rows);
        public Task<IReadOnlyList<AbsenceDto>> ListByYearAsync(string year, string cycle, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentIdAsync(long id, string year, string cycle, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<AbsenceDto>> GetBySectionAsync(string section, string year, string cycle, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> UpsertAsync(Absence row, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> DeleteByIdAsync(long id, string cycle, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> DeleteByYearAsync(string year, string cycle, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<AbsenceStatsDto> GetStatsAsync(string year, string cycle, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(string year, string cycle, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>> DistinctKeysByYearAsync(string year, string cycle, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
