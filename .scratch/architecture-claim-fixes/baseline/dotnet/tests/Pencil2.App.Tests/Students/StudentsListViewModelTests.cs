using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Documents;
using Microsoft.Extensions.Time.Testing;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Students;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.App.Tests.Students;

public sealed class StudentsListViewModelTests
{
    private static StudentDto Dto(
        long id,
        string code,
        string fullName,
        string? gender = null,
        string? section = null,
        string level = "",
        string? birthDate = null)
    {
        return new StudentDto(id, code, fullName, null, birthDate, "", gender, section,
            level, "", "2025/2026", "active", "new", "C");
    }

    private static StudentsListViewModel Create(
        List<StudentDto> roster,
        out FakeListQueries? queries,
        out FakeFilterStore? store,
        out FakePrinter? printer,
        out FakeNavigation? navigation,
        out FakePrompts? prompts,
        StudentListFilterState? saved = null,
        bool listThrows = false,
        ISchoolYearProvider? yearProvider = null,
        string schoolYear = "2025/2026",
        IReadOnlyDictionary<string, string>? derivedLevels = null,
        ActorContext? actor = null,
        RecordingErrorSink? errors = null,
        bool deleteThrows = false,
        bool printThrows = false,
        bool cardThrows = false,
        bool navigationThrows = false,
        TimeProvider? timeProvider = null,
        IDocumentOutputService? documentOutput = null,
        ISchoolIdentityStore? identityStore = null)
    {
        queries = new FakeListQueries(roster, listThrows, derivedLevels);
        store = new FakeFilterStore(saved ?? new StudentListFilterState());
        printer = new FakePrinter(printThrows);
        navigation = new FakeNavigation(navigationThrows);
        prompts = new FakePrompts();
        FakeStudentRepository repo = new() { ThrowOnDelete = deleteThrows };
        FakeActor provider = new(actor);
        return new StudentsListViewModel(
            new StudentQueryService(repo, provider),
            new StudentCommandService(repo, provider, new StubUnitOfWork()),
            provider,
            prompts,
            errors ?? new RecordingErrorSink(),
            listQueries: queries,
            cardQuery: new FakeCardQuery(cardThrows),
            filterStore: store,
            printer: printer,
            navigation: navigation,
            yearProvider: yearProvider,
            timeProvider: timeProvider,
            documentOutput: documentOutput,
            identityStore: identityStore)
        {
            SchoolYear = schoolYear,
        };
    }

    [Fact]
    public async Task LoadAsyncRestoresPersistedFiltersAndRendersPageOne()
    {
        List<StudentDto> roster =
        [
            Dto(1, "M1", "أحمد", "m", "S1", "الأولى"),
            Dto(2, "M2", "بدر", "f", "S2", "الثانية"),
        ];
        StudentsListViewModel vm = Create(roster, out _, out _, out _, out _, out _, new StudentListFilterState("أحمد", "", "", ""));

        await vm.LoadAsync();

        Assert.Equal("أحمد", vm.SearchText);
        Assert.Equal(1, vm.Total);
        Assert.Equal(1, vm.Page);
        Assert.Equal("1-1 من 1", vm.RangeText);
        Assert.Equal("أحمد", vm.Rows.Single().Student.FullName);
        Assert.Equal(1, vm.Rows.Single().Index);
        Assert.Equal(["", "الأولى", "الثانية"], vm.Levels.ToList());
        Assert.Equal(["", "S1", "S2"], vm.Classes.ToList());
        Assert.True(vm.HasRows);
        Assert.False(vm.IsEmpty);
        Assert.Null(vm.ErrorMessage);
        Assert.Equal("تم عرض 1 تلميذ(ة).", vm.FeedbackMessage);
    }

    [Fact]
    public async Task LoadAsyncFailureShowsErrorState()
    {
        StudentsListViewModel vm = Create([], out _, out _, out _, out _, out FakePrompts? prompts, null, true);

        await vm.LoadAsync();

        Assert.Equal("تعذر جلب بيانات التلاميذ. حاول مرة أخرى.", vm.ErrorMessage);
        Assert.Equal(0, vm.Total);
        Assert.False(vm.IsEmpty);
        Assert.NotEmpty(prompts!.Toasts);
    }

