using Pencil2.App.Common.Documents;
using Microsoft.Extensions.Time.Testing;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Teachers;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.Grades;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using CommunityToolkit.Mvvm.Input;
using Xunit;

namespace Pencil2.App.Tests.Teachers;

public sealed class TeachersViewModelListTests
{
    private sealed class FakeTeacherRepository : ITeacherRepository
    {
        private readonly IReadOnlyList<Teacher> _teachers;

        public FakeTeacherRepository(IReadOnlyList<Teacher> teachers) => _teachers = teachers;

        public IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default) => _teachers;

        public Teacher? Find(int id, CancellationToken ct = default) =>
            _teachers.FirstOrDefault(t => t.Id == id);

        public int Add(Teacher teacher, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public void Update(Teacher teacher, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public void SoftDelete(int id, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public int SoftDeleteByYear(string schoolYear, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default) => [];
        public void Update(Teacher teacher, DateTime? expectedUpdatedAt, CancellationToken ct = default) => Update(teacher, ct);
    }

    private sealed class StubUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) =>
            work(ct);

        public Task<T> ExecuteAsync<T>(
            Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }

    private sealed class FakeAffiliationRepository : IAffiliationRepository
    {
        public Task<TeacherCycleAffiliation?> FindAsync(int teacherId, string schoolYear,
            string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<TeacherCycleAffiliation?>(null);

        public Task<IReadOnlyList<TeacherCycleAffiliation>> ListForTeacherAsync(
            int teacherId, string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TeacherCycleAffiliation>>([]);

        public Task<Teacher?> FindTeacherAsync(int teacherId, CancellationToken ct = default) =>
            Task.FromResult<Teacher?>(null);

        public Task<bool> IsKnownCycleAsync(string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(false);

        public Task<bool> IsInstitutionCycleAsync(string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(false);

        public Task UpsertAsync(TeacherCycleAffiliation affiliation, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task DeleteManualAsync(int teacherId, string schoolYear, string cycleCode,
            CancellationToken ct = default) => Task.CompletedTask;

        public Task AuditAsync(string kind, int teacherId, string schoolYear, string source,
            IReadOnlyList<string> cycles, CancellationToken ct = default) => Task.CompletedTask;
    }

    private static Teacher MakeTeacher(int id, string name, string? gender = null,
        string? cadre = null, string? subject = null, string? source = null,
        string? functionTitle = null, bool surplus = false) =>
        new()
        {
            Id = id,
            SchoolYear = "2025/2026",
            FullName = name,
            Gender = gender,
            Cadre = cadre,
            Subject = subject,
            Source = source,
            FunctionTitle = functionTitle,
            IsSurplus = surplus
        };

    private sealed class FakeTeacherPrinter : ITeacherListPrintService
    {
        public List<TeacherPrintRequest> Requests { get; } = [];

        public Task PrintAsync(TeacherPrintRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.CompletedTask;
        }
    }

    private sealed class RouterMessages : IMessageService
    {
        public bool ConfirmAnswer { get; set; } = true;
        public int ConfirmCalls { get; private set; }
        public List<(string Message, MessageSeverity Severity)> Toasts { get; } = [];

        public void Toast(
            string message,
            MessageSeverity severity = MessageSeverity.Info) =>
            Toasts.Add((message, severity));

        public ILoadingHandle Loading(string message) =>
            throw new NotImplementedException();

        public Task<ConfirmResult> ConfirmAsync(
            ConfirmRequest request,
            CancellationToken ct = default)
        {
            ConfirmCalls++;
            return Task.FromResult(new ConfirmResult(ConfirmAnswer, null, false));
        }

        public Task<int> ActionAsync(
            ActionRequest request,
            CancellationToken ct = default) =>
            Task.FromResult(-1);

        public void ReportValidation(IEnumerable<FieldValidation> issues)
        {
        }

        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised
        {
            add { }
            remove { }
        }

        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported
        {
            add { }
            remove { }
        }
    }

    internal static TeachersViewModel CreateViewModel(
        IReadOnlyList<Teacher> teachers,
        TimeProvider? timeProvider = null,
        INavigationService? navigation = null,
        ITeacherListPrintService? printer = null,
        AssignmentReviewService? review = null,
        IDocumentOutputService? documentOutput = null,
        ISchoolIdentityStore? identityStore = null,
        TeacherWorkspaceViewModel? workspace = null)
    {
        var actor = TestActorProvider.Admin();
        var clock = timeProvider ?? TimeProvider.System;
        var guard = new AcademicWriteGuard(actor, PermissiveSchoolYearCalendarSnapshot.Instance, clock);
        var service = new TeacherService(
            new FakeTeacherRepository(teachers), actor, clock, guard: guard);
        var affiliations = new AffiliationService(
            new FakeAffiliationRepository(), actor, new StubUnitOfWork(), guard);
        return new TeachersViewModel(
            service, affiliations, new RecordingErrorSink(), timeProvider: timeProvider,
            navigation: navigation, printer: printer, assignmentReview: review, documentOutput: documentOutput,
            identityStore: identityStore, workspace: workspace,
            actorProvider: workspace is null ? null : TestActorProvider.Admin())
        {
            SchoolYear = "2025/2026",
        };
    }

    private sealed class FakeDocumentOutput : IDocumentOutputService
    {
        public PdfPreviewRequest? Request { get; private set; }
        public Task<PreviewAdmission> TryOpenPreviewAsync(PdfPreviewRequest request, CancellationToken cancellationToken = default)
        {
            Request = request;
            return Task.FromResult(PreviewAdmission.Accepted);
        }
        public Task CloseAsync() => Task.CompletedTask;
    }

    [Fact]
    public async Task PdfCapturesFilteredTeachersAndLoadedYearAsSnapshot()
    {
        var teachers = ManyTeachers(45);
        var output = new FakeDocumentOutput();
        var vm = CreateViewModel(teachers, documentOutput: output);
        await vm.RefreshAsync();
        vm.SearchText = "أستاذ";
        vm.GenderFilter = TeacherQuery.GenderFemale;
        vm.SubjectFilter = "رياضيات";
        vm.CadreFilter = "إطار";
        vm.SetPage(2);
        vm.SchoolYear = "2026/2027";
        vm.ShowSeal = true;
        Assert.True(vm.PdfPreviewCommand.CanExecute(null));
        await vm.PreviewPdfAsync();
        var request = Assert.IsType<PdfPreviewRequest>(output.Request);
        var document = Assert.IsType<TeacherListPdfDocument>(request.Document);
        Assert.Equal(22, document.Rows.Length);
        Assert.Equal("2025/2026", request.Metadata.SchoolYear);
        Assert.True(request.Metadata.ShowSeal);
        Assert.Contains("البحث: أستاذ", request.Metadata.Context);
        Assert.Contains("المادة: رياضيات", request.Metadata.Context);
        Assert.Contains($"الجنس: {TeacherQuery.GenderFemale}", request.Metadata.Context);
        Assert.Contains("الإطار: إطار", request.Metadata.Context);
        Assert.Contains("المصدر:", request.Metadata.Context);
        Assert.Contains("الوظيفة:", request.Metadata.Context);
        Assert.Contains("الفائض فقط:", request.Metadata.Context);
        Assert.Contains("للمراجعة فقط:", request.Metadata.Context);
        var captured = document.Rows.ToArray();
        teachers[1].FullName = "changed";
        teachers.Clear();
        vm.ClearFilters();
        vm.Dispose();
        Assert.Equal(captured, document.Rows.ToArray());
    }

    [Fact]
    public async Task PdfIsDisabledForEmptyRoster()
    {
        var vm = CreateViewModel([], documentOutput: new FakeDocumentOutput());
        await vm.RefreshAsync();
        Assert.False(vm.PdfPreviewCommand.CanExecute(null));
    }

    private static List<Teacher> ManyTeachers(int count)
    {
        var list = new List<Teacher>(count);
        for (int i = 1; i <= count; i++)
        {
            list.Add(MakeTeacher(i, $"أستاذ {i}", gender: i % 2 == 0 ? "أنثى" : "ذكر",
                cadre: "إطار", subject: "رياضيات", source: "manual", functionTitle: "مدرس"));
        }

        return list;
    }

    [Fact]
    public async Task RefreshLoadsFirstPageWithStatsAndRowNumbers()
    {
        var vm = CreateViewModel(ManyTeachers(45));

        await vm.RefreshAsync();

        Assert.Equal(45, vm.TotalCount);
        Assert.Equal(45, vm.FilteredCount);
        Assert.Equal(new TeacherStats(45, 0, 23, 22, 0), vm.Stats);
        Assert.Equal("45 / 45 أستاذ", vm.CounterText);
        Assert.Equal(1, vm.Page);
        Assert.Equal(3, vm.TotalPages);
        Assert.True(vm.ShowPager);
        Assert.Equal(20, vm.PagedRows.Count);
        Assert.Equal(1, vm.PagedRows[0].RowNumber);
        Assert.Equal(20, vm.PagedRows[19].RowNumber);
        Assert.Equal("1–20 من 45", vm.RangeText);
        Assert.Equal("صفحة 1 / 3", vm.PageText);
    }

    [Fact]
    public async Task PagingKeepsGlobalRowNumbers()
    {
        var vm = CreateViewModel(ManyTeachers(45));
        await vm.RefreshAsync();

        vm.SetPage(2);

        Assert.Equal(2, vm.Page);
        Assert.Equal(21, vm.PagedRows[0].RowNumber);
        Assert.Equal("21–40 من 45", vm.RangeText);

        vm.SetPage(99);

        Assert.Equal(3, vm.Page);
        Assert.Equal(5, vm.PagedRows.Count);
        Assert.Equal(45, vm.PagedRows[^1].RowNumber);
    }

    [Fact]
    public async Task GenderFilterResetsToFirstPage()
    {
        var vm = CreateViewModel(ManyTeachers(45));
        await vm.RefreshAsync();
        vm.SetPage(3);

        vm.GenderFilter = TeacherQuery.GenderFemale;

        Assert.Equal(1, vm.Page);
        Assert.Equal(22, vm.FilteredCount);
        Assert.Equal(22, vm.Items.Count);
        Assert.Equal("22 / 45 أستاذ", vm.CounterText);
        // Stats stay over the unfiltered loaded set.
        Assert.Equal(45, vm.Stats.Total);
    }

    [Fact]
    public async Task SearchAppliesAfterDebounce()
    {
        var teachers = ManyTeachers(10);
        teachers.Add(MakeTeacher(99, "خديجة بنعيسى", gender: "أنثى"));
        var time = new FakeTimeProvider();
        var vm = CreateViewModel(teachers, time);
        await vm.RefreshAsync();

        vm.SearchText = "خديجة";
        time.Advance(TimeSpan.FromMilliseconds(TeachersViewModel.SearchDebounceMs));
        await vm.SearchDebouncePending;

        Assert.Equal(11, vm.TotalCount);
        Assert.Single(vm.PagedRows);
        Assert.Equal("خديجة بنعيسى", vm.PagedRows[0].Teacher.FullName);
    }

    [Fact]
    public async Task SurplusToggleFiltersAndMarksCounter()
    {
        var teachers = ManyTeachers(10);
        teachers[0].IsSurplus = true;
        teachers[1].Position = "Enseignant en surnombre";
        var vm = CreateViewModel(teachers);
        await vm.RefreshAsync();

        vm.ToggleSurplusOnly();

        Assert.True(vm.SurplusOnly);
        Assert.Equal(2, vm.FilteredCount);
        Assert.Equal("2 / 10 أستاذ (فائضون)", vm.CounterText);
        Assert.Equal(2, vm.Stats.Surplus);
    }

    [Fact]
    public async Task ChangingFilterClearsSurplusOnly()
    {
        var vm = CreateViewModel(ManyTeachers(10));
        await vm.RefreshAsync();

        vm.ToggleSurplusOnly();
        vm.GenderFilter = TeacherQuery.GenderMale;

        Assert.False(vm.SurplusOnly);
        Assert.Equal(5, vm.FilteredCount);
    }

    [Fact]
    public async Task EmptyResultShowsEmptyState()
    {
        var vm = CreateViewModel(ManyTeachers(5));
        await vm.RefreshAsync();

        vm.SearchText = "zzzz-no-match";
        vm.ApplyFilters();

        Assert.False(vm.HasResults);
        Assert.True(vm.HasNoResults);
        Assert.False(vm.ShowPager);
        Assert.Empty(vm.PagedRows);
        Assert.Equal("لا توجد بيانات بخصوص معايير البحث المحددة", TeachersViewModel.EmptyText);
        Assert.Equal("0 / 5 أستاذ", vm.CounterText);
    }

    [Fact]
    public async Task CadreOptionsComeFromLoadedRows()
    {
        var teachers = new[]
        {
            MakeTeacher(1, "a", cadre: "ب"),
            MakeTeacher(2, "b", cadre: "ا"),
            MakeTeacher(3, "c"),
        };
        var vm = CreateViewModel(teachers);

        await vm.RefreshAsync();

        Assert.Equal(
            new[] { string.Empty, "ا", "ب" },
            vm.CadreOptions.Select(o => o.Value));
        Assert.Equal("كل الأطر", vm.CadreOptions[0].Label);
    }

    [Fact]
    public async Task SelectingRowSyncsSelectedTeacher()
    {
        var vm = CreateViewModel(ManyTeachers(5));
        await vm.RefreshAsync();

        vm.SelectedRow = vm.PagedRows[2];

        Assert.NotNull(vm.SelectedTeacher);
        Assert.Equal(vm.PagedRows[2].Teacher.Id, vm.SelectedTeacher.Id);
    }

    [Fact]
    public async Task ActivationSeedsActiveYearAndLoadsTeachers()
    {
        var service = new TeacherService(
            new FakeTeacherRepository(ManyTeachers(3)), TestActorProvider.Admin());
        var affiliations = new AffiliationService(
            new FakeAffiliationRepository(), TestActorProvider.Admin(), new StubUnitOfWork());
        var vm = new TeachersViewModel(service, affiliations, new RecordingErrorSink(), null, new FakeYearProvider());

        await vm.ActivateAsync();

        // H17: the page used to open with an empty school year and no rows.
        Assert.Equal("2025/2026", vm.SchoolYear);
        Assert.Equal(3, vm.TotalCount);
        Assert.Null(vm.StatusMessage);
    }

    [Fact]
    public async Task RefreshSurfacesStoreFailureInsteadOfThrowing()
    {
        var service = new TeacherService(
            new ThrowingTeacherRepository(), TestActorProvider.Admin());
        var affiliations = new AffiliationService(
            new FakeAffiliationRepository(), TestActorProvider.Admin(), new StubUnitOfWork());
        var vm = new TeachersViewModel(service, affiliations, new RecordingErrorSink(), null, new FakeYearProvider());

        await vm.ActivateAsync();

        Assert.Equal("تعذر تحميل قائمة الأساتذة. حاول مرة أخرى.", vm.ErrorMessage);
        Assert.Null(vm.StatusMessage);
        Assert.True(vm.HasNoResults);
        Assert.Empty(vm.Items);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task ClearFiltersCommandResetsSearchDropdownsAndSurplus()
    {
        var vm = CreateViewModel(ManyTeachers(10));
        await vm.RefreshAsync();
        vm.SearchText = "أستاذ";
        vm.GenderFilter = TeacherQuery.GenderMale;
        vm.SubjectFilter = "رياضيات";
        vm.SurplusOnly = true;

        vm.ClearFiltersCommand.Execute(null);

        Assert.Equal(string.Empty, vm.SearchText);
        Assert.Equal(string.Empty, vm.GenderFilter);
        Assert.Equal(string.Empty, vm.SubjectFilter);
        Assert.False(vm.SurplusOnly);
        Assert.Equal(10, vm.FilteredCount);
    }

    private sealed class FakeYearProvider : ISchoolYearProvider
    {
        public string? ActiveYear { get; set; } = "2025/2026";
        public event Action<string>? ActiveYearChanged;

        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult(ActiveYear);

        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([ActiveYear!]);

        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default)
        {
            ActiveYear = schoolYear;
            ActiveYearChanged?.Invoke(schoolYear);
            return Task.CompletedTask;
        }
    }

    private sealed class ThrowingTeacherRepository : ITeacherRepository
    {
        public IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default) =>
            throw new InvalidOperationException("store down");
        public Teacher? Find(int id, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public int Add(Teacher teacher, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public void Update(Teacher teacher, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public void SoftDelete(int id, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public int SoftDeleteByYear(string schoolYear, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default) => [];
        public void Update(Teacher teacher, DateTime? expectedUpdatedAt, CancellationToken ct = default) => Update(teacher, ct);
    }

    private sealed class SuggestionRepository : IAssignmentReviewRepository
    {
        public List<TeacherTeachingAssignment> Suggestions { get; } = [];

        public Task<IReadOnlyList<AssignmentReviewRow>> ListForTeacherAsync(
            int teacherId, string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AssignmentReviewRow>>([]);

        public Task<IReadOnlyList<AssignmentReviewRow>> ListReviewQueueAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AssignmentReviewRow>>([]);

        public Task<AssignmentReviewRow?> FindAsync(int id, CancellationToken ct = default) =>
            Task.FromResult<AssignmentReviewRow?>(null);

        public Task<IReadOnlySet<int>> FindSuggestionTeachersInScopeAsync(
            IReadOnlyCollection<int> teacherIds, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlySet<int>>(teacherIds.ToHashSet());

        public Task<int> AddSuggestionsAsync(
            IReadOnlyList<TeacherTeachingAssignment> suggestions, CancellationToken ct = default)
        {
            Suggestions.AddRange(suggestions);
            return Task.FromResult(suggestions.Count);
        }

        public Task UpdateDecisionAsync(
            int id, string cycleCode, string confidence, string decisionSource,
            int? decidedByUserId, string decidedAt, bool isActive, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class ResolveGradeStore : IGradeStore
    {
        public List<GradeRecord> Unresolved { get; } = [];
        public Func<string, Task<IReadOnlyList<GradeRecord>>>? LoadUnresolved { get; init; }

        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>([]);

        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(
            GradeFilter filter, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<GradeRecord>> ListUnresolvedTeacherAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            LoadUnresolved?.Invoke(schoolYear) ?? Task.FromResult<IReadOnlyList<GradeRecord>>(Unresolved);

        public Task<IReadOnlyList<GradeRecord>> ResolveTeacherAsync(
            ResolveGradeTeacherRequest request, CancellationToken ct = default)
        {
            List<GradeRecord> matched = Unresolved.ToList();
            Unresolved.Clear();
            return Task.FromResult<IReadOnlyList<GradeRecord>>(matched);
        }

        public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task SaveManyAsync(
            IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task DeleteAsync(
            int id, string? actor, string? reason, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class FixedYear : Pencil2.Application.Staff.ISchoolYearProvider
    {
        public Task<string?> GetActiveAsync(CancellationToken ct = default) =>
            Task.FromResult<string?>("2025/2026");
    }

    private sealed class ReviewSchoolYear : Pencil2.Application.Staff.ISchoolYearProvider
    {
        public string SchoolYear { get; set; } = "2025/2026";

        public Task<string?> GetActiveAsync(CancellationToken ct = default) =>
            Task.FromResult<string?>(SchoolYear);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OlderUnresolvedGradeQueryCannotReplaceNewerYearResults(bool queryFails)
    {
        var year = new ReviewSchoolYear();
        var olderQueryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var olderGrades = new TaskCompletionSource<IReadOnlyList<GradeRecord>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var grades = new ResolveGradeStore
        {
            LoadUnresolved = schoolYear =>
            {
                if (schoolYear == "2025/2026")
                {
                    olderQueryStarted.SetResult();
                    return olderGrades.Task;
                }

                return Task.FromResult<IReadOnlyList<GradeRecord>>(
                    [new GradeRecord { TeacherName = "New year unresolved", Subject = "Math" }]);
            },
        };
        var actor = TestActorProvider.Admin();
        var clock = new AcademicYear2025Clock();
        var guard = new AcademicWriteGuard(actor, PermissiveSchoolYearCalendarSnapshot.Instance, clock);
        List<Teacher> teachers = ManyTeachers(3);
        var review = new AssignmentReviewService(
            new SuggestionRepository(), actor, year, grades, new FakeTeacherRepository(teachers), clock, guard);
        using TeachersViewModel vm = CreateViewModel(teachers, review: review);

        Task olderRefresh = vm.RefreshAsync();
        try
        {
            await Task.WhenAny(olderQueryStarted.Task, olderRefresh).WaitAsync(TimeSpan.FromSeconds(30));
            Assert.True(olderQueryStarted.Task.IsCompletedSuccessfully,
                "The older refresh finished before it requested unresolved grades.");
            vm.SchoolYear = year.SchoolYear = "2026/2027";
            await vm.RefreshAsync();
            Assert.Equal("New year unresolved", Assert.Single(vm.UnresolvedGroups).TeacherName);

            if (queryFails)
            {
                olderGrades.SetException(new InvalidOperationException("Obsolete grade query failed."));
            }
            else
            {
                olderGrades.SetResult([new GradeRecord { TeacherName = "Old year unresolved", Subject = "Math" }]);
            }

            await olderRefresh;
            Assert.Equal("New year unresolved", Assert.Single(vm.UnresolvedGroups).TeacherName);
        }
        finally
        {
            olderGrades.TrySetCanceled();
        }
    }

    [Fact]
    public async Task ManagerResolvesUnresolvedGradesFromTheListPage()
    {
        List<Teacher> teachers = ManyTeachers(3);
        ResolveGradeStore grades = new();
        grades.Unresolved.Add(new GradeRecord
        {
            Id = 1,
            SchoolYear = "2025/2026",
            CycleCode = CycleCodes.Collegial,
            StudentCode = "S1",
            Section = "1AS",
            Subject = "رياضيات",
            Grade = 12,
            TeacherName = "أ. العلمي",
        });
        SuggestionRepository suggestions = new();
        var actor = TestActorProvider.Admin();
        var clock = new AcademicYear2025Clock();
        var guard = new AcademicWriteGuard(actor, PermissiveSchoolYearCalendarSnapshot.Instance, clock);
        var review = new AssignmentReviewService(
            suggestions, actor, new FixedYear(), grades,
            new FakeTeacherRepository(teachers), clock, guard);
        TeachersViewModel vm = CreateViewModel(teachers, review: review);

        await vm.RefreshAsync();

        Assert.True(vm.CanReviewGrades);
        UnresolvedGradeGroup group = Assert.Single(vm.UnresolvedGroups);
        vm.SelectedResolveTeacher = vm.ResolveTeacherOptions[0];
        Assert.True(vm.ResolveGradeCommand.CanExecute(group));

        await ((IAsyncRelayCommand<UnresolvedGradeGroup>)vm.ResolveGradeCommand)
            .ExecuteAsync(group);

        Assert.Empty(vm.UnresolvedGroups);
        Assert.Contains("تم حسم 1", vm.StatusMessage);
        Assert.Single(suggestions.Suggestions);
        Assert.Equal("manager_review", suggestions.Suggestions[0].Source);
    }

    [Fact]
    public async Task ImportShortcutNavigatesToTheImportCenter()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        NavigationService navigation = new(
            messages,
            localizer,
            new PageRegistry(),
            FakeModuleAvailability.AllAvailable(),
            TestActorProvider.Admin());
        PageRegistrations.RegisterFactories(navigation, _ => new object());
        TeachersViewModel vm = CreateViewModel(ManyTeachers(3), navigation: navigation);
        await vm.RefreshAsync();

        await vm.OpenImportCenterAsync();

        Assert.Equal("settings-imports", navigation.CurrentPageId);
    }

    [Fact]
    public async Task ImportShortcutDeniedForSpecialisteAndPromptsWhenDirtyWithRealRouter()
    {
        var viewerMessages = new RouterMessages();
        var viewerNavigation = new NavigationService(
            viewerMessages,
            new ResxLocalizer(),
            new PageRegistry(),
            FakeModuleAvailability.AllAvailable(),
            TestActorProvider.ForRole(Roles.Specialiste));
        int viewerSettingsFactoryCalls = 0;
        using TeachersViewModel viewer = CreateViewModel([], navigation: viewerNavigation);
        viewerNavigation.RegisterFactory("teachers-list", () => viewer);
        viewerNavigation.RegisterFactory("settings-imports", () =>
        {
            viewerSettingsFactoryCalls++;
            return new object();
        });
        Assert.False(await viewerNavigation.NavigateAsync("teachers-list"));

        await viewer.OpenImportCenterAsync();

        Assert.NotEqual("settings-imports", viewerNavigation.CurrentPageId);
        Assert.Equal(0, viewerSettingsFactoryCalls);
        Assert.Contains(
            viewerMessages.Toasts,
            toast => toast.Message == new ResxLocalizer().GetString("Nav.AccessDenied")
                && toast.Severity == MessageSeverity.Warning);
        Assert.Equal(0, viewerMessages.ConfirmCalls);

        var principalMessages = new RouterMessages { ConfirmAnswer = false };
        var principalNavigation = new NavigationService(
            principalMessages,
            new ResxLocalizer(),
            new PageRegistry(),
            FakeModuleAvailability.AllAvailable(),
            TestActorProvider.ForRole(Roles.Directeur));
        int principalSettingsFactoryCalls = 0;
        using TeachersViewModel principal = CreateViewModel([], navigation: principalNavigation);
        principalNavigation.RegisterFactory("teachers-list", () => principal);
        principalNavigation.RegisterFactory("settings-imports", () =>
        {
            principalSettingsFactoryCalls++;
            return new object();
        });
        Assert.True(await principalNavigation.NavigateAsync("teachers-list"));
        principal.MarkDirty();

        await principal.OpenImportCenterAsync();
        Assert.Equal("teachers-list", principalNavigation.CurrentPageId);
        Assert.Equal(1, principalMessages.ConfirmCalls);
        Assert.Equal(0, principalSettingsFactoryCalls);

        principalMessages.ConfirmAnswer = true;
        await principal.OpenImportCenterAsync();
        Assert.Equal("settings-imports", principalNavigation.CurrentPageId);
        Assert.Equal(2, principalMessages.ConfirmCalls);
        Assert.Equal(1, principalSettingsFactoryCalls);
    }

    [Fact]
    public async Task PrintSendsEveryFilteredTeacherWithTheFullListLabel()
    {
        FakeTeacherPrinter printer = new();
        TeachersViewModel vm = CreateViewModel(ManyTeachers(45), printer: printer);
        await vm.RefreshAsync();

        Assert.True(vm.PrintCommand.CanExecute(null));
        await vm.PrintAsync();

        TeacherPrintRequest request = Assert.Single(printer.Requests);
        Assert.Equal(45, request.Rows.Count); // filtered list, not the 20-row page
        Assert.Equal("2025/2026", request.SchoolYear);
        Assert.Equal("كل الأساتذة", request.FilterLabel);
        Assert.All(request.Rows, row => Assert.Equal("رياضيات", row.Subject));
    }

    [Fact]
    public async Task PrintIsDisabledWithoutRows()
    {
        FakeTeacherPrinter printer = new();
        TeachersViewModel vm = CreateViewModel([], printer: printer);
        await vm.RefreshAsync();

        Assert.False(vm.PrintCommand.CanExecute(null));
    }

    [Fact]
    public async Task PrintAndPdfFlushPendingSearchConsistently()
    {
        List<Teacher> teachers =
        [
            MakeTeacher(1, "أحمد العلمي", subject: "رياضيات"),
            MakeTeacher(2, "خديجة بنعيسى", subject: "فيزياء"),
        ];
        FakeTimeProvider time = new(new DateTimeOffset(2026, 4, 1, 9, 0, 0, TimeSpan.Zero));
        FakeTeacherPrinter printer = new();
        FakeDocumentOutput output = new();
        TeachersViewModel vm = CreateViewModel(
            teachers,
            timeProvider: time,
            printer: printer,
            documentOutput: output);
        await vm.RefreshAsync();

        vm.SearchText = "خديجة";
        await vm.PrintAsync();

        TeacherPrintRequest printRequest = Assert.Single(printer.Requests);
        TeacherPrintRow printed = Assert.Single(printRequest.Rows);
        Assert.Equal("خديجة بنعيسى", printed.FullName);

        vm.SearchText = "أحمد";
        await vm.PreviewPdfAsync();

        PdfPreviewRequest pdfRequest = Assert.IsType<PdfPreviewRequest>(output.Request);
        TeacherListPdfDocument pdfDocument = Assert.IsType<TeacherListPdfDocument>(pdfRequest.Document);
        TeacherPdfRow pdfRow = Assert.Single(pdfDocument.Rows);
        Assert.Equal("أحمد العلمي", pdfRow.FullName);
    }

    [Fact]
    public async Task PrintAndPdfFreezeSelectionYearSealAndTimestampBeforeAwaitingIdentityStore()
    {
        List<Teacher> teachers = ManyTeachers(25);
        FakeTimeProvider time = new(new DateTimeOffset(2026, 4, 10, 8, 0, 0, TimeSpan.Zero));
        DateTimeOffset expectedCapturedAt = time.GetLocalNow();
        TaskCompletionSource<SchoolIdentity> pendingIdentity = new();
        FakeIdentityStore identityStore = new(_ => pendingIdentity.Task);
        FakeTeacherPrinter printer = new();
        TeachersViewModel vm = CreateViewModel(
            teachers,
            timeProvider: time,
            printer: printer,
            identityStore: identityStore);
        await vm.RefreshAsync();

        vm.SubjectFilter = "رياضيات";
        vm.SetPage(2);
        Assert.Equal(2, vm.Page);
        vm.ShowSeal = true;

        Task printTask = vm.PrintAsync();
        Assert.Equal(1, identityStore.CallCount);

        // Mutate filters, loaded year, seal, and clock while awaiting identity store.
        vm.ShowSeal = false;
        vm.SearchText = "لا-يوجد";
        vm.SubjectFilter = string.Empty;
        vm.SchoolYear = "2026/2027";
        vm.SurplusOnly = true;
        time.Advance(TimeSpan.FromHours(4));

        pendingIdentity.SetResult(SchoolIdentity.Defaults with
        {
            SchoolName = "ثانوية المجد",
            SchoolYear = "2026/2027",
        });
        await printTask;

        TeacherPrintRequest printRequest = Assert.Single(printer.Requests);
        Assert.Equal(25, printRequest.Rows.Count);
        Assert.Equal("2025/2026", printRequest.SchoolYear);
        Assert.Equal("نتائج التصفية الحالية", printRequest.FilterLabel);
        Assert.True(printRequest.ShowSeal);
        Assert.Equal(expectedCapturedAt.DateTime, printRequest.PrintedAt);
        Assert.NotNull(printRequest.Branding);
        Assert.Equal("ثانوية المجد", printRequest.Branding.SchoolName);
        Assert.Equal("2025/2026", printRequest.Branding.DocumentSchoolYear);
        Assert.True(printRequest.Branding.ShowSeal);

        // Verify the same frozen snapshot guarantee for PDF preview.
        FakeTimeProvider pdfTime = new(new DateTimeOffset(2026, 4, 11, 9, 0, 0, TimeSpan.Zero));
        DateTimeOffset expectedPdfCapturedAt = pdfTime.GetLocalNow();
        TaskCompletionSource<SchoolIdentity> pdfIdentityTcs = new();
        FakeIdentityStore pdfIdentityStore = new(_ => pdfIdentityTcs.Task);
        FakeDocumentOutput pdfOutput = new();
        TeachersViewModel pdfVm = CreateViewModel(
            ManyTeachers(25),
            timeProvider: pdfTime,
            documentOutput: pdfOutput,
            identityStore: pdfIdentityStore);
        await pdfVm.RefreshAsync();

        pdfVm.SubjectFilter = "رياضيات";
        pdfVm.SetPage(2);
        pdfVm.ShowSeal = true;

        Task pdfTask = pdfVm.PreviewPdfAsync();
        Assert.Equal(1, pdfIdentityStore.CallCount);

        pdfVm.ShowSeal = false;
        pdfVm.SearchText = "لا-يوجد";
        pdfVm.SubjectFilter = string.Empty;
        pdfVm.SchoolYear = "2026/2027";
        pdfVm.SurplusOnly = true;
        pdfTime.Advance(TimeSpan.FromHours(5));

        pdfIdentityTcs.SetResult(SchoolIdentity.Defaults with
        {
            SchoolName = "ثانوية المجد",
            SchoolYear = "2026/2027",
        });
        await pdfTask;

        PdfPreviewRequest pdfRequest = Assert.IsType<PdfPreviewRequest>(pdfOutput.Request);
        TeacherListPdfDocument pdfDocument = Assert.IsType<TeacherListPdfDocument>(pdfRequest.Document);
        Assert.Equal(25, pdfDocument.Rows.Length);
        Assert.Equal("2025/2026", pdfRequest.Metadata.SchoolYear);
        Assert.Contains("المادة: رياضيات", pdfRequest.Metadata.Context, StringComparison.Ordinal);
        Assert.Contains("الفائض فقط: لا", pdfRequest.Metadata.Context, StringComparison.Ordinal);
        Assert.True(pdfRequest.Metadata.ShowSeal);
        Assert.Equal(expectedPdfCapturedAt, pdfRequest.Metadata.CapturedAt);
        Assert.NotNull(pdfRequest.Metadata.Branding);
        Assert.Equal("ثانوية المجد", pdfRequest.Metadata.Branding.SchoolName);
        Assert.Equal("2025/2026", pdfRequest.Metadata.Branding.DocumentSchoolYear);
        Assert.True(pdfRequest.Metadata.Branding.ShowSeal);
    }

    [Fact]
    public async Task PrintAllowsMoreThanPdfLimitWhilePdfRejectsBeforeIdentityStore()
    {
        List<Teacher> teachers = ManyTeachers(DocumentOutputService.MaxInputItems + 1);
        FakeIdentityStore identityStore = new(_ => Task.FromResult(SchoolIdentity.Defaults));
        FakeTeacherPrinter printer = new();
        FakeDocumentOutput output = new();
        TeachersViewModel vm = CreateViewModel(
            teachers,
            printer: printer,
            documentOutput: output,
            identityStore: identityStore);
        await vm.RefreshAsync();

        await vm.PrintAsync();
        TeacherPrintRequest printRequest = Assert.Single(printer.Requests);
        Assert.Equal(DocumentOutputService.MaxInputItems + 1, printRequest.Rows.Count);
        Assert.Equal(1, identityStore.CallCount);

        await Assert.ThrowsAsync<DocumentOutputLimitException>(() => vm.PreviewPdfAsync());
        Assert.Equal(1, identityStore.CallCount);
        Assert.Null(output.Request);
    }

    [Fact]
    public async Task EmptySelectionAfterPendingSearchFlushesSkipsIdentityStore()
    {
        FakeTimeProvider time = new(new DateTimeOffset(2026, 4, 1, 9, 0, 0, TimeSpan.Zero));
        FakeIdentityStore identityStore = new(_ => Task.FromResult(SchoolIdentity.Defaults));
        FakeTeacherPrinter printer = new();
        FakeDocumentOutput output = new();
        TeachersViewModel vm = CreateViewModel(
            ManyTeachers(5),
            timeProvider: time,
            printer: printer,
            documentOutput: output,
            identityStore: identityStore);
        await vm.RefreshAsync();

        vm.SearchText = "zzzz-no-match";
        await vm.PrintAsync();

        Assert.Empty(printer.Requests);
        Assert.Equal(0, identityStore.CallCount);

        await vm.PreviewPdfAsync();

        Assert.Null(output.Request);
        Assert.Equal(0, identityStore.CallCount);
    }

    private sealed class BlockingYearTeacherRepository(
        ManualResetEventSlim oldYearEntered,
        ManualResetEventSlim releaseOldYear) : ITeacherRepository
    {
        public IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default)
        {
            if (schoolYear == "2025/2026")
            {
                oldYearEntered.Set();
                releaseOldYear.Wait(TimeSpan.FromSeconds(5), CancellationToken.None);
                return [new Teacher { Id = 1, SchoolYear = "2025/2026", FullName = "Stale 2025 Teacher" }];
            }

            return [new Teacher { Id = 2, SchoolYear = "2026/2027", FullName = "Current 2026 Teacher" }];
        }

        public Teacher? Find(int id, CancellationToken ct = default) => null;
        public int Add(Teacher teacher, CancellationToken ct = default) => throw new NotSupportedException();
        public void Update(Teacher teacher, CancellationToken ct = default) => throw new NotSupportedException();
        public void SoftDelete(int id, CancellationToken ct = default) => throw new NotSupportedException();
        public int SoftDeleteByYear(string schoolYear, CancellationToken ct = default) => throw new NotSupportedException();
        public IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default) => [];
        public void Update(Teacher teacher, DateTime? expectedUpdatedAt, CancellationToken ct = default) => Update(teacher, ct);
    }

    [Fact]
    public async Task OlderSlowRefreshDoesNotOverwriteNewerYearRoster()
    {
        using var oldYearEntered = new ManualResetEventSlim(false);
        using var releaseOldYear = new ManualResetEventSlim(false);
        var repo = new BlockingYearTeacherRepository(oldYearEntered, releaseOldYear);
        var actor = TestActorProvider.Admin();
        var guard = new AcademicWriteGuard(actor, PermissiveSchoolYearCalendarSnapshot.Instance);
        var service = new TeacherService(repo, actor, guard: guard);
        var affiliations = new AffiliationService(new FakeAffiliationRepository(), actor, new StubUnitOfWork(), guard);
        using var vm = new TeachersViewModel(service, affiliations, new RecordingErrorSink())
        {
            SchoolYear = "2025/2026",
        };

        Task slowOldRefresh = vm.RefreshAsync();
        Assert.True(oldYearEntered.Wait(TimeSpan.FromSeconds(5)));

        vm.SchoolYear = "2026/2027";
        await vm.RefreshAsync();
        Assert.Equal("Current 2026 Teacher", Assert.Single(vm.Items).FullName);

        releaseOldYear.Set();
        await slowOldRefresh;

        Assert.Equal("2026/2027", vm.SchoolYear);
        Assert.Equal("Current 2026 Teacher", Assert.Single(vm.Items).FullName);
    }

    private sealed class FakeIdentityStore : ISchoolIdentityStore
    {
        private readonly Func<CancellationToken, Task<SchoolIdentity>> _get;

        public FakeIdentityStore(Func<CancellationToken, Task<SchoolIdentity>> get) => _get = get;

        public int CallCount { get; private set; }

        public Task<SchoolIdentity> GetAsync(CancellationToken ct = default)
        {
            CallCount++;
            return _get(ct);
        }

        public Task SaveAsync(SchoolIdentity identity, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
