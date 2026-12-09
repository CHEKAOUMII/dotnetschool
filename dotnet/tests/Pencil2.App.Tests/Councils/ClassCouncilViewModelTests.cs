using System.Windows;
using System.Windows.Controls;
using Pencil2.App.Councils;
using Pencil2.App.Councils.Views;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Application.Councils;
using Pencil2.Application.Grades;
using Pencil2.Application.StageRules;
using Pencil2.Application.Students;
using Pencil2.Domain.Councils;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Pencil2.UI.Controls;
using Xunit;

namespace Pencil2.App.Tests.Councils;

public sealed class ClassCouncilViewModelTests
{
    private const string SchoolYear = "2026/2027";
    private const string Cycle = CycleCodes.Qualifiant;

    [Fact]
    public async Task FilteringByNameOrStatusNeverAltersCohortRanks()
    {
        var vm = CreateViewModel(out _);
        vm.SchoolYear = SchoolYear;
        vm.CycleCode = Cycle;
        vm.SelectedTermCode = "1";
        vm.SelectedSectionCode = "2BACSPF-1";

        await vm.LoadPreviewAsync();

        Assert.Equal(2, vm.FilteredRows.Count);
        ClassCouncilRowViewModel secondRankBeforeFilter = vm.FilteredRows.Single(r => r.StudentCode == "S2");
        Assert.Equal(2, secondRankBeforeFilter.Dto.ClassRank);
        Assert.Equal("2 / 2", secondRankBeforeFilter.ClassRankText);

        // Apply search filter so only S2 remains visible
        vm.SearchText = "سلمى";
        ClassCouncilRowViewModel filtered = Assert.Single(vm.FilteredRows);
        Assert.Equal("S2", filtered.StudentCode);
        Assert.Equal(2, filtered.Dto.ClassRank);
        Assert.Equal("2 / 2", filtered.ClassRankText);
    }

    [Fact]
    public async Task DraftlessApprovalConflictRefreshesSelectedRowAndPreservesConflictBanner()
    {
        ClassCouncilViewModel vm = CreateViewModel(
            out _,
            out MutableGrades grades,
            out FakeRepo repo);
        vm.SchoolYear = SchoolYear;
        vm.CycleCode = Cycle;
        vm.SelectedTermCode = "1";
        vm.SelectedSectionCode = "2BACSPF-1";
        await vm.LoadPreviewAsync();
        vm.SelectedRow = vm.FilteredRows.Single(r => r.StudentCode == "S1");
        vm.EditorDecisionLabel = "لوحة الشرف";

        grades.Rows[1] = Grade("S2", 18.0);
        await vm.ApproveSelectedCommand.ExecuteAsync(null);

        Assert.NotNull(vm.ConflictBannerText);
        Assert.Contains("أحمد", vm.ConflictBannerText);
        Assert.NotNull(vm.StatusMessage);
        Assert.Contains("أحمد", vm.StatusMessage);
        Assert.True(vm.HasWarning);
        Assert.NotNull(vm.SelectedRow);
        Assert.Equal(2, vm.SelectedRow.Dto.ClassRank);
        Assert.Empty(repo.Decisions);

        await vm.ApproveSelectedCommand.ExecuteAsync(null);

        Assert.NotNull(vm.SelectedRow);
        Assert.True(vm.SelectedRow.IsApproved);
        Assert.Single(repo.Decisions);
    }

    [Fact]
    public async Task ClosingNarrowReviewDrawerLeavesRevisionMode()
    {
        using ClassCouncilViewModel vm = CreateViewModel(out _);
        vm.SchoolYear = SchoolYear;
        vm.CycleCode = Cycle;
        vm.SelectedTermCode = "1";
        vm.SelectedSectionCode = "2BACSPF-1";
        await vm.LoadPreviewAsync();
        vm.SelectedRow = vm.FilteredRows.Single(row => row.StudentCode == "S1");
        vm.EditorDecisionLabel = "تشجيع";
        await vm.ApproveSelectedCommand.ExecuteAsync(null);
        vm.OpenReviewCommand.Execute(vm.SelectedRow);
        vm.BeginRevisionCommand.Execute(null);
        Assert.True(vm.IsRevisionMode);

        WpfTestApp.Run(() =>
        {
            var view = new ClassCouncilView { DataContext = vm };
            var drawer = Assert.IsType<DetailDrawer>(view.Content);
            view.Measure(new Size(350, 700));
            view.Arrange(new Rect(0, 0, 350, 700));
            view.UpdateLayout();

            Assert.True(drawer.IsOpen);
            var panel = Assert.IsType<Border>(drawer.Template.FindName("Drawer", drawer));
            Assert.InRange(panel.ActualWidth, 1, drawer.ActualWidth);
            var close = Assert.IsType<Button>(drawer.Template.FindName("PART_Close", drawer));
            close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.False(vm.IsReviewDrawerOpen);
            Assert.False(vm.IsRevisionMode);
        });
    }