    [Fact]
    public async Task SearchNowAsyncResetsToPageOne()
    {
        List<StudentDto> roster = Enumerable.Range(1, 30)
            .Select(i => Dto(i, $"M{i}", $"طالب {i}", "m", "S1", "الأولى"))
            .ToList();
        StudentsListViewModel vm = Create(roster, out _, out _, out _, out _, out _);
        await vm.LoadAsync();
        vm.NextPageCommand.Execute(null);
        Assert.Equal(2, vm.Page);

        vm.SearchText = "طالب 1";
        await vm.SearchNowAsync();

        Assert.Equal(1, vm.Page);
        Assert.Equal(11, vm.Total); // طالب 1, طالب 10..19
    }

    [Fact]
    public async Task SortCommandTogglesDirectionAndKeepsPage()
    {
        List<StudentDto> roster = Enumerable.Range(1, 30)
            .Select(i => Dto(i, $"M{i:00}", $"طالب {i}", "m", "S1", "الأولى"))
            .ToList();
        StudentsListViewModel vm = Create(roster, out _, out _, out _, out _, out _);
        await vm.LoadAsync();
        vm.NextPageCommand.Execute(null);

        vm.SortCommand.Execute("full_name");
        Assert.Equal("full_name", vm.SortColumn);
        Assert.False(vm.SortDescending);
        Assert.Equal(2, vm.Page);

        vm.SortCommand.Execute("full_name");
        Assert.True(vm.SortDescending);
        Assert.Equal(2, vm.Page);

        vm.SortCommand.Execute("index");
        Assert.Equal("full_name", vm.SortColumn);
    }

    [Fact]
    public async Task PagingNavigatesAndReportsRanges()
    {
        List<StudentDto> roster = Enumerable.Range(1, 30)
            .Select(i => Dto(i, $"M{i}", $"طالب {i}", "m", "S1", "الأولى"))
            .ToList();
        StudentsListViewModel vm = Create(roster, out _, out _, out _, out _, out _);
        await vm.LoadAsync();

        Assert.Equal(25, StudentsListViewModel.ListPageSize);
        Assert.Equal(2, vm.TotalPages);
        Assert.Equal([1, 2], vm.PageNumbers.Select(p => p.Number).ToList());
        Assert.Equal("1-25 من 30", vm.RangeText);

        vm.NextPageCommand.Execute(null);
        Assert.Equal(2, vm.Page);
        Assert.Equal(5, vm.Rows.Count);
        Assert.Equal(26, vm.Rows[0].Index);
        Assert.Equal("26-30 من 30", vm.RangeText);

        Assert.False(vm.GoToPageCommand.CanExecute(99));
        Assert.True(vm.GoToPageCommand.CanExecute(1));
        vm.GoToPageCommand.Execute(1);
        Assert.Equal(1, vm.Page);

        vm.LastPageCommand.Execute(null);
        Assert.Equal(2, vm.Page);
        vm.FirstPageCommand.Execute(null);
        Assert.Equal(1, vm.Page);
    }

    [Fact]
    public async Task PrintCommandSendsEveryFilteredRow()
    {
        List<StudentDto> roster = Enumerable.Range(1, 30)
            .Select(i => Dto(i, $"M{i}", $"طالب {i}", "m", "S1", "الأولى"))
            .ToList();
        StudentsListViewModel vm = Create(roster, out _, out _, out FakePrinter? printer, out _, out _);
        await vm.LoadAsync();

        Assert.True(vm.PrintCommand.CanExecute(null));
        // PrintDialog is UI-only; the fake records the request instead.
        await ((IAsyncRelayCommand)vm.PrintCommand).ExecuteAsync(null);

        Assert.NotNull(printer!.LastRequest);
        Assert.Equal(30, printer.LastRequest.Rows.Count);
        Assert.Equal("كل الأقسام", printer.LastRequest.ClassLabel);
        Assert.Equal("2025/2026", printer.LastRequest.SchoolYear);
    }

    [Fact]
    public async Task PrintCommandDisabledWhenNoRows()
    {
        StudentsListViewModel vm = Create([], out _, out _, out _, out _, out FakePrompts? prompts);
        await vm.LoadAsync();

        Assert.False(vm.PrintCommand.CanExecute(null));
        await vm.PrintAsync();
        Assert.Contains(prompts!.Toasts, t => t.Contains("لا توجد بيانات للطباعة"));
    }

