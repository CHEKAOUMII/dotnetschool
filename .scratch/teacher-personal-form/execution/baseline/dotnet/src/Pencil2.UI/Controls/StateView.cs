using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Pencil2.UI.Controls;

public enum StateViewMode
{
    /// <summary>Busy/empty/error replace the content (page loads).</summary>
    Inline,

    /// <summary>The content stays and a busy overlay sits above it (blocking operations).</summary>
    Overlay,
}

public enum StateViewState
{
    Content,
    Busy,
    Empty,
    Error,
}

/// <summary>Loading, empty and error states around a content region.</summary>
public class StateView : ContentControl
{
    public static readonly DependencyProperty IsBusyProperty = DependencyProperty.Register(
        nameof(IsBusy), typeof(bool), typeof(StateView), new PropertyMetadata(false, OnStateInputChanged));

    public static readonly DependencyProperty BusyTextProperty = DependencyProperty.Register(
        nameof(BusyText), typeof(string), typeof(StateView), new PropertyMetadata(UiText.Busy));

    public static readonly DependencyProperty IsEmptyProperty = DependencyProperty.Register(
        nameof(IsEmpty), typeof(bool), typeof(StateView), new PropertyMetadata(false, OnStateInputChanged));

    public static readonly DependencyProperty EmptyTitleProperty = DependencyProperty.Register(
        nameof(EmptyTitle), typeof(string), typeof(StateView), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty EmptyTextProperty = DependencyProperty.Register(
        nameof(EmptyText), typeof(string), typeof(StateView), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty EmptyIconProperty = DependencyProperty.Register(
        nameof(EmptyIcon), typeof(string), typeof(StateView), new PropertyMetadata(Icons.Document));

    public static readonly DependencyProperty EmptyActionProperty = DependencyProperty.Register(
        nameof(EmptyAction), typeof(object), typeof(StateView), new PropertyMetadata(null));

    public static readonly DependencyProperty ErrorTextProperty = DependencyProperty.Register(
        nameof(ErrorText), typeof(string), typeof(StateView), new PropertyMetadata(string.Empty, OnStateInputChanged));

    public static readonly DependencyProperty RetryCommandProperty = DependencyProperty.Register(
        nameof(RetryCommand), typeof(ICommand), typeof(StateView), new PropertyMetadata(null));

    public static readonly DependencyProperty ModeProperty = DependencyProperty.Register(
        nameof(Mode), typeof(StateViewMode), typeof(StateView), new PropertyMetadata(StateViewMode.Inline, OnStateInputChanged));

    private static readonly DependencyPropertyKey StatePropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(State), typeof(StateViewState), typeof(StateView), new PropertyMetadata(StateViewState.Content));

    public static readonly DependencyProperty StateProperty = StatePropertyKey.DependencyProperty;

    static StateView() =>
        DefaultStyleKeyProperty.OverrideMetadata(typeof(StateView), new FrameworkPropertyMetadata(typeof(StateView)));

    public bool IsBusy
    {
        get => (bool)GetValue(IsBusyProperty);
        set => SetValue(IsBusyProperty, value);
    }

    public string BusyText
    {
        get => (string)GetValue(BusyTextProperty);
        set => SetValue(BusyTextProperty, value);
    }

    public bool IsEmpty
    {
        get => (bool)GetValue(IsEmptyProperty);
        set => SetValue(IsEmptyProperty, value);
    }

    public string EmptyTitle
    {
        get => (string)GetValue(EmptyTitleProperty);
        set => SetValue(EmptyTitleProperty, value);
    }

    public string EmptyText
    {
        get => (string)GetValue(EmptyTextProperty);
        set => SetValue(EmptyTextProperty, value);
    }

    public string EmptyIcon
    {
        get => (string)GetValue(EmptyIconProperty);
        set => SetValue(EmptyIconProperty, value);
    }

    public object? EmptyAction
    {
        get => GetValue(EmptyActionProperty);
        set => SetValue(EmptyActionProperty, value);
    }

    /// <summary>When not empty the error panel is shown (inline mode).</summary>
    public string ErrorText
    {
        get => (string)GetValue(ErrorTextProperty);
        set => SetValue(ErrorTextProperty, value);
    }

    public ICommand? RetryCommand
    {
        get => (ICommand?)GetValue(RetryCommandProperty);
        set => SetValue(RetryCommandProperty, value);
    }

    public StateViewMode Mode
    {
        get => (StateViewMode)GetValue(ModeProperty);
        set => SetValue(ModeProperty, value);
    }

    /// <summary>The state currently shown (read-only; drives the template).</summary>
    public StateViewState State => (StateViewState)GetValue(StateProperty);

    private static void OnStateInputChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (StateView)d;
        view.SetValue(StatePropertyKey, view.Resolve());
    }

    // Busy wins over error, error over empty; overlay mode only ever shows busy.
    private StateViewState Resolve()
    {
        if (IsBusy)
        {
            return StateViewState.Busy;
        }

        if (Mode == StateViewMode.Overlay)
        {
            return StateViewState.Content;
        }

        if (!string.IsNullOrEmpty(ErrorText))
        {
            return StateViewState.Error;
        }

        return IsEmpty ? StateViewState.Empty : StateViewState.Content;
    }
}
