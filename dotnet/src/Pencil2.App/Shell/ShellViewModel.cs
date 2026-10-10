// Shell view-model: sidebar items (role-filtered by PageRegistry), top-bar
// stage switcher, theme toggle, toast area. ViewModels register their page
// factories with INavigationService at module startup.
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Theming;

namespace Pencil2.App.Shell;

public sealed record ToastItem(string Message, MessageSeverity Severity);

public abstract class ViewModelBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
}

public sealed class SidebarItem : ViewModelBase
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
        set => Set(ref _isActive, value);
    }
}

/// <summary>Accordion section. A "direct" group (Home) navigates instead of expanding.</summary>
public sealed class SidebarGroup : ViewModelBase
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
            if (Set(ref _isExpanded, value))
            {
                OnPropertyChanged(nameof(ShowItems));
            }
        }
    }

    public bool HasActive
    {
        get => _hasActive;
        set => Set(ref _hasActive, value);
    }

    public bool ShowItems => IsExpanded && !IsDirect;
}

public sealed class RelayCommand : ICommand
{
    private readonly Action<object?> _execute;
    private readonly Func<object?, bool>? _canExecute;

    public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;

    public void Execute(object? parameter) => _execute(parameter);
}

public sealed class ShellViewModel : ViewModelBase, IDisposable
{
    private readonly PageRegistry _registry;
    private readonly INavigationService _navigation;
    private readonly IMessageService _messages;
    private readonly ThemeManager _themes;
    private readonly ICycleProvider? _cycles;
    private readonly ILocalizer _localizer;
    private string _role;
    private object? _currentContent;
    private string? _currentPageId;
    private StageSwitcherState _switcherState;
    private bool _isSidebarCollapsed;

    public ShellViewModel(
        PageRegistry registry,
        INavigationService navigation,
        IMessageService messages,
        ThemeManager themes,
        ILocalizer localizer,
        ICycleProvider? cycles = null,
        string role = "viewer")
    {
        _registry = registry;
        _navigation = navigation;
        _messages = messages;
        _themes = themes;
        _localizer = localizer;
        _cycles = cycles;
        _role = PageRegistry.ResolveRole(role);

        Groups = [];
        CycleOptions = [];
        Toasts = [];
        NavigateCommand = new RelayCommand(p => _ = NavigateAsync(p as string));
        ToggleThemeCommand = new RelayCommand(_ => _themes.Toggle());
        ToggleSidebarCommand = new RelayCommand(_ => IsSidebarCollapsed = !IsSidebarCollapsed);
        GroupCommand = new RelayCommand(p => OnGroupInvoked(p as SidebarGroup));
        DismissToastCommand = new RelayCommand(p =>
        {
            if (p is ToastItem toast)
            {
                Toasts.Remove(toast);
            }
        });

        _navigation.Navigated += OnNavigated;
        _messages.ToastRaised += OnToastRaised;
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
            if (Set(ref _isSidebarCollapsed, value))
            {
                OnPropertyChanged(nameof(SidebarWidth));
            }
        }
    }

    public double SidebarWidth => IsSidebarCollapsed ? SidebarCollapsedWidth : SidebarExpandedWidth;

    public string ToggleSidebarLabel => _localizer.GetString("Nav.ToggleSidebar");

    public ICommand ToggleSidebarCommand { get; }

    public ICommand GroupCommand { get; }

    public ObservableCollection<CycleOption> CycleOptions { get; }

    public ObservableCollection<ToastItem> Toasts { get; }

    public ICommand NavigateCommand { get; }

    public ICommand ToggleThemeCommand { get; }

    public ICommand DismissToastCommand { get; }

    public object? CurrentContent
    {
        get => _currentContent;
        private set => Set(ref _currentContent, value);
    }

    public string? CurrentPageId
    {
        get => _currentPageId;
        private set => Set(ref _currentPageId, value);
    }

    public StageSwitcherState SwitcherState
    {
        get => _switcherState;
        private set => Set(ref _switcherState, value);
    }

    public string Role
    {
        get => _role;
        set
        {
            if (Set(ref _role, PageRegistry.ResolveRole(value)))
            {
                RebuildSidebar();
            }
        }
    }

    public async Task LoadCyclesAsync(CancellationToken ct = default)
    {
        CycleOptions.Clear();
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

        SwitcherState = state;
    }

    public async Task SwitchCycleAsync(string cycleCode, CancellationToken ct = default)
    {
        if (_cycles is null)
        {
            return;
        }

        await _cycles.SetActiveAsync(cycleCode, ct).ConfigureAwait(true);
        await LoadCyclesAsync(ct).ConfigureAwait(true);
        // Hard barrier like the Electron reload: re-navigate to the current
        // page so no cached rule set survives the switch.
        if (CurrentPageId is not null)
        {
            string id = CurrentPageId;
            CurrentContent = null;
            CurrentPageId = null;
            await NavigateAsync(id, ct).ConfigureAwait(true);
        }
    }

    public void Dispose()
    {
        _navigation.Navigated -= OnNavigated;
        _messages.ToastRaised -= OnToastRaised;
    }

    private async Task NavigateAsync(string? pageId, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(pageId) || !_registry.CanAccess(Role, pageId))
        {
            _messages.Toast(_localizer.GetString("Nav.AccessDenied"), MessageSeverity.Warning);
            return;
        }

        await _navigation.NavigateAsync(pageId, ct).ConfigureAwait(true);
    }

    private void OnNavigated(object? sender, string pageId)
    {
        CurrentPageId = pageId;
        UpdateActiveItem();
        if (_navigation is NavigationService service)
        {
            CurrentContent = service.CurrentViewModel;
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
                Toasts.Remove(existing);
            }

            return;
        }

        Toasts.Add(new ToastItem(toast.Message, toast.Severity));
        while (Toasts.Count > 5)
        {
            Toasts.RemoveAt(0);
        }
    }

    private void RebuildSidebar()
    {
        Groups.Clear();
        IReadOnlyList<string> allowed = _registry.GetAllowedPages(Role);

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