    [Fact]
    public async Task LevelChangeCascadesClasses()
    {
        List<StudentDto> roster =
        [
            Dto(1, "M1", "أ", "m", "S1", "الأولى"),
            Dto(2, "M2", "ب", "f", "S2", "الثانية"),
        ];
        StudentsListViewModel vm = Create(roster, out _, out _, out _, out _, out _);
        await vm.LoadAsync();
        vm.SelectedClass = "S2";

        vm.SelectedLevel = "الأولى";

        Assert.Equal(["", "S1"], vm.Classes.ToList());
        Assert.Equal(string.Empty, vm.SelectedClass);
        await vm.SearchNowAsync();
        Assert.Equal(1, vm.Total);
    }

    [Fact]
    public async Task LoadAsyncShowsSectionsDerivedLevelsWhenStoredLevelIsEmpty()
    {
        // Step 3: students.level stays empty; the level lives only in the
        // sections table (section -> level). The page must still offer the
        // level/class filters and show each row's effective level.
        List<StudentDto> roster =
        [
            Dto(1, "M1", "أ", "m", "S1", ""),
            Dto(2, "M2", "ب", "f", "S2", ""),
        ];
        Dictionary<string, string> derived = new() { ["S1"] = "الأولى", ["S2"] = "الثانية" };
        StudentsListViewModel vm = Create(
            roster, out _, out _, out _, out _, out _, derivedLevels: derived);

        await vm.LoadAsync();

        Assert.Equal(["", "الأولى", "الثانية"], vm.Levels.ToList());
        Assert.Equal(["", "S1", "S2"], vm.Classes.ToList());
        Assert.Equal("الأولى", vm.Rows.Single(r => r.Student.Code == "M1").Level);
        Assert.Equal("الثانية", vm.Rows.Single(r => r.Student.Code == "M2").Level);

        vm.SelectedLevel = "الأولى";
        await vm.SearchNowAsync();

        Assert.Equal(["", "S1"], vm.Classes.ToList());
        Assert.Equal(1, vm.Total);
        Assert.Equal("M1", vm.Rows.Single().Student.Code);
    }

    [Fact]
    public async Task CardOpenLoadsAndCloseResets()
    {
        StudentDto student = Dto(1, "M1", "أحمد", "m", "S1", "الأولى");
        StudentsListViewModel vm = Create([student], out _, out _, out _, out _, out _);
        await vm.LoadAsync();

        await vm.OpenCardAsync(student);

        Assert.True(vm.IsCardOpen);
        Assert.False(vm.IsCardLoading);
        Assert.Equal(student, vm.CardStudent);
        Assert.NotNull(vm.Card);
        Assert.Equal(3.5, vm.Card.JustifiedHours);

        await vm.OpenCardAsync(null);
        Assert.True(vm.IsCardOpen);

        vm.CloseCard();
        Assert.False(vm.IsCardOpen);
        Assert.Null(vm.Card);
        Assert.Null(vm.CardStudent);
    }

    [Fact]
    public async Task NavigateToProfileUsesCardThenSelection()
    {
        StudentDto student = Dto(1, "M1", "أحمد");
        StudentsListViewModel vm = Create([student], out _, out _, out _, out FakeNavigation? navigation, out _);
        await vm.LoadAsync();

        await vm.NavigateToProfileAsync();
        Assert.Empty(navigation!.Pages);

        vm.Selected = vm.Rows.Single();
        await vm.NavigateToProfileAsync();
        Assert.Equal(["student-profile-prototype"], navigation.Pages);
        Assert.Equal("M1", Assert.IsType<Pencil2.App.StudentProfile.StudentProfileRequest>(navigation.LastParameter).StudentCode);

        await vm.OpenImportCenterAsync();
        Assert.Equal(["student-profile-prototype", "settings-imports"], navigation.Pages);
    }

    [Fact]
    public async Task ClearFiltersAsyncResetsEverything()
    {
        List<StudentDto> roster =
        [
            Dto(1, "M1", "أحمد", "m", "S1", "الأولى"),
            Dto(2, "M2", "بدر", "f", "S2", "الثانية"),
        ];
        StudentsListViewModel vm = Create(roster, out _, out FakeFilterStore? store, out _, out _, out _);
        await vm.LoadAsync();
        vm.SearchText = "أحمد";
        vm.SortCommand.Execute("full_name");

        await vm.ClearFiltersAsync();

        Assert.Equal(string.Empty, vm.SearchText);
        Assert.Null(vm.SortColumn);
        Assert.Equal(2, vm.Total);
        Assert.Equal(new StudentListFilterState(), store!.LastSaved);
    }

