using System.Reflection;
using Pencil2.Application.Auth;
using Pencil2.Application.Profile;
using Pencil2.Application.Students;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Profile;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Application.Tests.Students;

public sealed class StudentAgeRiskQueryTests
{
    private const string Year = "2024/2025";
    private static readonly StubActorProvider Actor =
        new(new ActorContext(1, CycleCodes.Collegial, new HashSet<string> { Roles.Directeur }));

    [Fact]
    public async Task CohortUsesActiveRowsStableReferenceAndCanonicalHistoricalLevel()
    {
        Student current = Student("M1", "أحمد", Year, "1AC-1", "1AC",
            new DateOnly(2009, 1, 1));
        Student future = Student("M2", "مريم", Year, "1AC-1", "1AC",
            new DateOnly(2025, 1, 1));
        Student inactive = Student("M3", "سليم", Year, "1AC-1", "1AC",
            new DateOnly(2009, 1, 1));
        inactive.Status = StudentStatus.NotEnrolled;
        Student[] rows = [current, future, inactive];
        StudentHistoricalEnrollment[] history =
        [
            new("M1", "2023/2024", "1APIC-1", "1APIC", StudentStatus.Active),
            new("M1", "2022/2023", "1AC-2", "1AC", StudentStatus.Active),
        ];
        var proxy = DispatchProxy.Create<IStudentRepository, AgeRepositoryProxy>();
        var repository = (AgeRepositoryProxy)proxy;
        repository.Current = rows;
        repository.Prior = history;

        StudentAgeRiskQueryService service =
            new(proxy, Actor, new Sections());
        AgeRiskCohortSnapshot snapshot = await service.BuildAsync(Year);

        Assert.Equal(2, snapshot.ByLevel.Single().ActiveCount);
        Assert.Equal(1, snapshot.ByLevel.Single().InvalidOrMissingBirthDateCount);
        Assert.Equal(RiskLevel.Critical, snapshot.ByStudentCode["M1"].FinalRiskLevel);
        Assert.Equal(2, snapshot.ByStudentCode["M1"].CurrentLevelRepetitions);
        Assert.DoesNotContain(snapshot.ByStudentCode, pair => pair.Key == "M3");
        Assert.Equal(15, snapshot.AllLevelsAgeBuckets.Single().Age);
    }

    [Fact]
    public async Task MissingHistoryIsUnavailableWithoutInventingRepetitionRisk()
    {
        Student current = Student("M1", "أحمد", Year, "1AC-1", "1AC", null);
        var proxy = DispatchProxy.Create<IStudentRepository, AgeRepositoryProxy>();
        var repository = (AgeRepositoryProxy)proxy;
        repository.Current = [current];
        repository.ThrowOnPrior = true;

        StudentAgeRiskQueryService service =
            new(proxy, Actor, new Sections());
        AgeRiskCohortSnapshot snapshot = await service.BuildAsync(Year);

        Assert.False(snapshot.ByStudentCode["M1"].HistoryAvailable);
        Assert.Null(snapshot.ByStudentCode["M1"].RepetitionRiskLevel);
        Assert.Null(snapshot.ByStudentCode["M1"].FinalRiskLevel);
        Assert.Empty(snapshot.AtRiskStudents);
    }

    [Fact]
    public async Task ProfileAndCohortEvaluationAreIdenticalForHistoricalRows()
    {
        Student current = Student("M1", "أحمد", Year, "1AC-1", "1AC",
            new DateOnly(2009, 6, 1));
        Student priorActive = Student("M1", "أحمد", "2023/2024", "1AC-1", "1AC",
            new DateOnly(2009, 6, 1));
        Student priorNotEnrolled = Student(
            "M1", "أحمد", "2022/2023", "1AC-1", "1AC", new DateOnly(2009, 6, 1));
        priorNotEnrolled.Status = StudentStatus.NotEnrolled;
        Student[] all = [current, priorActive, priorNotEnrolled];
        var proxy = DispatchProxy.Create<IStudentRepository, AgeRepositoryProxy>();
        var repository = (AgeRepositoryProxy)proxy;
        repository.Current = all;
        repository.Prior =
        [
            new("M1", "2023/2024", "1AC-1", "1AC", StudentStatus.Active),
            new("M1", "2022/2023", "1AC-1", "1AC", StudentStatus.NotEnrolled),
        ];

        Sections sections = new();
        AgeRiskCohortSnapshot cohort =
            await new StudentAgeRiskQueryService(proxy, Actor, sections).BuildAsync(Year);
        StudentProfileDto profile =
            await new StudentProfileQuery(Actor, proxy, sectionLevels: sections)
                .BuildAsync("M1", Year);

        Assert.Equal(cohort.ByStudentCode["M1"], profile.AgeEvaluation);
    }

