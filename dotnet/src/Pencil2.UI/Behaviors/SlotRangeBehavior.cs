using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Pencil2.UI.Accessibility;

namespace Pencil2.UI.Behaviors;

/// <summary>
/// Supplies Space-toggle and contiguous Shift-range semantics for native slot controls.
/// Range mutations stay in the binding/data-context pipeline and never bypass control enablement.
/// </summary>
public static class SlotRangeBehavior
{
    private sealed class SlotState
    {
        public KeyEventHandler? PreviewKeyDownHandler { get; set; }
        public MouseButtonEventHandler? PreviewMouseDownHandler { get; set; }
        public RoutedEventHandler? GotKeyboardFocusHandler { get; set; }
    }

    private sealed class RangeState
    {
        public DependencyObject? Anchor { get; set; }
    }

    private static readonly ConditionalWeakTable<DependencyObject, SlotState> States = [];
    private static readonly ConditionalWeakTable<DependencyObject, RangeState> RangeStates = [];

    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(SlotRangeBehavior),
        new PropertyMetadata(true, OnIsEnabledChanged));

    public static readonly DependencyProperty IsSelectedProperty = DependencyProperty.RegisterAttached(
        "IsSelected", typeof(bool), typeof(SlotRangeBehavior),
        new FrameworkPropertyMetadata(
            false,
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty RowIndexProperty = DependencyProperty.RegisterAttached(
        "RowIndex", typeof(int), typeof(SlotRangeBehavior),
        new PropertyMetadata(-1));

    public static readonly DependencyProperty ColumnIndexProperty = DependencyProperty.RegisterAttached(
        "ColumnIndex", typeof(int), typeof(SlotRangeBehavior),
        new PropertyMetadata(-1));

    public static readonly DependencyProperty LabelProperty = DependencyProperty.RegisterAttached(
        "Label", typeof(string), typeof(SlotRangeBehavior),
        new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty RangeScopeProperty = DependencyProperty.RegisterAttached(
        "RangeScope", typeof(FrameworkElement), typeof(SlotRangeBehavior),
        new PropertyMetadata(null));

    public static readonly DependencyProperty AnnouncementScopeProperty = DependencyProperty.RegisterAttached(
        "AnnouncementScope", typeof(FrameworkElement), typeof(SlotRangeBehavior),
        new PropertyMetadata(null));

    public static readonly DependencyProperty IsRangeSelectedProperty = DependencyProperty.RegisterAttached(
        "IsRangeSelected", typeof(bool), typeof(SlotRangeBehavior),
        new PropertyMetadata(false));

    public static readonly DependencyProperty RangeActiveProperty = DependencyProperty.RegisterAttached(
        "RangeActive", typeof(bool), typeof(SlotRangeBehavior),
        new PropertyMetadata(false));

    public static readonly DependencyProperty RangeStartProperty = DependencyProperty.RegisterAttached(
        "RangeStart", typeof(string), typeof(SlotRangeBehavior),
        new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty RangeEndProperty = DependencyProperty.RegisterAttached(
        "RangeEnd", typeof(string), typeof(SlotRangeBehavior),
        new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty RangeCountProperty = DependencyProperty.RegisterAttached(
        "RangeCount", typeof(int), typeof(SlotRangeBehavior),
        new PropertyMetadata(0));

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

    public static bool GetIsSelected(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (bool)element.GetValue(IsSelectedProperty);
    }

    public static void SetIsSelected(DependencyObject element, bool value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(IsSelectedProperty, value);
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

    public static string GetLabel(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (string?)element.GetValue(LabelProperty) ?? string.Empty;
    }

    public static void SetLabel(DependencyObject element, string value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(LabelProperty, value ?? string.Empty);
    }

    public static FrameworkElement? GetRangeScope(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (FrameworkElement?)element.GetValue(RangeScopeProperty);
    }

    public static void SetRangeScope(DependencyObject element, FrameworkElement? value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(RangeScopeProperty, value);
    }

    public static FrameworkElement? GetAnnouncementScope(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (FrameworkElement?)element.GetValue(AnnouncementScopeProperty);
    }

    public static void SetAnnouncementScope(DependencyObject element, FrameworkElement? value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(AnnouncementScopeProperty, value);
    }

    public static bool GetIsRangeSelected(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (bool)element.GetValue(IsRangeSelectedProperty);
    }

    public static void SetIsRangeSelected(DependencyObject element, bool value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(IsRangeSelectedProperty, value);
    }

    public static bool GetRangeActive(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (bool)element.GetValue(RangeActiveProperty);
    }

    public static void SetRangeActive(DependencyObject element, bool value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(RangeActiveProperty, value);
    }

    public static string GetRangeStart(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (string?)element.GetValue(RangeStartProperty) ?? string.Empty;
    }

    public static void SetRangeStart(DependencyObject element, string value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(RangeStartProperty, value ?? string.Empty);
    }

    public static string GetRangeEnd(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (string?)element.GetValue(RangeEndProperty) ?? string.Empty;
    }

    public static void SetRangeEnd(DependencyObject element, string value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(RangeEndProperty, value ?? string.Empty);
    }

    public static int GetRangeCount(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (int)element.GetValue(RangeCountProperty);
    }

    public static void SetRangeCount(DependencyObject element, int value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(RangeCountProperty, value);
    }

    public static (int Start, int End) ResolveRangeColumns(int anchorColumn, int endColumn) =>
        anchorColumn <= endColumn
            ? (anchorColumn, endColumn)
            : (endColumn, anchorColumn);

    public static bool ApplyRange(DependencyObject scope, DependencyObject anchor, DependencyObject end)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(anchor);
        ArgumentNullException.ThrowIfNull(end);

        FrameworkElement? resolvedScope = ResolveScope(scope, anchor);
        if (resolvedScope is null)
        {
            return false;
        }

        bool selected = GetSelectedState(anchor);
        return ApplyRangeCore(resolvedScope, anchor, end, selected, announce: true);
    }

    public static bool Toggle(DependencyObject slot)
    {
        ArgumentNullException.ThrowIfNull(slot);
        if (slot is not UIElement owner || !GetIsEnabled(slot) || !IsCandidateEnabled(slot))
        {
            return false;
        }

        FrameworkElement? scope = ResolveScope(slot, slot);
        if (scope is null)
        {
            return false;
        }

        ToggleOwner(owner, scope);
        return true;
    }

    private sealed record CandidateCoordinate(DependencyObject Element, int Row, int Column);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement owner)
        {
            return;
        }

        if ((bool)e.NewValue)
        {
            SlotState state = States.GetValue(owner, _ => new SlotState());
            if (state.PreviewKeyDownHandler is null)
            {
                state.PreviewKeyDownHandler = (_, args) => OnPreviewKeyDown(owner, args);
                owner.AddHandler(UIElement.PreviewKeyDownEvent, state.PreviewKeyDownHandler, true);
            }

            if (state.PreviewMouseDownHandler is null)
            {
                state.PreviewMouseDownHandler = (_, args) => OnPreviewMouseDown(owner, args);
                owner.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent,
                    state.PreviewMouseDownHandler, true);
            }

            if (state.GotKeyboardFocusHandler is null)
            {
                state.GotKeyboardFocusHandler = (_, args) => OnGotKeyboardFocus(owner, args);
                owner.AddHandler(Keyboard.GotKeyboardFocusEvent, state.GotKeyboardFocusHandler, true);
            }
        }
        else if (States.TryGetValue(owner, out SlotState? state))
        {
            if (state.PreviewKeyDownHandler is not null)
            {
                owner.RemoveHandler(UIElement.PreviewKeyDownEvent, state.PreviewKeyDownHandler);
                state.PreviewKeyDownHandler = null;
            }

            if (state.PreviewMouseDownHandler is not null)
            {
                owner.RemoveHandler(UIElement.PreviewMouseLeftButtonDownEvent,
                    state.PreviewMouseDownHandler);
                state.PreviewMouseDownHandler = null;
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
        if (!ReferenceEquals(args.OriginalSource, owner))
        {
            return;
        }

        FrameworkElement? scope = ResolveScope(owner, owner);
        if (scope is null)
        {
            return;
        }

        RangeState rangeState = RangeStates.GetValue(scope, _ => new RangeState());
        if ((Keyboard.Modifiers & ModifierKeys.Shift) == 0 || rangeState.Anchor is null)
        {
            rangeState.Anchor = owner;
        }
    }

    private static void OnPreviewMouseDown(UIElement owner, MouseButtonEventArgs args)
    {
        if (!GetIsEnabled(owner) || !IsCandidateEnabled(owner))
        {
            return;
        }

        FrameworkElement? scope = ResolveScope(owner, owner);
        if (scope is null)
        {
            return;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            args.Handled = true;
            RangeState rangeState = RangeStates.GetValue(scope, _ => new RangeState());
            if (rangeState.Anchor is null)
            {
                rangeState.Anchor = owner;
            }

            ApplyRangeCore(scope, rangeState.Anchor, owner,
                GetSelectedState(rangeState.Anchor), announce: true);
            return;
        }

        RangeState normalState = RangeStates.GetValue(scope, _ => new RangeState());
        normalState.Anchor = owner;
    }

    private static void OnPreviewKeyDown(UIElement owner, KeyEventArgs args)
    {
        if (!GetIsEnabled(owner) || !IsCandidateEnabled(owner))
        {
            return;
        }

        FrameworkElement? scope = ResolveScope(owner, owner);
        if (scope is null)
        {
            return;
        }

        if (args.Key == Key.Space)
        {
            args.Handled = true;
            ToggleOwner(owner, scope);
            return;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Shift) == 0
            || args.Key is not (Key.Left or Key.Right))
        {
            return;
        }

        args.Handled = true;
        RangeState rangeState = RangeStates.GetValue(scope, _ => new RangeState());
        if (rangeState.Anchor is null)
        {
            rangeState.Anchor = owner;
        }

        CandidateCoordinate? current = FindCandidates(scope)
            .FirstOrDefault(candidate => ReferenceEquals(candidate.Element, owner));
        if (current is null)
        {
            return;
        }

        bool rightToLeft = scope.FlowDirection == FlowDirection.RightToLeft;
        int step = args.Key == Key.Left
            ? (rightToLeft ? 1 : -1)
            : (rightToLeft ? -1 : 1);
        int targetColumn = current.Column + step;

        CandidateCoordinate? target = FindCandidates(scope)
            .FirstOrDefault(candidate =>
                candidate.Row == current.Row
                && candidate.Column == targetColumn
                && IsCandidateEnabled(candidate.Element));
        if (target is null)
        {
            return;
        }

        ApplyRangeCore(scope, rangeState.Anchor, target.Element,
            GetSelectedState(rangeState.Anchor), announce: true);
        if (target.Element is FrameworkElement framework)
        {
            framework.Focus();
        }
    }

    private static void ToggleOwner(UIElement owner, FrameworkElement scope)
    {
        bool next = !GetSelectedState(owner);
        string label = ResolveLabel(owner);
        SetSelectedState(owner, next);

        SetRangeActive(scope, false);
        SetRangeStart(scope, string.Empty);
        SetRangeEnd(scope, string.Empty);
        SetRangeCount(scope, 0);
        foreach (CandidateCoordinate candidate in FindCandidates(scope))
        {
            SetIsRangeSelected(candidate.Element, false);
        }

        FrameworkElement announcementScope =
            GetAnnouncementScope(owner) ?? GetAnnouncementScope(scope) ?? scope;
        LiveAnnouncer.Announce(
            announcementScope,
            next
                ? $"تم تحديد الحصة {label}"
                : $"تم إلغاء تحديد الحصة {label}",
            assertive: false);
    }

    private static bool ApplyRangeCore(
        FrameworkElement scope,
        DependencyObject anchor,
        DependencyObject end,
        bool selected,
        bool announce)
    {
        List<CandidateCoordinate> candidates = FindCandidates(scope);
        CandidateCoordinate? anchorCandidate = candidates.FirstOrDefault(candidate =>
            ReferenceEquals(candidate.Element, anchor));
        CandidateCoordinate? endCandidate = candidates.FirstOrDefault(candidate =>
            ReferenceEquals(candidate.Element, end));
        if (anchorCandidate is null || endCandidate is null)
        {
            return false;
        }

        (int start, int finish) = ResolveRangeColumns(
            anchorCandidate.Column,
            endCandidate.Column);
        int row = anchorCandidate.Row;
        List<DependencyObject> affected = candidates
            .Where(candidate =>
                candidate.Row == row
                && candidate.Column >= start
                && candidate.Column <= finish
                && IsCandidateEnabled(candidate.Element))
            .OrderBy(candidate => candidate.Column)
            .Select(candidate => candidate.Element)
            .ToList();

        if (affected.Count == 0)
        {
            return false;
        }

        string startLabel = ResolveLabel(anchorCandidate.Element);
        string endLabel = ResolveLabel(endCandidate.Element);
        string countLabel = affected.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);

        if (announce)
        {
            FrameworkElement announcementScope =
                GetAnnouncementScope(anchor)
                ?? GetAnnouncementScope(end)
                ?? GetAnnouncementScope(scope)
                ?? scope;
            LiveAnnouncer.Announce(
                announcementScope,
                $"النطاق من {startLabel} إلى {endLabel}: {countLabel} حصص؛ "
                + (selected ? "تم تحديد الغياب" : "تم إلغاء الغياب"),
                assertive: false);
        }

        SetRangeActive(scope, true);
        SetRangeStart(scope, startLabel);
        SetRangeEnd(scope, endLabel);
        SetRangeCount(scope, affected.Count);

        foreach (CandidateCoordinate candidate in candidates)
        {
            SetIsRangeSelected(candidate.Element,
                affected.Contains(candidate.Element));
        }

        foreach (DependencyObject slot in affected)
        {
            SetSelectedState(slot, selected);
        }

        return true;
    }

    private static FrameworkElement? ResolveScope(DependencyObject element, DependencyObject anchor)
    {
        FrameworkElement? explicitScope = GetRangeScope(anchor);
        if (explicitScope is not null)
        {
            return explicitScope;
        }

        DependencyObject? current = element;
        while (current is not null)
        {
            if (current is DataGrid or ItemsControl or Grid or Border or UserControl)
            {
                if (current is FrameworkElement framework)
                {
                    return framework;
                }
            }

            current = VisualParent(current);
        }

        return element as FrameworkElement;
    }

    private static DependencyObject? VisualParent(DependencyObject element)
    {
        DependencyObject? parent = System.Windows.Media.VisualTreeHelper.GetParent(element);
        if (parent is not null)
        {
            return parent;
        }

        return element is FrameworkElement framework ? framework.Parent : null;
    }

    private static List<CandidateCoordinate> FindCandidates(FrameworkElement scope)
    {
        List<CandidateCoordinate> result = [];
        int visualIndex = 0;

        void Collect(DependencyObject current)
        {
            if (current is DependencyObject candidate
                && current is FrameworkElement framework
                && !ReferenceEquals(current, scope)
                && IsPotentialCandidate(framework))
            {
                int row = GetCoordinateRow(scope, framework, visualIndex);
                int column = GetCoordinateColumn(scope, framework, visualIndex);
                result.Add(new CandidateCoordinate(candidate, row, column));
                visualIndex++;
            }

            int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(current);
            for (int index = 0; index < count; index++)
            {
                Collect(System.Windows.Media.VisualTreeHelper.GetChild(current, index));
            }
        }

        Collect(scope);
        return result
            .DistinctBy(candidate => candidate.Element)
            .OrderBy(candidate => candidate.Row)
            .ThenBy(candidate => candidate.Column)
            .ToList();
    }

    private static bool IsPotentialCandidate(FrameworkElement element) =>
        element.ReadLocalValue(ColumnIndexProperty) != DependencyProperty.UnsetValue
        || element.ReadLocalValue(RowIndexProperty) != DependencyProperty.UnsetValue
        || element is CheckBox
        || element is RadioButton
        || element is ToggleButton;

    private static int GetCoordinateRow(
        FrameworkElement scope,
        FrameworkElement candidate,
        int visualIndex)
    {
        if (scope is DataGrid dataGrid)
        {
            DataGridRow? row = FindAncestor<DataGridRow>(candidate);
            if (row is not null)
            {
                int rowIndex = dataGrid.ItemContainerGenerator.IndexFromContainer(row);
                if (rowIndex >= 0)
                {
                    return rowIndex;
                }
            }
        }

        if (candidate.ReadLocalValue(RowIndexProperty) != DependencyProperty.UnsetValue)
        {
            int row = GetRowIndex(candidate);
            if (row >= 0)
            {
                return row;
            }
        }

        if (candidate.Parent is Grid grid)
        {
            return Grid.GetRow(candidate);
        }

        return 0;
    }

    private static int GetCoordinateColumn(
        FrameworkElement scope,
        FrameworkElement candidate,
        int visualIndex)
    {
        if (candidate.ReadLocalValue(ColumnIndexProperty) != DependencyProperty.UnsetValue)
        {
            int column = GetColumnIndex(candidate);
            if (column >= 0)
            {
                return column;
            }
        }

        if (scope is DataGrid)
        {
            DataGridCell? cell = FindAncestor<DataGridCell>(candidate);
            if (cell?.Column is not null)
            {
                return cell.Column.DisplayIndex;
            }
        }

        if (candidate.Parent is Grid grid)
        {
            return Grid.GetColumn(candidate);
        }

        return visualIndex;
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

            current = VisualParent(current);
        }

        return null;
    }

    private static bool IsCandidateEnabled(DependencyObject candidate)
    {
        if (candidate is UIElement ui && !ui.IsEnabled)
        {
            return false;
        }

        if (!GetIsEnabled(candidate))
        {
            return false;
        }

        return true;
    }

    private static bool GetSelectedState(DependencyObject candidate)
    {
        if (candidate is ToggleButton toggle)
        {
            return toggle.IsChecked == true;
        }

        return GetIsSelected(candidate);
    }

    private static void SetSelectedState(DependencyObject candidate, bool selected)
    {
        if (candidate is ToggleButton toggle)
        {
            toggle.IsChecked = selected;
        }

        SetIsSelected(candidate, selected);
    }

    private static string ResolveLabel(DependencyObject candidate)
    {
        string attached = GetLabel(candidate);
        if (!string.IsNullOrWhiteSpace(attached))
        {
            return attached;
        }

        if (candidate is FrameworkElement framework)
        {
            string? automationName = AutomationProperties.GetName(framework);
            if (!string.IsNullOrWhiteSpace(automationName))
            {
                return automationName;
            }
        }

        int column = GetColumnIndex(candidate);
        return column >= 0 ? $"الحصة {column + 1}" : "الحصة";
    }
}