    [Fact]
    public async Task RevisionConflictRefreshesPreviewPreservesBannerAndAllowsRetry()
    {
        ClassCouncilViewModel vm = CreateViewModel(
            out _,
            out MutableGrades grades,
            out FakeRepo repo);
        vm.SchoolYear = SchoolYear;
        vm.CycleCode = Cycle;
        vm.SelectedTermCode = "1";
        vm.SelectedSectionCode = "2BACSPF-1";
        await vm.LoadPreviewAsync();
        vm.SelectedRow = vm.FilteredRows.Single(r => r.StudentCode == "S1");
        vm.EditorDecisionLabel = "تشجيع";
        await vm.ApproveSelectedCommand.ExecuteAsync(null);
        Assert.True(vm.SelectedRow!.IsApproved);

        vm.OpenReviewCommand.Execute(vm.SelectedRow);
        vm.BeginRevisionCommand.Execute(null);
        vm.EditorRevisionReason = "مراجعة بعد تغير ترتيب الزملاء";
        grades.Rows[1] = Grade("S2", 18.0);

        await vm.ConfirmRevisionCommand.ExecuteAsync(null);

        Assert.NotNull(vm.ConflictBannerText);
        Assert.Contains("أحمد", vm.ConflictBannerText);
        Assert.Contains("رتبة القسم", vm.ConflictBannerText);
        Assert.Equal(vm.ConflictBannerText, vm.StatusMessage);
        Assert.True(vm.HasWarning);
        Assert.NotNull(vm.SelectedRow);
        Assert.Equal(2, vm.SelectedRow.Dto.ClassRank);
        Assert.Single(repo.Decisions);
        Assert.Equal(1, repo.Decisions[0].Revision);

        await vm.ConfirmRevisionCommand.ExecuteAsync(null);

        Assert.NotNull(vm.SelectedRow);
        Assert.Equal(2, vm.SelectedRow.Dto.Revision);
        Assert.Equal(2, repo.Decisions.Count);
        Assert.Equal(2, repo.Decisions[1].ClassRank);
        Assert.Equal(ClassCouncilDecisionStatus.Superseded, repo.Decisions[0].Status);
    }

    private static ClassCouncilViewModel CreateViewModel(out RecordingErrorSink sink)
        => CreateViewModel(out sink, out _, out _);

    private static ClassCouncilViewModel CreateViewModel(
        out RecordingErrorSink sink,
        out MutableGrades grades,
        out FakeRepo repo)
    {
        sink = new RecordingErrorSink();
        var clock = new FixedClock();
        var actor = new StubActor(new ActorContext(1, Cycle, new HashSet<string> { Roles.Principal }, Username: "principal"));
        var students = new[]
        {
            new Student { Id = 1, Code = "S1", FullName = "أحمد", Section = "2BACSPF-1", Level = "2BAC", SchoolYear = SchoolYear, CycleCode = Cycle, Status = StudentStatus.Active },
            new Student { Id = 2, Code = "S2", FullName = "سلمى", Section = "2BACSPF-1", Level = "2BAC", SchoolYear = SchoolYear, CycleCode = Cycle, Status = StudentStatus.Active },
        };
        grades = new MutableGrades(
        [
            Grade("S1", 16.0),
            Grade("S2", 12.0),
        ]);

        var calc = new ClassResultsCalculationService(
            grades,
            new FakeRules(),
            new FakeStudents(students),
            new FakeSectionLevels(),
            clock);
        repo = new FakeRepo(students);
        var service = new ClassCouncilService(calc, repo, actor, clock: clock);

        return new ClassCouncilViewModel(service, sink, actorProvider: actor, clock: clock);
    }

    private static GradeRecord Grade(string studentCode, double value) => new()
    {
        Id = int.Parse(studentCode[1..], System.Globalization.CultureInfo.InvariantCulture),
        SchoolYear = SchoolYear,
        CycleCode = Cycle,
        StudentCode = studentCode,
        Subject = "الرياضيات",
        Semester = "1",
        Grade = value,
    };

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class StubActor(ActorContext ctx) : IActorProvider
    {
        public ActorContext Current => ctx;
    }