    [Fact]
    public async Task LoadAsyncResolvesActiveYearWhenUnset()
    {
        List<StudentDto> roster = [Dto(1, "M1", "أحمد")];
        StudentsListViewModel vm = Create(roster, out FakeListQueries? queries, out _, out _, out _, out _,
            yearProvider: new FakeYearProvider("2024/2025"), schoolYear: string.Empty);

        await vm.LoadAsync();

        Assert.Equal("2024/2025", vm.SchoolYear);
        Assert.Equal("2024/2025", queries!.LastSchoolYear);
        Assert.Equal(1, vm.Total);
    }

    [Fact]
    public async Task ViewerDeleteSurfacesTheAuthorizationMessageAsAToast()
    {
        StudentDto student = Dto(1, "M1", "أحمد");
        ActorContext viewer = new(9, "C", new HashSet<string> { "viewer" });
        RecordingErrorSink sink = new();
        StudentsListViewModel vm = Create(
            [student], out _, out _, out _, out _, out FakePrompts? prompts, actor: viewer, errors: sink);
        await vm.LoadAsync();
        vm.Selected = vm.Rows.Single();

        await vm.DeleteSelectedAsync();

        Assert.Single(sink.Reported);
        var authEx = Assert.IsType<AuthorizationException>(sink.Reported[0]);
        Assert.Equal(AuthorizationErrorCodes.Forbidden, authEx.Code);
        Assert.Equal(string.Empty, authEx.Message);
    }

    [Fact]
    public async Task DeleteSelectedAsyncKeepsWorking()
    {
        StudentDto student = Dto(1, "M1", "أحمد");
        StudentsListViewModel vm = Create([student], out _, out _, out _, out _, out FakePrompts? prompts);
        await vm.LoadAsync();
        vm.Selected = vm.Rows.Single();

        await vm.DeleteSelectedAsync();

        Assert.Contains(prompts!.Toasts, t => t.Contains("تم حذف التلميذ"));
    }

