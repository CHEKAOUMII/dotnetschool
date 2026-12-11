using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Pencil2.UI.Behaviors;

public readonly record struct RovingGridCoordinate(int Row, int Column);

/// <summary>
/// Adds deterministic 2D keyboard focus to a native grid-style container.
/// The container owns one Tab stop; arrow keys move between explicitly or
/// spatially indexed descendants.
/// </summary>
public static class RovingGridBehavior
{
    private sealed class GridState
    {
        public KeyEventHandler? PreviewKeyDownHandler { get; set; }
        public RoutedEventHandler? GotKeyboardFocusHandler { get; set; }
        public RovingGridCoordinate Active { get; set; } = new(0, 0);
    }

    private sealed record Candidate(FrameworkElement Element, RovingGridCoordinate Coordinate);

    private static readonly ConditionalWeakTable<DependencyObject, GridState> States = [];

    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(RovingGridBehavior),
        new PropertyMetadata(false, OnIsEnabledChanged));

    public static readonly DependencyProperty RowIndexProperty = DependencyProperty.RegisterAttached(
        "RowIndex", typeof(int), typeof(RovingGridBehavior),
        new PropertyMetadata(0));

    public static readonly DependencyProperty ColumnIndexProperty = DependencyProperty.RegisterAttached(
        "ColumnIndex", typeof(int), typeof(RovingGridBehavior),
        new PropertyMetadata(0));

    public static readonly DependencyProperty RowCountProperty = DependencyProperty.RegisterAttached(
        "RowCount", typeof(int), typeof(RovingGridBehavior),
        new PropertyMetadata(0, OnContainerPropertyChanged));

    public static readonly DependencyProperty ColumnCountProperty = DependencyProperty.RegisterAttached(
        "ColumnCount", typeof(int), typeof(RovingGridBehavior),
        new PropertyMetadata(0, OnContainerPropertyChanged));

    public static readonly DependencyProperty ActiveRowIndexProperty = DependencyProperty.RegisterAttached(
        "ActiveRowIndex", typeof(int), typeof(RovingGridBehavior),
        new PropertyMetadata(0));

    public static readonly DependencyProperty ActiveColumnIndexProperty = DependencyProperty.RegisterAttached(
        "ActiveColumnIndex", typeof(int), typeof(RovingGridBehavior),
        new PropertyMetadata(0));

    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.RegisterAttached(
        "IsActive", typeof(bool), typeof(RovingGridBehavior),
        new PropertyMetadata(false));

    public static bool GetIsEnabled(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (bool)element.GetValue(IsEnabledProperty);
    }

    public static void SetIsEnabled(DependencyObject element, bool value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(IsEnabledProperty, value);
    }

    public static int GetRowIndex(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (int)element.GetValue(RowIndexProperty);
    }

    public static void SetRowIndex(DependencyObject element, int value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(RowIndexProperty, value);
    }

    public static int GetColumnIndex(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (int)element.GetValue(ColumnIndexProperty);
    }

    public static void SetColumnIndex(DependencyObject element, int value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(ColumnIndexProperty, value);
    }

    public static int GetRowCount(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (int)element.GetValue(RowCountProperty);
    }

    public static void SetRowCount(DependencyObject element, int value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(RowCountProperty, value);
    }

    public static int GetColumnCount(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (int)element.GetValue(ColumnCountProperty);
    }

    public static void SetColumnCount(DependencyObject element, int value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(ColumnCountProperty, value);
    }

    public static int GetActiveRowIndex(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (int)element.GetValue(ActiveRowIndexProperty);
    }

    public static void SetActiveRowIndex(DependencyObject element, int value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(ActiveRowIndexProperty, value);
    }

    public static int GetActiveColumnIndex(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (int)element.GetValue(ActiveColumnIndexProperty);
    }

    public static void SetActiveColumnIndex(DependencyObject element, int value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(ActiveColumnIndexProperty, value);
    }

    public static bool GetIsActive(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (bool)element.GetValue(IsActiveProperty);
    }

    public static void SetIsActive(DependencyObject element, bool value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(IsActiveProperty, value);
    }

    public static RovingGridCoordinate ResolveArrowDestination(
        RovingGridCoordinate origin,
        Key key,
        bool isRightToLeft,
        int rowCount,
        int columnCount)
    {
        int row = Math.Clamp(origin.Row, 0, Math.Max(0, rowCount - 1));
        int column = Math.Clamp(origin.Column, 0, Math.Max(0, columnCount - 1));

        if (key == Key.Left)
        {
            int step = isRightToLeft ? 1 : -1;
            column = columnCount > 0 ? Math.Clamp(column + step, 0, columnCount - 1) : column;
        }
        else if (key == Key.Right)
        {
            int step = isRightToLeft ? -1 : 1;
            column = columnCount > 0 ? Math.Clamp(column + step, 0, columnCount - 1) : column;
        }
        else if (key == Key.Up)
        {
            row = rowCount > 0 ? Math.Clamp(row - 1, 0, rowCount - 1) : row;
        }
        else if (key == Key.Down)
        {
            row = rowCount > 0 ? Math.Clamp(row + 1, 0, rowCount - 1) : row;
        }
        else if (key == Key.Home)
        {
            column = 0;
        }
        else if (key == Key.End)
        {
            column = columnCount > 0 ? columnCount - 1 : 0;
        }

        return new RovingGridCoordinate(row, column);
    }

    public static RovingGridCoordinate ResolveArrowDestination(
        RovingGridCoordinate origin,
        Key key,
        FlowDirection flowDirection,
        int rowCount,
        int columnCount) =>
        ResolveArrowDestination(origin, key, flowDirection == FlowDirection.RightToLeft, rowCount, columnCount);

    public static RovingGridCoordinate ResolveArrowDestination(
        int row,
        int column,
        Key key,
        bool isRightToLeft,
        int rowCount,
        int columnCount) =>
        ResolveArrowDestination(new RovingGridCoordinate(row, column), key, isRightToLeft, rowCount, columnCount);

    private static void OnContainerPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is UIElement && GetIsEnabled(d))
        {
            SyncTabStops(d);
        }
    }

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement owner)
        {
            return;
        }

        if ((bool)e.NewValue)
        {
            GridState state = States.GetValue(owner, _ => new GridState());
            if (state.PreviewKeyDownHandler is null)
            {
                state.PreviewKeyDownHandler = (_, args) => OnPreviewKeyDown(owner, args);
                owner.AddHandler(UIElement.PreviewKeyDownEvent, state.PreviewKeyDownHandler, true);
            }

            if (state.GotKeyboardFocusHandler is null)
            {
                state.GotKeyboardFocusHandler = (_, args) => OnGotKeyboardFocus(owner, args);
                owner.AddHandler(Keyboard.GotKeyboardFocusEvent, state.GotKeyboardFocusHandler, true);
            }

            KeyboardNavigation.SetTabNavigation(owner, KeyboardNavigationMode.Once);
            KeyboardNavigation.SetDirectionalNavigation(owner, KeyboardNavigationMode.Contained);
            SyncTabStops(owner);
        }
        else if (States.TryGetValue(owner, out GridState? state))
        {
            if (state.PreviewKeyDownHandler is not null)
            {
                owner.RemoveHandler(UIElement.PreviewKeyDownEvent, state.PreviewKeyDownHandler);
                state.PreviewKeyDownHandler = null;
            }

            if (state.GotKeyboardFocusHandler is not null)
            {
                owner.RemoveHandler(Keyboard.GotKeyboardFocusEvent, state.GotKeyboardFocusHandler);
                state.GotKeyboardFocusHandler = null;
            }
        }
    }

    private static void OnGotKeyboardFocus(UIElement owner, RoutedEventArgs args)
    {
        if (States.TryGetValue(owner, out GridState? state))
        {
            Candidate? candidate = FindCandidateContaining(owner, args.OriginalSource as DependencyObject);
            if (candidate is not null)
            {
                state.Active = candidate.Coordinate;
                SetActive(owner, candidate);
            }
        }
    }

    private static void OnPreviewKeyDown(UIElement owner, KeyEventArgs args)
    {
        if (!GetIsEnabled(owner) || (Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            return;
        }

        if (args.Key is not (Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End))
        {
            return;
        }

        SyncTabStops(owner);
        Candidate? current = FindCandidateContaining(owner, args.OriginalSource as DependencyObject);
        if (current is null)
        {
            return;
        }

        List<Candidate> candidates = FindCandidates(owner);
        var enabled = candidates.Where(IsAvailable).ToLookup(candidate => candidate.Coordinate);
        RovingGridCoordinate? destination = ResolveEnabledDestination(
            current.Coordinate, args.Key, (owner as FrameworkElement)?.FlowDirection ?? FlowDirection.LeftToRight,
            GetRowCount(owner), GetColumnCount(owner), enabled.Contains);
        args.Handled = true;
        if (destination is { } coordinate && enabled[coordinate].LastOrDefault() is { } target)
        {
            target.Element.Focus();
        }
    }

    internal static RovingGridCoordinate? ResolveEnabledDestination(
        RovingGridCoordinate origin, Key key, FlowDirection direction, int rows, int columns,
        Func<RovingGridCoordinate, bool> isAvailable)
    {
        RovingGridCoordinate current = ResolveArrowDestination(origin, key, direction, rows, columns);
        Key step = key switch
        {
            Key.Home => direction == FlowDirection.RightToLeft ? Key.Left : Key.Right,
            Key.End => direction == FlowDirection.RightToLeft ? Key.Right : Key.Left,
            _ => key,
        };
        while (true)
        {
            if (isAvailable(current))
            {
                return current;
            }
            RovingGridCoordinate next = ResolveArrowDestination(current, step, direction, rows, columns);
            if (next == current)
            {
                return null;
            }
            current = next;
        }
    }

    private static bool IsAvailable(Candidate candidate) =>
        candidate.Element.IsEnabled && candidate.Element.Focusable
        && candidate.Element.Visibility == Visibility.Visible;

    private static void SyncTabStops(DependencyObject owner)
    {
        if (owner is not UIElement ownerElement)
        {
            return;
        }

        GridState state = States.GetValue(owner, _ => new GridState());
        List<Candidate> candidates = FindCandidates(owner);
        if (candidates.Count == 0)
        {
            return;
        }

        Candidate? active = FindCandidateAtOwner(owner, candidates);
        if (active is null)
        {
            active = candidates.FirstOrDefault(IsAvailable);
        }

        foreach (Candidate candidate in candidates)
        {
            candidate.Element.SetValue(IsActiveProperty, false);
            if (candidate.Element is Control control)
            {
                control.IsTabStop = active is not null
                    && ReferenceEquals(control, active.Element);
            }
        }

        if (active is not null)
        {
            state.Active = active.Coordinate;
            SetActive(owner, active);
        }
    }

    private static Candidate? FindCandidateAtOwner(DependencyObject owner, IReadOnlyList<Candidate> candidates)
    {
        RovingGridCoordinate active = new(GetActiveRowIndex(owner), GetActiveColumnIndex(owner));
        Candidate? activeCandidate = candidates.LastOrDefault(candidate =>
            candidate.Coordinate == active && IsAvailable(candidate));
        if (activeCandidate is not null)
        {
            return activeCandidate;
        }

        if (States.TryGetValue(owner, out GridState? state))
        {
            return candidates.LastOrDefault(candidate =>
                candidate.Coordinate == state.Active && IsAvailable(candidate));
        }

        return null;
    }

    private static void SetActive(DependencyObject owner, Candidate active)
    {
        foreach (Candidate candidate in FindCandidates(owner))
        {
            candidate.Element.SetValue(IsActiveProperty,
                ReferenceEquals(candidate.Element, active.Element));
            if (candidate.Element is Control control)
            {
                control.IsTabStop = ReferenceEquals(control, active.Element);
            }
        }

        SetActiveRowIndex(owner, active.Coordinate.Row);
        SetActiveColumnIndex(owner, active.Coordinate.Column);
    }

    private static Candidate? FindCandidateContaining(DependencyObject owner, DependencyObject? source)
    {
        List<Candidate> candidates = FindCandidates(owner);
        DependencyObject? current = source;
        while (current is not null)
        {
            foreach (Candidate candidate in candidates)
            {
                if (ReferenceEquals(candidate.Element, current))
                {
                    return candidate;
                }
            }

            current = VisualTreeHelper.GetParent(current)
                      ?? (current is FrameworkElement framework ? framework.Parent : null);
        }

        return null;
    }

    private static List<Candidate> FindCandidates(DependencyObject owner)
    {
        List<Candidate> candidates = [];
        int columnCount = GetColumnCount(owner);

        void Collect(DependencyObject current)
        {
            if (current is FrameworkElement framework
                && !ReferenceEquals(framework, owner)
                && framework.Focusable
                && IsGridCandidate(owner, framework))
            {
                int row = GetRowIndex(framework);
                int column = GetColumnIndex(framework);
                bool rowIsExplicit =
                    framework.ReadLocalValue(RowIndexProperty) != DependencyProperty.UnsetValue;
                bool columnIsExplicit =
                    framework.ReadLocalValue(ColumnIndexProperty) != DependencyProperty.UnsetValue;
                if (!rowIsExplicit && owner is DataGrid dataGrid)
                {
                    DataGridRow? dataRow = FindAncestor<DataGridRow>(framework);
                    if (dataRow is not null)
                    {
                        int dataRowIndex = dataGrid.ItemContainerGenerator.IndexFromContainer(dataRow);
                        if (dataRowIndex >= 0)
                        {
                            row = dataRowIndex;
                            rowIsExplicit = true;
                        }
                    }
                }

                if (!columnIsExplicit)
                {
                    column = framework.Parent is Grid grid ? Grid.GetColumn(framework) : column;
                }

                if (!rowIsExplicit && !columnIsExplicit)
                {
                    int index = candidates.Count;
                    if (columnCount > 0)
                    {
                        row = index / columnCount;
                        column = index % columnCount;
                    }
                    else
                    {
                        column = index;
                        row = 0;
                    }
                }
                else if (!columnIsExplicit && columnCount > 0)
                {
                    column = candidates.Count % columnCount;
                }
                else if (!rowIsExplicit)
                {
                    row = columnCount > 0 ? candidates.Count / columnCount : 0;
                }

                candidates.Add(new Candidate(framework, new RovingGridCoordinate(row, column)));
            }

            int count = VisualTreeHelper.GetChildrenCount(current);
            for (int index = 0; index < count; index++)
            {
                Collect(VisualTreeHelper.GetChild(current, index));
            }
        }

        Collect(owner);

        candidates.Sort(static (left, right) =>
        {
            int row = left.Coordinate.Row.CompareTo(right.Coordinate.Row);
            return row != 0 ? row : left.Coordinate.Column.CompareTo(right.Coordinate.Column);
        });
        return candidates;
    }

    private static bool IsGridCandidate(
        DependencyObject owner,
        FrameworkElement element)
    {
        bool hasCoordinate =
            element.ReadLocalValue(RowIndexProperty) != DependencyProperty.UnsetValue
            || element.ReadLocalValue(ColumnIndexProperty) != DependencyProperty.UnsetValue;
        if (hasCoordinate || owner is not DataGrid)
        {
            return hasCoordinate
                || element is CheckBox
                || element is RadioButton
                || element is ToggleButton
                || element is Button
                || element is TextBox;
        }

        return false;
    }

    private static T? FindAncestor<T>(DependencyObject? element) where T : DependencyObject
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (current is T match)
            {
                return match;
            }

            current = VisualTreeHelper.GetParent(current)
                ?? (current is FrameworkElement framework ? framework.Parent : null);
        }

        return null;
    }
}
