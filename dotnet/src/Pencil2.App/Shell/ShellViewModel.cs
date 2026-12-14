// Shell view-model: sidebar items (role-filtered by PageRegistry), top-bar
// stage switcher, theme toggle, toast area. ViewModels register their page
// factories with INavigationService at module startup.
using System.Collections.ObjectModel;
using System.Net.Http;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Documents;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Diagnostics;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Domain.Calendar;
using Pencil2.Infrastructure.Backup;
using Pencil2.UI;
using Pencil2.UI.Theming;

namespace Pencil2.App.Shell;

public sealed class ToastItem(string message, MessageSeverity severity)
{
    public string Message { get; } = message;
    public MessageSeverity Severity { get; } = severity;
}

/// <summary>
/// One page activation, paired with the shell-owned token for that navigation.
/// Starting the next navigation cancels the token, so a superseded page can stop
/// its work and its late failure is not reported against the new page.
/// </summary>
public sealed record PageActivationRequest(IPageActivation Page, CancellationToken Token);

public sealed class SidebarItem : ObservableObject
{
    private bool _isActive;

    public SidebarItem(string pageId, string title)
    {
        PageId = pageId;
        Title = title;
    }

    public string PageId { get; }

    public string Title { get; }

    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }
}

/// <summary>Accordion section. A "direct" group (Home) navigates instead of expanding.</summary>
public sealed class SidebarGroup : ObservableObject
{
    private bool _isExpanded;
    private bool _hasActive;

    public SidebarGroup(string id, string glyph, string title, string shortTitle, IReadOnlyList<SidebarItem> items, bool isDirect = false)
    {
        Id = id;
        Glyph = glyph;
        Title = title;
        ShortTitle = shortTitle;
        Items = items;
        IsDirect = isDirect;
    }

    public string Id { get; }

    public string Glyph { get; }

    public string Title { get; }

    public string ShortTitle { get; }

    public IReadOnlyList<SidebarItem> Items { get; }

    public bool IsDirect { get; }

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value))
            {
                OnPropertyChanged(nameof(ShowItems));
            }
        }
    }

    public bool HasActive
    {
        get => _hasActive;
        set => SetProperty(ref _hasActive, value);
    }

    public bool ShowItems => IsExpanded && !IsDirect;
}

public sealed class ShellViewModel : PageViewModel, IDisposable
{
    private readonly PageRegistry _registry;
    private readonly INavigationService _navigation;
    private readonly IMessageService _messages;
    private readonly ThemeManager _themes;
    private readonly ICycleProvider? _cycles;
    private readonly ISchoolYearProvider? _schoolYears;
    private readonly ILocalizer _localizer;
    private readonly TimeProvider _timeProvider;
    private readonly IModuleAvailability _availability;
    private readonly DatabaseLifecycle? _databaseLifecycle;
    private readonly IBackupService? _backupService;
    private readonly Func<string?>? _backupFolderPicker;
    private readonly PilotSessionState? _pilotSession;
    private readonly ISchoolCalendar? _schoolCalendar;
    private readonly AppSession? _appSession;
    private readonly Dictionary<ToastItem, ITimer> _toastTimers = [];
    private CancellationTokenSource? _activationCts;
    private CancellationTokenSource? _pilotConnectionLifetime;
    private PilotConnectionStatus _pilotConnectionStatus;
    // Opt-in perf instrumentation only: request timestamp/page of the most
    // recent NavigateAsync, consumed by the next OnNavigated view-turn marker.
    private long _perfNavigationRequestedAt;
    private string? _perfNavigationPageId;
    private string _role;
    private object? _currentContent;
    private string? _currentPageId;
    private StageSwitcherState _switcherState;
    private bool _isSidebarCollapsed;
    private bool _isShutdownBusy;
    private bool _isBackingUp;
    private bool _isLoadingSwitchers;
    private bool _isSwitchingSchoolYear;
    private bool _isPageInteractionSuspended;
    private bool _destinationRefreshPending;
    private string? _selectedSchoolYear;
    private CycleOption? _selectedCycle;
    // Serializes top-bar destination switches through shell reconciliation so a
    // late completion cannot restore older selector/page state.
    private readonly SemaphoreSlim _switchGate = new(1, 1);
    private readonly IDestinationSwitchCoordinator? _destinationCoordinator;

