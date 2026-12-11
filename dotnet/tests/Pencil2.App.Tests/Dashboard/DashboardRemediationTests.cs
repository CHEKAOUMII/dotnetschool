using System.IO;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Time.Testing;
using Pencil2.App.Common.Session;
using Pencil2.App.Dashboard;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Students;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.App.Tests.Dashboard;

public sealed class DashboardRemediationTests
{
    private const string Year = "2025/2026";
    private const string Cycle = CycleCodes.Collegial;

    [Fact]
    public void DashboardViewRemovesCompositeRiskMockFixtureAndViewModelRemovesLastUpdatedText()
    {
        string xamlPath = Path.Combine(
            SolutionPaths.Root, "src", "Pencil2.App", "Dashboard", "Views", "DashboardView.xaml");
        string xaml = File.ReadAllText(xamlPath);

        Assert.DoesNotContain("مؤشر الخطر المركّب", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("640 (73%)", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("183 (21%)", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("54 (6%)", xaml, StringComparison.Ordinal);
        Assert.Null(typeof(DashboardViewModel).GetProperty("LastUpdatedText"));
    }

    [Theory]
    [InlineData(2025, 7, 15, 0, "0%")]
    [InlineData(2026, 1, 30, 50, "50%")]
    [InlineData(2026, 8, 5, 100, "100%")]
    public async Task SeasonProgressComputesFromClockWithinSchoolYearBounds(
        int year, int month, int day, int expectedPercent, string expectedText)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(year, month, day, 12, 0, 0, TimeSpan.Zero));
        var query = new StubDashboardQuery(new DashboardSnapshot(
            new JourneySummary(0, 0, 0, 0, 0), [], [], [], []));
        var vm = new DashboardViewModel(
            query,
            new FixedSchoolYearProvider(Year),
            new FixedCycleProvider(Cycle),
            new RecordingErrorSink(),
            clock: clock);

        await ((IAsyncRelayCommand)vm.RefreshCommand).ExecuteAsync(null);

        Assert.Equal(expectedPercent, vm.SeasonProgressPercent);
        Assert.Equal(expectedText, vm.SeasonProgressText);
    }

    [Theory]
    [InlineData(2025, 10, 15, MilestoneKind.Primary, MilestoneKind.Primary, MilestoneKind.Primary)]
    [InlineData(2026, 1, 10, MilestoneKind.Success, MilestoneKind.Primary, MilestoneKind.Primary)]
    [InlineData(2026, 2, 15, MilestoneKind.Success, MilestoneKind.Success, MilestoneKind.Danger)]
    [InlineData(2026, 8, 15, MilestoneKind.Success, MilestoneKind.Success, MilestoneKind.Success)]
    public async Task BuildMilestonesDerivesStatusesDynamicallyFromClock(
        int year, int month, int day, MilestoneKind first, MilestoneKind second, MilestoneKind third)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(year, month, day, 12, 0, 0, TimeSpan.Zero));
        var query = new StudentDashboardQuery(new FakeStudentRepo([]), clock);

        DashboardSnapshot snapshot = await query.GetSnapshotAsync(Year, Cycle);

