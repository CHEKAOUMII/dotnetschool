// Code-behind stays logic-free (plan DoD): it only forwards sidebar and
// switcher events to ShellViewModel commands, and registers the implicit
// view templates so navigated view-models render their paired views.
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Pencil2.App.Common.Documents;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Grades;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using System.Windows.Input;
#if DEBUG
using Pencil2.UI.Gallery;
#endif

namespace Pencil2.App.Shell;

public partial class ShellWindow : Window
{
    private readonly ShutdownCoordinator? _shutdown;
    private readonly INavigationService? _navigation;
    private readonly IDocumentOutputService? _documents;
    private readonly DatabaseLifecycle? _lifecycle;
    private readonly ICommandErrorSink? _errors;
    private ShellViewModel? _viewModel;
    private bool _closeRequested;
    private bool _closeConfirmed;

    public ShellWindow(
        ShutdownCoordinator? shutdown = null,
        INavigationService? navigation = null,
        IDocumentOutputService? documents = null,
        DatabaseLifecycle? lifecycle = null,
        ICommandErrorSink? errors = null)
    {
        _shutdown = shutdown;
        _navigation = navigation;
        _documents = documents;
        _lifecycle = lifecycle;
        _errors = errors;
        DataContextChanged += OnDataContextChanged;
        InitializeComponent();
        RegisterPageTemplates();
        KeyDown += OnShellKeyDown;
#if DEBUG
        PreviewKeyDown += OnPreviewKeyDown;
#endif
    }

    private ShellViewModel? ViewModel => DataContext as ShellViewModel;

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        _ = ViewModel?.MonitorPilotConnectionAsync();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is ShellViewModel vm)
        {
            _viewModel = vm;
        }
    }

    private void TopBarSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged)
        {
            return;
        }
        bool compact = e.NewSize.Width < 740;
        Grid.SetRow(SessionSwitches, compact ? 1 : 0);
        Grid.SetColumn(SessionSwitches, compact ? 0 : 2);
        Grid.SetColumnSpan(SessionSwitches, compact ? 5 : 1);
        SessionDivider.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        TopBar.Padding = new Thickness(compact ? 12 : 32, 8, compact ? 12 : 32, 8);
    }

    // Let page-specific shortcuts (e.g. the timetable picker) handle Ctrl+K first.
    private void OnShellKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control && SearchButton.IsEnabled)
        {
            PageSearch.IsOpen = true;
            e.Handled = true;
        }
    }

#if DEBUG
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.G && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            var gallery = new GalleryWindow(ViewModel?.Themes)
            {
                Owner = this,
                ShowInTaskbar = false,
            };
            gallery.Show();
            e.Handled = true;
        }
    }
#endif

    private void OpenPageSearch(object sender, RoutedEventArgs e) => PageSearch.IsOpen = true;

    private void FocusPageSearch(object sender, EventArgs e)
    {
        SearchQuery.Clear();
        UpdateSearchResults();
        SearchQuery.Focus();
    }

    private void FilterPages(object sender, TextChangedEventArgs e) => UpdateSearchResults();

    private void UpdateSearchResults()
    {
        string query = SearchQuery.Text.Trim();
        SearchResults.ItemsSource = ViewModel?.Groups
            .SelectMany(group => group.Items.Where(item =>
                group.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                item.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase)))
            .ToList();
        SearchResults.SelectedIndex = SearchResults.HasItems ? 0 : -1;
        if (SearchResults.HasItems)
        {
            SearchResults.ScrollIntoView(SearchResults.SelectedItem);
        }
    }

    private void SearchKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                PageSearch.IsOpen = false;
                SearchButton.Focus();
                break;
            case Key.Enter:
                NavigateToResult();
                break;
            case Key.Up or Key.Down when SearchResults.HasItems:
                int delta = e.Key == Key.Up ? -1 : 1;
                SearchResults.SelectedIndex = Math.Clamp(SearchResults.SelectedIndex + delta, 0, SearchResults.Items.Count - 1);
                SearchResults.ScrollIntoView(SearchResults.SelectedItem);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void ChooseSearchResult(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(SearchResults, source) is ListBoxItem)
        {
            NavigateToResult();
        }
    }

    private void NavigateToResult()
    {
        if (SearchResults.SelectedItem is SidebarItem item && ViewModel is { } vm &&
            vm.NavigateCommand.CanExecute(item.PageId))
        {
            PageSearch.IsOpen = false;
            vm.NavigateCommand.Execute(item.PageId);
        }
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        // The first close is cancelled synchronously: the dirty-page guard and
        // the backup run, then Close is invoked again and the re-entrant call
        // proceeds via the completed fast path. When the database lifecycle is
        // already Closing (e.g. right after RestoreBackupAsync), close immediately.
        if (_closeConfirmed
            || _shutdown is { IsCompleted: true } or { IsDatabaseClosing: true }
            || _lifecycle?.State == DatabaseLifecycleState.Closing)
        {
            return;
        }

        e.Cancel = true;
        if (_closeRequested)
        {
            return;
        }

        _closeRequested = true;
        try
        {
            if (_navigation is not null &&
                !await _navigation.CanLeaveAsync(CancellationToken.None).ConfigureAwait(true))
            {
                return;
            }

            if (_documents is not null)
            {
                await _documents.CloseAsync().ConfigureAwait(true);
            }

            if (_shutdown is null)
            {
                _closeConfirmed = true;
                _ = Dispatcher.BeginInvoke(new Action(Close));
            }
            else
            {
                await _shutdown.RequestCloseAsync(Close).ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            _errors?.Report(ex);
        }
        finally
        {
            _closeRequested = false;
        }
    }

    internal async Task CloseEndedSessionAsync()
    {
        // Mask the expired session before document cleanup or any network wait.
        if (IsVisible) { Hide(); }
        try
        {
            if (_documents is not null)
            {
                await _documents.CloseAsync().ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            _errors?.Report(ex);
        }
        finally
        {
            _closeConfirmed = true;
            Close();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        (ViewModel ?? _viewModel)?.Dispose();
        _viewModel = null;
        base.OnClosed(e);
    }

    private void CycleSwitch_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox box && box.SelectedItem is CycleOption option &&
            !option.IsDisabled && ViewModel is not null)
        {
            ViewModel.SwitchCycleCommand.Execute(option.CycleCode);
        }
    }

    private void SchoolYearSwitch_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox box && box.SelectedItem is string year &&
            !string.IsNullOrWhiteSpace(year) && ViewModel is not null)
        {
            ViewModel.SwitchSchoolYearCommand.Execute(year);
        }
    }

    /// <summary>
    /// Implicit DataTemplates mapping every registered view-model type to its
    /// view (read from the PageRegistrations API). Entries without a
    /// constructible FrameworkElement view are skipped: their pages can still
    /// navigate, the shell just renders them with the default template.
    /// </summary>
    private void RegisterPageTemplates()
    {
        foreach (PageViewEntry entry in PageRegistrations.All)
        {
            DataTemplateKey key = new(entry.ViewModelType);
            if (Resources.Contains(key))
            {
                continue;
            }

            if (!typeof(FrameworkElement).IsAssignableFrom(entry.ViewType))
            {
                continue;
            }

            if (entry.ViewType.GetConstructor(Type.EmptyTypes) is null)
            {
                continue;
            }

            DataTemplate template = new() { DataType = entry.ViewModelType };
            template.VisualTree = new FrameworkElementFactory(entry.ViewType);
            Resources.Add(key, template);
        }

        GradeSheetOverviewPage.RegisterTemplate(Resources);
    }
}
