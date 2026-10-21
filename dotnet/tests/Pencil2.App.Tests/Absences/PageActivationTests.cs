using System.Globalization;
using Pencil2.App.Absences;
using Pencil2.App.Correspondence;
using Pencil2.App.Navigation;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Students;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.App.Tests.Absences;

/// <summary>H2: the absence/correspondence pages load their data on activation.</summary>
public sealed class PageActivationTests
{
    private const string Year = "2025/2026";
    private const string Cycle = "C";

    private sealed class FakeYearProvider : ISchoolYearProvider
    {
        public string? ActiveYear { get; set; } = Year;
        public event Action<string>? ActiveYearChanged;

        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult(ActiveYear);

        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([Year]);

        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default)
        {
            ActiveYear = schoolYear;
            ActiveYearChanged?.Invoke(schoolYear);
            return Task.CompletedTask;
        }
    }

    private sealed class StubUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) =>
            work(ct);

        public Task<T> ExecuteAsync<T>(
            Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }

    private sealed class FakeStudentResolver : IAbsenceStudentResolver
    {
        public Task<AbsenceStudentOwner?> ResolveAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<AbsenceStudentOwner?>(null);

        public Task<AbsenceStudentOwner?> FindByIdAsync(
            long id, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<AbsenceStudentOwner?>(null);
    }

    private sealed class FakeAbsenceRepository : IAbsenceRepository
    {
        public List<AbsenceDto> Rows { get; } = [];
        public List<StudentAbsenceSummaryDto> Summary { get; } = [];

        public Task<IReadOnlyList<AbsenceDto>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceDto>>(Rows);

        public Task<AbsenceStatsDto> GetStatsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(new AbsenceStatsDto(Rows.Sum(r => r.Hours), [], [], []));

        public Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<StudentAbsenceSummaryDto>>(Summary);

        public Task<IReadOnlyList<AbsenceDto>> GetByStudentCodeAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentIdAsync(
            long studentId, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<AbsenceDto>> GetBySectionAsync(
            string section, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> UpsertAsync(Absence row, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> DeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> DeleteByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>>
            DistinctKeysByYearAsync(
                string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private sealed class FakeCorrespondenceRepository : ICorrespondenceRepository
    {
        public List<CorrespondenceLetterDto> Rows { get; } = [];

        public Task<IReadOnlyList<CorrespondenceLetterDto>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CorrespondenceLetterDto>>(Rows);
        public Task<IReadOnlyList<CorrespondenceLetterDto>> ListByStudentAsync(
            long studentId, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<long> InsertAsync(CorrespondenceLetter letter, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task MarkPrintedAsync(long id, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private sealed class FakeStudentRepository : IStudentRepository
    {
        public List<Student> Rows { get; } = [];

        public Task<IReadOnlyList<Student>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Student>>(Rows);

        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(
            string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<Student?> GetByCodeAsync(string code, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> SearchAsync(string schoolYear, string cycleCode, string name, string className, string code, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<long> InsertAsync(Student student, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<BulkUpsertResult> UpsertBulkAsync(IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> UpdateFieldsAsync(long id, string cycleCode, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> SoftDeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<StudentsByStatusResult> GetByStatusAsync(string schoolYear, string cycleCode, string status, string section, string searchTerm, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> UpdateStatusBulkAsync(IReadOnlyList<(long StudentId, string Status)> items, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlySet<string>> ListCodesAnyCycleAsync(string schoolYear, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<MovementStats> GetMovementStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<bool> ExistsInAnyCycleAsync(string studentCode, string schoolYear, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task InsertMovementAsync(StudentMovement movement, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> UpdateSectionAsync(long id, string cycleCode, string section, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> UpdateStatusAsync(long id, string cycleCode, StudentStatus status, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task SetDocumentStatusAsync(string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<FilesBulkResult> UpsertFilesBulkAsync(IReadOnlyList<FileUpsertItem> items, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> CountTotalAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private static AbsenceService AbsenceService(IAbsenceRepository repo) =>
        new(repo, new FakeStudentResolver(), new StubUnitOfWork(),
            new StubActorProvider(new ActorContext(1, Cycle, new HashSet<string> { Roles.Admin })));

    private static CorrespondenceService CorrespondenceService(ICorrespondenceRepository repo) =>
        new(repo, new FakeStudentResolver(), new StubUnitOfWork(),
            new StubActorProvider(new ActorContext(1, Cycle, new HashSet<string> { Roles.Admin })));

    private static AbsenceDto Absence(string code, DateOnly date, AbsenceType type, double hours = 2) =>
        new(1, null, code, "تلميذ", "1AC-1", date, date.Month.ToString(CultureInfo.InvariantCulture), type, hours, 0, null, Year, Cycle);

    private static Student Student(string code, string name, string section, string level) =>
        new()
        {
            Code = code,
            FullName = name,
            Section = section,
            Level = level,
            SchoolYear = Year,
            CycleCode = Cycle,
        };

    [Fact]
    public async Task AbsencesActivationSeedsYearAndLoadsRows()
    {
        FakeAbsenceRepository repo = new();
        repo.Rows.Add(Absence("M1", new DateOnly(2025, 10, 6), AbsenceType.Unjustified));
        AbsencesViewModel vm = new(AbsenceService(repo), new FakeYearProvider());

        await vm.ActivateAsync();

        Assert.Equal(Year, vm.SchoolYear);
        Assert.Single(vm.Rows);
    }

    [Fact]
    public async Task AnalyticsActivationSeedsYearAndLoadsStats()
    {
        FakeAbsenceRepository repo = new();
        repo.Rows.Add(Absence("M1", new DateOnly(2025, 10, 6), AbsenceType.Unjustified));
        repo.Summary.Add(new StudentAbsenceSummaryDto(1, "M1", "تلميذ", null, "1AC-1", 2, 0, 2));
        AbsenceAnalyticsViewModel vm = new(AbsenceService(repo), new FakeYearProvider());

        await vm.ActivateAsync();

        Assert.Equal(Year, vm.SchoolYear);
        Assert.NotNull(vm.Stats);
        Assert.Equal(2, vm.Stats.TotalHours);
        Assert.NotEmpty(vm.RatioBuckets);
    }

    [Fact]
    public async Task CorrespondenceActivationSeedsYearAndLoadsLetters()
    {
        FakeCorrespondenceRepository repo = new();
        repo.Rows.Add(new CorrespondenceLetterDto(
            1, null, "M1", "تلميذ", "1AC-1", "outgoing", new DateOnly(2025, 10, 6),
            2, Year, Cycle, false));
        CorrespondenceViewModel vm = new(CorrespondenceService(repo), new FakeYearProvider());

        await vm.ActivateAsync();

        Assert.Equal(Year, vm.SchoolYear);
        Assert.Single(vm.Letters);
    }

    [Fact]
    public async Task WeeklyActivationBuildsRosterAndFillsMarks()
    {
        DateOnly monday = new(2025, 10, 6);
        FakeStudentRepository students = new();
        students.Rows.Add(Student("M1", "أحمد", "1AC-1", "الأولى إعدادي"));
        students.Rows.Add(Student("M2", "سارة", "1AC-1", "الأولى إعدادي"));
        students.Rows.Add(Student("M3", "آدم", "2AC-1", "الثانية إعدادي"));

        FakeAbsenceRepository absences = new();
        absences.Rows.Add(Absence("M1", monday, AbsenceType.Justified));
        absences.Rows.Add(Absence("M2", monday.AddDays(1), AbsenceType.Unjustified));
        AbsenceService service = AbsenceService(absences);

        AbsenceWeeklyViewModel vm = new(
            Cycle, students, service, new FakeYearProvider())
        {
            WeekStart = monday,
            ClassName = "1AC-1",
        };

        await vm.ActivateAsync();

        Assert.Equal(2, vm.Sheet.Count);
        WeeklySheetRow first = vm.Sheet.First(r => r.StudentCode == "M1");
        Assert.Equal(AbsenceWeeklyViewModel.JustifiedMark, first.DayMarks[0]);
        WeeklySheetRow second = vm.Sheet.First(r => r.StudentCode == "M2");
        Assert.Equal(AbsenceWeeklyViewModel.UnjustifiedMark, second.DayMarks[1]);
        Assert.Equal(string.Empty, second.DayMarks[0]);
    }

    private sealed class StubActorProvider(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }
}
