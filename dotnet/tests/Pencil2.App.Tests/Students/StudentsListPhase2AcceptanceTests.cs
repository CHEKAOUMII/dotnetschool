// Phase 2 (docs/page-data-loading-plan.md) acceptance tests through the
// stable StudentsListViewModel entry point: first page is 25 rows, search
// and the restored age-risk filter apply to the whole roster (matches past
// the first page are found), tied-name paging neither duplicates nor drops
// rows, age-risk Excel export carries the complete filtered set (not the
// visible page), and a cancelled load publishes nothing.
// Fakes sit only at the composition seams the existing VM tests already use
// (list-query service, filter store, age-risk service/exporter, prompts).

using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.StudentProfile;
using Pencil2.App.Students;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Students;
using Pencil2.Domain.Profile;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.App.Tests.Students;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class StudentsListPhase2AcceptanceTests
{
    private static StudentDto Dto(long id, string code, string fullName) =>
        new(id, code, fullName, null, null, "", "m", "S1", "الأولى", "", "2025/2026", "active", "new", "C");

    private static StudentsListViewModel Create(
        List<StudentDto> roster,
        out FakeListQueries queries,
        StudentListFilterState? saved = null,
        IReadOnlyDictionary<string, StudentAgeEvaluation>? evaluations = null,
        FakeAgeRiskExporter? exporter = null,
        IStudentAgeRiskQueryService? delayedAgeRisk = null)
    {
        queries = new FakeListQueries(roster);
        var actor = new FakeActor();
        var ageRisk = delayedAgeRisk ?? (evaluations is null ? null : new FakeAgeRiskService(roster, evaluations));
        return new StudentsListViewModel(
            new StudentQueryService(new FakeStudentRepository(), actor),
            new StudentCommandService(new FakeStudentRepository(), actor, new StubUnitOfWork()),
            actor,
            new FakePrompts(),
            new RecordingErrorSink(),
            listQueries: queries,
            createProfile: () => throw new InvalidOperationException("Unexpected profile request."),
            filterStore: new FakeFilterStore(saved ?? new StudentListFilterState()),
            printer: new FakePrinter(),
            ageRisk: ageRisk,
            ageRiskExcel: exporter);
    }

    [Fact]
    public async Task ProductionPageResultPublishes25RowsWithoutReadingTheRosterAgain()
    {
        List<StudentDto> roster = Enumerable.Range(1, 60)
            .Select(i => Dto(i, $"M{i:D3}", $"طالب {i:D3}"))
            .ToList();
        using StudentsListViewModel vm = Create(roster, out FakeListQueries queries);
        queries.LoadHandler = (_, _) => throw new InvalidOperationException("Unexpected full roster read.");
        queries.PageHandler = request => new StudentListBoundedPage(
            roster.Take(request.PageSize).ToArray(),
            roster.Count,
            request.Page,
            request.PageSize,
            TotalPages: 3,
            queries.BuildLoadFor(request.SchoolYear).Options,
            new Dictionary<string, StudentAgeEvaluation>(),
            Policy: null,
            CycleCode: "C",
            DatabaseBounded: true);

        await vm.LoadAsync();

        Assert.Null(vm.ErrorMessage);
        Assert.Equal(60, vm.Total);
        Assert.Equal(3, vm.TotalPages);
        Assert.Equal(roster.Take(25).Select(student => student.Code), vm.Rows.Select(row => row.Student.Code));
    }

    [Fact]
    public async Task RestoredFiltersFromAnotherScopeAreClearedBeforeRowsArePublished()
    {
        List<StudentDto> roster = [Dto(1, "M001", "Student")];
        var saved = new StudentListFilterState(Level: "old-level", Class: "old-section");
        using StudentsListViewModel vm = Create(roster, out FakeListQueries queries, saved: saved);
        var requests = new List<StudentListPageRequest>();
        queries.PageHandler = request =>
        {
            requests.Add(request);
            bool valid = request.Level.Length == 0 && request.ClassName.Length == 0;
            return new StudentListBoundedPage(valid ? roster : [], valid ? 1 : 0, 1, request.PageSize, 1,
                queries.BuildLoadFor(request.SchoolYear).Options, new Dictionary<string, StudentAgeEvaluation>(),
                Policy: null, CycleCode: "C", DatabaseBounded: valid);
        };

        await vm.LoadAsync();

        Assert.Equal("M001", Assert.Single(vm.Rows).Student.Code);
        Assert.Empty(vm.SelectedLevel);
        Assert.Empty(vm.SelectedClass);
        Assert.Collection(requests,
            first => Assert.Equal("old-section", first.ClassName),
            second =>
            {
                Assert.Empty(second.Level);
                Assert.Empty(second.ClassName);
            });
    }

    [Fact]
    public async Task DefaultPageIsUsableWhileAgeAnnotationsAreStillPending()
    {
        List<StudentDto> roster = [Dto(1, "M001", "Student")];
        var ageRisk = new DelayedAgeRiskService();
        using StudentsListViewModel vm = Create(roster, out FakeListQueries queries, delayedAgeRisk: ageRisk);
        queries.PageHandler = request => new StudentListBoundedPage(
            roster, 1, 1, request.PageSize, 1, queries.BuildLoadFor(request.SchoolYear).Options,
            new Dictionary<string, StudentAgeEvaluation>(), Policy: null, CycleCode: "C", DatabaseBounded: true);

        await vm.LoadAsync().WaitAsync(TimeSpan.FromSeconds(5));
        IReadOnlyList<StudentDto> requested = await ageRisk.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("M001", Assert.Single(requested).Code);
        Assert.Equal("M001", Assert.Single(vm.Rows).Student.Code);
        Assert.False(vm.IsBusy);
        Assert.False(ageRisk.Result.Task.IsCompleted);
        ageRisk.Result.SetResult(AgeRiskVisibleAnnotation.Empty);
    }

    [Fact]
    public async Task SearchFindsStudentBeyondTheFirstPageOfTheRoster()
    {
        List<StudentDto> roster = Enumerable.Range(1, 60)
            .Select(i => Dto(i, $"M{i:D3}", i == 47 ? "هدف بعيد المنال" : $"طالب عادي {i:D3}"))
            .ToList();
        using StudentsListViewModel vm = Create(roster, out _);
        await vm.LoadAsync();

        Assert.Equal(25, vm.Rows.Count);
        Assert.DoesNotContain(vm.Rows, r => r.Student.Code == "M047");

        vm.SearchText = "بعيد المنال";
        await vm.SearchNowAsync();

        Assert.Equal(1, vm.Total);
        Assert.Equal("M047", Assert.Single(vm.Rows).Student.Code);
    }

    [Fact]
    public async Task TiedNamesPartitionAcrossPagesWithoutDuplicatesOrLoss()
    {
        List<StudentDto> roster = Enumerable.Range(1, 60)
            .Select(i => Dto(i, $"M{i:D3}", "بدر"))
            .ToList();
        using StudentsListViewModel vm = Create(roster, out _);
        await vm.LoadAsync();
        vm.SortCommand.Execute("full_name");

        var collected = new List<string>();
        Assert.Equal(3, vm.TotalPages);
        for (int page = 1; page <= vm.TotalPages; page++)
        {
            vm.GoToPageCommand.Execute(page);
            Assert.Equal(page, vm.Page);
            Assert.True(vm.Rows.Count <= 25);
            collected.AddRange(vm.Rows.Select(r => r.Student.Code));
        }

        Assert.Equal(roster.Select(r => r.Code), collected);
        Assert.Equal(collected.Count, collected.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task RestoredAgeRiskFilterFindsMatchesBeyondFirstPageAndExportsTheCompleteSet()
    {
        // 30 normal rows first, then 32 at-risk rows (16 risk + 16 critical).
        // The restored "risk_or_critical" filter must surface all 32 — not
        // just any that happen to fall in the first unfiltered page — and
        // the Excel export must carry all 32, not the 25 visible rows.
        List<StudentDto> roster = Enumerable.Range(1, 30)
            .Select(i => Dto(i, $"N{i:D3}", $"عادي {i}"))
            .Concat(Enumerable.Range(31, 32).Select(i => Dto(i, $"R{i:D3}", $"معرض {i}")))
            .ToList();
        var evaluations = new Dictionary<string, StudentAgeEvaluation>(StringComparer.Ordinal);
        foreach (StudentDto row in roster)
        {
            evaluations[row.Code] = Evaluation(row.Code.StartsWith('R')
                ? (row.Code[^2] - '0') % 2 == 0 ? RiskLevel.Critical : RiskLevel.Risk
                : RiskLevel.Normal);
        }
        var exporter = new FakeAgeRiskExporter();
        var saved = new StudentListFilterState(AgeRisk: "risk_or_critical");
        using StudentsListViewModel vm = Create(roster, out _, saved, evaluations, exporter);
        vm.SaveAgeRiskExcelPathPicker = _ => @"C:\temp\age-risk.xlsx";
        await vm.LoadAsync();

        Assert.Equal("risk_or_critical", vm.SelectedAgeRisk);
        Assert.Equal(32, vm.Total);
        Assert.Equal(2, vm.TotalPages);
        Assert.Equal(25, vm.Rows.Count);
        Assert.All(vm.Rows, r => Assert.StartsWith("R", r.Student.Code, StringComparison.Ordinal));

        await ((IAsyncRelayCommand)vm.ExportAgeRiskExcelCommand).ExecuteAsync(null);

        Assert.NotNull(exporter.LastRequest);
        Assert.Equal(32, exporter.LastRequest!.Rows.Count);
        Assert.Equal(
            roster.Where(r => r.Code.StartsWith('R')).Select(r => r.Code).OrderBy(c => c, StringComparer.Ordinal),
            exporter.LastRequest.Rows.Select(r => r.Student.Code).OrderBy(c => c, StringComparer.Ordinal));
    }

    [Fact]
    public async Task CancelledLoadPublishesNoRowsAndNoError()
    {
        List<StudentDto> roster = [Dto(1, "M1", "أحمد")];
        using StudentsListViewModel vm = Create(roster, out FakeListQueries queries);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        queries.LoadHandler = async (_, _) =>
        {
            started.TrySetResult();
            await gate.Task.ConfigureAwait(false);
            return queries.BuildLoadFor("2025/2026");
        };
        using var cts = new CancellationTokenSource();

        Task load = vm.LoadAsync(cts.Token);
        await started.Task; // genuinely in flight before cancellation
        cts.Cancel();
        gate.SetResult();
        await load;

        Assert.Equal(0, vm.Total);
        Assert.Empty(vm.Rows);
        Assert.Null(vm.ErrorMessage);
    }

    private static StudentAgeEvaluation Evaluation(RiskLevel final) => new(
        "1AC", 15, true, 12, 3, CompulsorySchoolingStatus.WithinCompulsoryAge,
        true, 0, 0, final, final, final, string.Empty);

    private sealed class FakeActor : IActorProvider
    {
        public ActorContext Current { get; } = new(7, "C", new HashSet<string> { "directeur" });
    }

    private sealed class FakePrompts : IUserPrompts
    {
        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) =>
            Task.FromResult(true);

        public void Toast(string message, bool isError = false) { }
    }

    private sealed class FakeFilterStore(StudentListFilterState initial) : IStudentListFilterStore
    {
        public StudentListFilterState LastSaved { get; private set; } = initial;
        public StudentListFilterState Load() => LastSaved;
        public void Save(StudentListFilterState state) => LastSaved = state;
    }

    private sealed class FakePrinter : IStudentListPrintService
    {
        public Task PrintAsync(StudentListPrintRequest request, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class FakeListQueries(List<StudentDto> roster) : IStudentListQueryService
    {
        public Func<string, CancellationToken, Task<StudentListLoad>>? LoadHandler { get; set; }
        public Func<StudentListPageRequest, StudentListBoundedPage>? PageHandler { get; set; }

        public Task<StudentListBoundedPage?> TryQueryBoundedPageAsync(
            StudentListPageRequest request, CancellationToken ct = default) =>
            Task.FromResult<StudentListBoundedPage?>(PageHandler?.Invoke(request));

        public StudentListLoad BuildLoadFor(string schoolYear)
        {
            Dictionary<string, string> map = StudentListFiltering.SectionLevelMap(roster);
            return new StudentListLoad(roster, new StudentListFilterOptions(
                StudentListFiltering.DistinctLevels(roster, map),
                StudentListFiltering.DistinctClasses(roster, string.Empty, map),
                map));
        }

        public async Task<StudentListLoad> LoadListAsync(string schoolYear, CancellationToken ct = default) =>
            LoadHandler is not null
                ? await LoadHandler(schoolYear, ct).ConfigureAwait(false)
                : BuildLoadFor(schoolYear);

        public Task<PagedResult<StudentDto>> QueryAsync(StudentListFilter filter, string schoolYear, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<StudentDto>> ListAllAsync(StudentListFilter filter, string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<StudentDto>>(roster);

        public Task<StudentListFilterOptions> GetFilterOptionsAsync(string schoolYear, CancellationToken ct = default) =>
            Task.FromResult(BuildLoadFor(schoolYear).Options);
    }

    private sealed class FakeAgeRiskService(
        IReadOnlyList<StudentDto> roster,
        IReadOnlyDictionary<string, StudentAgeEvaluation> evaluations) : IStudentAgeRiskQueryService
    {
        public Task<AgeRiskCohortSnapshot> BuildAsync(string schoolYear, CancellationToken ct = default) =>
            Task.FromResult(Snapshot());

        public Task<AgeRiskCohortSnapshot> BuildAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(Snapshot());

        private AgeRiskCohortSnapshot Snapshot()
        {
            AgeRiskStudent[] students = roster.Select(dto => new AgeRiskStudent(
                new Student
                {
                    Code = dto.Code,
                    FullName = dto.FullName,
                    Gender = dto.Gender,
                    Section = dto.Section,
                    Level = dto.Level,
                    SchoolYear = dto.SchoolYear,
                    CycleCode = dto.CycleCode,
                    Status = StudentStatus.Active,
                },
                evaluations[dto.Code])).ToArray();
            return new(
                "2025/2026", "C", LevelAgePolicy.Default, [],
                evaluations, [], [], new Dictionary<string, IReadOnlyList<AgeRiskBucket>>(), students);
        }
    }

    private sealed class DelayedAgeRiskService : IStudentAgeRiskQueryService
    {
        public TaskCompletionSource<IReadOnlyList<StudentDto>> Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<AgeRiskVisibleAnnotation> Result { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<AgeRiskVisibleAnnotation> AnnotateAsync(
            string schoolYear, IReadOnlyList<StudentDto> students, CancellationToken ct = default)
        {
            Started.TrySetResult(students);
            return Result.Task.WaitAsync(ct);
        }

        public Task<AgeRiskCohortSnapshot> BuildAsync(string schoolYear, CancellationToken ct = default) =>
            throw new InvalidOperationException("Unexpected cohort read.");

        public Task<AgeRiskCohortSnapshot> BuildAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new InvalidOperationException("Unexpected cohort read.");
    }

    private sealed class FakeAgeRiskExporter : IAgeRiskExcelExporter
    {
        public AgeRiskExportRequest? LastRequest { get; private set; }

        public Task ExportAsync(AgeRiskExportRequest request, CancellationToken ct = default)
        {
            LastRequest = request;
            return Task.CompletedTask;
        }
    }

    private sealed class StubUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) => work(ct);
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }

    private sealed class FakeStudentRepository : IStudentRepository
    {
        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Student?> GetByCodeAsync(string code, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default) => Task.FromResult<Student?>(null);
        public Task<IReadOnlyList<Student>> SearchAsync(string schoolYear, string cycleCode, string name, string className, string code, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<long> InsertAsync(Student student, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<BulkUpsertResult> UpsertBulkAsync(IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateFieldsAsync(long id, string cycleCode, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) => Task.FromResult(1);
        public Task<int> SoftDeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<StudentsByStatusResult> GetByStatusAsync(string schoolYear, string cycleCode, string status, string section, string searchTerm, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateStatusBulkAsync(IReadOnlyList<(long StudentId, string Status)> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(string schoolYear, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> ExistsInAnyCycleAsync(string studentCode, string schoolYear, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<MovementStats> GetMovementStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task InsertMovementAsync(StudentMovement movement, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateSectionAsync(long id, string cycleCode, string section, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateStatusAsync(long id, string cycleCode, StudentStatus status, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task SetDocumentStatusAsync(string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<FilesBulkResult> UpsertFilesBulkAsync(IReadOnlyList<FileUpsertItem> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> CountTotalAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) => throw new NotImplementedException();
    }
}
