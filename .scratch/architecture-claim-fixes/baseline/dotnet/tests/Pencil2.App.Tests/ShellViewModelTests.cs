using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Documents;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Shell;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.UI.Theming;
using System.Windows.Threading;
using Xunit;

namespace Pencil2.App.Tests;

public sealed class ShellViewModelTests
{
    private static ShellViewModel NewShell(
        PageRegistry registry,
        INavigationService navigation,
        IMessageService messages,
        ILocalizer localizer,
        ICycleProvider? cycles = null,
        ISchoolYearProvider? years = null,
        string role = "admin",
        TimeProvider? timeProvider = null,
        IDocumentPreviewPresentation? documentPreview = null) =>
        new(registry, navigation, messages, new ThemeManager(), localizer,
            new CommandErrorSink(messages, localizer), FakeModuleAvailability.AllAvailable(),
            cycles, years, role, timeProvider, documentPreview: documentPreview);

    private sealed class PreviewPresentation : IDocumentPreviewPresentation
    {
        public object? ActivePreview => null;
        public bool IsPreviewVisible { get; set; }
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        public void BeginClose()
        {
            IsPreviewVisible = false;
            PropertyChanged?.Invoke(this, new(nameof(IsPreviewVisible)));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DestinationSwitchClosesPreviewOnlyAfterDirtyPageAllowsLeaving(bool allowLeaving)
    {
        ResxLocalizer localizer = new();
        TrackingNavigationService navigation = new() { CanLeaveResult = allowLeaving };
        PreviewPresentation preview = new() { IsPreviewVisible = true };
        using var shell = NewShell(new PageRegistry(), navigation, new WpfMessageService(localizer), localizer,
            new TrackingCycleProvider(), new TrackingSchoolYearProvider(), documentPreview: preview);
        await shell.LoadCyclesAsync();
        await shell.LoadSchoolYearsAsync();

        bool switched = await shell.SwitchDestinationAsync("2026/2027", null);

        Assert.Equal(allowLeaving, switched);
        Assert.Equal(!allowLeaving, preview.IsPreviewVisible);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SidebarNavigationClosesPreviewOnlyAfterDirtyPageAllowsLeaving(bool allowLeaving)
    {
        ResxLocalizer localizer = new();
        TrackingNavigationService navigation = new() { CanLeaveResult = allowLeaving };
        PreviewPresentation preview = new() { IsPreviewVisible = true };
        using var shell = NewShell(new PageRegistry(), navigation, new WpfMessageService(localizer), localizer,
            documentPreview: preview);

        await shell.NavigateCommand.ExecuteAsync("students-list");

        Assert.Equal(!allowLeaving, preview.IsPreviewVisible);
        Assert.Equal(allowLeaving ? "students-list" : null, shell.CurrentPageId);
    }

    private sealed class TrackingSchoolYearProvider : ISchoolYearProvider
    {
        public string? ActiveYear { get; set; } = "2025/2026";
        public IReadOnlyList<string> Years { get; set; } = ["2026/2027", "2025/2026", "2024/2025"];
        public int SetActiveCalls { get; private set; }
        public event Action<string>? ActiveYearChanged;

        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult(ActiveYear);

        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) => Task.FromResult(Years);

        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default)
        {
            ActiveYear = schoolYear;
            SetActiveCalls++;
            ActiveYearChanged?.Invoke(schoolYear);
            return Task.CompletedTask;
        }
    }

    private sealed class TrackingCycleProvider : ICycleProvider
    {
        public string? ActiveCycle { get; set; } = "secondary_collegial";
        public int SetActiveCalls { get; private set; }

        public Task<IReadOnlyList<(string CycleCode, string LabelAr, bool IsActive, string Capability)>> ListAsync(CancellationToken ct = default)
        {
            IReadOnlyList<(string, string, bool, string)> list =
            [
                ("secondary_collegial", "الثانوي الإعدادي", true, "supported"),
                ("secondary_qualifiant", "الثانوي التأهيلي", true, "supported"),
            ];
            return Task.FromResult(list);
        }

        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult(ActiveCycle);

        public Task SetActiveAsync(string cycleCode, CancellationToken ct = default)
        {
            ActiveCycle = cycleCode;
            SetActiveCalls++;
            return Task.CompletedTask;
        }
    }

