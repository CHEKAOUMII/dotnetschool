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
#if DEBUG
using System.Windows.Input;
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
#if DEBUG
        PreviewKeyDown += OnPreviewKeyDown;
#endif
    }

    private ShellViewModel? ViewModel => DataContext as ShellViewModel;

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is ShellViewModel vm)
        {
            _viewModel = vm;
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
