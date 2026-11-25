using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Pencil2.Application.Timetable;
using Pencil2.UI.Behaviors;

namespace Pencil2.App.Timetable.Views;

public sealed class DurationVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is string s && !string.IsNullOrWhiteSpace(s) && s != "1 س" && s != "1h")
        {
            return Visibility.Visible;
        }
        if (value is int count && count > 0)
        {
            return Visibility.Visible;
        }

        return Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public partial class WeeklyTimetableGrid : UserControl
{
    public static readonly RoutedEvent ClearRequestedEvent = EventManager.RegisterRoutedEvent(
        nameof(ClearRequested), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(WeeklyTimetableGrid));

    public event RoutedEventHandler ClearRequested
    {
        add => AddHandler(ClearRequestedEvent, value);
        remove => RemoveHandler(ClearRequestedEvent, value);
    }
    public static readonly DependencyProperty GridModelProperty =
        DependencyProperty.Register(
            nameof(GridModel),
            typeof(TimetableGridModel),
            typeof(WeeklyTimetableGrid),
            new PropertyMetadata(null, (d, e) => ((WeeklyTimetableGrid)d).OnGridModelChanged()));

    public static readonly DependencyProperty TeacherTabProperty =
        DependencyProperty.Register(
            nameof(TeacherTab),
            typeof(TimetableTeacherTabViewModel),
            typeof(WeeklyTimetableGrid),
            new PropertyMetadata(null, (d, e) => ((WeeklyTimetableGrid)d).OnTeacherTabChanged((TimetableTeacherTabViewModel?)e.OldValue, (TimetableTeacherTabViewModel?)e.NewValue)));

    public static readonly DependencyProperty IsInteractiveProperty =
        DependencyProperty.Register(
            nameof(IsInteractive),
            typeof(bool),
            typeof(WeeklyTimetableGrid),
            new PropertyMetadata(false));

    public static readonly DependencyProperty ShowLegendProperty =
        DependencyProperty.Register(
            nameof(ShowLegend),
            typeof(bool),
            typeof(WeeklyTimetableGrid),
            new PropertyMetadata(true));

    private Point _dragOrigin;
    private FrameworkElement? _dragSource;
    private int _grabSlotOffset;
    private int _dragOverVersion;
    private TimetableTeacherTabViewModel? _subscribedTab;

    public WeeklyTimetableGrid()
    {
        InitializeComponent();
        BuildEmptySlots();
        GotKeyboardFocus += (_, _) => RefreshEmptySlotStates();
        LostKeyboardFocus += (_, _) => RefreshEmptySlotStates();
        RequestBringIntoView += (_, e) =>
        {
            // Mouse focus must not scroll the lesson away from the drag origin.
            if (Mouse.LeftButton == MouseButtonState.Pressed)
            {
                e.Handled = true;
            }
        };
        Loaded += (_, _) => OnTeacherTabChanged(null, TeacherTab);
        Unloaded += (_, _) =>
        {
            OnTeacherTabChanged(TeacherTab, null);
        };
    }

    public TimetableGridModel? GridModel
    {
        get => (TimetableGridModel?)GetValue(GridModelProperty);
        set => SetValue(GridModelProperty, value);
    }

    public TimetableTeacherTabViewModel? TeacherTab
    {
        get => (TimetableTeacherTabViewModel?)GetValue(TeacherTabProperty);
        set => SetValue(TeacherTabProperty, value);
    }

    public bool IsInteractive
    {
        get => (bool)GetValue(IsInteractiveProperty);
        set => SetValue(IsInteractiveProperty, value);
    }

    public bool ShowLegend
    {
        get => (bool)GetValue(ShowLegendProperty);
        set => SetValue(ShowLegendProperty, value);
    }

    private static readonly DayPeriod[] SlotPeriods = [DayPeriod.Morning, DayPeriod.Afternoon];
    private const int SlotsPerPeriod = 4;

    private static string FormatSlotTag(string day, DayPeriod period, string slotKey) => $"{day}|{period}|{slotKey}";

    private static bool TryParseSlotTag(object? tag, out string day, out DayPeriod period, out string slotKey)
    {
        day = slotKey = string.Empty;
        period = default;
        string[]? parts = (tag as string)?.Split('|');
        if (parts is not { Length: 3 } || !Enum.TryParse(parts[1], out period))
        {
            return false;
        }
        day = parts[0];
        slotKey = parts[2];
        return true;
    }

    /// <summary>Creates the quiet background slot for every day/period/hour, matching the MasterGrid layout.</summary>
    private void BuildEmptySlots()
    {
        // Row 0 is the header; column 0 holds day labels and column 5 the midday break.
        for (int dayIndex = 0; dayIndex < TimetableDays.StandardDays.Count; dayIndex++)
        {
            for (int periodIndex = 0; periodIndex < SlotPeriods.Length; periodIndex++)
            {
                for (int hour = 1; hour <= SlotsPerPeriod; hour++)
                {
                    string slotTag = FormatSlotTag(
                        TimetableDays.StandardDays[dayIndex],
                        SlotPeriods[periodIndex],
                        $"H{hour}");
                    var slot = new Border
                    {
                        Tag = slotTag,
                        Focusable = true,
                        AllowDrop = true,
                    };
                    int navigationColumn = periodIndex == 0 ? hour - 1 : 3 + hour;
                    RovingGridBehavior.SetRowIndex(slot, dayIndex);
                    RovingGridBehavior.SetColumnIndex(slot, navigationColumn);
                    SlotRangeBehavior.SetIsEnabled(slot, true);
                    SlotRangeBehavior.SetRowIndex(slot, dayIndex);
                    SlotRangeBehavior.SetColumnIndex(slot, navigationColumn);
                    SlotRangeBehavior.SetLabel(slot, slotTag);
                    SlotRangeBehavior.SetRangeScope(slot, MasterGrid);
                    SlotRangeBehavior.SetIsSelected(slot, false);
                    slot.SetResourceReference(StyleProperty, "Ui.Timetable.EmptyCell");
                    slot.GotKeyboardFocus += OnSlotKeyboardFocus;
                    slot.DragOver += OnCellDragOver;
                    slot.Drop += OnCellDrop;
                    slot.PreviewMouseDown += OnEmptySlotMouseDown;
                    slot.KeyDown += OnGridKeyDown;
                    Grid.SetRow(slot, dayIndex + 1);
                    Grid.SetColumn(slot, periodIndex == 0 ? hour : SlotsPerPeriod + 1 + hour);
                    MasterGrid.Children.Add(slot);
                }
            }
        }
    }

    private void OnGridModelChanged()
    {
        RebuildLessonCards();
        RefreshLegendItems();
        TeacherTab?.SyncGridModelStates(GridModel);
        RefreshEmptySlotStates();
    }

    private void RebuildLessonCards()
    {
        RovingGridCoordinate? focusedCoordinate =
            (Keyboard.FocusedElement as FrameworkElement)?.DataContext is TimetableGridCell focusedCell
                ? new RovingGridCoordinate(focusedCell.NavigationRow, focusedCell.NavigationColumn)
                : null;

        foreach (ContentPresenter card in MasterGrid.Children.OfType<ContentPresenter>().ToArray())
        {
            MasterGrid.Children.Remove(card);
        }
        if (GridModel is not { } model)
        {
            return;
        }
        foreach (TimetableGridCell cell in model.Cells)
        {
            MasterGrid.Children.Add(CreateLessonCard(cell));
        }

        if (focusedCoordinate is { } coordinate)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (FindLessonCard(coordinate) is { } border)
                {
                    border.Focus();
                    return;
                }

                Border? emptySlot = MasterGrid.Children.OfType<Border>()
                    .FirstOrDefault(candidate =>
                        candidate.Focusable
                        && RovingGridBehavior.GetRowIndex(candidate) == coordinate.Row
                        && RovingGridBehavior.GetColumnIndex(candidate) == coordinate.Column);
                emptySlot?.Focus();
            });
        }
    }

    private Border? FindLessonCard(RovingGridCoordinate coordinate)
    {
        foreach (ContentPresenter presenter in MasterGrid.Children.OfType<ContentPresenter>())
        {
            if (presenter.Content is not TimetableGridCell cell
                || cell.NavigationRow != coordinate.Row
                || cell.NavigationColumn != coordinate.Column)
            {
                continue;
            }

            if (GetLessonCard(presenter) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    internal bool FocusIssue(TimetableIssueItem issue)
    {
        Border? card = FindActivityCard(issue.ActivityId) ?? FindActivityCard(issue.ConflictingActivityId);
        if (card is null)
        {
            return false;
        }

        card.BringIntoView();
        return card.Focus();
    }

    private Border? FindActivityCard(string? activityId)
    {
        if (string.IsNullOrWhiteSpace(activityId))
        {
            return null;
        }

        var presenter = MasterGrid.Children.OfType<ContentPresenter>().FirstOrDefault(card =>
            card.Content is TimetableGridCell cell && cell.Lessons.Any(lesson => lesson.ActivityId == activityId));
        return presenter is null ? null : GetLessonCard(presenter);
    }

    private static Border? GetLessonCard(ContentPresenter presenter)
    {
        presenter.ApplyTemplate();
        return FindVisualChildren<Border>(presenter).FirstOrDefault(border => border.Name == "CellCard");
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                yield return match;
            }

            foreach (T nested in FindVisualChildren<T>(child))
            {
                yield return nested;
            }
        }
    }

    private void RefreshLegendItems()
    {
        if (FindName("LegendItemsControl") is not ItemsControl legend)
        {
            return;
        }

        IReadOnlyList<TimetableLegendItem>? items = GridModel?.LegendItems;
        legend.ItemsSource = items;
    }

    private ContentPresenter CreateLessonCard(TimetableGridCell cell)
    {
        // Headers, empty slots and lesson spans must use the same measured grid coordinates.
        var card = new ContentPresenter
        {
            Content = cell,
            ContentTemplate = (DataTemplate)Resources["LessonCardTemplate"],
            VerticalAlignment = cell.CellVerticalAlignment,
            Height = cell.CellHeight ?? double.NaN,
            Margin = cell.CellMargin,
            ClipToBounds = true,
        };
        Grid.SetRow(card, cell.GridRow);
        Grid.SetColumn(card, cell.GridColumn);
        Grid.SetColumnSpan(card, cell.ColumnSpan);
        Panel.SetZIndex(card, 2);
        return card;
    }

    private void OnTeacherTabChanged(TimetableTeacherTabViewModel? oldTab, TimetableTeacherTabViewModel? newTab)
    {
        oldTab = _subscribedTab;
        if (ReferenceEquals(oldTab, newTab))
        {
            return;
        }
        _subscribedTab = newTab;
        if (oldTab is not null)
        {
            oldTab.PropertyChanged -= OnTeacherTabPropertyChanged;
            if (oldTab.Workspace is { } ws)
            {
                ws.DraftChanged -= OnWorkspaceDraftChanged;
            }
        }

        if (newTab is not null)
        {
            newTab.PropertyChanged += OnTeacherTabPropertyChanged;
            if (newTab.Workspace is { } ws)
            {
                ws.DraftChanged += OnWorkspaceDraftChanged;
            }
            newTab.SyncGridModelStates(GridModel);
        }
        RefreshEmptySlotStates();
    }

    private void OnTeacherTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Status/banner text never changes how slots look; skipping it avoids a full grid pass per DragOver.
        if (e.PropertyName is nameof(TimetableTeacherTabViewModel.MoveStatusMessage)
            or nameof(TimetableTeacherTabViewModel.DragRejectionMessage)
            or nameof(TimetableTeacherTabViewModel.HasDragRejection)
            or nameof(TimetableTeacherTabViewModel.ShowMoveBanner)
            or nameof(TimetableTeacherTabViewModel.CanConfirmMove))
        {
            return;
        }
        RefreshGridState();
    }

    private void OnWorkspaceDraftChanged(object? sender, TimetableDraftChangedEventArgs e)
    {
        RefreshGridState();
    }

    private void RefreshGridState()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(RefreshGridState);
            return;
        }
        TeacherTab?.SyncGridModelStates(GridModel);
        RefreshEmptySlotStates();
    }

    private void RefreshEmptySlotStates()
    {
        if (MasterGrid is null)
        {
            return;
        }
        foreach (var slot in MasterGrid.Children.OfType<Border>().Where(border => border.Tag is string))
        {
            var cell = ResolveEmptySlot(slot);
            slot.DataContext = cell;
            slot.Focusable = TeacherTab is not null && cell?.IsOccupied != true;
            slot.AllowDrop = TeacherTab?.CanEdit == true;
            AutomationProperties.SetName(slot, cell?.AccessibleName ?? (string)slot.Tag);
            bool isTarget = cell is { IsOccupied: false } && TeacherTab?.MovePreview?.TargetSpan is { } target
                && target.Day == cell.Day && target.ContainsSlot(cell.Period, cell.SlotKey);
            bool? available = TeacherTab?.IsMoving == true ? cell?.CanAcceptMove : null;
            string background = available is not null ? available.Value ? "Pencil.SuccessSoft" : "Pencil.DangerSoft"
                : isTarget || cell?.IsSelected == true ? "Pencil.PrimaryMist" : "Pencil.Background";
            bool highlighted = isTarget || cell?.IsSelected == true || slot.IsKeyboardFocused;
            slot.SetResourceReference(BackgroundProperty, background);
            string border = available is not null ? available.Value ? "Pencil.Success" : "Pencil.Danger"
                : highlighted ? "Pencil.Primary" : "Pencil.Border";
            slot.SetResourceReference(Border.BorderBrushProperty, border);
            slot.BorderThickness = new Thickness(highlighted ? 2 : 1);
            slot.Opacity = 1.0;
            SlotRangeBehavior.SetIsSelected(slot, cell?.IsSelected == true);
        }
    }

    private TimetableGridCellViewModel? ResolveEmptySlot(FrameworkElement slot)
    {
        return TryParseSlotTag(slot.Tag, out string day, out DayPeriod period, out string slotKey)
            ? TeacherTab?.GetCell(day, period, slotKey) : null;
    }

    private void OnSlotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (TeacherTab is not { } tab || sender is not FrameworkElement element)
        {
            return;
        }
        if (tab.IsMoving)
        {
            PreviewFocusedTarget(element);
        }
        else if (element.DataContext is TimetableGridCell lesson)
        {
            var activity = tab.Workspace.DraftDocument.Activities.FirstOrDefault(a => a.Id == lesson.PrimaryLesson.ActivityId);
            if (activity is not null)
            {
                tab.SelectActivity(activity);
            }
        }
        else if (ResolveEmptySlot(element) is { } slot)
        {
            tab.SelectCell(slot);
        }
        RefreshEmptySlotStates();
    }

    private void PreviewFocusedTarget(FrameworkElement element)
    {
        if (element.DataContext is TimetableGridCell lesson)
        {
            TeacherTab?.HoverMoveTarget(lesson.DayName, lesson.Period, lesson.StartSlot);
        }
        else if (ResolveEmptySlot(element) is { } slot)
        {
            TeacherTab?.HoverMoveTarget(slot.Day, slot.Period, slot.SlotKey);
        }
    }

    private void OnEmptySlotMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (TeacherTab is not { } tab || sender is not FrameworkElement element
            || !TryParseSlotTag(element.Tag, out string day, out DayPeriod period, out string slotKey))
        {
            return;
        }

        element.Focus();

        if (tab.IsMoving)
        {
            tab.HoverMoveTarget(day, period, slotKey);
            tab.SyncGridModelStates(GridModel);
            e.Handled = true;
            return;
        }

        var cell = tab.GetCell(day, period, slotKey);
        if (cell is not null)
        {
            if (e.ClickCount == 2 && tab.CanEdit)
            {
                tab.OpenAddLessonDialog(cell);
            }
            else if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                tab.ToggleCellSelection(cell);
            }
            else
            {
                tab.SelectCell(cell);
            }
            tab.SyncGridModelStates(GridModel);
        }
    }

    private void OnCellMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragOrigin = e.GetPosition(this);
        _dragSource = sender as FrameworkElement;

        if (TeacherTab is not { } tab || sender is not FrameworkElement { DataContext: TimetableGridCell cell } elem)
        {
            return;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0)
        {
            elem.Focus();
        }
        if (tab.CanEdit)
        {
            elem.CaptureMouse();
        }

        string clickedSlot = cell.StartSlot;
        _grabSlotOffset = 0;
        if (cell.ColumnSpan > 1 && elem.ActualWidth > 0)
        {
            Point pos = e.GetPosition(elem);
            double width = elem.ActualWidth;
            double fromStart = elem.FlowDirection == FlowDirection.RightToLeft ? (width - pos.X) : pos.X;
            int slotOffset = (int)Math.Clamp(fromStart / (width / cell.ColumnSpan), 0, cell.ColumnSpan - 1);
            if (int.TryParse(cell.StartSlot.AsSpan(1), out int startIdx))
            {
                clickedSlot = $"H{startIdx + slotOffset}";
                _grabSlotOffset = slotOffset;
            }
        }

        if (tab.IsMoving)
        {
            tab.HoverMoveTarget(cell.DayName, cell.Period, clickedSlot);
            tab.SyncGridModelStates(GridModel);
            e.Handled = true;
            return;
        }

        var activity = tab.Workspace.DraftDocument.Activities.FirstOrDefault(a => a.Id == cell.PrimaryLesson.ActivityId);

        var vmCell = tab.GetCell(cell.DayName, cell.Period, clickedSlot) ?? tab.GetCell(cell.DayName, cell.Period, cell.StartSlot);
        if (vmCell is not null)
        {
            if (e.ClickCount == 2 && tab.CanEdit)
            {
                // The modal dialog swallows the mouse-up, so drop the capture and drag state first.
                _dragSource = null;
                elem.ReleaseMouseCapture();
                if (activity is not null)
                {
                    tab.OpenEditLessonDialog(activity);
                }
                else if (vmCell.Lesson is not null)
                {
                    tab.OpenEditLessonDialog(vmCell.Lesson);
                }
                else
                {
                    tab.OpenAddLessonDialog(vmCell);
                }
                e.Handled = true;
                return;
            }

            if (activity is not null)
            {
                tab.SelectActivity(activity, (Keyboard.Modifiers & ModifierKeys.Control) != 0);
            }
            else
            {
                tab.SelectCell(vmCell);
            }
            tab.SyncGridModelStates(GridModel);
        }
    }

    private void OnCellMouseUp(object sender, MouseButtonEventArgs e)
    {
        _dragSource = null;
        if (sender is FrameworkElement { IsMouseCaptured: true } element)
        {
            element.ReleaseMouseCapture();
        }
    }

    private void OnCellMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || !ReferenceEquals(sender, _dragSource)
            || sender is not FrameworkElement { DataContext: TimetableGridCell cell } element
            || TeacherTab is not { CanEdit: true } tab)
        {
            return;
        }

        Point position = e.GetPosition(this);
        if (Math.Abs(position.X - _dragOrigin.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(position.Y - _dragOrigin.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        _dragSource = null;
        element.ReleaseMouseCapture();

        var activity = tab.Workspace.DraftDocument.Activities.FirstOrDefault(a => a.Id == cell.PrimaryLesson.ActivityId);
        if (activity is null)
        {
            var vmCell = tab.GetCell(cell.DayName, cell.Period, cell.StartSlot);
            activity = vmCell?.Lesson;
        }

        if (activity is null)
        {
            return;
        }

        tab.StartDrag(activity);
        tab.SyncGridModelStates(GridModel);

        try
        {
            DragDrop.DoDragDrop(element, new DataObject(typeof(TimetableActivity), activity), DragDropEffects.Move);
        }
        finally
        {
            tab.FinishDrag();
        }
    }

    private void OnQueryContinueDrag(object sender, QueryContinueDragEventArgs e)
    {
        if (TeacherTab is not { IsDragging: true } tab)
        {
            return;
        }
        if (e.EscapePressed)
        {
            tab.CancelMove();
        }
        else if ((e.KeyStates & DragDropKeyStates.LeftMouseButton) == 0)
        {
            tab.RecordDragRelease();
        }
    }

    private void OnCellDragLeave(object sender, DragEventArgs e)
    {
        // Moving between slots raises DragLeave then DragOver back to back. Clear only if no
        // DragOver follows, otherwise the preview and banner flicker on every slot crossing.
        int version = _dragOverVersion;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (version == _dragOverVersion)
            {
                TeacherTab?.LeaveDragTarget();
            }
        });
    }

    private void OnCellDragOver(object sender, DragEventArgs e)
    {
        e.Effects = DragDropEffects.None;
        e.Handled = true;
        _dragOverVersion++;
        if (TeacherTab is not { IsDragging: true } tab
            || e.Data.GetData(typeof(TimetableActivity)) is not TimetableActivity dragged
            || dragged.Id != tab.MovingActivity?.Id
            || sender is not FrameworkElement element || ResolveEmptySlot(element) is not { IsOccupied: false } cell)
        {
            return;
        }

        // Keep the lesson's start aligned with the slot the user grabbed, not the one under the pointer.
        string targetSlot = cell.SlotKey;
        if (_grabSlotOffset > 0 && int.TryParse(targetSlot.AsSpan(1), out int hoveredIndex))
        {
            targetSlot = $"H{Math.Max(1, hoveredIndex - _grabSlotOffset)}";
        }

        var previous = tab.MovePreview;
        var preview = tab.HoverMoveTarget(cell.Day, cell.Period, targetSlot);
        if (!ReferenceEquals(previous, preview))
        {
            tab.SyncGridModelStates(GridModel);
        }
        if (preview?.IsAllowed == true && e.AllowedEffects.HasFlag(DragDropEffects.Move))
        {
            e.Effects = DragDropEffects.Move;
        }
    }

    /// <summary>
    /// Empty slots handle their own DragOver. Anything that bubbles up to the grid (lesson cards, headers)
    /// never accepts a drop, but hovering a lesson reports why instead of failing silently.
    /// </summary>
    private void OnOccupiedCellDragOver(object sender, DragEventArgs e)
    {
        e.Effects = DragDropEffects.None;
        e.Handled = true;
        _dragOverVersion++;
        if (TeacherTab is not { IsDragging: true } tab
            || e.OriginalSource is not FrameworkElement { DataContext: TimetableGridCell cell })
        {
            return;
        }

        if (cell.Lessons.Any(lesson => lesson.ActivityId == tab.MovingActivity?.Id))
        {
            // Hovering the lesson being dragged is neither a target nor an error.
            tab.LeaveDragTarget();
            return;
        }

        var previous = tab.MovePreview;
        var preview = tab.HoverMoveTarget(cell.DayName, cell.Period, cell.StartSlot);
        if (!ReferenceEquals(previous, preview))
        {
            tab.SyncGridModelStates(GridModel);
        }
    }

    private void OnCellDrop(object sender, DragEventArgs e)
    {
        OnCellDragOver(sender, e);
        if (e.Effects == DragDropEffects.Move && TeacherTab is { } tab && tab.MovePreview?.TargetSpan is { } target)
        {
            e.Effects = tab.ConfirmMove(target.Day, target.Period, target.StartSlot)?.Success == true
                ? DragDropEffects.Move : DragDropEffects.None;
        }
    }

    private void OnGridKeyDown(object sender, KeyEventArgs e)
    {
        if (TeacherTab is not { } tab)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            if (tab.IsMoving)
            {
                tab.CancelMove();
            }
            else
            {
                tab.ClearSelection();
            }
            tab.SyncGridModelStates(GridModel);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.M && (Keyboard.Modifiers == ModifierKeys.None || Keyboard.Modifiers == ModifierKeys.Control))
        {
            if (tab.CanStartMove)
            {
                tab.StartMoveCommand.Execute(null);
                tab.SyncGridModelStates(GridModel);
                e.Handled = true;
                return;
            }
        }

        if (e.Key == Key.Delete)
        {
            if (tab.CanClearSelectedLessons)
            {
                RaiseEvent(new RoutedEventArgs(ClearRequestedEvent, this));
                tab.SyncGridModelStates(GridModel);
                e.Handled = true;
                return;
            }
        }

        if (e.Key == Key.Enter || e.Key == Key.Space)
        {
            if (tab.IsMoving)
            {
                if (sender is FrameworkElement element)
                {
                    PreviewFocusedTarget(element);
                }
                if (tab.CanConfirmMove)
                {
                    tab.ConfirmMoveCommand.Execute(null);
                    tab.SyncGridModelStates(GridModel);
                    e.Handled = true;
                    return;
                }
            }
            else if (tab.CanEdit)
            {
                if (sender is FrameworkElement { DataContext: TimetableGridCell cell })
                {
                    var act = tab.Workspace.DraftDocument.Activities.FirstOrDefault(a => a.Id == cell.PrimaryLesson.ActivityId);
                    if (act is not null)
                    {
                        tab.OpenEditLessonDialog(act);
                        e.Handled = true;
                        return;
                    }
                }
                else if (sender is FrameworkElement slotElement
                    && TryParseSlotTag(slotElement.Tag, out string day, out DayPeriod period, out string slotKey)
                    && tab.GetCell(day, period, slotKey) is { } vmCell)
                {
                    tab.OpenAddLessonDialog(vmCell);
                    e.Handled = true;
                    return;
                }
            }
        }

    }

    private void OnEditCellActivityClick(object sender, RoutedEventArgs e)
    {
        if (TeacherTab is not { CanEdit: true } tab
            || sender is not MenuItem { DataContext: TimetableLessonBlock block })
        {
            return;
        }

        var activity = tab.Workspace.DraftDocument.Activities.FirstOrDefault(a => a.Id == block.ActivityId);
        if (activity is not null)
        {
            tab.OpenEditLessonDialog(activity);
        }
    }
}