    private sealed class TrackingNavigationService : INavigationService
    {
        private readonly Func<string, Task<bool>>? _navigate;

        public TrackingNavigationService(Func<string, Task<bool>>? navigate = null) =>
            _navigate = navigate;

        public List<string> NavigatedPages { get; } = [];
        public object? LastParameter { get; private set; }
        public string? CurrentPageId { get; private set; }
        public object? CurrentViewModel { get; private set; }
        public IReadOnlyCollection<string> RegisteredPageIds { get; } = [];
        public bool CanLeaveResult { get; set; } = true;
        public int CanLeaveCalls { get; private set; }
        public event EventHandler<string>? Navigated;

        public void RegisterFactory(string pageId, Func<object> viewModelFactory) { }
        public void SetCurrentViewModel(object viewModel) => CurrentViewModel = viewModel;

        public Task<bool> CanLeaveAsync(CancellationToken ct = default)
        {
            CanLeaveCalls++;
            return Task.FromResult(CanLeaveResult);
        }

        public async Task<bool> NavigateAsync(string pageId, CancellationToken ct = default)
        {
            bool result = _navigate is null || await _navigate(pageId);
            if (!result)
            {
                return false;
            }

            CurrentPageId = pageId;
            CurrentViewModel = new object();
            NavigatedPages.Add(pageId);
            Navigated?.Invoke(this, pageId);
            return true;
        }

        public Task<bool> NavigateAsync(string pageId, object? parameter, CancellationToken ct = default)
        {
            LastParameter = parameter;
            return NavigateAsync(pageId, ct);
        }
    }

    private sealed class ParameterPage(object parameter) : INavigationTarget
    {
        public object? NavigationParameter { get; private set; } = parameter;
        public void SetNavigationParameter(object? value) => NavigationParameter = value;
    }

    [Fact]
    public async Task SwitchingCyclePreservesStudentNavigationParameter()
    {
        ResxLocalizer localizer = new();
        TrackingNavigationService navigation = new();
        TrackingCycleProvider cycles = new();
        TrackingSchoolYearProvider years = new();
        ShellViewModel vm = NewShell(new PageRegistry(), navigation, new WpfMessageService(localizer), localizer, cycles, years);
        await vm.LoadCyclesAsync();
        await vm.LoadSchoolYearsAsync();
        await vm.NavigateCommand.ExecuteAsync("students-list");
        var request = new Pencil2.App.StudentProfile.StudentProfileRequest("M42");
        navigation.SetCurrentViewModel(new ParameterPage(request));
        await vm.SwitchCycleAsync("secondary_qualifiant");
        Assert.Same(request, navigation.LastParameter);
    }

    [Fact]
    public async Task LoadingOptionsDoesNotTriggerSwitchOrNavigation()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        PageRegistry registry = new();
        TrackingNavigationService navigation = new();
        TrackingCycleProvider cycleProvider = new();
        TrackingSchoolYearProvider yearProvider = new();

        ShellViewModel vm = NewShell(
            registry, navigation, messages, localizer, cycleProvider, yearProvider);

        await vm.LoadCyclesAsync();
        await vm.LoadSchoolYearsAsync();

        Assert.Equal(0, cycleProvider.SetActiveCalls);
        Assert.Equal(0, yearProvider.SetActiveCalls);
        Assert.Empty(navigation.NavigatedPages);

        Assert.Equal("2025/2026", vm.SelectedSchoolYear);
        Assert.NotNull(vm.SelectedCycle);
        Assert.Equal("secondary_collegial", vm.SelectedCycle!.CycleCode);
        Assert.Equal("السلك", vm.SwitcherLabel);
        Assert.Equal("السنة الدراسية", vm.SchoolYearLabel);
    }

    [Fact]
    public async Task SwitchingYearUpdatesActiveAndRenavigatesCurrentPage()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        PageRegistry registry = new();
        TrackingNavigationService navigation = new();
        TrackingCycleProvider cycleProvider = new();
        TrackingSchoolYearProvider yearProvider = new();

        ShellViewModel vm = NewShell(
            registry, navigation, messages, localizer, cycleProvider, yearProvider);

        await vm.LoadCyclesAsync();
        await vm.LoadSchoolYearsAsync();

