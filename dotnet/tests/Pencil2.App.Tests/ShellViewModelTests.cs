using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Documents;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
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
        string role = "directeur",
        TimeProvider? timeProvider = null,
        IDocumentPreviewPresentation? documentPreview = null,
        Pencil2.Infrastructure.Backup.IBackupService? backupService = null,
        Func<string?>? backupFolderPicker = null) =>
        new(registry, navigation, messages, new ThemeManager(), localizer,
            new CommandErrorSink(messages, localizer), FakeModuleAvailability.AllAvailable(),
            cycles, years, role, timeProvider, documentPreview: documentPreview,
            backupService: backupService, backupFolderPicker: backupFolderPicker);

    private sealed class PreviewPresentation : IDocumentPreviewPresentation
    {
        public object? ActivePreview => null;
        public bool IsPreviewVisible { get; set; }
        public int BeginCloseCalls { get; private set; }
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        public void BeginClose()
        {
            BeginCloseCalls++;
            IsPreviewVisible = false;
            PropertyChanged?.Invoke(this, new(nameof(IsPreviewVisible)));
        }
    }

    [Fact]
    public async Task LocalShellKeepsItsLocalModeWhenConnectionMonitoringStarts()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        using PilotSessionState pilot = new(new ServerPilotOptions(Enabled: false, BaseUrl: "https://school.example/"), new SessionContext());
        using ShellViewModel shell = new(new PageRegistry(), new TrackingNavigationService(), messages,
            new ThemeManager(), localizer, new CommandErrorSink(messages, localizer),
            FakeModuleAvailability.AllAvailable(), pilotSession: pilot);

        Task monitor = shell.MonitorPilotConnectionAsync();

        Assert.True(monitor.IsCompletedSuccessfully);
        await monitor;
        Assert.True(shell.IsLocalMode);
        Assert.False(shell.IsPilotConnected);
        Assert.False(shell.IsPilotUnavailable);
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
        Assert.Equal(allowLeaving ? 1 : 0, preview.BeginCloseCalls);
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

        public Task<bool> NavigateAsync(
            string pageId,
            CancellationToken ct = default) =>
            NavigateAsync(pageId, parameter: null, ct);

        public async Task<bool> NavigateAsync(
            string pageId,
            object? parameter,
            CancellationToken ct = default)
        {
            if (!await CanLeaveAsync(ct))
            {
                return false;
            }

            return await NavigateUncheckedAsync(pageId, parameter, ct);
        }

        private async Task<bool> NavigateUncheckedAsync(
            string pageId,
            object? parameter,
            CancellationToken ct)
        {
            LastParameter = parameter;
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

        public Task<bool> RefreshAsync(CancellationToken ct = default) =>
            CurrentPageId is null
                ? Task.FromResult(false)
                : NavigateUncheckedAsync(
                    CurrentPageId,
                    (CurrentViewModel as INavigationTarget)?.NavigationParameter,
                    ct);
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
    public async Task RefusedRouteRefreshLeavesOldPageDisabledUntilRetrySucceeds()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        PageRegistry registry = new();
        bool refreshAllowed = true;
        TrackingNavigationService navigation = new(_ => Task.FromResult(refreshAllowed));
        TrackingCycleProvider cycles = new();
        TrackingSchoolYearProvider schoolYears = new();
        using ShellViewModel vm = NewShell(registry, navigation, messages, localizer, cycles, schoolYears);
        await vm.LoadCyclesAsync();
        await vm.LoadSchoolYearsAsync();
        await vm.NavigateCommand.ExecuteAsync("students-list");

        refreshAllowed = false;
        Assert.True(await vm.SwitchDestinationAsync("2026/2027", null));

        Assert.Equal("2026/2027", vm.SelectedSchoolYear);
        Assert.True(vm.DestinationRefreshPending);
        Assert.False(vm.IsPageInteractionEnabled);
        Assert.Single(navigation.NavigatedPages);

        refreshAllowed = true;
        await vm.RetryDestinationRefreshCommand.ExecuteAsync(null);

        Assert.False(vm.DestinationRefreshPending);
        Assert.True(vm.IsPageInteractionEnabled);
        Assert.Equal(2, navigation.NavigatedPages.Count);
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
        PreviewPresentation preview = new();

        ShellViewModel vm = NewShell(
            registry, navigation, messages, localizer, cycleProvider, yearProvider, documentPreview: preview);

        await vm.LoadCyclesAsync();
        await vm.LoadSchoolYearsAsync();
        await vm.NavigateCommand.ExecuteAsync("students-list");
        Assert.Single(navigation.NavigatedPages);
        int promptsBeforeSwitch = navigation.CanLeaveCalls;
        preview.IsPreviewVisible = true;

        bool switched = await vm.SwitchDestinationAsync("2026/2027", "secondary_qualifiant");

        Assert.True(switched);
        Assert.Equal(promptsBeforeSwitch + 1, navigation.CanLeaveCalls);
        Assert.Equal(1, preview.BeginCloseCalls);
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
        PageRegistry registry = new();
        SessionContext sessionContext = new();
        sessionContext.SignIn(new SessionUser(1, "admin", "admin@school.test", "directeur"));
        TrackingSchoolIdentityStore store = new()
        {
            Current = SchoolIdentity.Defaults with { SchoolYear = "2025/2026" },
        };
        SettableTimeProvider clock = new(new DateTimeOffset(2025, 10, 15, 12, 0, 0, TimeSpan.Zero));
        AppSession session = new(
            sessionContext,

            studentRepoFactory: null,
            clock: clock);
        await session.InitializeAfterLoginAsync();
        NavigationService navigation = new(
            messages,
            localizer,
            registry,
            FakeModuleAvailability.AllAvailable(),
            session);
        navigation.RegisterFactory("students-list", () => new DirtyPage());
        ActivationCounter activation = new();
        session.AddActivationHandler((_, _) =>
        {
            Interlocked.Increment(ref activation.Value);
            return Task.CompletedTask;
        });

        ShellViewModel vm = NewShell(
            registry, navigation, messages, localizer, session, session, timeProvider: clock);
        await vm.LoadCyclesAsync();
        await vm.LoadSchoolYearsAsync();
        await navigation.NavigateAsync("students-list");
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
        Assert.Equal("students-list", vm.CurrentPageId);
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
        await vm.NavigateCommand.ExecuteAsync("students-movement");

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
            PageRegistry registry = new();
            NavigationService navigation = new(
                messages,
                localizer,
                registry,
                FakeModuleAvailability.AllAvailable(),
                TestActorProvider.Admin());
            List<string> order = [];
            var page = new RecordingActivationPage(() => order.Add("activate"));
            navigation.RegisterFactory("students-list", () => page);
            using ShellViewModel vm = NewShell(registry, navigation, messages, localizer);

            Task navigationTask = vm.NavigateCommand.ExecuteAsync("students-list");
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
            PageRegistry registry = new();
            NavigationService navigation = new(
                messages,
                localizer,
                registry,
                FakeModuleAvailability.AllAvailable(),
                TestActorProvider.Admin());
            List<string> activations = [];
            navigation.RegisterFactory("students-list", () => new RecordingActivationPage(() => activations.Add("students-list")));
            navigation.RegisterFactory("students-files", () => new RecordingActivationPage(() => activations.Add("students-files")));
            using ShellViewModel vm = NewShell(registry, navigation, messages, localizer);

            await vm.NavigateCommand.ExecuteAsync("students-list");
            Task firstActivation = vm.ActivatePageCommand.ExecutionTask!;
            await vm.NavigateCommand.ExecuteAsync("students-files");
            Task secondActivation = vm.ActivatePageCommand.ExecutionTask!;

            await Task.WhenAll(firstActivation, secondActivation).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(["students-files"], activations);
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
        PageRegistry registry = new();
        NavigationService navigation = new(
            messages,
            localizer,
            registry,
            FakeModuleAvailability.AllAvailable(),
            TestActorProvider.Admin());
        navigation.RegisterFactory("students-list", () => new FailingActivationPage());
        using ShellViewModel vm = NewShell(registry, navigation, messages, localizer);
        List<(string Message, MessageSeverity Severity)> toasts = [];
        messages.ToastRaised += (_, toast) => toasts.Add(toast);
        await vm.NavigateCommand.ExecuteAsync("students-list");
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
        PageRegistry registry = new();
        NavigationService navigation = new(
            messages,
            localizer,
            registry,
            FakeModuleAvailability.AllAvailable(),
            TestActorProvider.Admin());
        GatedActivationPage first = new();
        navigation.RegisterFactory("students-list", () => first);
        navigation.RegisterFactory("students-files", () => new ImmediateActivationPage());
        using ShellViewModel vm = NewShell(registry, navigation, messages, localizer);

        List<(string Message, MessageSeverity Severity)> toasts = [];
        messages.ToastRaised += (_, toast) => toasts.Add(toast);

        await vm.NavigateCommand.ExecuteAsync("students-list");
        Assert.False(first.Token.IsCancellationRequested);
        Task idle = WaitUntilIdleAsync(vm);

        await vm.NavigateCommand.ExecuteAsync("students-files");
        Assert.True(first.Token.IsCancellationRequested);
        Assert.Equal("students-files", vm.CurrentPageId);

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
    public async Task BackgroundToastIsAddedOnTheUiDispatcher()
    {
        await WpfTestApp.Run(async () =>
        {
            ResxLocalizer localizer = new();
            WpfMessageService messages = new(localizer);
            using ShellViewModel vm = NewShell(
                new PageRegistry(), new TrackingNavigationService(), messages, localizer);
            var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            var delivered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.Toasts.CollectionChanged += (_, _) => delivered.TrySetResult(dispatcher.CheckAccess());
            await Task.Run(() => messages.Toast("Background", MessageSeverity.Warning));
            Assert.True(await delivered.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        });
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
    public void ThemeGlyphShowsTheTargetModeAndNotifiesOnToggle()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        string path = System.IO.Path.GetTempFileName();
        try
        {
            var themes = new ThemeManager(path);
            using ShellViewModel vm = new(
                new PageRegistry(), new TrackingNavigationService(), messages, themes, localizer,
                new CommandErrorSink(messages, localizer), FakeModuleAvailability.AllAvailable());
            vm.SelectStandardThemeCommand.Execute(null);
            Assert.Equal(Pencil2.UI.Icons.Moon, vm.ThemeGlyph);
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
            Assert.True(vm.IsWarmDarkTheme);
            Assert.Equal(Pencil2.UI.Icons.Theme, vm.ThemeGlyph);
            vm.ToggleThemeCommand.Execute(null);
            Assert.True(vm.IsEyeCareTheme);
            Assert.Equal(Pencil2.UI.Icons.Moon, vm.ThemeGlyph);
        }
        finally
        {
            System.IO.File.Delete(path);
        }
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

    [Fact]
    public async Task BackupCommandOpensFolderPickerExportsToSelectedFolderAndShowsSuccessToast()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        var backup = new RecordingBackupService();
        int pickerCalls = 0;
        using ShellViewModel vm = NewShell(
            new PageRegistry(),
            new TrackingNavigationService(),
            messages,
            localizer,
            role: "directeur",
            backupService: backup,
            backupFolderPicker: () =>
            {
                pickerCalls++;
                return @"D:\USB\Pencil2Backups";
            });

        Assert.True(vm.CanBackup);
        Assert.True(vm.BackupCommand.CanExecute(null));

        await vm.BackupCommand.ExecuteAsync(null);

        Assert.Equal(1, pickerCalls);
        Assert.Equal([@"D:\USB\Pencil2Backups"], backup.ExportedDestinations);
        Assert.False(vm.IsBackingUp);
        ToastItem toast = Assert.Single(vm.Toasts);
        Assert.Equal(MessageSeverity.Success, toast.Severity);
        Assert.Contains("pencil2-20261117-180000.db", toast.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BackupCommandCancelledFolderPickerIsCleanNoOp()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        var backup = new RecordingBackupService();
        int pickerCalls = 0;
        using ShellViewModel vm = NewShell(
            new PageRegistry(),
            new TrackingNavigationService(),
            messages,
            localizer,
            role: "directeur",
            backupService: backup,
            backupFolderPicker: () =>
            {
                pickerCalls++;
                return null;
            });

        await vm.BackupCommand.ExecuteAsync(null);

        Assert.Equal(1, pickerCalls);
        Assert.Empty(backup.ExportedDestinations);
        Assert.Empty(vm.Toasts);
        Assert.False(vm.IsBackingUp);
    }

    [Theory]
    [InlineData("specialiste", false)]
    [InlineData("directeur", true)]
    [InlineData("censeur", true)]
    [InlineData("surveillant", true)]
    public void BackupCommandRespectsRoleCapabilitiesAndUpdatesWhenRoleChanges(string role, bool expectedCanBackup)
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        var backup = new RecordingBackupService();
        using ShellViewModel vm = NewShell(
            new PageRegistry(),
            new TrackingNavigationService(),
            messages,
            localizer,
            role: role,
            backupService: backup,
            backupFolderPicker: () => @"D:\USB\Pencil2Backups");

        Assert.Equal(expectedCanBackup, vm.CanBackup);
        Assert.Equal(expectedCanBackup, vm.BackupCommand.CanExecute(null));

        vm.Role = expectedCanBackup ? "specialiste" : "directeur";
        Assert.Equal(!expectedCanBackup, vm.CanBackup);
        Assert.Equal(!expectedCanBackup, vm.BackupCommand.CanExecute(null));
    }

    [Fact]
    public async Task BackupCommandReportsClassifiedErrorWithoutLeakingRawExceptionMessage()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        var backup = new RecordingBackupService(
            _ => Task.FromException<Pencil2.Infrastructure.Backup.BackupManifest>(
                new System.IO.IOException("raw usb secret path details")));
        using ShellViewModel vm = NewShell(
            new PageRegistry(),
            new TrackingNavigationService(),
            messages,
            localizer,
            role: "directeur",
            backupService: backup,
            backupFolderPicker: () => @"D:\USB\Pencil2Backups");

        List<(string Message, MessageSeverity Severity)> toasts = [];
        messages.ToastRaised += (_, toast) => toasts.Add(toast);

        await vm.BackupCommand.ExecuteAsync(null);

        Assert.False(vm.IsBackingUp);
        Assert.Contains(toasts, t =>
            t.Severity == MessageSeverity.Error
            && !t.Message.Contains("raw usb secret path details", StringComparison.Ordinal));
    }

    [Fact]
    public void ToastOverflowEvictsTransientToastBeforeStickyWarningOrError()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        ManualTimeProvider time = new();
        using ShellViewModel vm = NewShell(
            new PageRegistry(),
            new TrackingNavigationService(),
            messages,
            localizer,
            timeProvider: time);

        messages.Toast("sticky-error", MessageSeverity.Error);
        messages.Toast("sticky-warning", MessageSeverity.Warning);
        messages.Toast("transient-info", MessageSeverity.Info);
        messages.Toast("sticky-error-2", MessageSeverity.Error);
        messages.Toast("sticky-warning-2", MessageSeverity.Warning);
        messages.Toast("new-info", MessageSeverity.Success);

        Assert.Equal(5, vm.Toasts.Count);
        Assert.DoesNotContain(vm.Toasts, t => t.Message == "transient-info");
        Assert.Contains(vm.Toasts, t => t.Message == "sticky-error");
        Assert.Contains(vm.Toasts, t => t.Message == "sticky-warning");
        Assert.Contains(vm.Toasts, t => t.Message == "sticky-error-2");
        Assert.Contains(vm.Toasts, t => t.Message == "sticky-warning-2");
        Assert.Contains(vm.Toasts, t => t.Message == "new-info");
    }

    [Fact]
    public async Task ActivatePageDoesNotHangWhenStaleNonAppDispatcherSyncContextIsInstalled()
    {
        SynchronizationContext? previous = SynchronizationContext.Current;
        var unpumpedDispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(unpumpedDispatcher));
        try
        {
            ResxLocalizer localizer = new();
            WpfMessageService messages = new(localizer);
            PageRegistry registry = new();
            NavigationService navigation = new(
                messages,
                localizer,
                registry,
                FakeModuleAvailability.AllAvailable(),
                TestActorProvider.Admin());
            bool activated = false;
            navigation.RegisterFactory("students-list", () => new RecordingActivationPage(() => activated = true));
            using ShellViewModel vm = NewShell(registry, navigation, messages, localizer);

            await vm.NavigateCommand.ExecuteAsync("students-list");
            await vm.ActivatePageCommand.ExecutionTask!.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.True(activated);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    private sealed class GatedCalendar : Pencil2.Application.Calendar.ISchoolCalendar
    {
        public TaskCompletionSource? Gate { get; set; }
        public Exception? Failure { get; set; }
        public int RefreshCalls { get; private set; }
        /// <summary>Signalled each time RefreshAsync is entered; tests replace it per phase.</summary>
        public TaskCompletionSource Entered { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Pencil2.Application.Calendar.ISchoolYearCalendarSnapshot Snapshot { get; set; } =
            new Pencil2.Application.Calendar.SchoolYearCalendarSnapshot([]);

        public Task RefreshAsync(CancellationToken ct = default)
        {
            RefreshCalls++;
            Entered.TrySetResult();
            if (Failure is not null)
            {
                return Task.FromException(Failure);
            }

            TaskCompletionSource? gate = Gate;
            return gate is null ? Task.CompletedTask : gate.Task.WaitAsync(ct);
        }
    }

    private sealed class CalendarShell(
        ShellViewModel vm,
        AppSession session,
        GatedCalendar calendar,
        ConfirmMessages messages,
        PreviewPresentation preview,
        Func<int> pageBuilds)
    {
        public ShellViewModel ViewModel { get; } = vm;
        public AppSession Session { get; } = session;
        public GatedCalendar Calendar { get; } = calendar;
        public ConfirmMessages Messages { get; } = messages;
        public PreviewPresentation Preview { get; } = preview;
        public int PageBuilds => pageBuilds();
    }

    private static async Task<CalendarShell> NewCalendarShellAsync(
        ResxLocalizer localizer, bool confirmAnswer, PreviewPresentation preview, bool previewVisible = true)
    {
        ConfirmMessages messages = new() { ConfirmAnswer = confirmAnswer };
        PageRegistry registry = new();
        SessionContext sessionContext = new();
        sessionContext.SignIn(new SessionUser(1, "admin", "admin@school.test", "directeur"));
        SettableTimeProvider clock = new(new DateTimeOffset(2025, 10, 15, 12, 0, 0, TimeSpan.Zero));
        GatedCalendar calendar = new();
        AppSession session = new(
            sessionContext,
            clock: clock,
            calendar: calendar);
        await session.InitializeAfterLoginAsync();
        NavigationService navigation = new(
            messages, localizer, registry, FakeModuleAvailability.AllAvailable(), session);
        int pageBuilds = 0;
        navigation.RegisterFactory("students-list", () =>
        {
            pageBuilds++;
            return new DirtyPage();
        });
        ShellViewModel vm = NewShell(
            registry, navigation, messages, localizer, session, session,
            timeProvider: clock, documentPreview: preview);
        await vm.LoadCyclesAsync();
        await vm.LoadSchoolYearsAsync();
        await navigation.NavigateAsync("students-list");
        // Set visibility only after the setup navigation so OnNavigated does not
        // count as a preview close for the switch under test.
        preview.IsPreviewVisible = previewVisible;
        return new CalendarShell(vm, session, calendar, messages, preview, () => pageBuilds);
    }

    private static async Task WaitUntilRefreshEnteredAsync(GatedCalendar calendar, AppSession session)
    {
        await calendar.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(session.IsPreparing);
    }

    [Fact]
    public async Task CancelledSwitchDuringPreparationKeepsPageSelectorsAndPreview()
    {
        ResxLocalizer localizer = new();
        PreviewPresentation preview = new();
        CalendarShell shell = await NewCalendarShellAsync(localizer, confirmAnswer: true, preview);
        using ShellViewModel vm = shell.ViewModel;
        Assert.Equal(1, shell.PageBuilds);
        Assert.Equal("2025/2026", vm.SelectedSchoolYear);

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        shell.Calendar.Gate = gate;
        shell.Calendar.Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = new CancellationTokenSource();
        Task switching = vm.SwitchSchoolYearAsync("2026/2027", cts.Token);
        await WaitUntilRefreshEnteredAsync(shell.Calendar, shell.Session);
        // Old destination is still published during preparation.
        Assert.Equal("2025/2026", shell.Session.ActiveSchoolYear);
        Assert.False(vm.IsPageInteractionEnabled);

        cts.Cancel();
        gate.TrySetResult();
        await switching;

        Assert.Equal("2025/2026", shell.Session.ActiveSchoolYear);
        Assert.Equal("2025/2026", vm.SelectedSchoolYear);
        Assert.Equal(1, shell.PageBuilds);
        Assert.True(preview.IsPreviewVisible);
        Assert.Equal(0, preview.BeginCloseCalls);
        Assert.Equal(1, shell.Messages.ConfirmCalls);
        Assert.True(vm.IsPageInteractionEnabled);
    }

    [Fact]
    public async Task AppliedSwitchClosesPreviewRefreshesRouteOnceAndReconcilesSelectors()
    {
        ResxLocalizer localizer = new();
        PreviewPresentation preview = new();
        CalendarShell shell = await NewCalendarShellAsync(localizer, confirmAnswer: true, preview);
        using ShellViewModel vm = shell.ViewModel;

        bool switched = await vm.SwitchDestinationAsync("2026/2027", "secondary_qualifiant");

        Assert.True(switched);
        Assert.Equal(new SessionDestination("2026/2027", "secondary_qualifiant"), shell.Session.PublishedDestination);
        Assert.Equal("2026/2027", shell.Session.ActiveSchoolYear);
        Assert.Equal("secondary_qualifiant", shell.Session.ActiveCycle);
        Assert.Equal("2026/2027", vm.SelectedSchoolYear);
        Assert.Equal("secondary_qualifiant", vm.SelectedCycle!.CycleCode);
        Assert.Equal(2, shell.PageBuilds);
        Assert.Equal(1, preview.BeginCloseCalls);
        Assert.False(preview.IsPreviewVisible);
        Assert.Equal(1, shell.Messages.ConfirmCalls);
        Assert.Equal(2, shell.Calendar.RefreshCalls);
        Assert.Equal("students-list", vm.CurrentPageId);
    }

    [Fact]
    public async Task CallerCancellationAfterPublicationStillRefreshesTheAppliedDestination()
    {
        var preview = new PreviewPresentation();
        CalendarShell shell = await NewCalendarShellAsync(new ResxLocalizer(), confirmAnswer: true, preview);
        using ShellViewModel vm = shell.ViewModel;
        using var cancellation = new CancellationTokenSource();
        shell.Session.ContextChanged += cancellation.Cancel;

        bool switched = await vm.SwitchDestinationAsync("2026/2027", null, cancellation.Token);

        Assert.True(switched);
        Assert.True(cancellation.IsCancellationRequested);
        Assert.Equal("2026/2027", vm.SelectedSchoolYear);
        Assert.Equal(2, shell.PageBuilds);
        Assert.True(vm.IsPageInteractionEnabled);
    }

    [Fact]
    public async Task CalendarFailureDuringSwitchKeepsOriginalPageSelectorsAndPreview()
    {
        ResxLocalizer localizer = new();
        PreviewPresentation preview = new();
        CalendarShell shell = await NewCalendarShellAsync(localizer, confirmAnswer: true, preview);
        using ShellViewModel vm = shell.ViewModel;
        shell.Calendar.Failure = new IOException("calendar unavailable");

        bool switched = await vm.SwitchDestinationAsync("2026/2027", null);

        Assert.False(switched);
        Assert.Equal("2025/2026", shell.Session.ActiveSchoolYear);
        Assert.Equal("2025/2026", vm.SelectedSchoolYear);
        Assert.Equal(1, shell.PageBuilds);
        Assert.True(preview.IsPreviewVisible);
        Assert.Equal(0, preview.BeginCloseCalls);
        Assert.Equal(1, shell.Messages.ConfirmCalls);
    }

    [Fact]
    public async Task OverlappingTopBarSwitchesEachRefreshOnceAndReconcileToLastApplied()
    {
        ResxLocalizer localizer = new();
        PreviewPresentation preview = new();
        CalendarShell shell = await NewCalendarShellAsync(localizer, confirmAnswer: true, preview);
        using ShellViewModel vm = shell.ViewModel;

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        shell.Calendar.Gate = gate;
        shell.Calendar.Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> first = vm.SwitchDestinationAsync("2026/2027", null);
        await WaitUntilRefreshEnteredAsync(shell.Calendar, shell.Session);
        Task<bool> second = vm.SwitchDestinationAsync("2024/2025", null);
        // The first switch holds the shell gate, so the second cannot complete yet.
        Assert.False(second.IsCompleted);

        gate.TrySetResult();
        Assert.True(await first);
        Assert.True(await second);

        Assert.Equal("2024/2025", shell.Session.ActiveSchoolYear);
        Assert.Equal("2024/2025", vm.SelectedSchoolYear);
        // One initial page plus exactly one refresh per applied switch.
        Assert.Equal(3, shell.PageBuilds);
        Assert.Equal(2, preview.BeginCloseCalls);
    }

    [Fact]
    public async Task ShellWindowTopBarComboBoxesStaySynchronizedAcrossSwitchesAndCancellation()
    {
        await WpfTestApp.Run(async () =>
        {
            ResxLocalizer localizer = new();
            WpfMessageService messages = new(localizer);
            PageRegistry registry = new();
            TrackingNavigationService navigation = new();
            TrackingCycleProvider cycleProvider = new();
            TrackingSchoolYearProvider yearProvider = new();

            using ShellViewModel vm = NewShell(
                registry, navigation, messages, localizer, cycleProvider, yearProvider);
            await vm.LoadCyclesAsync();
            await vm.LoadSchoolYearsAsync();
            await vm.NavigateCommand.ExecuteAsync("students-list");

            var window = new ShellWindow { DataContext = vm, ShowInTaskbar = false };
            try
            {
                window.Show();
                window.UpdateLayout();

                var yearSwitch = Assert.IsType<System.Windows.Controls.ComboBox>(window.FindName("SchoolYearSwitch"));
                var cycleSwitch = Assert.IsType<System.Windows.Controls.ComboBox>(window.FindName("CycleSwitch"));

                Assert.Equal("2025/2026", yearSwitch.SelectedItem);
                Assert.Equal("secondary_collegial", Assert.IsType<CycleOption>(cycleSwitch.SelectedItem).CycleCode);

                // Switching cycle must keep the school-year ComboBox populated and selected.
                await vm.SwitchCycleAsync("secondary_qualifiant");
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
                Assert.Equal("2025/2026", yearSwitch.SelectedItem);
                Assert.Equal("secondary_qualifiant", Assert.IsType<CycleOption>(cycleSwitch.SelectedItem).CycleCode);

                // Switching year must keep the cycle ComboBox populated and selected.
                await vm.SwitchSchoolYearAsync("2026/2027");
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
                Assert.Equal("2026/2027", yearSwitch.SelectedItem);
                Assert.Equal("secondary_qualifiant", Assert.IsType<CycleOption>(cycleSwitch.SelectedItem).CycleCode);

                // Declining a leave prompt after UI selection must snap the ComboBox back.
                navigation.CanLeaveResult = false;
                yearSwitch.SetCurrentValue(System.Windows.Controls.ComboBox.SelectedItemProperty, "2024/2025");
                await vm.SwitchSchoolYearAsync("2024/2025");
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
                Assert.Equal("2026/2027", yearSwitch.SelectedItem);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private sealed class RecordingBackupService(
        Func<string, Task<Pencil2.Infrastructure.Backup.BackupManifest>>? export = null)
        : Pencil2.Infrastructure.Backup.IBackupService
    {
        public List<string> ExportedDestinations { get; } = [];

        public Task<Pencil2.Infrastructure.Backup.BackupManifest> CreateBackupAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<Pencil2.Infrastructure.Backup.BackupManifest> CreateBackupAsync(
            Pencil2.Infrastructure.Backup.BackupReason reason,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<Pencil2.Infrastructure.Backup.BackupManifest> ExportBackupAsync(
            string destinationDirectory,
            CancellationToken cancellationToken = default)
        {
            ExportedDestinations.Add(destinationDirectory);
            if (export is not null)
            {
                return export(destinationDirectory);
            }

            return Task.FromResult(new Pencil2.Infrastructure.Backup.BackupManifest(
                FileName: "pencil2-20261117-180000.db",
                Sha256: new string('A', 64),
                CreatedUtc: new DateTime(2026, 11, 17, 18, 0, 0, DateTimeKind.Utc),
                Encrypted: true,
                SchemaVersion: "20261101000000_Init",
                AppVersion: "1.0.0",
                Sequence: 1,
                Reason: Pencil2.Infrastructure.Backup.BackupReason.Manual));
        }

        public Task<Pencil2.Infrastructure.Backup.BackupValidationResult> ValidateBackupAsync(
            string backupPath,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task RestoreBackupAsync(string backupPath, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IReadOnlyList<Pencil2.Infrastructure.Backup.BackupManifest> ListBackups() => [];

        public void SweepStaleRestoreStaging() { }
    }
}
