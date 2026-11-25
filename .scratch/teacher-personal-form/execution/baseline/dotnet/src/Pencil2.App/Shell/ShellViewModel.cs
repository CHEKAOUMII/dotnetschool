// Shell view-model: sidebar items (role-filtered by PageRegistry), top-bar
// stage switcher, theme toggle, toast area. ViewModels register their page
// factories with INavigationService at module startup.
using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Documents;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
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
    private readonly Dictionary<ToastItem, ITimer> _toastTimers = [];
    private CancellationTokenSource? _activationCts;
    private string _role;
    private object? _currentContent;
    private string? _currentPageId;
    private StageSwitcherState _switcherState;
    private bool _isSidebarCollapsed;
    private bool _isShutdownBusy;
    private bool _isLoadingSwitchers;
    private bool _isSwitchingSchoolYear;
    private string? _selectedSchoolYear;
    private CycleOption? _selectedCycle;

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
        string role = "viewer",
        TimeProvider? timeProvider = null,
        DatabaseLifecycle? databaseLifecycle = null,
        IDocumentPreviewPresentation? documentPreview = null)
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
        _timeProvider = timeProvider ?? TimeProvider.System;
        _databaseLifecycle = databaseLifecycle;
        DocumentPreview = documentPreview;
        _role = PageRegistry.ResolveRole(role);

        Groups = [];
        CycleOptions = [];
        SchoolYearOptions = [];
        Toasts = [];
        NavigateCommand = GuardedCommand<string>((pageId, ct) => NavigateAsync(pageId, ct));
        SwitchCycleCommand = GuardedCommand<string>((cycle, ct) => SwitchCycleAsync(cycle, ct));
        SwitchSchoolYearCommand = GuardedCommand<string>((year, ct) => SwitchSchoolYearAsync(year, ct));
        ActivatePageCommand = GuardedCommand<PageActivationRequest>(
            (request, _) => ActivatePageAsync(request),
            options: AsyncRelayCommandOptions.AllowConcurrentExecutions);
        RefreshSchoolYearsCommand = GuardedCommand(ct => LoadSchoolYearsAsync(ct));
        ToggleThemeCommand = GuardedSyncCommand(() =>
        {
            _themes.Toggle();
            OnPropertyChanged(nameof(ThemeGlyph));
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

        RebuildSidebar();
    }

    /// <summary>Home entry followed by the role-filtered accordion sections.</summary>
    public ObservableCollection<SidebarGroup> Groups { get; }

    public const double SidebarExpandedWidth = 230;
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
        set => SetProperty(ref _isShutdownBusy, value);
    }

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
        set => SetProperty(ref _selectedSchoolYear, value);
    }

    public string SwitcherLabel => _localizer.GetString("Switcher.Label");

    public string SchoolYearLabel => _localizer.GetString("Switcher.SchoolYearLabel");

    public ObservableCollection<ToastItem> Toasts { get; }

    public IDocumentPreviewPresentation? DocumentPreview { get; }

    public IAsyncRelayCommand<string> NavigateCommand { get; }

    public IAsyncRelayCommand<string> SwitchCycleCommand { get; }

    public IAsyncRelayCommand<string> SwitchSchoolYearCommand { get; }

    public IAsyncRelayCommand<PageActivationRequest> ActivatePageCommand { get; }

    public IAsyncRelayCommand RefreshSchoolYearsCommand { get; }

    public IRelayCommand ToggleThemeCommand { get; }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "WPF binding target")]
    public string ThemeGlyph => Icons.Theme;

    internal ThemeManager Themes => _themes;

    public IRelayCommand<ToastItem?> DismissToastCommand { get; }

    public object? CurrentContent
    {
        get => _currentContent;
        private set => SetProperty(ref _currentContent, value);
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
            }
        }
    }

    public async Task LoadCyclesAsync(CancellationToken ct = default)
    {
        _isLoadingSwitchers = true;
        try
        {
            CycleOptions.Clear();
            SelectedCycle = null;
            if (_cycles is null)
            {
                SwitcherState = StageSwitcherState.Hidden;
                return;
            }

            var cycles = await _cycles.ListAsync(ct).ConfigureAwait(true);
            string? active = await _cycles.GetActiveAsync(ct).ConfigureAwait(true);
            var (state, options) = StageSwitcher.Build(cycles, active, _localizer.GetString);
            foreach (var option in options)
            {
                CycleOptions.Add(option);
            }

            SelectedCycle = options.FirstOrDefault(o => o.IsSelected);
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

        if (await SwitchDestinationAsync(null, cycleCode, ct).ConfigureAwait(true))
        {
            return;
        }

        // The ComboBox already moved its selection; put it back without touching
        // the session, the persisted identity or the current page.
        SelectedCycle = CycleOptions.FirstOrDefault(option =>
                string.Equals(option.CycleCode, current, StringComparison.OrdinalIgnoreCase))
            ?? CycleOptions.FirstOrDefault(option => option.IsSelected);
    }

    /// <summary>
    /// One-click switch for the import center: the dirty-page guard runs once, then
    /// the year and/or cycle are changed through the session providers, the option
    /// lists reload and the current page is navigated exactly once.
    /// </summary>
    public async Task<bool> SwitchDestinationAsync(
        string? schoolYear, string? cycleCode, CancellationToken ct = default)
    {
        if (_isLoadingSwitchers)
        {
            return false;
        }

        string? targetYear = string.IsNullOrWhiteSpace(schoolYear) ? null : schoolYear.Trim();
        string? targetCycle = string.IsNullOrWhiteSpace(cycleCode) ? null : cycleCode.Trim();

        string? currentYear = _schoolYears is null
            ? null
            : await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true);
        string? currentCycle = _cycles is null
            ? null
            : await _cycles.GetActiveAsync(ct).ConfigureAwait(true);

        bool changeYear = targetYear is not null
            && _schoolYears is not null
            && !string.Equals(currentYear, targetYear, StringComparison.OrdinalIgnoreCase);
        bool changeCycle = targetCycle is not null
            && _cycles is not null
            && !string.Equals(currentCycle, targetCycle, StringComparison.OrdinalIgnoreCase);
        if (!changeYear && !changeCycle)
        {
            return true;
        }

        if (!await _navigation.CanLeaveAsync(ct).ConfigureAwait(true))
        {
            return false;
        }

        DocumentPreview?.BeginClose();

        if (changeYear)
        {
            // SetActiveAsync raises ActiveYearChanged; the shell reloads the list
            // itself below, so the event-driven reload is suppressed here to
            // avoid two overlapping LoadSchoolYearsAsync runs.
            _isSwitchingSchoolYear = true;
            try
            {
                await _schoolYears!.SetActiveAsync(targetYear!, ct).ConfigureAwait(true);
            }
            finally
            {
                _isSwitchingSchoolYear = false;
            }
        }

        if (changeCycle)
        {
            await _cycles!.SetActiveAsync(targetCycle!, ct).ConfigureAwait(true);
        }

        await LoadSchoolYearsAsync(ct).ConfigureAwait(true);
        await LoadCyclesAsync(ct).ConfigureAwait(true);
        await RefreshCurrentPageAsync(ct).ConfigureAwait(true);
        return true;
    }

    public async Task LoadSchoolYearsAsync(CancellationToken ct = default)
    {
        _isLoadingSwitchers = true;
        try
        {
            SchoolYearOptions.Clear();
            SelectedSchoolYear = null;
            if (_schoolYears is null)
            {
                return;
            }

            IReadOnlyList<string> years = await _schoolYears.ListAsync(ct).ConfigureAwait(true);
            string? active = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true);
            foreach (string year in years)
            {
                SchoolYearOptions.Add(year);
            }

            SelectedSchoolYear = active;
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

        if (await SwitchDestinationAsync(schoolYear, null, ct).ConfigureAwait(true))
        {
            return;
        }

        // Nothing changes when the user keeps the dirty page: not the session,
        // not the persisted identity year, not the page.
        SelectedSchoolYear = current;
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
        return start is null ? Task.CompletedTask : NavigateAsync(start, ct);
    }

    private async Task RefreshCurrentPageAsync(CancellationToken ct = default)
    {
        // Hard barrier like the Electron reload: refresh the current page so a fresh
        // view-model is built for the new year/cycle. The old content stays on screen
        // until the new one replaces it. The caller already passed CanLeaveAsync, so
        // go straight to navigation instead of asking the dirty page a second time.
        if (CurrentPageId is not null)
        {
            await _navigation.RefreshAsync(ct).ConfigureAwait(true);
        }
    }

    public override void Dispose()
    {
        _navigation.Navigated -= OnNavigated;
        _messages.ToastRaised -= OnToastRaised;
        if (_schoolYears is not null)
        {
            _schoolYears.ActiveYearChanged -= OnActiveSchoolYearChanged;
        }

        foreach (ITimer timer in _toastTimers.Values)
        {
            timer.Dispose();
        }

        _toastTimers.Clear();
        _activationCts?.Cancel();
        _activationCts?.Dispose();
        _activationCts = null;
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
        try
        {
            if (SynchronizationContext.Current is DispatcherSynchronizationContext)
            {
                await Dispatcher.Yield(DispatcherPriority.Background);
            }

            request.Token.ThrowIfCancellationRequested();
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
            // Superseded navigation: the page is no longer on screen.
        }
    }

    private async Task NavigateAsync(string? pageId, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(pageId) || !_registry.CanAccess(Role, pageId))
        {
            _messages.Toast(_localizer.GetString("Nav.AccessDenied"), MessageSeverity.Warning);
            return;
        }

        string id = PageRegistry.NormalizePageId(pageId);
        if (!IsPageAvailable(id))
        {
            _messages.Toast(_localizer.GetString("Nav.PageUnavailable"), MessageSeverity.Warning);
            return;
        }

        if (!await _navigation.CanNavigateToAsync(id, ct).ConfigureAwait(true))
        {
            return;
        }

        bool navigated = await _navigation.NavigateAsync(id, ct).ConfigureAwait(true);
        if (navigated)
        {
            DocumentPreview?.BeginClose();
        }
        if (!navigated && !RegisteredIds().Contains(id))
        {
            // H1: ids without a registered factory used to fail silently.
            _messages.Toast(_localizer.GetString("Nav.PageUnavailable"), MessageSeverity.Warning);
        }
    }

    private void OnNavigated(object? sender, string pageId)
    {
        DocumentPreview?.BeginClose();
        // Cancel before starting the next page so exactly one activation at a
        // time owns the shell's navigation token.
        _activationCts?.Cancel();
        _activationCts?.Dispose();
        _activationCts = new CancellationTokenSource();
        CurrentPageId = pageId;
        UpdateActiveItem();
        CurrentContent = _navigation.CurrentViewModel;
        if (CurrentContent is IPageActivation page)
        {
            ActivatePageCommand.Execute(new PageActivationRequest(page, _activationCts.Token));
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
            DismissToast(Toasts[0]);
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

    /// <summary>D-RF1: a page is available only when every required port has an adapter.</summary>
    private bool IsPageAvailable(string pageId)
    {
        PageViewEntry? entry = PageRegistrations.Find(pageId);
        return entry is null || entry.RequiredPorts.All(_availability.IsAvailable);
    }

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
}