        // Simulate navigating to students-list
        await vm.NavigateCommand.ExecuteAsync("students-list");
        Assert.Single(navigation.NavigatedPages);
        Assert.Equal("students-list", vm.CurrentPageId);

        // Switch school year
        await vm.SwitchSchoolYearAsync("2026/2027");

        Assert.Equal(1, yearProvider.SetActiveCalls);
        Assert.Equal("2026/2027", vm.SelectedSchoolYear);
        // Navigation called again to re-navigate current page
        Assert.Equal(2, navigation.NavigatedPages.Count);
        Assert.Equal("students-list", navigation.NavigatedPages[1]);
    }

    [Fact]
    public async Task SwitchingCycleUpdatesActiveAndRenavigatesCurrentPage()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        PageRegistry registry = new();
        TrackingNavigationService navigation = new();
        TrackingCycleProvider cycleProvider = new();
        TrackingSchoolYearProvider yearProvider = new();

        ShellViewModel vm = NewShell(
            registry, navigation, messages, localizer, cycleProvider, yearProvider);

        await vm.LoadCyclesAsync();
        await vm.LoadSchoolYearsAsync();

        await vm.NavigateCommand.ExecuteAsync("students-list");
        Assert.Single(navigation.NavigatedPages);

        // Switch cycle
        await vm.SwitchCycleAsync("secondary_qualifiant");

        Assert.Equal(1, cycleProvider.SetActiveCalls);
        Assert.Equal("secondary_qualifiant", vm.SelectedCycle!.CycleCode);
        Assert.Equal(2, navigation.NavigatedPages.Count);
        Assert.Equal("students-list", navigation.NavigatedPages[1]);
    }

    [Fact]
    public async Task SwitchDestinationChangesYearAndCycleWithOnePromptAndOneRefresh()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        PageRegistry registry = new();
        TrackingNavigationService navigation = new();
        TrackingCycleProvider cycleProvider = new();
        TrackingSchoolYearProvider yearProvider = new();

        ShellViewModel vm = NewShell(
            registry, navigation, messages, localizer, cycleProvider, yearProvider);

        await vm.LoadCyclesAsync();
        await vm.LoadSchoolYearsAsync();
        await vm.NavigateCommand.ExecuteAsync("students-list");
        Assert.Single(navigation.NavigatedPages);
        int promptsBeforeSwitch = navigation.CanLeaveCalls;

        bool switched = await vm.SwitchDestinationAsync("2026/2027", "secondary_qualifiant");

        Assert.True(switched);
        Assert.Equal(promptsBeforeSwitch + 1, navigation.CanLeaveCalls);
        Assert.Equal(1, yearProvider.SetActiveCalls);
        Assert.Equal(1, cycleProvider.SetActiveCalls);
        Assert.Equal("2026/2027", yearProvider.ActiveYear);
        Assert.Equal("secondary_qualifiant", cycleProvider.ActiveCycle);
        Assert.Equal(2, navigation.NavigatedPages.Count);
        Assert.Equal("students-list", navigation.NavigatedPages[1]);
        Assert.Equal("2026/2027", vm.SelectedSchoolYear);
        Assert.Equal("secondary_qualifiant", vm.SelectedCycle!.CycleCode);
    }

    [Fact]
    public async Task CancelledDestinationSwitchChangesNothing()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        PageRegistry registry = new();
        TrackingNavigationService navigation = new();
        TrackingCycleProvider cycleProvider = new();
        TrackingSchoolYearProvider yearProvider = new();

        ShellViewModel vm = NewShell(
            registry, navigation, messages, localizer, cycleProvider, yearProvider);

        await vm.LoadCyclesAsync();
        await vm.LoadSchoolYearsAsync();
        await vm.NavigateCommand.ExecuteAsync("students-list");
        Assert.Single(navigation.NavigatedPages);
        int promptsBeforeSwitch = navigation.CanLeaveCalls;
        navigation.CanLeaveResult = false;

        bool switched = await vm.SwitchDestinationAsync("2026/2027", "secondary_qualifiant");

        Assert.False(switched);
        Assert.Equal(promptsBeforeSwitch + 1, navigation.CanLeaveCalls);
        Assert.Equal(0, yearProvider.SetActiveCalls);
        Assert.Equal(0, cycleProvider.SetActiveCalls);
        Assert.Equal("2025/2026", yearProvider.ActiveYear);
        Assert.Equal("secondary_collegial", cycleProvider.ActiveCycle);
        Assert.Single(navigation.NavigatedPages);
        Assert.Equal("2025/2026", vm.SelectedSchoolYear);
        Assert.Equal("secondary_collegial", vm.SelectedCycle!.CycleCode);
    }

    [Fact]
    public async Task DestinationSwitchBridgeIsFalseUntilAttached()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        PageRegistry registry = new();
        TrackingNavigationService navigation = new();
        TrackingCycleProvider cycleProvider = new();
        TrackingSchoolYearProvider yearProvider = new();
        ShellViewModel vm = NewShell(
            registry, navigation, messages, localizer, cycleProvider, yearProvider);
        await vm.LoadCyclesAsync();
        await vm.LoadSchoolYearsAsync();
        var bridge = new DestinationSwitchBridge();

        Assert.False(await bridge.SwitchAsync("2026/2027", "secondary_qualifiant"));

        bridge.Attach(vm);
        Assert.True(await bridge.SwitchAsync("2026/2027", "secondary_qualifiant"));
        Assert.Equal("2026/2027", yearProvider.ActiveYear);
        Assert.Equal("secondary_qualifiant", cycleProvider.ActiveCycle);
    }

    [Fact]
    public async Task SwitchingToSameValueDoesNotTriggerRenavigation()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        PageRegistry registry = new();
        TrackingNavigationService navigation = new();
        TrackingCycleProvider cycleProvider = new();
        TrackingSchoolYearProvider yearProvider = new();

        ShellViewModel vm = NewShell(
            registry, navigation, messages, localizer, cycleProvider, yearProvider);

        await vm.LoadCyclesAsync();
        await vm.LoadSchoolYearsAsync();

        await vm.NavigateCommand.ExecuteAsync("students-list");
        Assert.Single(navigation.NavigatedPages);

        // Switch to the year that is already active
        await vm.SwitchSchoolYearAsync("2025/2026");
        Assert.Equal(0, yearProvider.SetActiveCalls);
        Assert.Single(navigation.NavigatedPages);

        // Switch to the cycle that is already active
        await vm.SwitchCycleAsync("secondary_collegial");
        Assert.Equal(0, cycleProvider.SetActiveCalls);
        Assert.Single(navigation.NavigatedPages);
    }

    private sealed class ConfirmMessages : IMessageService
    {
        public bool ConfirmAnswer { get; set; } = true;
        public int ConfirmCalls { get; private set; }

        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default)
        {
            ConfirmCalls++;
            return Task.FromResult(new ConfirmResult(ConfirmAnswer, null, false));
        }

        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info)
        {
        }

        public ILoadingHandle Loading(string message) => throw new NotSupportedException();

        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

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

    private sealed class DirtyPage : IDirtyAware
    {
        public bool IsDirty => true;
        public string DirtyMessageKey => "Nav.UnsavedMessage";
    }

    private sealed class TrackingSchoolIdentityStore : ISchoolIdentityStore
    {
        public SchoolIdentity Current { get; set; } = SchoolIdentity.Defaults;
        public int SaveCalls { get; private set; }

        public Task<SchoolIdentity> GetAsync(CancellationToken ct = default) => Task.FromResult(Current);

        public Task SaveAsync(SchoolIdentity identity, CancellationToken ct = default)
        {
            Current = identity;
            SaveCalls++;
            return Task.CompletedTask;
        }
    }

    private sealed class ActivationCounter
    {
        public int Value;
    }

    private sealed class DirtyShell(
        ShellViewModel vm,
        AppSession session,
        TrackingSchoolIdentityStore store,
        ActivationCounter activation)
    {
        public ShellViewModel ViewModel { get; } = vm;
        public AppSession Session { get; } = session;
        public TrackingSchoolIdentityStore Store { get; } = store;
        public int ActivationCalls => Volatile.Read(ref activation.Value);
    }

    private sealed class SettableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private static async Task<DirtyShell> NewDirtyShellAsync(ConfirmMessages messages, ResxLocalizer localizer)
    {
        NavigationService navigation = new(messages, localizer);
        navigation.RegisterFactory("dirty", () => new DirtyPage());

        SessionContext sessionContext = new();
        sessionContext.SignIn(new SessionUser(1, "admin", "admin@school.test", "admin"));
        TrackingSchoolIdentityStore store = new()
        {
            Current = SchoolIdentity.Defaults with { SchoolYear = "2025/2026" },
        };
        SettableTimeProvider clock = new(new DateTimeOffset(2025, 10, 15, 12, 0, 0, TimeSpan.Zero));
        AppSession session = new(
            sessionContext,
            _ => Task.FromResult<IReadOnlyList<string>>([]),

            studentRepoFactory: null,
            clock: clock);
        await session.InitializeAfterLoginAsync();
        ActivationCounter activation = new();
        session.AddActivationHandler((_, _) =>
        {
            Interlocked.Increment(ref activation.Value);
            return Task.CompletedTask;
        });

        ShellViewModel vm = NewShell(
            new PageRegistry(), navigation, messages, localizer, session, session, timeProvider: clock);
        await vm.LoadCyclesAsync();
        await vm.LoadSchoolYearsAsync();
        await navigation.NavigateAsync("dirty");
        return new DirtyShell(vm, session, store, activation);
    }

    [Fact]
    public async Task CancelledCycleSwitchLeavesSessionAndPersistedYearUntouched()
    {
        ResxLocalizer localizer = new();
        ConfirmMessages messages = new() { ConfirmAnswer = false };
        DirtyShell shell = await NewDirtyShellAsync(messages, localizer);
        using ShellViewModel vm = shell.ViewModel;

        vm.SelectedCycle = vm.CycleOptions.Single(option => option.CycleCode == "secondary_qualifiant");
        await vm.SwitchCycleAsync("secondary_qualifiant");

        Assert.Equal("secondary_collegial", shell.Session.ActiveCycle);
        Assert.Equal("2025/2026", shell.Session.ActiveSchoolYear);
        Assert.Equal("2025/2026", shell.Store.Current.SchoolYear);
        Assert.Equal(0, shell.Store.SaveCalls);
        Assert.Equal(0, shell.ActivationCalls);
        Assert.Equal("secondary_collegial", vm.SelectedCycle!.CycleCode);
        Assert.Equal(1, messages.ConfirmCalls);
    }

    [Fact]
    public async Task CancelledSchoolYearSwitchLeavesSessionAndPersistedYearUntouched()
    {
        ResxLocalizer localizer = new();
        ConfirmMessages messages = new() { ConfirmAnswer = false };
        DirtyShell shell = await NewDirtyShellAsync(messages, localizer);
        using ShellViewModel vm = shell.ViewModel;

        vm.SelectedSchoolYear = "2026/2027";
        await vm.SwitchSchoolYearAsync("2026/2027");

        Assert.Equal("secondary_collegial", shell.Session.ActiveCycle);
        Assert.Equal("2025/2026", shell.Session.ActiveSchoolYear);
        Assert.Equal("2025/2026", shell.Store.Current.SchoolYear);
        Assert.Equal(0, shell.Store.SaveCalls);
        Assert.Equal(0, shell.ActivationCalls);
        Assert.Equal("2025/2026", vm.SelectedSchoolYear);
        Assert.Equal(1, messages.ConfirmCalls);
    }

    [Fact]
    public async Task ConfirmedSchoolYearSwitchKeepsOnePromptAndUpdatesSession()
    {
        ResxLocalizer localizer = new();
        ConfirmMessages messages = new() { ConfirmAnswer = true };
        DirtyShell shell = await NewDirtyShellAsync(messages, localizer);
        using ShellViewModel vm = shell.ViewModel;

        await vm.SwitchSchoolYearAsync("2026/2027");

        Assert.Equal("2026/2027", shell.Session.ActiveSchoolYear);
        Assert.Equal("2025/2026", shell.Store.Current.SchoolYear);
        Assert.Equal(0, shell.Store.SaveCalls);
        Assert.Equal(1, shell.ActivationCalls);
        Assert.Equal("2026/2027", vm.SelectedSchoolYear);
        Assert.Equal(1, messages.ConfirmCalls);
        Assert.Equal("dirty", vm.CurrentPageId);
    }

    [Fact]
    public async Task CancelledNavigationStaysOnTheCurrentPage()
    {
        ResxLocalizer localizer = new();
        TrackingNavigationService navigation = new();
        using ShellViewModel vm = NewShell(
            new PageRegistry(), navigation, new WpfMessageService(localizer), localizer);

        await vm.NavigateCommand.ExecuteAsync("students-list");
        Assert.Single(navigation.NavigatedPages);

        navigation.CanLeaveResult = false;
        await vm.NavigateCommand.ExecuteAsync("students-register");

        Assert.Single(navigation.NavigatedPages);
        Assert.Equal(2, navigation.CanLeaveCalls);
        Assert.Equal("students-list", vm.CurrentPageId);
    }

    [Fact]
    public async Task ExternalActiveYearChangeUpdatesSelectedSchoolYear()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        PageRegistry registry = new();
        TrackingNavigationService navigation = new();
        TrackingCycleProvider cycleProvider = new();
        TrackingSchoolYearProvider yearProvider = new();

        using ShellViewModel vm = NewShell(
            registry, navigation, messages, localizer, cycleProvider, yearProvider);

        await vm.LoadSchoolYearsAsync();
        Assert.Equal("2025/2026", vm.SelectedSchoolYear);

        // External update fires ActiveYearChanged; the handler runs the reload
        // command, so awaiting that command's task is deterministic (Task 22).
        await yearProvider.SetActiveAsync("2026/2027");
        await vm.RefreshSchoolYearsCommand.ExecutionTask!.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("2026/2027", vm.SelectedSchoolYear);
    }

    [Fact]
    public async Task NavigationFailureShowsAnErrorToast()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        TrackingNavigationService navigation = new(
            _ => throw new InvalidOperationException("nav boom"));
        using ShellViewModel vm = NewShell(
            new PageRegistry(), navigation, messages, localizer);

        List<(string Message, MessageSeverity Severity)> toasts = [];
        messages.ToastRaised += (_, toast) => toasts.Add(toast);

        await vm.NavigateCommand.ExecuteAsync("students-list");

        Assert.Contains(toasts, toast =>
            toast.Message.Contains(localizer.GetString("ErrorUnexpected"), StringComparison.Ordinal)
            && !toast.Message.Contains("nav boom", StringComparison.Ordinal)
            && toast.Severity == MessageSeverity.Error);
    }

    [Fact]
    public async Task NavigationRendersTheViewModelExposedByThePort()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        TrackingNavigationService navigation = new();
        using ShellViewModel vm = NewShell(
            new PageRegistry(), navigation, messages, localizer);

        await vm.NavigateCommand.ExecuteAsync("students-list");

        Assert.NotNull(navigation.CurrentViewModel);
        Assert.Same(navigation.CurrentViewModel, vm.CurrentContent);
        Assert.Equal("students-list", vm.CurrentPageId);
    }

    [Fact]
    public async Task NavigationReturnsAndRenderPriorityRunsBeforeSynchronousActivation()
    {
        await WpfTestApp.Run(async () =>
        {
            ResxLocalizer localizer = new();
            WpfMessageService messages = new(localizer);
            NavigationService navigation = new(messages, localizer);
            List<string> order = [];
            var page = new RecordingActivationPage(() => order.Add("activate"));
            navigation.RegisterFactory("first", () => page);
            using ShellViewModel vm = NewShell(new PageRegistry(), navigation, messages, localizer);

            Task navigationTask = vm.NavigateCommand.ExecuteAsync("first");
            Assert.True(navigationTask.IsCompletedSuccessfully);
            Assert.Same(page, vm.CurrentContent);
            Assert.Empty(order);

            _ = Dispatcher.CurrentDispatcher.BeginInvoke(
                DispatcherPriority.Render, new Action(() => order.Add("render")));
            await vm.ActivatePageCommand.ExecutionTask!.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(["render", "activate"], order);
        });
    }

    [Fact]
    public async Task SupersededQueuedActivationNeverStarts()
    {
        await WpfTestApp.Run(async () =>
        {
            ResxLocalizer localizer = new();
            WpfMessageService messages = new(localizer);
            NavigationService navigation = new(messages, localizer);
            List<string> activations = [];
            navigation.RegisterFactory("first", () => new RecordingActivationPage(() => activations.Add("first")));
            navigation.RegisterFactory("second", () => new RecordingActivationPage(() => activations.Add("second")));
            using ShellViewModel vm = NewShell(new PageRegistry(), navigation, messages, localizer);

            await vm.NavigateCommand.ExecuteAsync("first");
            Task firstActivation = vm.ActivatePageCommand.ExecutionTask!;
            await vm.NavigateCommand.ExecuteAsync("second");
            Task secondActivation = vm.ActivatePageCommand.ExecutionTask!;

            await Task.WhenAll(firstActivation, secondActivation).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(["second"], activations);
        });
    }

    private sealed class RecordingActivationPage(Action activate) : IPageActivation
    {
        public Task ActivateAsync(CancellationToken ct = default)
        {
            activate();
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task OneActivationFailureRaisesOneToast()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        NavigationService navigation = new(messages, localizer);
        navigation.RegisterFactory("first", () => new FailingActivationPage());
        using ShellViewModel vm = NewShell(new PageRegistry(), navigation, messages, localizer);
        List<(string Message, MessageSeverity Severity)> toasts = [];
        messages.ToastRaised += (_, toast) => toasts.Add(toast);
        await vm.NavigateCommand.ExecuteAsync("first");
        await WaitUntilIdleAsync(vm);
        Assert.Single(toasts);
    }

    private sealed class FailingActivationPage : IPageActivation
    {
        public Task ActivateAsync(CancellationToken ct = default) => Task.FromException(new InvalidOperationException("activation failure"));
    }

    [Fact]
    public async Task NavigatingAwayCancelsThePreviousActivationAndSuppressesItsLateFailure()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        NavigationService navigation = new(messages, localizer);
        GatedActivationPage first = new();
        navigation.RegisterFactory("first", () => first);
        navigation.RegisterFactory("second", () => new ImmediateActivationPage());
        using ShellViewModel vm = NewShell(new PageRegistry(), navigation, messages, localizer);

        List<(string Message, MessageSeverity Severity)> toasts = [];
        messages.ToastRaised += (_, toast) => toasts.Add(toast);

        await vm.NavigateCommand.ExecuteAsync("first");
        Assert.False(first.Token.IsCancellationRequested);
        Task idle = WaitUntilIdleAsync(vm);

        await vm.NavigateCommand.ExecuteAsync("second");
        Assert.True(first.Token.IsCancellationRequested);
        Assert.Equal("second", vm.CurrentPageId);

        // The superseded page ignores cancellation and fails late: the shell
        // must not toast a failure for a page it already left.
        first.Release();
        await Assert.ThrowsAsync<InvalidOperationException>(() => first.Completion);
        await idle;

        Assert.Empty(toasts);
        Assert.Empty(vm.Toasts);
    }

    private static async Task WaitUntilIdleAsync(ShellViewModel vm)
    {
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ShellViewModel.IsBusy) && !vm.IsBusy)
            {
                vm.PropertyChanged -= OnChanged;
                idle.TrySetResult();
            }
        }

        vm.PropertyChanged += OnChanged;
        if (!vm.IsBusy)
        {
            vm.PropertyChanged -= OnChanged;
            return;
        }

        await idle.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private sealed class GatedActivationPage : IPageActivation
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CancellationToken Token { get; private set; }

        public Task Completion { get; private set; } = Task.CompletedTask;

        public void Release() => _release.TrySetResult();

        public Task ActivateAsync(CancellationToken ct = default)
        {
            Token = ct;
            Completion = RunAsync();
            return Completion;
        }

        private async Task RunAsync()
        {
            await _release.Task.ConfigureAwait(true);
            throw new InvalidOperationException("late activation failure");
        }
    }

    private sealed class ImmediateActivationPage : IPageActivation
    {
        public Task ActivateAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    [Fact]
    public void TransientToastsAutoDismissWhileWarningsStay()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        ManualTimeProvider time = new();

        WpfTestApp.Run(() =>
        {
            using ShellViewModel vm = NewShell(
                new PageRegistry(), new TrackingNavigationService(), messages, localizer,
                timeProvider: time);

            messages.Toast("تم الحفظ", MessageSeverity.Success);
            messages.Toast("تحقق من البيانات", MessageSeverity.Warning);
            Assert.Equal(2, vm.Toasts.Count);
            Assert.Single(time.Timers);

            time.FireAll();

            Assert.Single(vm.Toasts);
            Assert.Equal(MessageSeverity.Warning, vm.Toasts[0].Severity);

            vm.DismissToastCommand.Execute(vm.Toasts[0]);
            Assert.Empty(vm.Toasts);
        });
    }

    [Fact]
    public void DuplicateIdenticalToastsEachHaveOwnTimerAndAutoDismiss()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        ManualTimeProvider time = new();

        WpfTestApp.Run(() =>
        {
            using ShellViewModel vm = NewShell(
                new PageRegistry(), new TrackingNavigationService(), messages, localizer,
                timeProvider: time);

            messages.Toast("تم الحفظ", MessageSeverity.Success);
            messages.Toast("تم الحفظ", MessageSeverity.Success);

            Assert.Equal(2, vm.Toasts.Count);
            Assert.Equal(2, time.Timers.Count);

            time.FireAll();

            Assert.Empty(vm.Toasts);
        });
    }

    [Fact]
    public void ThemeGlyphMatchesIconsThemeAndNotifiesOnToggle()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        using ShellViewModel vm = NewShell(
            new PageRegistry(), new TrackingNavigationService(), messages, localizer);

        Assert.Equal(Pencil2.UI.Icons.Theme, vm.ThemeGlyph);
        bool changed = false;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellViewModel.ThemeGlyph))
            {
                changed = true;
            }
        };
        vm.ToggleThemeCommand.Execute(null);
        Assert.True(changed);
    }

    [Fact]
    public async Task PreCanceledTokenReturnsDismissedWithoutThrowing()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        ConfirmResult result = await messages.ConfirmAsync(new ConfirmRequest("Title", "Message"), cts.Token);
        Assert.True(result.Dismissed);
        Assert.False(result.Confirmed);

        int actionResult = await messages.ActionAsync(new ActionRequest("Title", "Message", ["OK"]), cts.Token);
        Assert.Equal(-1, actionResult);
    }

    [Fact]
    public void StandardShortcutsAreRegistered()
    {
        ShortcutService shortcuts = new();
        var list = shortcuts.List();

        Assert.Contains(list, s => s.Id == ShortcutService.SaveId && s.Gesture.Key == System.Windows.Input.Key.S && s.Gesture.Modifiers == System.Windows.Input.ModifierKeys.Control);
        Assert.Contains(list, s => s.Id == ShortcutService.RefreshId && s.Gesture.Key == System.Windows.Input.Key.F5 && s.Gesture.Modifiers == System.Windows.Input.ModifierKeys.None);
        Assert.Contains(list, s => s.Id == ShortcutService.PrintPreviewId && s.Gesture.Key == System.Windows.Input.Key.P && s.Gesture.Modifiers == System.Windows.Input.ModifierKeys.Control);
        Assert.Contains(list, s => s.Id == ShortcutService.FocusSearchId && s.Gesture.Key == System.Windows.Input.Key.F && s.Gesture.Modifiers == System.Windows.Input.ModifierKeys.Control);
        Assert.Contains(list, s => s.Id == ShortcutService.FocusSearchId && s.Gesture.Key == System.Windows.Input.Key.Oem2 && s.Gesture.Modifiers == System.Windows.Input.ModifierKeys.None);
        Assert.Contains(list, s => s.Id == ShortcutService.CloseDialogId && s.Gesture.Key == System.Windows.Input.Key.Escape && s.Gesture.Modifiers == System.Windows.Input.ModifierKeys.None);
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        public List<ManualTimer> Timers { get; } = [];

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(callback, state);
            Timers.Add(timer);
            return timer;
        }

        public void FireAll()
        {
            foreach (ManualTimer timer in Timers.ToArray())
            {
                timer.Fire();
            }
        }
    }

    private sealed class ManualTimer : ITimer
    {
        private readonly TimerCallback _callback;
        private readonly object? _state;

        public ManualTimer(TimerCallback callback, object? state)
        {
            _callback = callback;
            _state = state;
        }

        public bool IsDisposed { get; private set; }

        public void Fire()
        {
            if (!IsDisposed)
            {
                _callback(_state);
            }
        }

        public bool Change(TimeSpan dueTime, TimeSpan period) => !IsDisposed;

        public void Dispose() => IsDisposed = true;

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
