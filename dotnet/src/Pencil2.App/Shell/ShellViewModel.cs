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

public sealed record SidebarItem(string PageId, string Title);

public sealed record ToastItem(string Message, MessageSeverity Severity);

public abstract class ViewModelBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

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

        SidebarItems = [];
        CycleOptions = [];
        Toasts = [];
        NavigateCommand = new RelayCommand(p => _ = NavigateAsync(p as string));
        ToggleThemeCommand = new RelayCommand(_ => _themes.Toggle());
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

    public ObservableCollection<SidebarItem> SidebarItems { get; }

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
        SidebarItems.Clear();
        foreach (string id in _registry.GetAllowedPages(Role))
        {
            SidebarItems.Add(new SidebarItem(id, _localizer.GetString($"Nav.{id}")));
        }
    }
}