    public ShellViewModel(
        PageRegistry registry,
        INavigationService navigation,
        IMessageService messages,
        ThemeManager themes,
        ILocalizer localizer,
        ICommandErrorSink errors,
        IModuleAvailability availability,
        ICycleProvider? cycles = null,
        ISchoolYearProvider? schoolYears = null,
        string role = "",
        TimeProvider? timeProvider = null,
        DatabaseLifecycle? databaseLifecycle = null,
        IDocumentPreviewPresentation? documentPreview = null,
        IBackupService? backupService = null,
        Func<string?>? backupFolderPicker = null,
        IDestinationSwitchCoordinator? destinationCoordinator = null,
        PilotSessionState? pilotSession = null,
        ISchoolCalendar? schoolCalendar = null,
        AppSession? appSession = null)
        : base(errors)
    {
        _registry = registry;
        _navigation = navigation;
        _messages = messages;
        _themes = themes;
        _localizer = localizer;
        _availability = availability ?? throw new ArgumentNullException(nameof(availability));
        _cycles = cycles;
        _schoolYears = schoolYears;
        // The real session object is the coordinator; plain provider pairs get the
        // legacy adapter so minimal shells keep the direct provider behavior.
        _destinationCoordinator = destinationCoordinator
            ?? schoolYears as IDestinationSwitchCoordinator
            ?? cycles as IDestinationSwitchCoordinator
            ?? (cycles is not null || schoolYears is not null
                ? new ProviderDestinationSwitchCoordinator(cycles, schoolYears)
                : null);
        _timeProvider = timeProvider ?? TimeProvider.System;
        _databaseLifecycle = databaseLifecycle;
        DocumentPreview = documentPreview;
        _backupService = backupService;
        _backupFolderPicker = backupFolderPicker;
        _pilotSession = pilotSession;
        _schoolCalendar = schoolCalendar;
        _appSession = appSession;
        _role = PageRegistry.ResolveRole(role);

        Groups = [];
        CycleOptions = [];
        SchoolYearOptions = [];
        Toasts = [];
        NavigateCommand = GuardedCommand<string>((pageId, ct) => NavigateAsync(pageId, "navigate", ct));
        SwitchCycleCommand = GuardedCommand<string>((cycle, ct) => SwitchCycleAsync(cycle, ct));
        SwitchSchoolYearCommand = GuardedCommand<string>((year, ct) => SwitchSchoolYearAsync(year, ct));
        ActivatePageCommand = GuardedCommand<PageActivationRequest>(
            (request, _) => ActivatePageAsync(request),
            options: AsyncRelayCommandOptions.AllowConcurrentExecutions);
        RefreshSchoolYearsCommand = GuardedCommand(ct => LoadSchoolYearsAsync(ct));
        RetryDestinationRefreshCommand = GuardedCommand(
            RetryDestinationRefreshAsync, () => DestinationRefreshPending);
        BackupCommand = GuardedCommand(
            ct => ExportBackupAsync(ct),
            () => CanBackup && !IsBackingUp && !IsShutdownBusy);
        LogoutCommand = GuardedCommand(
            LogoutAsync,
            () => CanLogout && !IsShutdownBusy);
        RefreshPilotConfigCommand = GuardedCommand(RefreshPilotConfigAsync);
        SelectPaletteCommand = GuardedSyncCommand<string>(name =>
        {
            if (Enum.TryParse(name, out AppPalette palette))
            {
                _themes.SetPalette(palette);
                NotifyThemeChanged();
            }
        });
        ToggleThemeCommand = GuardedSyncCommand(() =>
        {
            _themes.Toggle();
            NotifyThemeChanged();
        });
        SelectEyeCareThemeCommand = GuardedSyncCommand(() =>
        {
            _themes.SetTheme(AppTheme.Light);
            NotifyThemeChanged();
        });
        SelectWarmDarkThemeCommand = GuardedSyncCommand(() =>
        {
            _themes.SetTheme(AppTheme.Dark);
            NotifyThemeChanged();
        });
        SelectStandardThemeCommand = GuardedSyncCommand(() =>
        {
            _themes.SetTheme(AppTheme.Standard);
            NotifyThemeChanged();
        });
        ToggleSidebarCommand = GuardedSyncCommand(
            () => IsSidebarCollapsed = !IsSidebarCollapsed);
        GroupCommand = GuardedSyncCommand<SidebarGroup?>(OnGroupInvoked);
        DismissToastCommand = GuardedSyncCommand<ToastItem?>(DismissToast);

        _navigation.Navigated += OnNavigated;
        _messages.ToastRaised += OnToastRaised;
        if (_schoolYears is not null)
        {
            _schoolYears.ActiveYearChanged += OnActiveSchoolYearChanged;
        }

        if (_pilotSession is not null)
        {
            _pilotSession.StateChanged += OnPilotStateChanged;
            _pilotSession.ConfigVersionChanged += OnPilotConfigVersionChanged;
            _pilotSession.SessionExpired += OnPilotSessionExpired;
        }

        RebuildSidebar();
    }

    /// <summary>Home entry followed by the role-filtered accordion sections.</summary>
    public ObservableCollection<SidebarGroup> Groups { get; }

    public const double SidebarExpandedWidth = 248;
    public const double SidebarCollapsedWidth = 62;

    public bool IsSidebarCollapsed
    {
        get => _isSidebarCollapsed;
        set
        {
            if (SetProperty(ref _isSidebarCollapsed, value))
            {
                OnPropertyChanged(nameof(SidebarWidth));
            }
        }
    }

    public double SidebarWidth => IsSidebarCollapsed ? SidebarCollapsedWidth : SidebarExpandedWidth;