    [Fact]
    public async Task DeleteSelectedAsyncWhenServiceThrowsToastsAndResetsBusy()
    {
        StudentDto student = Dto(1, "M1", "أحمد");
        RecordingErrorSink sink = new();
        StudentsListViewModel vm = Create([student], out _, out _, out _, out _, out FakePrompts? prompts,
            deleteThrows: true, errors: sink);
        await vm.LoadAsync();
        vm.Selected = vm.Rows.Single();

        await vm.DeleteSelectedAsync();

        Assert.Single(sink.Reported);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task PrintAsyncWhenPrinterThrowsToastsAndResetsBusy()
    {
        List<StudentDto> roster = [Dto(1, "M1", "أحمد")];
        RecordingErrorSink sink = new();
        StudentsListViewModel vm = Create(roster, out _, out _, out _, out _, out FakePrompts? prompts,
            printThrows: true, errors: sink);
        await vm.LoadAsync();

        await vm.PrintAsync();

        Assert.Single(sink.Reported);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task OpenCardAsyncWhenCardQueryThrowsSetsCardErrorAndResetsLoading()
    {
        StudentDto student = Dto(1, "M1", "أحمد");
        RecordingErrorSink sink = new();
        StudentsListViewModel vm = Create([student], out _, out _, out _, out _, out FakePrompts? prompts,
            cardThrows: true, errors: sink);
        await vm.LoadAsync();

        await vm.OpenCardAsync(student);

        Assert.True(vm.IsCardOpen);
        Assert.False(vm.IsCardLoading);
        Assert.StartsWith("تعذر تحميل بطاقة التلميذ.", vm.CardError, StringComparison.Ordinal);
        Assert.Single(sink.Described);
        Assert.Contains(prompts!.Toasts, t => t.StartsWith("تعذر تحميل بطاقة التلميذ.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NavigateToProfileCommandReportsNavigationFailuresToTheErrorSink()
    {
        StudentDto student = Dto(1, "M1", "أحمد");
        RecordingErrorSink sink = new();
        StudentsListViewModel vm = Create([student], out _, out _, out _, out _, out _,
            navigationThrows: true, errors: sink);
        await vm.LoadAsync();
        vm.Selected = vm.Rows.Single();

        await ((IAsyncRelayCommand)vm.NavigateToProfileCommand).ExecuteAsync(null);

        Assert.Single(sink.Reported);
        Assert.IsType<InvalidOperationException>(sink.Reported[0]);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task DebouncedSearchAppliesFiltersAutomatically()
    {
        List<StudentDto> roster =
        [
            Dto(1, "M1", "أحمد", "m", "S1", "الأولى"),
            Dto(2, "M2", "بدر", "f", "S2", "الثانية"),
        ];
        var time = new FakeTimeProvider();
        StudentsListViewModel vm = Create(roster, out _, out _, out _, out _, out _, timeProvider: time);
        await vm.LoadAsync();
        Assert.Equal(2, vm.Total);

        vm.SearchText = "أحمد";
        Assert.Equal(2, vm.Total); // debounce pending: not applied synchronously.

        time.Advance(TimeSpan.FromMilliseconds(StudentsListViewModel.SearchDebounceMs));
        await vm.SearchDebouncePending;

        Assert.Equal(1, vm.Total);
        Assert.Equal("أحمد", vm.Rows.Single().Student.FullName);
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
    public async Task PdfCapturesFilteredRosterAndLoadedYearAsSnapshot()
    {
        var roster = Enumerable.Range(1, 30).Select(i => Dto(i, $"M{i}", $"طالب {i}", "m", "S1", "الأولى")).ToList();
        roster.Add(Dto(31, "other", "آخر", "f", "S2", "الثانية"));
        var output = new FakeDocumentOutput();
        var vm = Create(roster, out _, out _, out _, out _, out _, documentOutput: output);
        await vm.LoadAsync();
        vm.SearchText = "طالب";
        vm.SelectedLevel = "الأولى";
        vm.SelectedClass = "S1";
        vm.SelectedGender = "m";
        await vm.SearchNowAsync();
        vm.SortCommand.Execute("full_name");
        vm.NextPageCommand.Execute(null);
        vm.ShowSeal = true;
        Assert.True(vm.PdfPreviewCommand.CanExecute(null));
        await vm.PreviewPdfAsync();
        var request = Assert.IsType<PdfPreviewRequest>(output.Request);
        vm.SchoolYear = "2026/2027";
        var document = Assert.IsType<StudentListPdfDocument>(request.Document);
        Assert.Equal(30, document.Rows.Length);
        Assert.Equal("2025/2026", request.Metadata.SchoolYear);
        Assert.True(request.Metadata.ShowSeal);
        Assert.Contains("القسم: S1", request.Metadata.Context);
        Assert.Contains("المستوى: الأولى", request.Metadata.Context);
        Assert.Contains("الجنس: m", request.Metadata.Context);
        Assert.Contains("البحث: طالب", request.Metadata.Context);
        Assert.Contains("full_name", request.Metadata.Context);
        var captured = document.Rows.ToArray();
        roster.Clear();
        await vm.ClearFiltersAsync();
        vm.Dispose();
        Assert.Equal(captured, document.Rows.ToArray());
    }

    [Fact]
    public async Task PdfIsDisabledForEmptyRoster()
    {
        var vm = Create([], out _, out _, out _, out _, out _, documentOutput: new FakeDocumentOutput());
        await vm.LoadAsync();
        Assert.False(vm.PdfPreviewCommand.CanExecute(null));
    }

    [Fact]
    public async Task PrintAndPdfFlushPendingSearchConsistently()
    {
        List<StudentDto> roster =
        [
            Dto(1, "M1", "أحمد", "m", "S1", "الأولى"),
            Dto(2, "M2", "بدر", "f", "S2", "الثانية"),
        ];
        FakeTimeProvider time = new(new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero));
        FakeDocumentOutput output = new();
        StudentsListViewModel vm = Create(
            roster, out _, out _, out FakePrinter? printer, out _, out _,
            timeProvider: time,
            documentOutput: output);
        await vm.LoadAsync();

        vm.SearchText = "أحمد";
        await vm.PrintAsync();

        Assert.NotNull(printer!.LastRequest);
        Assert.Single(printer.LastRequest.Rows);
        Assert.Equal("M1", printer.LastRequest.Rows[0].Code);

        vm.SearchText = "بدر";
        await vm.PreviewPdfAsync();

        PdfPreviewRequest request = Assert.IsType<PdfPreviewRequest>(output.Request);
        StudentListPdfDocument document = Assert.IsType<StudentListPdfDocument>(request.Document);
        Assert.Single(document.Rows);
        Assert.Equal("M2", document.Rows[0].Code);
    }

    [Fact]
    public async Task PrintAndPdfFreezeSelectionYearSealAndTimestampBeforeAwaitingIdentityStore()
    {
        List<StudentDto> roster = Enumerable.Range(1, 28)
            .Select(i => Dto(i, $"M{i:00}", $"تلميذ {i}", "m", "S1", "الأولى"))
            .ToList();
        roster.Add(Dto(29, "M29", "آخر", "f", "S2", "الثانية"));

        FakeTimeProvider time = new(new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero));
        DateTimeOffset expectedCapturedAt = time.GetLocalNow();
        TaskCompletionSource<SchoolIdentity> pendingIdentity = new();
        FakeIdentityStore identityStore = new(_ => pendingIdentity.Task);
        FakeDocumentOutput output = new();
        StudentsListViewModel vm = Create(
            roster, out _, out _, out FakePrinter? printer, out _, out _,
            timeProvider: time,
            documentOutput: output,
            identityStore: identityStore);
        await vm.LoadAsync();

        vm.SelectedClass = "S1";
        await vm.SearchNowAsync();
        vm.NextPageCommand.Execute(null);
        Assert.Equal(2, vm.Page);
        vm.ShowSeal = true;

        Task printTask = vm.PrintAsync();
        Assert.Equal(1, identityStore.CallCount);

        // Mutate filters, seal, loaded year/reload, and clock while awaiting identity store.
        vm.ShowSeal = false;
        vm.SearchText = "لا-يوجد";
        vm.SelectedClass = string.Empty;
        vm.SchoolYear = "2026/2027";
        time.Advance(TimeSpan.FromHours(5));

        pendingIdentity.SetResult(SchoolIdentity.Defaults with
        {
            SchoolName = "مدرسة النجاح",
            SchoolYear = "2026/2027",
        });
        await printTask;

        StudentListPrintRequest printRequest = Assert.IsType<StudentListPrintRequest>(printer!.LastRequest);
        Assert.Equal(28, printRequest.Rows.Count);
        Assert.Equal("2025/2026", printRequest.SchoolYear);
        Assert.Equal("S1", printRequest.ClassLabel);
        Assert.True(printRequest.ShowSeal);
        Assert.Equal(expectedCapturedAt.DateTime, printRequest.PrintedAt);
        Assert.NotNull(printRequest.Branding);
        Assert.Equal("مدرسة النجاح", printRequest.Branding.SchoolName);
        Assert.Equal("2025/2026", printRequest.Branding.DocumentSchoolYear);
        Assert.True(printRequest.Branding.ShowSeal);

        // Now verify the same frozen snapshot guarantee for PDF preview.
        FakeTimeProvider pdfTime = new(new DateTimeOffset(2026, 3, 2, 11, 0, 0, TimeSpan.Zero));
        DateTimeOffset expectedPdfCapturedAt = pdfTime.GetLocalNow();
        TaskCompletionSource<SchoolIdentity> pdfIdentityTcs = new();
        FakeIdentityStore pdfIdentityStore = new(_ => pdfIdentityTcs.Task);
        FakeDocumentOutput pdfOutput = new();
        StudentsListViewModel pdfVm = Create(
            roster, out _, out _, out _, out _, out _,
            timeProvider: pdfTime,
            documentOutput: pdfOutput,
            identityStore: pdfIdentityStore);
        await pdfVm.LoadAsync();

        pdfVm.SelectedClass = "S1";
        await pdfVm.SearchNowAsync();
        pdfVm.NextPageCommand.Execute(null);
        pdfVm.ShowSeal = true;

        Task pdfTask = pdfVm.PreviewPdfAsync();
        Assert.Equal(1, pdfIdentityStore.CallCount);

        pdfVm.ShowSeal = false;
        pdfVm.SearchText = "لا-يوجد";
        pdfVm.SelectedClass = string.Empty;
        pdfVm.SchoolYear = "2026/2027";
        pdfTime.Advance(TimeSpan.FromHours(6));

        pdfIdentityTcs.SetResult(SchoolIdentity.Defaults with
        {
            SchoolName = "مدرسة النجاح",
            SchoolYear = "2026/2027",
        });
        await pdfTask;

        PdfPreviewRequest pdfRequest = Assert.IsType<PdfPreviewRequest>(pdfOutput.Request);
        StudentListPdfDocument pdfDocument = Assert.IsType<StudentListPdfDocument>(pdfRequest.Document);
        Assert.Equal(28, pdfDocument.Rows.Length);
        Assert.Equal("2025/2026", pdfRequest.Metadata.SchoolYear);
        Assert.Contains("القسم: S1", pdfRequest.Metadata.Context, StringComparison.Ordinal);
        Assert.True(pdfRequest.Metadata.ShowSeal);
        Assert.Equal(expectedPdfCapturedAt, pdfRequest.Metadata.CapturedAt);
        Assert.NotNull(pdfRequest.Metadata.Branding);
        Assert.Equal("مدرسة النجاح", pdfRequest.Metadata.Branding.SchoolName);
        Assert.Equal("2025/2026", pdfRequest.Metadata.Branding.DocumentSchoolYear);
        Assert.True(pdfRequest.Metadata.Branding.ShowSeal);
    }

    [Fact]
    public async Task PrintAllowsMoreThanPdfLimitWhilePdfRejectsBeforeIdentityStore()
    {
        List<StudentDto> roster = Enumerable.Range(1, DocumentOutputService.MaxInputItems + 1)
            .Select(i => Dto(i, $"M{i:0000}", $"تلميذ {i}", "m", "S1", "الأولى"))
            .ToList();
        FakeIdentityStore identityStore = new(_ => Task.FromResult(SchoolIdentity.Defaults));
        FakeDocumentOutput output = new();
        StudentsListViewModel vm = Create(
            roster, out _, out _, out FakePrinter? printer, out _, out _,
            documentOutput: output,
            identityStore: identityStore);
        await vm.LoadAsync();

        await vm.PrintAsync();
        Assert.NotNull(printer!.LastRequest);
        Assert.Equal(DocumentOutputService.MaxInputItems + 1, printer.LastRequest.Rows.Count);
        Assert.Equal(1, identityStore.CallCount);

        await Assert.ThrowsAsync<DocumentOutputLimitException>(() => vm.PreviewPdfAsync());
        Assert.Equal(1, identityStore.CallCount);
        Assert.Null(output.Request);
    }

    [Fact]
    public async Task EmptySelectionAfterPendingSearchFlushesSkipsIdentityStore()
    {
        List<StudentDto> roster =
        [
            Dto(1, "M1", "أحمد", "m", "S1", "الأولى"),
            Dto(2, "M2", "بدر", "f", "S2", "الثانية"),
        ];
        FakeTimeProvider time = new(new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero));
        FakeIdentityStore identityStore = new(_ => Task.FromResult(SchoolIdentity.Defaults));
        FakeDocumentOutput output = new();
        StudentsListViewModel vm = Create(
            roster, out _, out _, out FakePrinter? printer, out _, out FakePrompts? prompts,
            timeProvider: time,
            documentOutput: output,
            identityStore: identityStore);
        await vm.LoadAsync();

        vm.SearchText = "غير-موجود";
        await vm.PrintAsync();

        Assert.Null(printer!.LastRequest);
        Assert.Equal(0, identityStore.CallCount);
        Assert.Contains(prompts!.Toasts, t => t.Contains("لا توجد بيانات للطباعة", StringComparison.Ordinal));

        vm.SearchText = "غير-موجود-أيضا";
        await vm.PreviewPdfAsync();

        Assert.Null(output.Request);
        Assert.Equal(0, identityStore.CallCount);
        Assert.Contains(prompts.Toasts, t => t.Contains("لا توجد بيانات للمعاينة", StringComparison.Ordinal));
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

    private sealed class FakeActor : IActorProvider
    {
        public FakeActor(ActorContext? actor = null) =>
            Current = actor ?? new(7, "C", new HashSet<string> { "admin" });

        public ActorContext Current { get; }
    }

    private sealed class FakePrompts : IUserPrompts
    {
        public List<string> Toasts { get; } = [];

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) =>
            Task.FromResult(true);

        public void Toast(string message, bool isError = false) => Toasts.Add(message);
    }

    private sealed class FakeListQueries : IStudentListQueryService
    {
        private readonly List<StudentDto> _roster;
        private readonly bool _throw;
        private readonly IReadOnlyDictionary<string, string>? _derivedLevels;

        public FakeListQueries(
            List<StudentDto> roster, bool listThrows = false,
            IReadOnlyDictionary<string, string>? derivedLevels = null)
        {
            _roster = roster;
            _throw = listThrows;
            _derivedLevels = derivedLevels;
        }

        public Task<PagedResult<StudentDto>> QueryAsync(StudentListFilter filter, string schoolYear, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public string? LastSchoolYear { get; private set; }

        public Task<IReadOnlyList<StudentDto>> ListAllAsync(StudentListFilter filter, string schoolYear, CancellationToken ct = default)
        {
            if (_throw)
            {
                throw new InvalidOperationException("store down");
            }

            LastSchoolYear = schoolYear;
            return Task.FromResult<IReadOnlyList<StudentDto>>(_roster);
        }

        public Task<StudentListFilterOptions> GetFilterOptionsAsync(string schoolYear, CancellationToken ct = default)
        {
            Dictionary<string, string> map = StudentListFiltering.SectionLevelMap(_roster);
            return Task.FromResult(new StudentListFilterOptions(
                StudentListFiltering.DistinctLevels(_roster, map, _derivedLevels),
                StudentListFiltering.DistinctClasses(_roster, string.Empty, map, _derivedLevels),
                map,
                _derivedLevels));
        }
    }

    private sealed class FakeCardQuery : IStudentCardQuery
    {
        private readonly bool _throwOnBuild;

        public FakeCardQuery(bool throwOnBuild = false) => _throwOnBuild = throwOnBuild;

        public Task<StudentCardDto> BuildAsync(StudentDto student, string schoolYear, CancellationToken ct = default) =>
            _throwOnBuild
                ? throw new InvalidOperationException("card boom")
                : Task.FromResult(new StudentCardDto(
                    student, 3.5, 1, true,
                    new StudentCardGradeKpis(14.25, false, 2, 4, 16, 10),
                    [], true, null));
    }

    private sealed class FakeFilterStore : IStudentListFilterStore
    {
        public FakeFilterStore(StudentListFilterState initial) => LastSaved = initial;

        public StudentListFilterState LastSaved { get; private set; }

        public StudentListFilterState Load() => LastSaved;

        public void Save(StudentListFilterState state) => LastSaved = state;
    }

    private sealed class FakePrinter : IStudentListPrintService
    {
        private readonly bool _throwOnPrint;

        public FakePrinter(bool throwOnPrint = false) => _throwOnPrint = throwOnPrint;

        public StudentListPrintRequest? LastRequest { get; private set; }

        public Task PrintAsync(StudentListPrintRequest request, CancellationToken ct = default)
        {
            if (_throwOnPrint)
            {
                throw new InvalidOperationException("print boom");
            }

            LastRequest = request;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeNavigation : INavigationService
    {
        private readonly bool _throwOnNavigate;

        public FakeNavigation(bool throwOnNavigate = false) => _throwOnNavigate = throwOnNavigate;

        public List<string> Pages { get; } = [];
        public object? LastParameter { get; private set; }

        public bool CanLeaveResult { get; set; } = true;

        public string? CurrentPageId => Pages.Count == 0 ? null : Pages[^1];

        public object? CurrentViewModel => null;

        public IReadOnlyCollection<string> RegisteredPageIds { get; } = [];

        public event EventHandler<string>? Navigated;

        public void RegisterFactory(string pageId, Func<object> viewModelFactory) =>
            throw new NotImplementedException();

        public Task<bool> CanLeaveAsync(CancellationToken ct = default) => Task.FromResult(CanLeaveResult);

        public Task<bool> NavigateAsync(string pageId, CancellationToken ct = default)
        {
            if (_throwOnNavigate)
            {
                throw new InvalidOperationException("nav boom");
            }

            Pages.Add(pageId);
            Navigated?.Invoke(this, pageId);
            return Task.FromResult(true);
        }

        public Task<bool> NavigateAsync(string pageId, object? parameter, CancellationToken ct = default)
        {
            LastParameter = parameter;
            return NavigateAsync(pageId, ct);
        }
    }

    private sealed class FakeYearProvider : ISchoolYearProvider
    {
        private readonly string? _active;

        public FakeYearProvider(string? active) => _active = active;

        public event Action<string>? ActiveYearChanged;

        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<string?> GetActiveAsync(CancellationToken ct = default) =>
            Task.FromResult(_active);

        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default)
        {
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

    private sealed class FakeStudentRepository : IStudentRepository
    {
        public bool ThrowOnDelete { get; set; }

        public Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) =>
            ThrowOnDelete ? throw new InvalidOperationException("delete boom") : Task.FromResult(1);

        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<Student?> GetByCodeAsync(string code, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<Student?>(null);
        public Task<IReadOnlyList<Student>> SearchAsync(string schoolYear, string cycleCode, string name, string className, string code, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<long> InsertAsync(Student student, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<BulkUpsertResult> UpsertBulkAsync(IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> UpdateFieldsAsync(long id, string cycleCode, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> SoftDeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<StudentsByStatusResult> GetByStatusAsync(string schoolYear, string cycleCode, string status, string section, string searchTerm, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> UpdateStatusBulkAsync(IReadOnlyList<(long StudentId, string Status)> items, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(string schoolYear, CancellationToken ct = default) =>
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
}