        Assert.Equal([first, second, third], snapshot.Milestones.Select(m => m.Kind).ToArray());
    }

    [Fact]
    public async Task UnknownGenderIsNotCountedAsFemaleAcrossDashboardMetrics()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2025, 10, 15, 12, 0, 0, TimeSpan.Zero));
        Student[] students =
        [
            NewStudent("S1", "ذكر", "1", "1A", new DateOnly(2010, 1, 1)),
            NewStudent("S2", "أنثى", "1", "1A", new DateOnly(2010, 1, 1)),
            NewStudent("S3", "غير محدد", "1", "1A", new DateOnly(2010, 1, 1)),
        ];
        var timetable = new TimetableDocument
        {
            Classes = ["1A"],
            Activities =
            [
                new TimetableActivity(
                    "A1",
                    "T1",
                    new SubjectIdentity("MATH", "الرياضيات"),
                    "1A",
                    RoomIdentity.Create("R1"),
                    TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1)),
            ],
        };
        var query = new StudentDashboardQuery(
            new FakeStudentRepo(students),
            clock,
            new FixedTimetableStore(TimetableDocumentCodec.Encode(timetable)));

        DashboardSnapshot snapshot = await query.GetSnapshotAsync(Year, Cycle);

        Assert.Equal(1, snapshot.Males);
        Assert.Equal(1, snapshot.Females);

        LevelBreakdown level = Assert.Single(snapshot.LevelBreakdowns);
        Assert.Equal(1, level.Males);
        Assert.Equal(1, level.Females);

        AgeBucket bucket = Assert.Single(snapshot.Ages);
        Assert.Equal(1, bucket.Males);
        Assert.Equal(1, bucket.Females);

        SubjectRatio ratio = Assert.Single(snapshot.Ratios);
        Assert.Equal(3, ratio.StudentCount);
        Assert.Equal(1, ratio.MaleStudents);
        Assert.Equal(1, ratio.FemaleStudents);
    }

    [Fact]
    public async Task LevelCodeNormalizationAndSectionCountsAreCaseInsensitive()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2025, 10, 15, 12, 0, 0, TimeSpan.Zero));
        Student[] students =
        [
            NewStudent("S1", "ذكر", "1ac", "1A"),
            NewStudent("S2", "أنثى", "1ac", "1a"),
            NewStudent("S3", "ذكر", "tc", "TC1"),
            NewStudent("S4", "أنثى", "1bac", "1BAC1"),
        ];
        var query = new StudentDashboardQuery(new FakeStudentRepo(students), clock);

        DashboardSnapshot snapshot = await query.GetSnapshotAsync(Year, Cycle);

        Assert.Equal(3, snapshot.Summary.Sections);
        LevelBreakdown firstAc = Assert.Single(snapshot.LevelBreakdowns, l => l.LevelCode.Equals("1ac", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("الأولى ثانوي إعدادي", firstAc.Name);
        Assert.Equal(1, firstAc.Classes);

        LevelBreakdown tc = Assert.Single(snapshot.LevelBreakdowns, l => l.LevelCode.Equals("tc", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("الجذع المشترك", tc.Name);

        LevelBreakdown firstBac = Assert.Single(snapshot.LevelBreakdowns, l => l.LevelCode.Equals("1bac", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("الأولى بكالوريا", firstBac.Name);
    }

    [Fact]
    public async Task UnjoinedSummaryUsesNotEnrolledDirectlyAndCanceledFirstRefreshKeepsIsLoadedFalse()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 30, 12, 0, 0, TimeSpan.Zero));
        var snapshotWithEmptyRisks = new DashboardSnapshot(
            new JourneySummary(5, 3, 2, 1, 2) { NotEnrolled = 4 }, [], [], [], []);
        var vm = new DashboardViewModel(
            new StubDashboardQuery(snapshotWithEmptyRisks),
            new FixedSchoolYearProvider(Year),
            new FixedCycleProvider(Cycle),
            new RecordingErrorSink(),
            clock: clock);

        await ((IAsyncRelayCommand)vm.RefreshCommand).ExecuteAsync(null);
        Assert.True(vm.IsLoaded);
        Assert.Equal("4 غير ملتحقين", vm.UnjoinedSummary);

        var cancelingVm = new DashboardViewModel(
            new CancelingDashboardQuery(),
            new FixedSchoolYearProvider(Year),
            new FixedCycleProvider(Cycle),
            new RecordingErrorSink(),
            clock: clock);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelingVm.ActivateAsync(cts.Token));
        Assert.False(cancelingVm.IsLoaded);
    }

    private static Student NewStudent(string code, string gender, string level, string section, DateOnly? birth = null) => new()
    {
        Code = code,
        FullName = "Student " + code,
        Gender = gender,
        Level = level,
        Section = section,
        BirthDate = birth ?? new DateOnly(2010, 1, 1),
        SchoolName = "School",
        SchoolYear = Year,
        CycleCode = Cycle,
        Status = StudentStatus.Active,
    };

    private sealed class StubDashboardQuery(DashboardSnapshot snapshot) : IDashboardQuery
    {
        public Task<DashboardSnapshot> GetSnapshotAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(snapshot);
    }

    private sealed class CancelingDashboardQuery : IDashboardQuery
    {
        public Task<DashboardSnapshot> GetSnapshotAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            throw new OperationCanceledException(ct);
        }
    }

    private sealed class FixedSchoolYearProvider(string year) : Pencil2.App.Common.Session.ISchoolYearProvider
    {
        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([year]);
        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult<string?>(year);
        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default) => Task.CompletedTask;
        public event Action<string>? ActiveYearChanged { add { } remove { } }
    }

    private sealed class FixedCycleProvider(string cycle) : ICycleProvider
    {
        public Task<IReadOnlyList<(string CycleCode, string LabelAr, bool IsActive, string Capability)>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<(string, string, bool, string)>>([(cycle, cycle, true, "students.read")]);
        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult<string?>(cycle);
        public Task SetActiveAsync(string cycleCode, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FixedTimetableStore(string json) : ITimetableDataStore
    {
        public Task<TimetableDataRow?> GetAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<TimetableDataRow?>(new TimetableDataRow { SchoolYear = schoolYear, CycleCode = cycleCode, DataJson = json });
        public Task UpsertAsync(string schoolYear, string cycleCode, string json, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task DeleteAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeStudentRepo(IReadOnlyList<Student> students) : IStudentRepository
    {
        public Task<IReadOnlyList<Student>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(students);
        public Task<MovementStats> GetMovementStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(new MovementStats(0, 0, 0, 0));
        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Student?> GetByCodeAsync(string code, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Student>> SearchAsync(string schoolYear, string cycleCode, string name, string className, string code, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<long> InsertAsync(Student student, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<BulkUpsertResult> UpsertBulkAsync(IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> UpdateFieldsAsync(long id, string cycleCode, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> SoftDeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<StudentsByStatusResult> GetByStatusAsync(string schoolYear, string cycleCode, string status, string section, string searchTerm, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> UpdateStatusBulkAsync(IReadOnlyList<(long StudentId, string Status)> items, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(string schoolYear, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> ExistsInAnyCycleAsync(string studentCode, string schoolYear, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task InsertMovementAsync(StudentMovement movement, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> UpdateSectionAsync(long id, string cycleCode, string section, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> UpdateStatusAsync(long id, string cycleCode, StudentStatus status, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SetDocumentStatusAsync(string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<FilesBulkResult> UpsertFilesBulkAsync(IReadOnlyList<FileUpsertItem> items, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> CountTotalAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }
}
