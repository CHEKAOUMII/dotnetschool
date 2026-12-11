using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Pencil2.App.Teachers.Views;

public partial class TeacherEditorModal : UserControl
{
    private FrameworkElement? _pendingOpener;

    public static readonly DependencyProperty OpenerProperty = DependencyProperty.Register(
        nameof(Opener),
        typeof(FrameworkElement),
        typeof(TeacherEditorModal),
        new PropertyMetadata(null, static (d, _) => ((TeacherEditorModal)d).StopWaitingForOpener()));

    public static readonly DependencyProperty FallbackFocusProperty = DependencyProperty.Register(
        nameof(FallbackFocus), typeof(FrameworkElement), typeof(TeacherEditorModal));

    public TeacherEditorModal()
    {
        InitializeComponent();
        IsVisibleChanged += OnVisibilityChanged;
        Unloaded += (_, _) => StopWaitingForOpener();
    }

    public FrameworkElement? Opener
    {
        get => (FrameworkElement?)GetValue(OpenerProperty);
        set => SetValue(OpenerProperty, value);
    }

    public FrameworkElement? FallbackFocus
    {
        get => (FrameworkElement?)GetValue(FallbackFocusProperty);
        set => SetValue(FallbackFocusProperty, value);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled || e.Key != Key.Escape)
        {
            return;
        }

        e.Handled = true;
        if (!EditorView.DismissOpenDropdown())
        {
            RequestClose();
        }
    }

    private void OnScrimMouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        RequestClose();
    }

    private void RequestClose()
    {
        if (DataContext is TeacherEditorViewModel editor && editor.CloseCommand.CanExecute(null))
        {
            editor.CloseCommand.Execute(null);
        }
    }

    private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        StopWaitingForOpener();
        if (IsVisible)
        {
            Dispatcher.BeginInvoke(FocusOnOpen, DispatcherPriority.Loaded);
        }
        else
        {
            Dispatcher.BeginInvoke(RestoreFocusOnClose, DispatcherPriority.Loaded);
        }
    }

    private void FocusOnOpen()
    {
        if (!IsLoaded || !IsVisible)
        {
            return;
        }

        EditorView.FocusPrimaryField();
    }

    private void RestoreFocusOnClose()
    {
        if (!IsLoaded || IsVisible)
        {
            return;
        }

        if (Opener?.Focus() == true)
        {
            return;
        }

        FallbackFocus?.Focus();
        if (Opener is { IsVisible: true, IsEnabled: false } opener)
        {
            // A save can refresh the host before its edit button becomes available again.
            _pendingOpener = opener;
            opener.IsEnabledChanged += OnOpenerEnabledChanged;
        }
    }

    private void OnOpenerEnabledChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is FrameworkElement { IsEnabled: true } opener)
        {
            StopWaitingForOpener();
            if (!IsVisible && (FallbackFocus is null || FallbackFocus.IsKeyboardFocused))
            {
                opener.Focus();
            }
        }
    }

    private void StopWaitingForOpener()
    {
        if (_pendingOpener is not null)
        {
            _pendingOpener.IsEnabledChanged -= OnOpenerEnabledChanged;
            _pendingOpener = null;
        }
    }
}