    [Fact]
    public async Task SectionLevelFailureOnlyMarksStudentsWhoNeedThatHistoryUnavailable()
    {
        Student currentOne = Student("M1", "أحمد", Year, "1AC-1", "1AC", null);
        Student currentTwo = Student("M2", "بدر", Year, "1AC-2", "1AC", null);
        Student m1PriorOne = Student(
            "M1", "أحمد", "2023/2024", "1AC-1", "1AC", null);
        Student m1PriorTwo = Student(
            "M1", "أحمد", "2022/2023", "1AC-1", "1AC", null);
        Student m2Prior = Student(
            "M2", "بدر", "2021/2022", "1AC-2", "1AC", null);
        var proxy = DispatchProxy.Create<IStudentRepository, AgeRepositoryProxy>();
        var repository = (AgeRepositoryProxy)proxy;
        repository.Current =
        [
            currentOne, currentTwo, m1PriorOne, m1PriorTwo, m2Prior,
        ];
        repository.Prior =
        [
            new("M1", "2023/2024", "1AC-1", "1AC", StudentStatus.Active),
            new("M1", "2022/2023", "1AC-1", "1AC", StudentStatus.Active),
            new("M2", "2021/2022", "1AC-2", "1AC", StudentStatus.Active),
        ];
        Sections sections = new();
        sections.ThrowOnYears.Add("2021/2022");

        AgeRiskCohortSnapshot cohort =
            await new StudentAgeRiskQueryService(proxy, Actor, sections).BuildAsync(Year);
        StudentProfileQuery profileQuery = new(Actor, proxy, sectionLevels: sections);
        StudentProfileDto profileOne = await profileQuery.BuildAsync("M1", Year);
        StudentProfileDto profileTwo = await profileQuery.BuildAsync("M2", Year);

        StudentAgeEvaluation one = cohort.ByStudentCode["M1"];
        Assert.Equal(RiskLevel.Critical, one.FinalRiskLevel);
        Assert.Equal(2, one.TotalObservedRepetitions);
        Assert.True(one.HistoryAvailable);
        Assert.Equal(one, profileOne.AgeEvaluation);
        StudentAgeEvaluation two = cohort.ByStudentCode["M2"];
        Assert.False(two.HistoryAvailable);
        Assert.Null(two.RepetitionRiskLevel);
        Assert.Equal(two, profileTwo.AgeEvaluation);
    }

    [Fact]
    public async Task HistoricalSectionCancellationIsPropagated()
    {
        Student current = Student("M1", "أحمد", Year, "1AC-1", "1AC", null);
        var proxy = DispatchProxy.Create<IStudentRepository, AgeRepositoryProxy>();
        var repository = (AgeRepositoryProxy)proxy;
        repository.Current = [current];
        repository.Prior =
        [
            new("M1", "2023/2024", "1AC-1", "1AC", StudentStatus.Active),
        ];
        Sections sections = new();
        sections.CancelOnYears.Add("2023/2024");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new StudentAgeRiskQueryService(proxy, Actor, sections).BuildAsync(Year));
    }

    [Fact]
    public async Task HistoricalRepositoryCancellationIsPropagated()
    {
        Student current = Student("M1", "أحمد", Year, "1AC-1", "1AC", null);
        var proxy = DispatchProxy.Create<IStudentRepository, AgeRepositoryProxy>();
        var repository = (AgeRepositoryProxy)proxy;
        repository.Current = [current];
        repository.CancelOnPrior = true;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new StudentAgeRiskQueryService(proxy, Actor, new Sections()).BuildAsync(Year));
    }

    private static Student Student(
        string code, string name, string year, string section, string level, DateOnly? birthDate) =>
        new()
        {
            Code = code,
            FullName = name,
            BirthDate = birthDate,
            Section = section,
            Level = level,
            SchoolYear = year,
            CycleCode = CycleCodes.Collegial,
            Status = StudentStatus.Active,
            Gender = "m",
        };

    private sealed class Sections : ISectionLevelProvider
    {
        public HashSet<string> ThrowOnYears { get; } = new(StringComparer.Ordinal);
        public HashSet<string> CancelOnYears { get; } = new(StringComparer.Ordinal);

        public Task<IReadOnlyDictionary<string, string>> GetLevelsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            if (CancelOnYears.Contains(schoolYear))
            {
                throw new OperationCanceledException(ct);
            }

            if (ThrowOnYears.Contains(schoolYear))
            {
                throw new InvalidOperationException("section levels unavailable");
            }

            return Task.FromResult<IReadOnlyDictionary<string, string>>(
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["1AC-1"] = "1AC",
                    ["1AC-2"] = "1AC",
                    ["1APIC-1"] = "1APIC",
                });
        }
    }

    public class AgeRepositoryProxy : DispatchProxy
    {
        public Student[] Current { get; set; } = [];
        public StudentHistoricalEnrollment[] Prior { get; set; } = [];
        public bool ThrowOnPrior { get; set; }
        public bool CancelOnPrior { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name switch
            {
                nameof(IStudentRepository.ListByYearAsync) =>
                    Task.FromResult<IReadOnlyList<Student>>(
                        Current.Where(row =>
                            row.SchoolYear == (string)args![0]!
                            && row.CycleCode == (string)args[1]!).ToArray()),
                nameof(IStudentRepository.ListPriorEnrollmentsByCodesAsync) =>
                    CancelOnPrior
                        ? Task.FromException<IReadOnlyList<StudentHistoricalEnrollment>>(
                            new OperationCanceledException())
                        : ThrowOnPrior
                        ? Task.FromException<IReadOnlyList<StudentHistoricalEnrollment>>(
                            new InvalidOperationException("unavailable"))
                        : Task.FromResult<IReadOnlyList<StudentHistoricalEnrollment>>(Prior),
                nameof(IStudentRepository.ListEnrollmentsByCodeAsync) =>
                    Task.FromResult<IReadOnlyList<Student>>(
                        Current.Where(row =>
                            row.Code == (string)args![0]!
                            && row.CycleCode == (string)args[1]!).ToArray()),
                nameof(IStudentRepository.GetByCodeAsync) =>
                    Task.FromResult(Current.SingleOrDefault(row =>
                        row.Code == (string)args![0]!
                        && row.SchoolYear == (string)args[1]!
                        && row.CycleCode == (string)args[2]!)),
                _ => throw new NotSupportedException(targetMethod?.Name),
            };
    }
}
