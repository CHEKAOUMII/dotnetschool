using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Documents;
using Microsoft.Extensions.Time.Testing;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.StudentProfile;
using Pencil2.App.StudentProfile.Views;
using Pencil2.App.Students;
using Pencil2.App.Students.Views;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Profile;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Students;
using Pencil2.UI.Controls;
using Xunit;

namespace Pencil2.App.Tests.Students;

[Collection(WpfUiCollectionDefinition.Name)]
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
        out FakeNavigation navigation,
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
        Func<StudentProfileViewModel>? createProfile = null,
        TimeProvider? timeProvider = null,
        IDocumentOutputService? documentOutput = null,
        ISchoolIdentityStore? identityStore = null,
        INavigationService? navigationOverride = null,
        IStudentAgeRiskQueryService? ageRisk = null,
        IAgeRiskExcelExporter? ageRiskExcel = null,
        PilotSessionState? pilotSession = null)
    {
        queries = new FakeListQueries(roster, listThrows, derivedLevels);
        store = new FakeFilterStore(saved ?? new StudentListFilterState());
        printer = new FakePrinter(printThrows);
        navigation = new FakeNavigation();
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
            createProfile: createProfile ?? (() => throw new InvalidOperationException("Unexpected profile request.")),
            filterStore: store,
            printer: printer,
            navigation: navigationOverride ?? navigation,
            yearProvider: yearProvider,
            timeProvider: timeProvider,
            documentOutput: documentOutput,
            identityStore: identityStore,
            ageRisk: ageRisk,
            ageRiskExcel: ageRiskExcel,
            pilotSession: pilotSession)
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
    public async Task ViewButtonOpensFullProfileInsideRoster()
    {
        await WpfTestApp.Run(async () =>
        {
            const string dataYear = "2024/2025";
            StudentDto student = Dto(1, "M1", "أحمد", "m", "S1", "الأولى") with { SchoolYear = dataYear };
            StudentDto other = Dto(2, "M2", "بدر", "m", "S1", "الأولى") with { SchoolYear = dataYear };
            TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<int> readThread = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using StudentsListViewModel vm = Create([student, other], out _, out _, out _, out FakeNavigation navigation, out _,
                saved: new StudentListFilterState("", "", "S1", ""), schoolYear: dataYear,
                createProfile: () => CreateProfile(new RosterProfileQuery(student, ready.Task, readThread)));
            await vm.LoadAsync();
            vm.Selected = vm.Rows.Single(row => row.Student == other);
            StudentsListView view = new() { DataContext = vm };
            view.Measure(new Size(1500, 850));
            view.Arrange(new Rect(0, 0, 1500, 850));
            view.UpdateLayout();
            await view.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            PageScaffold roster = Assert.Single(VisualDescendants<PageScaffold>(view));
            Button button = Assert.Single(VisualDescendants<Button>(view),
                button => AutomationProperties.GetName(button) == $"عرض ملف التلميذ {student.FullName}"
                    && button.CommandParameter is StudentListRow row && row.Student == student);

            Task loading = Assert.IsAssignableFrom<IAsyncRelayCommand>(button.Command).ExecuteAsync(button.CommandParameter);
            await view.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.DataBind);
            view.UpdateLayout();
            StudentProfileView profileView = Assert.Single(VisualDescendants<StudentProfileView>(view));
            StudentProfileViewModel profile = Assert.IsType<StudentProfileViewModel>(profileView.DataContext);
            Assert.Equal(Visibility.Collapsed, roster.Visibility);
            Assert.True(profile.IsBusy);
            Assert.False(profile.ShowPicker);
            Assert.Contains(VisualDescendants<StateView>(profileView),
                state => state.State == StateViewState.Busy && state.BusyText.Contains(student.FullName, StringComparison.Ordinal));
            Assert.NotEqual(Environment.CurrentManagedThreadId, await readThread.Task.WaitAsync(TimeSpan.FromSeconds(5)));

            ready.SetResult();
            await loading;
            Assert.Equal(student, profile.Profile?.Student);

            Button back = Assert.Single(VisualDescendants<Button>(profileView),
                button => AutomationProperties.GetName(button) == "العودة");
            Assert.True(back.IsEnabled);
            profile.Guidance.LitArabic = 12;
            Assert.True(vm.IsDirty);
            navigation.CanLeaveResult = false;
            await Assert.IsAssignableFrom<IAsyncRelayCommand>(back.Command).ExecuteAsync(null);
            Assert.Same(profile, vm.OpenedProfile);

            navigation.CanLeaveResult = true;
            await Assert.IsAssignableFrom<IAsyncRelayCommand>(back.Command).ExecuteAsync(null);
            Assert.Equal(Visibility.Visible, roster.Visibility);
            Assert.Equal("S1", vm.SelectedClass);
            Assert.Equal(other, vm.Selected?.Student);
            Assert.False(vm.IsDirty);
            Assert.Empty(navigation.Pages);
        });
    }

    private static IEnumerable<T> VisualDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                yield return match;
            }
            foreach (T descendant in VisualDescendants<T>(child))
            {
                yield return descendant;
            }
        }
    }

    [Fact]
    public async Task OpenImportCenterNavigatesToSettingsImports()
    {
        using StudentsListViewModel vm = Create([], out _, out _, out _, out FakeNavigation navigation, out _);
        await vm.OpenImportCenterAsync();
        Assert.Equal(["settings-imports"], navigation.Pages);
        Assert.True(vm.ShowImport);
        Assert.False(vm.ShowRosterPreviewFallback);
        Assert.False(vm.OpenRosterPreviewCommand.CanExecute(null));
    }

    [Fact]
    public async Task PilotRosterPreviewOnlyShowsFallbackAndStrictImportDoesNotNavigate()
    {
        using PilotSessionState session = await OpenPilotSessionAsync(Bootstrap(importsSupported: false));
        using StudentsListViewModel vm = Create(
            [], out _, out _, out _, out FakeNavigation navigation, out _, pilotSession: session);

        Assert.False(vm.ShowImport);
        Assert.True(vm.ShowRosterPreviewFallback);
        Assert.False(vm.OpenImportCommand.CanExecute(null));
        Assert.True(vm.OpenRosterPreviewCommand.CanExecute(null));

        await vm.OpenImportCenterAsync();
        Assert.Empty(navigation.Pages);

        await vm.OpenRosterPreviewAsync();
        Assert.Equal(["students-roster-preview"], navigation.Pages);
    }

    [Fact]
    public async Task PilotImportCenterAvailableShowsStrictImportAndHidesRosterPreviewFallback()
    {
        using PilotSessionState session = await OpenPilotSessionAsync(Bootstrap(importsSupported: true));
        using StudentsListViewModel vm = Create(
            [], out _, out _, out _, out FakeNavigation navigation, out _, pilotSession: session);

        Assert.True(vm.ShowImport);
        Assert.False(vm.ShowRosterPreviewFallback);
        Assert.True(vm.OpenImportCommand.CanExecute(null));
        Assert.False(vm.OpenRosterPreviewCommand.CanExecute(null));

        await vm.OpenImportCenterAsync();
        Assert.Equal(["settings-imports"], navigation.Pages);
    }

    [Fact]
    public void ImportRequiresSupportedPageAllowedPageAndWriteCapability()
    {
        var granted = Bootstrap(importsSupported: true);
        Assert.True(PilotImportAccess.AllowsImport(granted));
        Assert.False(PilotImportAccess.AllowsImport(null));
        Assert.False(PilotImportAccess.AllowsImport(granted with { AllowedPages = [] }));
        Assert.False(PilotImportAccess.AllowsImport(granted with { SupportedPages = [] }));
        Assert.False(PilotImportAccess.AllowsImport(granted with { GrantedCapabilities = [] }));
    }

    [Fact]
    public Task ImportHeaderRefreshesCommandsUntilPageDisposal() =>
        WpfTestApp.Run(async () =>
        {
            using PilotSessionState session = await OpenPilotSessionAsync(Bootstrap(importsSupported: true));
            using StudentsListViewModel vm = Create(
                [], out _, out _, out _, out _, out _, pilotSession: session);
            int changes = 0;
            vm.OpenImportCommand.CanExecuteChanged += (_, _) => changes++;
            var client = Assert.IsType<StubPilotClient>(session.RequireClient());
            client.Bootstrap = Bootstrap(importsSupported: false);
            await session.RefreshBootstrapAsync();
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            Assert.True(changes > 0);
            Assert.False(vm.ShowImport);
            Assert.True(vm.ShowRosterPreviewFallback);
            Assert.True(vm.OpenRosterPreviewCommand.CanExecute(null));

            vm.Dispose();
            changes = 0;
            client.Bootstrap = Bootstrap(importsSupported: true);
            await session.RefreshBootstrapAsync();
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            Assert.Equal(0, changes);
        });

    private static SettingsBootstrapResponse Bootstrap(bool importsSupported) => new(
        "C", Roles.Directeur, 1, null, null, null, null,
        AllowedPages: ["settings-imports"],
        GrantedCapabilities: [Capability.ImportWrite.Name])
    {
        SupportedPages = importsSupported ? ["settings-imports"] : [],
    };

    private static async Task<PilotSessionState> OpenPilotSessionAsync(SettingsBootstrapResponse bootstrap)
    {
        var stub = new StubPilotClient { Bootstrap = bootstrap };
        var session = new PilotSessionState(
            new ServerPilotOptions(Enabled: true, BaseUrl: "https://pilot.example.test/"),
            new SessionContext(),
            _ => stub);
        await session.LoginAsync(new Uri("https://pilot.example.test/"), "principal", "secret");
        await session.RefreshBootstrapAsync();
        return session;
    }

    [Fact]
    public async Task OpenImportCenterDeniedForViewerAndRespectsDirtyStateWithRealRouter()
    {
        var viewerMessages = new RouterMessages();
        var viewerNavigation = new NavigationService(
            viewerMessages,
            new ResxLocalizer(),
            new PageRegistry(),
            FakeModuleAvailability.AllAvailable(),
            TestActorProvider.ForRole(Roles.Specialiste));
        int viewerFactoryCalls = 0;
        using StudentsListViewModel viewer = Create(
            [],
            out _,
            out _,
            out _,
            out _,
            out _,
            navigationOverride: viewerNavigation);
        viewerNavigation.RegisterFactory("students-list", () => viewer);
        viewerNavigation.RegisterFactory("settings-imports", () =>
        {
            viewerFactoryCalls++;
            return new object();
        });
        Assert.True(await viewerNavigation.NavigateAsync("students-list"));
        viewer.MarkDirty();

        await viewer.OpenImportCenterAsync();

        Assert.Equal("students-list", viewerNavigation.CurrentPageId);
        Assert.Equal(0, viewerFactoryCalls);
        Assert.Equal(0, viewerMessages.ConfirmCalls);
        Assert.Contains(
            viewerMessages.Toasts,
            toast => toast.Message == new ResxLocalizer().GetString("Nav.AccessDenied")
                && toast.Severity == MessageSeverity.Warning);

        var principalMessages = new RouterMessages { ConfirmAnswer = false };
        var principalNavigation = new NavigationService(
            principalMessages,
            new ResxLocalizer(),
            new PageRegistry(),
            FakeModuleAvailability.AllAvailable(),
            TestActorProvider.ForRole(Roles.Directeur));
        int principalFactoryCalls = 0;
        using StudentsListViewModel principal = Create(
            [],
            out _,
            out _,
            out _,
            out _,
            out _,
            navigationOverride: principalNavigation);
        principalNavigation.RegisterFactory("students-list", () => principal);
        principalNavigation.RegisterFactory("settings-imports", () =>
        {
            principalFactoryCalls++;
            return new object();
        });
        Assert.True(await principalNavigation.NavigateAsync("students-list"));
        principal.MarkDirty();

        await principal.OpenImportCenterAsync();

        Assert.Equal("students-list", principalNavigation.CurrentPageId);
        Assert.Equal(1, principalMessages.ConfirmCalls);
        Assert.Equal(0, principalFactoryCalls);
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
    public async Task LoadAndRefreshUseOneCombinedLoadAndLocalInteractionsDoNotReload()
    {
        // Candidate 07: each load/refresh is one scoped application load; page,
        // search, and sort changes then run on the already-loaded in-memory data.
        List<StudentDto> roster = Enumerable.Range(1, 30)
            .Select(i => Dto(i, $"M{i}", $"طالب {i}", "m", "S1", "الأولى"))
            .ToList();
        StudentsListViewModel vm = Create(roster, out FakeListQueries? queries, out _, out _, out _, out _);

        await vm.LoadAsync();

        Assert.Equal(1, queries!.LoadListCalls);
        Assert.Equal(0, queries.ListAllCalls);
        Assert.Equal(0, queries.FilterOptionsCalls);
        Assert.Equal("2025/2026", queries.LastSchoolYear);
        Assert.Equal(30, vm.Total);

        await vm.LoadAsync(); // explicit refresh: exactly one more combined load
        Assert.Equal(2, queries.LoadListCalls);
        Assert.Equal(0, queries.ListAllCalls);
        Assert.Equal(0, queries.FilterOptionsCalls);

        vm.NextPageCommand.Execute(null); // page turn: local paging, no reload
        Assert.Equal(2, vm.Page);
        Assert.Equal(2, queries.LoadListCalls);

        vm.SearchText = "طالب 1";
        await vm.SearchNowAsync(); // text search: local filtering, no reload
        Assert.Equal(11, vm.Total);
        Assert.Equal(2, queries.LoadListCalls);

        vm.SortCommand.Execute("full_name"); // sort: local, no reload
        Assert.Equal("full_name", vm.SortColumn);
        Assert.Equal(2, queries.LoadListCalls);
    }

    [Fact]
    public async Task YearChangeWhilePreviousLoadInFlightSuppressesTheStaleResult()
    {
        List<StudentDto> rosterA = [Dto(1, "A1", "أول", "m", "S1", "الأولى")];
        List<StudentDto> rosterB =
        [
            Dto(2, "B1", "ثاني", "m", "S1", "الأولى"),
            Dto(3, "B2", "ثالث", "f", "S2", "الثانية"),
        ];
        List<StudentDto> rosterC = Enumerable.Range(1, 5)
            .Select(i => Dto(10 + i, $"C{i}", $"ج{i}", "m", "S1", "الأولى"))
            .ToList();
        FakeYearProvider years = new("2025/2026");
        StudentsListViewModel vm = Create(
            rosterA, out FakeListQueries? queries, out _, out _, out _, out _,
            yearProvider: years, schoolYear: string.Empty);
        queries!.RostersByYear["2026/2027"] = rosterB;
        queries.RostersByYear["2027/2028"] = rosterC;

        await vm.LoadAsync();
        Assert.Equal("2025/2026", vm.SchoolYear);
        Assert.Equal(1, vm.Total);
        int callsAfterFirstLoad = queries.LoadListCalls;

        // The 2026/2027 load stays in flight (ignores cancellation) until the gate opens.
        TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        // Started signal: Task.Run(delegate, token) never invokes the delegate when the
        // token is already cancelled, so the newer load below could cancel this one
        // before it begins and the test would pass without ever exercising the stale
        // suppression after the gate. Awaiting `started` proves the controlled load is
        // genuinely in flight (parked on the gate) before the newer load cancels it.
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        queries.LoadHandler = async (year, _) =>
        {
            if (year == "2026/2027")
            {
                started.TrySetResult();
                await gate.Task.ConfigureAwait(false);
            }

            return queries.BuildLoadFor(year);
        };

        years.ActiveYear = "2026/2027";
        Task staleLoad = vm.LoadAsync(); // destination change while this load is in flight
        await started.Task; // the controlled load has actually started before we supersede it
        years.ActiveYear = "2027/2028";
        await vm.LoadAsync(); // newer load wins

        Assert.Equal("2027/2028", vm.SchoolYear);
        Assert.Equal(5, vm.Total);
        Assert.Equal("2027/2028", queries.LastSchoolYear);

        gate.SetResult();
        await staleLoad; // the stale 2026/2027 result must not overwrite the newer view

        Assert.Equal("2027/2028", vm.SchoolYear);
        Assert.Equal(5, vm.Total);
        Assert.Equal(5, vm.Rows.Count);
        Assert.Equal(callsAfterFirstLoad + 2, queries.LoadListCalls);
    }

    [Fact]
    public async Task PrintFromLaterPageSendsFullFilteredSetWithCapturedDocumentSchoolYear()
    {
        List<StudentDto> roster = Enumerable.Range(1, 60)
            .Select(i => Dto(i, $"M{i:00}", $"تلميذ {i}", "m", "S1", "الأولى"))
            .Concat(Enumerable.Range(61, 7)
                .Select(i => Dto(i, $"X{i}", $"آخر {i}", "f", "S2", "الثانية")))
            .ToList();
        StudentsListViewModel vm = Create(roster, out _, out _, out FakePrinter? printer, out _, out _);
        await vm.LoadAsync();

        vm.SelectedClass = "S1";
        await vm.SearchNowAsync();
        Assert.Equal(60, vm.Total);
        Assert.Equal(3, vm.TotalPages);

        vm.LastPageCommand.Execute(null); // print from a later page
        Assert.Equal(3, vm.Page);

        await vm.PrintAsync();

        Assert.NotNull(printer!.LastRequest);
        // The document carries the full filtered set, not just the visible page.
        Assert.Equal(60, printer.LastRequest.Rows.Count);
        Assert.All(printer.LastRequest.Rows, row => Assert.Equal("S1", row.Section));
        Assert.Equal("S1", printer.LastRequest.ClassLabel);
        // Captured document school year: the year the roster was loaded for.
        Assert.Equal("2025/2026", printer.LastRequest.SchoolYear);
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
    public async Task ProfileLoadFailureReturnsToRosterAndReportsError()
    {
        StudentDto student = Dto(1, "M1", "أحمد");
        var failure = new InvalidOperationException("profile load failed");
        RecordingErrorSink sink = new();
        using StudentsListViewModel vm = Create([student], out _, out _, out _, out _, out _, errors: sink,
            createProfile: () => CreateProfile(new RosterProfileQuery(student, Task.FromException(failure))));
        await vm.LoadAsync();

        await Assert.IsAssignableFrom<IAsyncRelayCommand>(vm.OpenProfileCommand).ExecuteAsync(vm.Rows.Single());

        Assert.Null(vm.OpenedProfile);
        Assert.Same(failure, Assert.Single(sink.Reported));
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

    [Fact]
    public async Task NavigationRequestClearsSavedFiltersAndKeepsFilteredExportParity()
    {
        List<StudentDto> roster =
        [
            Dto(1, "M1", "أحمد", "m", "S1", "1AC", "2009-01-01"),
            Dto(2, "M2", "بدر", "f", "S1", "1AC", "2012-01-01"),
        ];
        StudentAgeEvaluation critical = new(
            "1AC", 15, true, 12, 3, CompulsorySchoolingStatus.WithinCompulsoryAge,
            true, 0, 0, Pencil2.Domain.Profile.RiskLevel.Critical,
            Pencil2.Domain.Profile.RiskLevel.Normal,
            Pencil2.Domain.Profile.RiskLevel.Critical, "فارق +3");
        StudentAgeEvaluation normal = new(
            "1AC", 12, true, 12, 0, CompulsorySchoolingStatus.WithinCompulsoryAge,
            true, 0, 0, Pencil2.Domain.Profile.RiskLevel.Normal,
            Pencil2.Domain.Profile.RiskLevel.Normal,
            Pencil2.Domain.Profile.RiskLevel.Normal, "مطابق");
        var ageService = new FakeAgeRiskService(roster, critical, normal);
        var exporter = new FakeAgeRiskExporter();
        var documents = new FakeDocumentOutput();
        StudentListFilterState saved = new("قديم", "الأولى", "S9", "f");
        using StudentsListViewModel vm = Create(
            roster, out _, out FakeFilterStore? store, out _, out _, out _,
            saved,
            actor: new ActorContext(7, "secondary_collegial", new HashSet<string> { "directeur" }),
            ageRisk: ageService,
            ageRiskExcel: exporter,
            documentOutput: documents);
        vm.SetNavigationParameter(new StudentsListNavigationRequest(
            "2025/2026", "secondary_collegial", "1AC", "risk_or_critical"));
        vm.SaveAgeRiskExcelPathPicker = _ => @"C:\temp\age-risk.xlsx";
        IAsyncRelayCommand pdfCommand = vm.AgeRiskPdfPreviewCommand;
        var pdfAvailability = new List<bool>();
        pdfCommand.CanExecuteChanged += (_, _) => pdfAvailability.Add(pdfCommand.CanExecute(null));
        Assert.False(pdfCommand.CanExecute(null));

        await vm.LoadAsync();
        Assert.Contains(true, pdfAvailability);
        await vm.LoadAsync();
        await ((IAsyncRelayCommand)vm.ExportAgeRiskExcelCommand).ExecuteAsync(null);
        await pdfCommand.ExecuteAsync(null);

        Assert.Single(vm.Rows);
        Assert.Equal("M1", vm.Rows[0].Student.Code);
        Assert.Empty(vm.SearchText);
        Assert.Empty(vm.SelectedClass);
        Assert.Empty(vm.SelectedGender);
        Assert.Equal(saved, store!.LastSaved);
        Assert.NotNull(exporter.LastRequest);
        Assert.Single(exporter.LastRequest!.Rows);
        Assert.Equal("M1", exporter.LastRequest.Rows[0].Student.Code);
        Assert.NotNull(documents.Request);
        AgeRiskListPdfDocument pdf = Assert.IsType<AgeRiskListPdfDocument>(documents.Request.Document);
        Assert.Equal("M1", Assert.Single(pdf.Rows).Code);
        Assert.Contains("1AC", pdf.Metadata.Context, StringComparison.Ordinal);
        Assert.Contains("إجمالي التكرار", pdf.Metadata.Context, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("1ACSM", "1AC")]
    [InlineData("1ac", "1ac")]
    public Task CanonicalNavigationLevelIsVisibleAndClearsWithoutDroppingOtherFilters(
        string storedLevel, string displayedLevel) =>
        WpfTestApp.Run(async () =>
        {
            List<StudentDto> roster =
            [
                Dto(1, "M1", "طالب أول", "m", "S1", "الأولى إعدادي"),
                Dto(2, "M2", "طالب ثاني", "m", "S2", storedLevel),
                Dto(3, "M3", "طالب ثالث", "m", "S3", "2AC"),
            ];
            StudentAgeEvaluation Critical(string level) => new(
                level, 15, true, 12, 3, CompulsorySchoolingStatus.WithinCompulsoryAge,
                true, 0, 0, Pencil2.Domain.Profile.RiskLevel.Critical,
                Pencil2.Domain.Profile.RiskLevel.Normal,
                Pencil2.Domain.Profile.RiskLevel.Critical, "فارق +3");
            var ageService = new FakeAgeRiskService(
                roster, Critical("1AC"), Critical("1AC"), Critical("2AC"));
            var exporter = new FakeAgeRiskExporter();
            var documents = new FakeDocumentOutput();
            StudentListFilterState saved = new("محفوظ", "2AC", "S3", "m");
            using StudentsListViewModel vm = Create(
                roster, out _, out FakeFilterStore? store, out _, out _, out _,
                saved,
                actor: new ActorContext(7, "secondary_collegial", new HashSet<string> { "directeur" }),
                ageRisk: ageService,
                ageRiskExcel: exporter,
                documentOutput: documents);
            vm.SetNavigationParameter(new StudentsListNavigationRequest(
                "2025/2026", "secondary_collegial", "1AC", "risk_or_critical"));
            vm.SaveAgeRiskExcelPathPicker = _ => @"C:\temp\age-risk.xlsx";
            StudentsListView view = new() { DataContext = vm };
            view.Measure(new Size(1500, 850));
            view.Arrange(new Rect(0, 0, 1500, 850));
            view.UpdateLayout();
            await view.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            ComboBox levelPicker = Assert.Single(VisualDescendants<ComboBox>(view),
                combo => AutomationProperties.GetName(combo) == "المستوى");

            await vm.LoadAsync();
            await view.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
            Assert.Contains(displayedLevel, levelPicker.Items.Cast<string>());
            Assert.Equal(displayedLevel, levelPicker.SelectedItem);
            await vm.LoadAsync();
            await view.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);

            Assert.Equal(displayedLevel, vm.SelectedLevel);
            Assert.Equal(displayedLevel, levelPicker.SelectedItem);
            Assert.Contains(displayedLevel, vm.Levels);
            Assert.Equal(2, vm.Total);
            Assert.Equal(["M1", "M2"], vm.Rows.Select(row => row.Student.Code).ToArray());
            Assert.Equal(saved, store!.LastSaved);
            await ((IAsyncRelayCommand)vm.ExportAgeRiskExcelCommand).ExecuteAsync(null);
            Assert.Equal(2, exporter.LastRequest!.Rows.Count);
            Assert.Equal("1AC", exporter.LastRequest.AppliedFilters["المستوى"]);
            await vm.AgeRiskPdfPreviewCommand.ExecuteAsync(null);
            Assert.Contains("المستوى: 1AC",
                Assert.IsType<AgeRiskListPdfDocument>(documents.Request!.Document).Metadata.Context,
                StringComparison.Ordinal);

            vm.SearchText = "طالب";
            vm.SelectedGender = "m";
            levelPicker.SetCurrentValue(ComboBox.SelectedItemProperty, string.Empty);
            await vm.SearchNowAsync();
            await ((IAsyncRelayCommand)vm.ExportAgeRiskExcelCommand).ExecuteAsync(null);

            Assert.Empty(vm.SelectedLevel);
            Assert.Equal("risk_or_critical", vm.SelectedAgeRisk);
            Assert.Equal("طالب", vm.SearchText);
            Assert.Equal("m", vm.SelectedGender);
            Assert.Equal(3, vm.Total);
            Assert.Equal(3, exporter.LastRequest!.Rows.Count);
            Assert.DoesNotContain("المستوى", exporter.LastRequest.AppliedFilters);
            Assert.Equal(
                new StudentListFilterState("طالب", string.Empty, string.Empty, "m", "risk_or_critical"),
                store.LastSaved);

            levelPicker.SetCurrentValue(ComboBox.SelectedItemProperty, displayedLevel);
            await vm.SearchNowAsync();
            Assert.Equal(["M1", "M2"], vm.Rows.Select(row => row.Student.Code).ToArray());
            Assert.Equal("1AC", store.LastSaved.CanonicalLevel);

            vm.SelectedClass = "S1";
            levelPicker.SetCurrentValue(ComboBox.SelectedItemProperty, string.Empty);
            await vm.SearchNowAsync();
            Assert.Equal("S1", vm.SelectedClass);
            Assert.Equal("M1", Assert.Single(vm.Rows).Student.Code);
        });

    [Fact]
    public void RosterRepetitionTextDistinguishesUnavailableHistoryFromKnownZero()
    {
        StudentDto student = Dto(1, "M1", "أحمد");
        StudentAgeEvaluation unavailable = new(
            null, null, false, null, null, CompulsorySchoolingStatus.Unknown,
            false, 0, 0, null, null, null, "سجل التكرار غير متاح");
        StudentAgeEvaluation knownZero = unavailable with
        {
            HistoryAvailable = true,
            ReasonText = string.Empty,
        };

        StudentListRow unavailableRow = new(1, student, "", unavailable);
        StudentListRow knownRow = new(1, student, "", knownZero);

        Assert.Contains(
            $"تكرار {AgeRiskReportText.RepetitionUnavailable}",
            unavailableRow.AgeRiskText,
            StringComparison.Ordinal);
        Assert.DoesNotContain("تكرار 0", unavailableRow.AgeRiskText, StringComparison.Ordinal);
        Assert.Contains("تكرار 0", knownRow.AgeRiskText, StringComparison.Ordinal);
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
        // The year setter starts a background read of the shared fake roster.
        // Wait for it before clearing the source collection below.
        var reload = Assert.IsAssignableFrom<CommunityToolkit.Mvvm.Input.IAsyncRelayCommand>(vm.LoadCommand);
        await (reload.ExecutionTask ?? Task.CompletedTask);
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
            Current = actor ?? new(7, "C", new HashSet<string> { "directeur" });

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

        /// <summary>Per-school-year rosters for destination-change tests; falls back to the default roster.</summary>
        public Dictionary<string, List<StudentDto>> RostersByYear { get; } = new(StringComparer.Ordinal);

        /// <summary>Optional override for the combined load (stale-load tests).</summary>
        public Func<string, CancellationToken, Task<StudentListLoad>>? LoadHandler { get; set; }

        public int LoadListCalls { get; private set; }
        public int ListAllCalls { get; private set; }
        public int FilterOptionsCalls { get; private set; }

        public string? LastSchoolYear { get; private set; }

        public List<StudentDto> RowsFor(string schoolYear) =>
            RostersByYear.TryGetValue(schoolYear, out List<StudentDto>? rows) ? rows : _roster;

        public StudentListLoad BuildLoadFor(string schoolYear)
        {
            List<StudentDto> rows = RowsFor(schoolYear);
            Dictionary<string, string> map = StudentListFiltering.SectionLevelMap(rows);
            return new StudentListLoad(rows, new StudentListFilterOptions(
                StudentListFiltering.DistinctLevels(rows, map, _derivedLevels),
                StudentListFiltering.DistinctClasses(rows, string.Empty, map, _derivedLevels),
                map,
                _derivedLevels));
        }

        public Task<PagedResult<StudentDto>> QueryAsync(StudentListFilter filter, string schoolYear, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public async Task<StudentListLoad> LoadListAsync(string schoolYear, CancellationToken ct = default)
        {
            LoadListCalls++;
            LastSchoolYear = schoolYear;
            if (LoadHandler is not null)
            {
                return await LoadHandler(schoolYear, ct).ConfigureAwait(false);
            }

            if (_throw)
            {
                throw new InvalidOperationException("store down");
            }

            return BuildLoadFor(schoolYear);
        }

        public Task<IReadOnlyList<StudentDto>> ListAllAsync(StudentListFilter filter, string schoolYear, CancellationToken ct = default)
        {
            ListAllCalls++;
            if (_throw)
            {
                throw new InvalidOperationException("store down");
            }

            LastSchoolYear = schoolYear;
            return Task.FromResult<IReadOnlyList<StudentDto>>(RowsFor(schoolYear));
        }

        public Task<StudentListFilterOptions> GetFilterOptionsAsync(string schoolYear, CancellationToken ct = default)
        {
            FilterOptionsCalls++;
            return Task.FromResult(BuildLoadFor(schoolYear).Options);
        }
    }

    private static StudentProfileViewModel CreateProfile(IStudentProfileQuery query)
    {
        var actor = TestActorProvider.Admin();
        return new StudentProfileViewModel(new ProfileTabService(new EmptyProfileRepository(), actor), actor,
            new RecordingErrorSink(), query, schoolYears: new FakeYearProvider("2026/2027"),
            students: new StudentQueryService(new FakeStudentRepository(), actor));
    }

    private sealed class RosterProfileQuery(
        StudentDto student, Task ready, TaskCompletionSource<int>? readThread = null) : IStudentProfileQuery
    {
        public async Task<StudentProfileDto> BuildAsync(string studentCode, string schoolYear, CancellationToken ct)
        {
            readThread?.SetResult(Environment.CurrentManagedThreadId);
            await ready.WaitAsync(ct);
            StudentDto? matching = (studentCode, schoolYear) == (student.Code, student.SchoolYear) ? student : null;
            return new StudentProfileDto(matching, true, null, [], new Dictionary<string, double>(),
                false, false, false, 0, 0, [], true, [], true);
        }
    }

    private sealed class EmptyProfileRepository : IProfileRepository
    {
        public Task<IReadOnlyList<ProfileTabRow>> ListTabsAsync(string studentCode, string schoolYear,
            string cycleCode, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ProfileTabRow>>([]);

        public Task<SaveTabOutcome> SaveTabAsync(string studentCode, string schoolYear, string cycleCode,
            string tabKey, string sanitizedDataJson, string? updatedBy, DateTime? expectedUpdatedAt, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task SaveRiskSnapshotAsync(string studentCode, string schoolYear, string cycleCode, long? riskScore,
            string? riskLevel, string? updatedBy, CancellationToken ct = default) => throw new NotSupportedException();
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
        public List<string> Pages { get; } = [];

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
            Pages.Add(pageId);
            Navigated?.Invoke(this, pageId);
            return Task.FromResult(true);
        }

        public Task<bool> NavigateAsync(string pageId, object? parameter, CancellationToken ct = default) =>
            NavigateAsync(pageId, ct);
    }

    private sealed class StubPilotClient : IPencil2PilotClient
    {
        public SettingsBootstrapResponse Bootstrap { get; set; } = null!;

        public string? SessionToken { get; set; }

        public string? ActiveCycleCode { get; set; }

        public string? SelectedSchoolYear { get; set; }

        public string AppVersion { get; set; } = "0.1.0";

        public long LastObservedConfigVersion => 1;

        public event Action<long>? ConfigVersionChanged
        {
            add { }
            remove { }
        }

        public Task<HealthStatusResponse> GetHealthAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<LoginResponse> LoginAsync(LoginRequest request, CancellationToken ct = default)
        {
            SessionToken = "token-1";
            return Task.FromResult(new LoginResponse(
                SessionToken,
                DateTimeOffset.UtcNow.AddHours(1),
                new SessionInfoDto(1, request.UserName, null, Roles.Directeur, false, ["C"], "2025/2026", 1)));
        }

        public Task LogoutAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<SessionInfoDto> GetMeAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<StudentListResponse> ListStudentsAsync(StudentListRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<StudentSearchResponse> SearchStudentsAsync(StudentSearchRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<DailyAbsencesScreenResponse> GetDailyAbsencesScreenAsync(
            string schoolYear, string section, DateOnly absenceDate, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<SaveDailyAbsencesResponse> SaveDailyAbsencesAsync(
            SaveDailyAbsencesRequest request, string? operationId = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<HistoricalAbsenceSnapshotDto> GetHistoricalAbsenceSnapshotAsync(
            long studentId, string schoolYear, DateOnly absenceDate, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<HistoricalAbsenceCorrectResponse> CorrectHistoricalAbsenceAsync(
            HistoricalAbsenceCorrectRequest request, string? operationId = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<AbsenceAnalyticsResponse> GetAbsenceAnalyticsAsync(string schoolYear, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<CorrectionPrepareResponse> PrepareCorrectionAsync(
            CorrectionPrepareRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<CalendarYearsOverviewResponse> GetCalendarYearsAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<SettingsBootstrapResponse> GetSettingsBootstrapAsync(CancellationToken ct = default) =>
            Task.FromResult(Bootstrap);
    }

        private sealed class FakeAgeRiskService(
            IReadOnlyList<StudentDto> roster,
            params StudentAgeEvaluation[] evaluations) : IStudentAgeRiskQueryService
        {
            private AgeRiskCohortSnapshot Snapshot()
            {
                var byCode = roster.Zip(evaluations)
                    .ToDictionary(pair => pair.First.Code, pair => pair.Second, StringComparer.Ordinal);
                AgeRiskStudent[] students = roster.Zip(evaluations)
                    .Select(pair =>
                        new AgeRiskStudent(new Student
                        {
                            Code = pair.First.Code,
                            FullName = pair.First.FullName,
                            Gender = pair.First.Gender,
                            BirthDate = DateOnly.TryParse(pair.First.BirthDate, out DateOnly birth)
                                ? birth
                                : null,
                            Section = pair.First.Section,
                            Level = pair.First.Level,
                            SchoolYear = pair.First.SchoolYear,
                            CycleCode = pair.First.CycleCode,
                            Status = StudentStatus.Active,
                        }, pair.Second))
                    .ToArray();
                return new(
                    "2025/2026",
                    "secondary_collegial",
                    LevelAgePolicy.Default,
                    [],
                    byCode,
                    students.Where(row =>
                        row.Evaluation.FinalRiskLevel
                            is Pencil2.Domain.Profile.RiskLevel.Risk
                            or Pencil2.Domain.Profile.RiskLevel.Critical)
                        .ToArray(),
                    [],
                    new Dictionary<string, IReadOnlyList<AgeRiskBucket>>(),
                    students);
            }

            public Task<AgeRiskCohortSnapshot> BuildAsync(
                string schoolYear, CancellationToken ct = default) =>
                Task.FromResult(Snapshot());

            public Task<AgeRiskCohortSnapshot> BuildAsync(
                string schoolYear, string cycleCode, CancellationToken ct = default) =>
                Task.FromResult(Snapshot());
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

    private sealed class FakeYearProvider : ISchoolYearProvider
    {
        public FakeYearProvider(string? active) => ActiveYear = active;

        public string? ActiveYear { get; set; }

        public event Action<string>? ActiveYearChanged;

        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<string?> GetActiveAsync(CancellationToken ct = default) =>
            Task.FromResult(ActiveYear);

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
