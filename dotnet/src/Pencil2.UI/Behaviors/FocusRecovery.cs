using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using System.Windows.Media;

namespace Pencil2.UI.Behaviors;

/// <summary>
/// Transfers focus to a declared fallback when a subtree containing keyboard focus is hidden or unloaded.
/// Recovery is dispatcher-scheduled and never steals focus from an external subtree.
/// </summary>
public static class FocusRecovery
{
    private sealed class RecoveryState
    {
        public bool FocusWasInside { get; set; }
        public RoutedEventHandler? GotKeyboardFocusHandler { get; set; }
        public RoutedEventHandler? LostKeyboardFocusHandler { get; set; }
        public DependencyPropertyChangedEventHandler? IsVisibleChangedHandler { get; set; }
        public RoutedEventHandler? UnloadedHandler { get; set; }
    }

    private static readonly ConditionalWeakTable<DependencyObject, RecoveryState> States = [];

    public static readonly DependencyProperty FallbackTargetProperty =
        DependencyProperty.RegisterAttached(
            "FallbackTarget",
            typeof(FrameworkElement),
            typeof(FocusRecovery),
            new PropertyMetadata(null, OnFallbackTargetChanged));

    public static FrameworkElement? GetFallbackTarget(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (FrameworkElement?)element.GetValue(FallbackTargetProperty);
    }

    public static void SetFallbackTarget(DependencyObject element, FrameworkElement? value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(FallbackTargetProperty, value);
    }

    public static bool TryRecover(DependencyObject? owner)
    {
        if (owner is not FrameworkElement framework)
        {
            return false;
        }

        FrameworkElement? fallback = GetFallbackTarget(framework);
        if (fallback is null)
        {
            return false;
        }

        if (framework.IsVisible && framework.IsLoaded)
        {
            return false;
        }

        RecoveryState state = States.GetValue(framework, _ => new RecoveryState());
        bool focusInside = state.FocusWasInside
                           || framework.IsKeyboardFocusWithin
                           || IsFocusedElementInside(framework);
        if (!focusInside)
        {
            return false;
        }

        framework.Dispatcher.BeginInvoke(
            DispatcherPriority.Input,
            new Action(() => RecoverCore(framework, fallback, state)));
        return true;
    }

    public static bool Recover(DependencyObject? owner) => TryRecover(owner);

    private static void OnFallbackTargetChanged(
        DependencyObject d,
        DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement owner)
        {
            return;
        }

        RecoveryState state = States.GetValue(owner, _ => new RecoveryState());
        if (e.NewValue is FrameworkElement)
        {
            Attach(owner, state);
        }
        else
        {
            Detach(owner, state);
        }
    }

    private static void Attach(FrameworkElement owner, RecoveryState state)
    {
        if (state.GotKeyboardFocusHandler is null)
        {
            state.GotKeyboardFocusHandler = (_, args) =>
            {
                if (args.OriginalSource is DependencyObject source
                    && IsInSubtree(owner, source))
                {
                    state.FocusWasInside = true;
                }
            };
            owner.AddHandler(
                Keyboard.GotKeyboardFocusEvent,
                state.GotKeyboardFocusHandler,
                true);
        }

        if (state.LostKeyboardFocusHandler is null)
        {
            state.LostKeyboardFocusHandler = (_, args) =>
            {
                if (args is KeyboardFocusChangedEventArgs focusArgs
                    && focusArgs.NewFocus is DependencyObject newFocus
                    && IsInSubtree(owner, newFocus))
                {
                    state.FocusWasInside = true;
                    return;
                }

                if (owner.IsVisible && owner.IsLoaded)
                {
                    state.FocusWasInside = false;
                }
            };
            owner.AddHandler(
                Keyboard.LostKeyboardFocusEvent,
                state.LostKeyboardFocusHandler,
                true);
        }

        if (state.IsVisibleChangedHandler is null)
        {
            state.IsVisibleChangedHandler = (_, _) =>
            {
                if (!owner.IsVisible)
                {
                    TryRecover(owner);
                }
            };
            owner.IsVisibleChanged += state.IsVisibleChangedHandler;
        }

        if (state.UnloadedHandler is null)
        {
            state.UnloadedHandler = (_, _) => TryRecover(owner);
            owner.Unloaded += state.UnloadedHandler;
        }
    }

    private static void Detach(FrameworkElement owner, RecoveryState state)
    {
        if (state.GotKeyboardFocusHandler is not null)
        {
            owner.RemoveHandler(Keyboard.GotKeyboardFocusEvent, state.GotKeyboardFocusHandler);
            state.GotKeyboardFocusHandler = null;
        }

        if (state.LostKeyboardFocusHandler is not null)
        {
            owner.RemoveHandler(Keyboard.LostKeyboardFocusEvent, state.LostKeyboardFocusHandler);
            state.LostKeyboardFocusHandler = null;
        }

        if (state.IsVisibleChangedHandler is not null)
        {
            owner.IsVisibleChanged -= state.IsVisibleChangedHandler;
            state.IsVisibleChangedHandler = null;
        }

        if (state.UnloadedHandler is not null)
        {
            owner.Unloaded -= state.UnloadedHandler;
            state.UnloadedHandler = null;
        }
    }

    private static void RecoverCore(
        FrameworkElement owner,
        FrameworkElement fallback,
        RecoveryState state)
    {
        if (!state.FocusWasInside
            && !owner.IsKeyboardFocusWithin
            && !IsFocusedElementInside(owner))
        {
            IInputElement? currentFocus = Keyboard.FocusedElement;
            if (currentFocus is DependencyObject dependency
                && !IsInSubtree(owner, dependency))
            {
                return;
            }
        }

        if (owner.IsVisible && owner.IsLoaded)
        {
            return;
        }

        if (!fallback.IsVisible
            || !fallback.IsEnabled
            || !fallback.Focusable)
        {
            return;
        }

        fallback.Focus();
        state.FocusWasInside = false;
    }

    private static bool IsFocusedElementInside(FrameworkElement owner)
    {
        if (Keyboard.FocusedElement is not DependencyObject focused)
        {
            return false;
        }

        return IsInSubtree(owner, focused);
    }

    private static bool IsInSubtree(DependencyObject root, DependencyObject candidate)
    {
        DependencyObject? current = candidate;
        while (current is not null)
        {
            if (ReferenceEquals(root, current))
            {
                return true;
            }

            DependencyObject? parent = VisualTreeHelper.GetParent(current);
            if (parent is null && current is FrameworkElement framework)
            {
                parent = framework.Parent;
            }

            current = parent;
        }

        return false;
    }
}