    /// <summary>True while the exit backup runs; the shell shows a blocking overlay.</summary>
    public bool IsShutdownBusy
    {
        get => _isShutdownBusy;
        set
        {
            if (SetProperty(ref _isShutdownBusy, value))
            {
                BackupCommand.NotifyCanExecuteChanged();
                LogoutCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsPilotMode => _pilotSession is { IsPilotMode: true };

    public bool IsLocalMode => !IsPilotMode;

    public bool CanBackup =>
        !IsPilotMode
        && _backupService is not null
        && RoleCapabilities.HasCapability(Role, Capability.ImportWrite);

    public bool CanLogout => IsPilotMode && (_pilotSession?.IsAuthenticated ?? false);

    public string PilotStatusBanner => _localizer.GetString(_pilotConnectionStatus switch
    {
        PilotConnectionStatus.Connected => "Pilot.Connection.Connected",
        PilotConnectionStatus.Unavailable => "Pilot.Connection.Unavailable",
        _ => "Pilot.Connection.Checking",
    });

    public bool IsPilotConnected => _pilotConnectionStatus == PilotConnectionStatus.Connected;

    public bool IsPilotUnavailable => _pilotConnectionStatus == PilotConnectionStatus.Unavailable;

    internal async Task MonitorPilotConnectionAsync()
    {
        if (_pilotSession is not { IsPilotMode: true, ServerBaseUri: { } serverUri } pilot
            || _pilotConnectionLifetime is not null)
        {
            return;
        }

        _pilotConnectionLifetime = new CancellationTokenSource();
        using HttpClient client = PilotTransport.CreateHttpClient(pilot.Options, serverUri);
        client.MaxResponseContentBufferSize = 4096;
        await PilotConnectionMonitor.RunAsync(
            client, _timeProvider, SetPilotConnectionStatus, _pilotConnectionLifetime.Token).ConfigureAwait(true);
    }

    private void SetPilotConnectionStatus(PilotConnectionStatus status)
    {
        if (SetProperty(ref _pilotConnectionStatus, status, nameof(PilotStatusBanner)))
        {
            OnPropertyChanged(nameof(IsPilotConnected));
            OnPropertyChanged(nameof(IsPilotUnavailable));
        }
    }

    public string LogoutButtonLabel => _localizer.GetString("Pilot.LogoutButton");

    public string LogoutButtonTooltip => _localizer.GetString("Pilot.LogoutTooltip");

    public string SchoolName
    {
        get
        {
            string name = _pilotSession?.Bootstrap?.SchoolName ?? string.Empty;
            string mark = PilotSchoolIdentityStore.TenantMark(_pilotSession?.School);
            return mark.Length == 0 ? name : $"[{mark}] {name}";
        }
    }

    public string SchoolSubtitle
    {
        get
        {
            if (!IsPilotMode || _pilotSession?.Bootstrap is not { } b)
            {
                return string.Empty;
            }

            string?[] parts = [b.AcademyName, b.ProvinceName];
            return string.Join(" — ", parts.Where(static p => !string.IsNullOrWhiteSpace(p)));
        }
    }

    public string? SelectedSchoolYearStateText
    {
        get
        {
            if (!IsPilotMode || string.IsNullOrWhiteSpace(SelectedSchoolYear) || _schoolCalendar is null)
            {
                return null;
            }

            SchoolYearState state = _schoolCalendar.Snapshot.GetState(SelectedSchoolYear, _timeProvider.GetLocalNow());
            return state switch
            {
                SchoolYearState.Preparing => _localizer.GetString("Pilot.YearState.Preparing"),
                SchoolYearState.Active => _localizer.GetString("Pilot.YearState.Active"),
                SchoolYearState.Closed => _localizer.GetString("Pilot.YearState.Closed"),
                SchoolYearState.Reopened => _localizer.GetString("Pilot.YearState.Reopened"),
                _ => null,
            };
        }
    }

    public bool IsBackingUp
    {
        get => _isBackingUp;
        private set
        {
            if (SetProperty(ref _isBackingUp, value))
            {
                BackupCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string BackupButtonLabel => _localizer.GetString("Backup.ExportButton");

    public string BackupButtonTooltip => _localizer.GetString("Backup.ExportTooltip");

    public IAsyncRelayCommand BackupCommand { get; }

    public IAsyncRelayCommand LogoutCommand { get; }

    public IAsyncRelayCommand RefreshPilotConfigCommand { get; }

    public event Action? LogoutCompleted;

    public string ToggleSidebarLabel => _localizer.GetString("Nav.ToggleSidebar");

    public IRelayCommand ToggleSidebarCommand { get; }

    public IRelayCommand<SidebarGroup?> GroupCommand { get; }

    public ObservableCollection<CycleOption> CycleOptions { get; }

    public ObservableCollection<string> SchoolYearOptions { get; }

    public CycleOption? SelectedCycle
    {
        get => _selectedCycle;
        set => SetProperty(ref _selectedCycle, value);
    }

    public string? SelectedSchoolYear
    {
        get => _selectedSchoolYear;
        set
        {
            if (SetProperty(ref _selectedSchoolYear, value))
            {
                OnPropertyChanged(nameof(SelectedSchoolYearStateText));
            }
        }
    }

    public string SwitcherLabel => _localizer.GetString("Switcher.Label");

    public string SchoolYearLabel => _localizer.GetString("Switcher.SchoolYearLabel");
    public string EducationCycleLabel => _localizer.GetString("Switcher.EducationCycleLabel");

    public ObservableCollection<ToastItem> Toasts { get; }

    public IDocumentPreviewPresentation? DocumentPreview { get; }

    public IAsyncRelayCommand<string> NavigateCommand { get; }

    public IAsyncRelayCommand<string> SwitchCycleCommand { get; }

    public IAsyncRelayCommand<string> SwitchSchoolYearCommand { get; }

    public IAsyncRelayCommand<PageActivationRequest> ActivatePageCommand { get; }

    public IAsyncRelayCommand RefreshSchoolYearsCommand { get; }
    public IAsyncRelayCommand RetryDestinationRefreshCommand { get; }

    public IRelayCommand ToggleThemeCommand { get; }
    public IRelayCommand<string> SelectPaletteCommand { get; }

    public bool IsClassicPalette => _themes.Palette == AppPalette.Classic;
    public bool IsBluePalette => _themes.Palette == AppPalette.Blue;
    public bool IsAtlasPalette => _themes.Palette == AppPalette.Atlas;
    public bool IsPlumPalette => _themes.Palette == AppPalette.Plum;

    public IRelayCommand SelectEyeCareThemeCommand { get; }

    public IRelayCommand SelectWarmDarkThemeCommand { get; }

    public IRelayCommand SelectStandardThemeCommand { get; }

    public bool IsEyeCareTheme => _themes.Current == AppTheme.Light;

    public bool IsWarmDarkTheme => _themes.Current == AppTheme.Dark;

    public bool IsStandardTheme => _themes.Current == AppTheme.Standard;

    private void NotifyThemeChanged()
    {
        OnPropertyChanged(nameof(ThemeGlyph));
        OnPropertyChanged(nameof(IsClassicPalette));
        OnPropertyChanged(nameof(IsBluePalette));
        OnPropertyChanged(nameof(IsAtlasPalette));
        OnPropertyChanged(nameof(IsPlumPalette));
        OnPropertyChanged(nameof(IsEyeCareTheme));
        OnPropertyChanged(nameof(IsWarmDarkTheme));
        OnPropertyChanged(nameof(IsStandardTheme));
    }

    public string ThemeGlyph => IsWarmDarkTheme ? Icons.Theme : Icons.Moon;

    internal ThemeManager Themes => _themes;

    public IRelayCommand<ToastItem?> DismissToastCommand { get; }

    public object? CurrentContent
    {
        get => _currentContent;
        private set => SetProperty(ref _currentContent, value);
    }

    public bool IsPageInteractionEnabled => !_isPageInteractionSuspended && !DestinationRefreshPending;

    public bool DestinationRefreshPending
    {
        get => _destinationRefreshPending;
        private set
        {
            if (SetProperty(ref _destinationRefreshPending, value))
            {
                OnPropertyChanged(nameof(IsPageInteractionEnabled));
                RetryDestinationRefreshCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string? CurrentPageId
    {
        get => _currentPageId;
        private set => SetProperty(ref _currentPageId, value);
    }

    public StageSwitcherState SwitcherState
    {
        get => _switcherState;
        private set => SetProperty(ref _switcherState, value);
    }

    public string Role
    {
        get => _role;
        set
        {
            if (SetProperty(ref _role, PageRegistry.ResolveRole(value)))
            {
                RebuildSidebar();
                OnPropertyChanged(nameof(CanBackup));
                BackupCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public async Task LoadCyclesAsync(CancellationToken ct = default)
    {
        _isLoadingSwitchers = true;
        try
        {
            if (_cycles is null)
            {
                CycleOptions.Clear();
                SelectedCycle = null;
                SwitcherState = StageSwitcherState.Hidden;
                return;
            }

            var cycles = await _cycles.ListAsync(ct).ConfigureAwait(true);
            string? active = await _cycles.GetActiveAsync(ct).ConfigureAwait(true);
            var (state, options) = StageSwitcher.Build(cycles, active, _localizer.GetString);
            if (!CycleOptions.SequenceEqual(options))
            {
                // Clear SelectedCycle before resetting the collection so WPF's OneWay
                // SelectedItem binding re-syncs even when the active cycle matches the
                // previous one by record equality.
                SelectedCycle = null;
                CycleOptions.Clear();
                foreach (var option in options)
                {
                    CycleOptions.Add(option);
                }
            }

            SelectedCycle = options.FirstOrDefault(o => o.IsSelected);
            OnPropertyChanged(nameof(SelectedCycle));
            SwitcherState = state;
        }
        finally
        {
            _isLoadingSwitchers = false;
        }
    }

    public async Task SwitchCycleAsync(string cycleCode, CancellationToken ct = default)
    {
        if (_isLoadingSwitchers || _cycles is null)
        {
            return;
        }

        string? current = await _cycles.GetActiveAsync(ct).ConfigureAwait(true);
        if (string.Equals(current, cycleCode, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // The session-owned destination operation runs the dirty-page prompt once;
        // on rejection or cancellation the selectors are reset to the published
        // destination inside SwitchDestinationCoreAsync.
        await SwitchDestinationAsync(null, cycleCode, ct).ConfigureAwait(true);
    }

    /// <summary>
    /// One-click switch for the import center: the session-owned destination
    /// operation validates the target, runs the dirty-page guard once, prepares
    /// while the old destination stays published, then publishes the pair once;
    /// the shell closes the old document preview at publication, reloads the
    /// selectors and refreshes the current page exactly once. Returns false when
    /// the switch did not apply.
    /// </summary>
    public async Task<bool> SwitchDestinationAsync(
        string? schoolYear, string? cycleCode, CancellationToken ct = default)
    {
        DestinationSwitchOutcome outcome = await SwitchDestinationCoreAsync(schoolYear, cycleCode, ct)
            .ConfigureAwait(true);
        return outcome.Status is DestinationSwitchStatus.Applied
            or DestinationSwitchStatus.Unchanged
            or DestinationSwitchStatus.RefreshFailed;
    }

    private async Task<DestinationSwitchOutcome> SwitchDestinationCoreAsync(
        string? schoolYear, string? cycleCode, CancellationToken ct)
    {
        IDestinationSwitchCoordinator? coordinator = _destinationCoordinator;
        if (coordinator is null)
        {
            return new DestinationSwitchOutcome(DestinationSwitchStatus.Unchanged);
        }

        if (_isLoadingSwitchers)
        {
            return new DestinationSwitchOutcome(DestinationSwitchStatus.Cancelled);
        }

        // Serialize switches through the shell so a late completion cannot restore
        // older selector or page state over a newer switch.
        try
        {
            await _switchGate.WaitAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await ResetSelectorsToCurrentAsync(CancellationToken.None).ConfigureAwait(true);
            return new DestinationSwitchOutcome(DestinationSwitchStatus.Cancelled);
        }
        try
        {
            var target = new SessionDestination(schoolYear, cycleCode);
            _isSwitchingSchoolYear = true;
            DestinationSwitchOutcome outcome;
            try
            {
                outcome = await coordinator.SwitchDestinationAsync(
                    target, ConfirmLeaveForDestinationAsync, ct).ConfigureAwait(true);
            }
            finally
            {
                _isSwitchingSchoolYear = false;
            }

            if (outcome.Status != DestinationSwitchStatus.Applied)
            {
                // Unchanged, rejected, cancelled or preparation failure: keep the
                // original destination, selectors and page.
                if (outcome.Status != DestinationSwitchStatus.Unchanged)
                {
                    await ResetSelectorsToCurrentAsync(CancellationToken.None).ConfigureAwait(true);
                    if (outcome.Status == DestinationSwitchStatus.PreparationFailed && outcome.Error is not null)
                    {
                        ReportError(outcome.Error);
                    }
                }

                return outcome;
            }

            // Publication happened: close the old document preview, then reconcile
            // selectors and the route with the session lifetime so caller
            // cancellation after publication cannot leave stale UI state.
            DocumentPreview?.BeginClose();
            try
            {
                await ReconcileDestinationAsync(CancellationToken.None).ConfigureAwait(true);
                return outcome;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await ResetSelectorsToCurrentAsync(CancellationToken.None).ConfigureAwait(true);
                DestinationRefreshPending = true;
                ReportError(ex);
                return outcome with
                {
                    Status = DestinationSwitchStatus.RefreshFailed,
                    ReasonCode = "PAGE_REFRESH_FAILED",
                };
            }
        }
        finally
        {
            SuspendPageInteraction(false);
            _switchGate.Release();
        }
    }

    private async Task<bool> ConfirmLeaveForDestinationAsync(CancellationToken ct)
    {
        bool canLeave = await _navigation.CanLeaveAsync(ct).ConfigureAwait(true);
        if (canLeave)
        {
            SuspendPageInteraction(true);
        }

        return canLeave;
    }

    private void SuspendPageInteraction(bool suspended)
    {
        _isPageInteractionSuspended = suspended;
        OnPropertyChanged(nameof(IsPageInteractionEnabled));
    }

    private async Task RetryDestinationRefreshAsync(CancellationToken ct)
    {
        await _switchGate.WaitAsync(ct).ConfigureAwait(true);
        try
        {
            if (DestinationRefreshPending)
            {
                await ReconcileDestinationAsync(ct).ConfigureAwait(true);
            }
        }
        finally
        {
            _switchGate.Release();
        }
    }

    private async Task ReconcileDestinationAsync(CancellationToken ct)
    {
        await LoadSchoolYearsAsync(ct).ConfigureAwait(true);
        await LoadCyclesAsync(ct).ConfigureAwait(true);
        await RefreshCurrentPageAsync(ct).ConfigureAwait(true);
        DestinationRefreshPending = false;
    }

    private async Task ResetSelectorsToCurrentAsync(CancellationToken ct)
    {
        bool previousLoading = _isLoadingSwitchers;
        _isLoadingSwitchers = true;
        try
        {
            if (_schoolYears is not null)
            {
                SelectedSchoolYear = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true);
                OnPropertyChanged(nameof(SelectedSchoolYear));
            }

            if (_cycles is not null)
            {
                string? active = await _cycles.GetActiveAsync(ct).ConfigureAwait(true);
                SelectedCycle = CycleOptions.FirstOrDefault(option =>
                        string.Equals(option.CycleCode, active, StringComparison.OrdinalIgnoreCase))
                    ?? CycleOptions.FirstOrDefault(option => option.IsSelected);
                OnPropertyChanged(nameof(SelectedCycle));
            }
        }
        finally
        {
            _isLoadingSwitchers = previousLoading;
        }
    }

    public async Task LoadSchoolYearsAsync(CancellationToken ct = default)
    {
        _isLoadingSwitchers = true;
        try
        {
            if (_schoolYears is null)
            {
                SchoolYearOptions.Clear();
                SelectedSchoolYear = null;
                return;
            }

            IReadOnlyList<string> years = await _schoolYears.ListAsync(ct).ConfigureAwait(true);
            string? active = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true);
            if (!SchoolYearOptions.SequenceEqual(years, StringComparer.Ordinal))
            {
                // Clear SelectedSchoolYear before resetting the collection so WPF's OneWay
                // SelectedItem binding re-syncs even when the active school year is unchanged.
                SelectedSchoolYear = null;
                SchoolYearOptions.Clear();
                foreach (string year in years)
                {
                    SchoolYearOptions.Add(year);
                }
            }

            SelectedSchoolYear = active;
            OnPropertyChanged(nameof(SelectedSchoolYear));
            OnPropertyChanged(nameof(SelectedSchoolYearStateText));
        }
        finally
        {
            _isLoadingSwitchers = false;
        }
    }

    public async Task SwitchSchoolYearAsync(string schoolYear, CancellationToken ct = default)
    {
        if (_isLoadingSwitchers || _schoolYears is null || string.IsNullOrWhiteSpace(schoolYear))
        {
            return;
        }

        string? current = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true);
        if (string.Equals(current, schoolYear, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // Nothing changes when the user keeps the dirty page: not the session,
        // not the persisted identity year, not the page. On failure the selectors
        // are reset to the published destination inside SwitchDestinationCoreAsync.
        await SwitchDestinationAsync(schoolYear, null, ct).ConfigureAwait(true);
    }

    /// <summary>Opens the start page after login (home, or the first page the role may see).</summary>
    public Task NavigateHomeAsync(CancellationToken ct = default)
    {
        HashSet<string> registered = RegisteredIds();
        List<string> allowed = _registry.GetAllowedPages(Role)
            .Where(id => registered.Contains(id) && IsPageAvailable(id))
            .ToList();
        string? start = allowed.Contains(SidebarMenu.HomePageId, StringComparer.OrdinalIgnoreCase)
            ? SidebarMenu.HomePageId
            : allowed.Count > 0 ? allowed[0] : null;
        return start is null ? Task.CompletedTask : NavigateAsync(start, "home", ct);
    }

    private async Task RefreshCurrentPageAsync(CancellationToken ct = default)
    {
        // Hard barrier like the Electron reload: refresh the current page so a fresh
        // view-model is built for the new year/cycle. The old content stays on screen
        // until the new one replaces it. The caller already passed CanLeaveAsync, so
        // go straight to navigation instead of asking the dirty page a second time.
        if (CurrentPageId is not null && !await _navigation.RefreshAfterLeaveAsync(ct).ConfigureAwait(true))
        {
            throw new InvalidOperationException("The current page could not be refreshed for the selected destination.");
        }
    }

    public override void Dispose()
    {
        _pilotConnectionLifetime?.Cancel();
        _pilotConnectionLifetime?.Dispose();
        _pilotConnectionLifetime = null;
        _navigation.Navigated -= OnNavigated;
        _messages.ToastRaised -= OnToastRaised;
        if (_schoolYears is not null)
        {
            _schoolYears.ActiveYearChanged -= OnActiveSchoolYearChanged;
        }

        if (_pilotSession is not null)
        {
            _pilotSession.StateChanged -= OnPilotStateChanged;
            _pilotSession.ConfigVersionChanged -= OnPilotConfigVersionChanged;
            _pilotSession.SessionExpired -= OnPilotSessionExpired;
        }

        foreach (ITimer timer in _toastTimers.Values)
        {
            timer.Dispose();
        }

        _toastTimers.Clear();
        _activationCts?.Cancel();
        _activationCts?.Dispose();
        _activationCts = null;
        _switchGate.Dispose();
        base.Dispose();
    }

    private void OnActiveSchoolYearChanged(string newYear)
    {
        if (_isSwitchingSchoolYear)
        {
            return;
        }

        RefreshSchoolYearsCommand.Execute(null);
    }

    /// <summary>
    /// D-RF8: page loading is normal database work and takes the shared side.
    /// A failure of a page that navigation already superseded is dropped: the
    /// user has moved on, so an error toast about the old page would be wrong.
    /// </summary>
    private async Task ActivatePageAsync(PageActivationRequest request)
    {
        // Opt-in timing only; outcomes mirror the existing control flow exactly
        // (cancelled is swallowed, failures rethrow through the finally marker).
        string? perfPageId = CurrentPageId;
        long perfStartedAt = PerformanceMarkers.GetTimestamp();
        long perfInnerStartedAt = 0;
        string perfOutcome = "completed";
        try
        {
            if (System.Windows.Application.Current?.Dispatcher is { HasShutdownStarted: false } appDispatcher
                && appDispatcher.CheckAccess())
            {
                await Dispatcher.Yield(DispatcherPriority.Background);
            }

            request.Token.ThrowIfCancellationRequested();
            perfInnerStartedAt = PerformanceMarkers.GetTimestamp();
            if (_databaseLifecycle is null)
            {
                await request.Page.ActivateAsync(request.Token).ConfigureAwait(true);
            }
            else
            {
                await _databaseLifecycle.RunSharedAsync(
                    token => request.Page.ActivateAsync(token), request.Token).ConfigureAwait(true);
            }
        }
        catch (Exception) when (request.Token.IsCancellationRequested)
        {
            perfOutcome = "cancelled";
            // Superseded navigation: the page is no longer on screen.
        }
        catch (Exception)
        {
            perfOutcome = "failed";
            throw;
        }
        finally
        {
            PerformanceMarkers.ActivationCompleted(
                perfPageId,
                request.Page.GetType().Name,
                perfOutcome,
                perfStartedAt,
                perfInnerStartedAt);
        }
    }

    private Task<bool> NavigateAsync(string? pageId, string source = "navigate", CancellationToken ct = default)
    {
        if (PerformanceMarkers.Enabled)
        {
            _perfNavigationPageId = pageId;
            _perfNavigationRequestedAt = PerformanceMarkers.NavigationRequested(pageId, source);
            PerformanceMarkers.SetStage(pageId);
        }

        return _navigation.NavigateAsync(pageId ?? string.Empty, ct);
    }

    private void OnNavigated(object? sender, string pageId)
    {
        if (DocumentPreview is { IsPreviewVisible: true } preview)
        {
            preview.BeginClose();
        }
        // Cancel before starting the next page so exactly one activation at a
        // time owns the shell's navigation token.
        _activationCts?.Cancel();
        _activationCts?.Dispose();
        _activationCts = new CancellationTokenSource();
        CurrentPageId = pageId;
        UpdateActiveItem();
        CurrentContent = _navigation.CurrentViewModel;
        DestinationRefreshPending = false;
        PerformanceMarkers.SetStage(pageId);
        PostPerfViewTurnMarker(pageId, _activationCts.Token);
        if (CurrentContent is IPageActivation page)
        {
            ActivatePageCommand.Execute(new PageActivationRequest(page, _activationCts.Token));
        }
    }

    /// <summary>
    /// Opt-in only: posts a Background-priority callback so its execution
    /// proves the assigned view passed a render turn. The request timestamp is
    /// consumed once; refreshes (which never pass NavigateAsync) skip it.
    /// </summary>
    private void PostPerfViewTurnMarker(string pageId, CancellationToken activationToken)
    {
        if (!PerformanceMarkers.Enabled || _perfNavigationRequestedAt <= 0
            || !string.Equals(_perfNavigationPageId, pageId, StringComparison.OrdinalIgnoreCase))
        {
            _perfNavigationRequestedAt = 0;
            _perfNavigationPageId = null;
            return;
        }

        long requestedAt = _perfNavigationRequestedAt;
        _perfNavigationRequestedAt = 0;
        _perfNavigationPageId = null;
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted)
        {
            return;
        }

        try
        {
            dispatcher.BeginInvoke(
                DispatcherPriority.Background,
                new Action(() =>
                {
                    if (!activationToken.IsCancellationRequested)
                    {
                        PerformanceMarkers.ViewTurnCompleted(pageId, requestedAt);
                    }
                }));
        }
        catch (InvalidOperationException)
        {
            // Dispatcher already shut down (tests/teardown); marker is optional.
        }
    }

    private void OnToastRaised(object? sender, (string Message, MessageSeverity Severity) toast)
    {
        if (toast.Message.StartsWith("DONE:", StringComparison.Ordinal))
        {
            string done = toast.Message[5..];
            var existing = Toasts.FirstOrDefault(t => t.Message == done);
            if (existing is not null)
            {
                DismissToast(existing);
            }

            return;
        }

        var item = new ToastItem(toast.Message, toast.Severity);
        Toasts.Add(item);
        while (Toasts.Count > 5)
        {
            ToastItem victim = Toasts.FirstOrDefault(
                    static t => t.Severity is MessageSeverity.Info or MessageSeverity.Success)
                ?? Toasts[0];
            DismissToast(victim);
        }

        // Info and Success confirmations are transient; warnings stay until dismissed.
        if (toast.Severity is MessageSeverity.Info or MessageSeverity.Success)
        {
            _toastTimers[item] = _timeProvider.CreateTimer(
                _ => DismissDueToast(item),
                state: null,
                dueTime: TimeSpan.FromSeconds(5),
                period: Timeout.InfiniteTimeSpan);
        }
    }

    private void DismissDueToast(ToastItem toast)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            DismissToast(toast);
            return;
        }

        dispatcher.BeginInvoke(new Action(() => DismissToast(toast)));
    }

    private void DismissToast(ToastItem? toast)
    {
        if (toast is null)
        {
            return;
        }

        if (_toastTimers.Remove(toast, out ITimer? timer))
        {
            timer.Dispose();
        }

        Toasts.Remove(toast);
    }

    private HashSet<string> RegisteredIds() =>
        new(_navigation.RegisteredPageIds, StringComparer.OrdinalIgnoreCase);

    private bool IsPageAvailable(string pageId) =>
        PageRegistrations.IsPageAvailable(pageId, _availability)
        && _availability.IsPageAvailable(pageId);

    private void RebuildSidebar()
    {
        Groups.Clear();
        // H1: the registry matrix contains page ids with no shipped view; the
        // sidebar only lists ids that can actually navigate. D-RF1 additionally
        // hides pages whose required module port is still unavailable.
        HashSet<string> registered = RegisteredIds();
        List<string> allowed = _registry.GetAllowedPages(Role)
            .Where(id => registered.Contains(id) && IsPageAvailable(id))
            .ToList();

        if (allowed.Contains(SidebarMenu.HomePageId, StringComparer.OrdinalIgnoreCase))
        {
            Groups.Add(new SidebarGroup(
                "home",
                SidebarMenu.HomeGlyph,
                _localizer.GetString("Nav.group.home"),
                _localizer.GetString("Nav.group.home.short"),
                [new SidebarItem(SidebarMenu.HomePageId, _localizer.GetString("Nav.group.home"))],
                isDirect: true));
        }

        foreach (SidebarSection section in SidebarMenu.Build(allowed))
        {
            Groups.Add(new SidebarGroup(
                section.Id,
                section.Glyph,
                _localizer.GetString($"Nav.group.{section.Id}"),
                _localizer.GetString($"Nav.group.{section.Id}.short"),
                [.. section.PageIds.Select(id => new SidebarItem(id, _localizer.GetString($"Nav.{id}")))]));
        }

        UpdateActiveItem();
    }

    /// <summary>Marks the current page and opens its section (accordion: one open at a time).</summary>
    private void UpdateActiveItem()
    {
        foreach (SidebarGroup group in Groups)
        {
            bool hasActive = false;
            foreach (SidebarItem item in group.Items)
            {
                item.IsActive = string.Equals(item.PageId, CurrentPageId, StringComparison.OrdinalIgnoreCase);
                hasActive |= item.IsActive;
            }

            group.HasActive = hasActive;
        }

        SidebarGroup? active = Groups.FirstOrDefault(g => g.HasActive && !g.IsDirect);
        if (active is not null)
        {
            ExpandOnly(active);
        }
    }

    private void OnGroupInvoked(SidebarGroup? group)
    {
        if (group is null)
        {
            return;
        }

        if (group.IsDirect)
        {
            NavigateCommand.Execute(group.Items[0].PageId);
            return;
        }

        if (IsSidebarCollapsed)
        {
            // Icon rail: first click widens the sidebar and opens that section.
            IsSidebarCollapsed = false;
            ExpandOnly(group);
            return;
        }

        if (group.IsExpanded)
        {
            group.IsExpanded = false;
        }
        else
        {
            ExpandOnly(group);
        }
    }

    private void ExpandOnly(SidebarGroup target)
    {
        foreach (SidebarGroup group in Groups)
        {
            group.IsExpanded = ReferenceEquals(group, target);
        }
    }

    private async Task ExportBackupAsync(CancellationToken ct)
    {
        if (!CanBackup || _backupService is null)
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        }

        string? folder = (_backupFolderPicker ?? PickBackupFolder)();
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        string inProgress = _localizer.GetString("Backup.ExportInProgress");
        IsBackingUp = true;
        _messages.Toast(inProgress, MessageSeverity.Info);
        try
        {
            BackupManifest manifest = await Task.Run(
                () => _backupService.ExportBackupAsync(folder, ct),
                ct).ConfigureAwait(true);
            _messages.Toast(
                _localizer.GetString("Backup.ExportSucceeded", manifest.FileName),
                MessageSeverity.Success);
        }
        finally
        {
            _messages.Toast("DONE:" + inProgress, MessageSeverity.Info);
            IsBackingUp = false;
        }
    }

    private string? PickBackupFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = _localizer.GetString("Backup.PickFolderTitle"),
            Multiselect = false,
        };

        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    private async Task LogoutAsync(CancellationToken ct)
    {
        if (!IsPilotMode || _pilotSession is null)
        {
            return;
        }

        if (!await _navigation.CanLeaveAsync(ct).ConfigureAwait(true))
        {
            return;
        }

        DocumentPreview?.BeginClose();
        await _pilotSession.LogoutAsync(ct).ConfigureAwait(true);
        LogoutCompleted?.Invoke();
    }

    private void OnPilotStateChanged()
    {
        RunOnDispatcher(() =>
        {
            OnPropertyChanged(nameof(CanLogout));
            OnPropertyChanged(nameof(SchoolName));
            OnPropertyChanged(nameof(SchoolSubtitle));
            OnPropertyChanged(nameof(SelectedSchoolYearStateText));
            LogoutCommand.NotifyCanExecuteChanged();
        });
    }

    private void OnPilotConfigVersionChanged(long _)
    {
        RunOnDispatcher(() =>
        {
            if (IsPilotMode && _pilotSession is { IsAuthenticated: true })
            {
                RefreshPilotConfigCommand.Execute(null);
            }
        });
    }

    private void OnPilotSessionExpired()
    {
        RunOnDispatcher(() =>
        {
            _messages.Toast(_localizer.GetString("Pilot.SessionExpired"), MessageSeverity.Warning);
            LogoutCompleted?.Invoke();
        });
    }

    private async Task RefreshPilotConfigAsync(CancellationToken ct)
    {
        if (!IsPilotMode || _pilotSession is not { IsAuthenticated: true })
        {
            return;
        }

        await _switchGate.WaitAsync(ct).ConfigureAwait(true);
        try
        {
            long version;
            do
            {
                version = _pilotSession.LastConfigVersion;
                await ApplyPilotConfigAsync(ct).ConfigureAwait(true);
            }
            while (_pilotSession.IsAuthenticated && version < _pilotSession.LastConfigVersion);
        }
        finally
        {
            _switchGate.Release();
        }
    }

    private async Task ApplyPilotConfigAsync(CancellationToken ct)
    {
        if (_pilotSession is not { IsAuthenticated: true })
        {
            return;
        }

        string? previousCycle = _appSession?.ActiveCycle;
        await _pilotSession.RefreshMeAsync(ct).ConfigureAwait(true);
        _appSession?.RefreshCycleCatalog();
        await _pilotSession.RefreshBootstrapAsync(ct).ConfigureAwait(true);
        await _registry.LoadOverridesAsync(ct).ConfigureAwait(true);
        if (_schoolCalendar is not null)
        {
            await _schoolCalendar.RefreshAsync(ct).ConfigureAwait(true);
        }

        string refreshedRole = _pilotSession.SessionInfo?.Role ?? Role;
        if (!string.Equals(PageRegistry.ResolveRole(refreshedRole), Role, StringComparison.OrdinalIgnoreCase))
        {
            Role = refreshedRole;
        }
        else
        {
            RebuildSidebar();
        }

        await LoadCyclesAsync(ct).ConfigureAwait(true);
        await LoadSchoolYearsAsync(ct).ConfigureAwait(true);

        if (previousCycle != _appSession?.ActiveCycle
            || CurrentPageId is not null
            && (!_registry.CanAccess(Role, CurrentPageId) || !IsPageAvailable(CurrentPageId)))
        {
            _navigation.ResetSession();
            CurrentContent = null;
            CurrentPageId = null;
            if (_appSession?.ActiveCycle is not null)
            {
                await NavigateHomeAsync(ct).ConfigureAwait(true);
            }
        }
        else if (CurrentContent is Absences.DailyAbsencesViewModel absences)
        {
            absences.RefreshWriteAccess();
        }
    }

    private static void RunOnDispatcher(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
            return;
        }

        if (!dispatcher.HasShutdownStarted)
        {
            dispatcher.BeginInvoke(action);
        }
    }
}