    private sealed class FakeRules : IStageRuleSetStore
    {
        private static readonly RuleSetPayload Payload = new()
        {
            RuleSet = new StageRuleSet { Id = 1, Revision = 1, SchoolYear = SchoolYear, Status = RuleSetStatuses.Active },
            CalculationPolicy = CalculationPolicy.Legacy(1, 1, Cycle),
            Coefficients = [new CoefficientRuleRow { RuleSetId = 1, CycleCode = Cycle, LevelCode = "*", StreamCode = "*", SubjectCode = "MATH", Coefficient = 3 }],
        };

        public Task<RuleSetPayload?> GetActiveAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult<RuleSetPayload?>(Payload);
        public Task<RuleSetPayload?> GetForCalculationAsync(string schoolYear, string cycleCode, DateOnly referenceDate, CancellationToken ct = default) => Task.FromResult<RuleSetPayload?>(Payload);
    }

    private sealed class FakeSectionLevels : ISectionLevelProvider
    {
        public Task<IReadOnlyDictionary<string, string>> GetLevelsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string> { ["2BACSPF-1"] = "2BAC" });
    }

    private sealed class MutableGrades(IEnumerable<GradeRecord> rows) : IGradeStore
    {
        public List<GradeRecord> Rows { get; } = [.. rows];
        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default) => Task.FromResult(new GradePage { Total = Rows.Count, Rows = Rows });
        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<GradeRecord>>(Rows.Where(r => r.StudentCode == studentCode).ToList());
        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<GradeRecord>>(Rows);
        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(GradeFilter filter, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<GradeRecord>>([]);
        public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveManyAsync(IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAsync(int id, string? actor, string? reason, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class FakeStudents(IReadOnlyList<Student> students) : IStudentRepository
    {
        public Task<IReadOnlyList<Student>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult(students);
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
        public Task<MovementStats> GetMovementStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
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

    private sealed class FakeRepo(IReadOnlyList<Student> students) : IClassCouncilRepository
    {
        private int _nextId = 1;
        public List<ClassCouncilDecision> Decisions { get; } = [];

        public Task<IReadOnlyList<ClassCouncilDecision>> ListByScopeAsync(string schoolYear, string cycleCode, string termCode, string? sectionCode = null, bool includeSuperseded = false, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ClassCouncilDecision>>(Decisions.Where(d =>
                d.SchoolYear == schoolYear
                && d.CycleCode == cycleCode
                && d.TermCode == termCode
                && (sectionCode is null || d.SectionCode == sectionCode)
                && (includeSuperseded || d.IsCurrent)).ToList());
        public Task<ClassCouncilDecision?> GetCurrentAsync(string schoolYear, string cycleCode, string termCode, string studentCode, CancellationToken ct = default) =>
            Task.FromResult(Decisions.FirstOrDefault(d =>
                d.SchoolYear == schoolYear
                && d.CycleCode == cycleCode
                && d.TermCode == termCode
                && d.StudentCode == studentCode
                && d.IsCurrent));
        public Task<IReadOnlyList<ClassCouncilDecision>> ListHistoryForStudentsAsync(IReadOnlyCollection<string> studentCodes, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ClassCouncilDecision>>(Decisions.Where(d =>
                d.CycleCode == cycleCode && studentCodes.Contains(d.StudentCode)).ToList());
        public Task<IReadOnlyList<Student>> ListEnrollmentsForStudentsAsync(IReadOnlyCollection<string> studentCodes, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(students);
        public Task<ClassCouncilDecision> UpsertDraftAsync(ClassCouncilDecision draft, CancellationToken ct = default)
        {
            if (draft.Id == 0)
            {
                draft.Id = _nextId++;
                Decisions.Add(draft);
            }
            return Task.FromResult(draft);
        }
        public Task ApproveBatchAsync(IReadOnlyList<ClassCouncilDecision> decisionsToApprove, CancellationToken ct = default)
        {
            foreach (ClassCouncilDecision decision in decisionsToApprove)
            {
                if (decision.Id == 0)
                {
                    decision.Id = _nextId++;
                    Decisions.Add(decision);
                }
            }
            return Task.CompletedTask;
        }
        public Task<ClassCouncilDecision> SupersedeAndCreateRevisionAsync(int approvedDecisionId, ClassCouncilDecision newRevision, CancellationToken ct = default)
        {
            ClassCouncilDecision current = Decisions.Single(d => d.Id == approvedDecisionId);
            current.Status = ClassCouncilDecisionStatus.Superseded;
            current.IsCurrent = false;
            newRevision.Id = _nextId++;
            Decisions.Add(newRevision);
            return Task.FromResult(newRevision);
        }
    }
}
