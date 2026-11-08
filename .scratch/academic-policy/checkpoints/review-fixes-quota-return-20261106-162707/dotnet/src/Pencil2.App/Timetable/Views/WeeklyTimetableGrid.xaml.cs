using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Pencil2.Application.Timetable;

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

public sealed class HexToBrushConverter : IValueConverter
{
    private static readonly Dictionary<string, SolidColorBrush> BrushCache = new(StringComparer.OrdinalIgnoreCase);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not string hex || string.IsNullOrWhiteSpace(hex))
        {
            return DependencyProperty.UnsetValue;
        }

        if (BrushCache.TryGetValue(hex, out var cached))
        {
            return cached;
        }

        if (!hex.StartsWith('#') || (hex.Length != 7 && hex.Length != 9))
        {
            return DependencyProperty.UnsetValue;
        }

        var color = (Color)ColorConverter.ConvertFromString(hex);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        BrushCache[hex] = brush;
        return brush;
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

    private Point _dragOrigin;
    private FrameworkElement? _dragSource;
    private TimetableTeacherTabViewModel? _subscribedTab;

    public WeeklyTimetableGrid()
    {
        InitializeComponent();
        GotKeyboardFocus += (_, _) => RefreshEmptySlotStates();
        LostKeyboardFocus += (_, _) => RefreshEmptySlotStates();
        Loaded += (_, _) => OnTeacherTabChanged(null, TeacherTab);
        Unloaded += (_, _) => OnTeacherTabChanged(TeacherTab, null);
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

    private void OnGridModelChanged()
    {
        TeacherTab?.SyncGridModelStates(GridModel);
        RefreshEmptySlotStates();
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
            slot.Focusable = TeacherTab is not null && cell?.IsOccupied != true;
            slot.AllowDrop = TeacherTab?.CanEdit == true;
            AutomationProperties.SetName(slot, cell?.AccessibleName ?? (string)slot.Tag);
            bool isTarget = cell is not null && TeacherTab?.MovePreview?.TargetSpan is { } target
                && target.Day == cell.Day && target.ContainsSlot(cell.Period, cell.SlotKey);
            bool isBlocked = isTarget && TeacherTab?.MovePreview?.IsAllowed == false;
            string background = isBlocked ? "Pencil.DangerSoft"
                : isTarget || cell?.IsSelected == true ? "Pencil.PrimaryMist" : "Pencil.Background";
            bool highlighted = isTarget || cell?.IsSelected == true || slot.IsKeyboardFocused;
            slot.SetResourceReference(BackgroundProperty, background);
            slot.SetResourceReference(Border.BorderBrushProperty, highlighted ? "Pencil.Primary" : "Pencil.Border");
            slot.BorderThickness = new Thickness(highlighted ? 2 : 0.5);
            slot.Opacity = highlighted ? 1 : 0.35;
        }
    }

    private TimetableGridCellViewModel? ResolveEmptySlot(FrameworkElement slot)
    {
        if (slot.Tag is not string coordinates)
        {
            return null;
        }
        string[] parts = coordinates.Split('|');
        return parts.Length == 3 && Enum.TryParse(parts[1], out DayPeriod period)
            ? TeacherTab?.GetCell(parts[0], period, parts[2]) : null;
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
            var activity = tab.Workspace.DraftDocument.Activities.First(a => a.Id == lesson.PrimaryLesson.ActivityId);
            tab.SelectActivity(activity);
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
        if (TeacherTab is not { } tab || sender is not FrameworkElement { Tag: string tag })
        {
            return;
        }

        string[] parts = tag.Split('|');
        if (parts.Length < 3)
        {
            return;
        }

        string day = parts[0];
        DayPeriod period = Enum.TryParse<DayPeriod>(parts[1], out var p) ? p : DayPeriod.Morning;
        string slotKey = parts[2];
        ((FrameworkElement)sender).Focus();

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

        string clickedSlot = cell.StartSlot;
        if (cell.ColumnSpan > 1 && elem.ActualWidth > 0)
        {
            Point pos = e.GetPosition(elem);
            double width = elem.ActualWidth;
            double fromStart = elem.FlowDirection == FlowDirection.RightToLeft ? (width - pos.X) : pos.X;
            int slotOffset = (int)Math.Clamp(fromStart / (width / cell.ColumnSpan), 0, cell.ColumnSpan - 1);
            if (int.TryParse(cell.StartSlot.AsSpan(1), out int startIdx))
            {
                clickedSlot = $"H{startIdx + slotOffset}";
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

        tab.StartMove(activity);
        tab.SyncGridModelStates(GridModel);

        DragDrop.DoDragDrop(element, new DataObject(typeof(TimetableActivity), activity), DragDropEffects.Move);
    }

    private void OnCellDragOver(object sender, DragEventArgs e)
    {
        e.Effects = DragDropEffects.None;
        if (TeacherTab is not { IsMoving: true } tab)
        {
            return;
        }

        string day = string.Empty;
        DayPeriod period = DayPeriod.Morning;
        string slotKey = "H1";

        if (sender is FrameworkElement { DataContext: TimetableGridCell cell } elem)
        {
            day = cell.DayName;
            period = cell.Period;
            slotKey = cell.StartSlot;

            if (cell.ColumnSpan > 1 && elem.ActualWidth > 0)
            {
                Point pos = e.GetPosition(elem);
                double width = elem.ActualWidth;
                double fromStart = elem.FlowDirection == FlowDirection.RightToLeft ? (width - pos.X) : pos.X;
                int slotOffset = (int)Math.Clamp(fromStart / (width / cell.ColumnSpan), 0, cell.ColumnSpan - 1);
                if (int.TryParse(cell.StartSlot.AsSpan(1), out int startIdx))
                {
                    slotKey = $"H{startIdx + slotOffset}";
                }
            }
        }
        else if (sender is FrameworkElement { Tag: string tag })
        {
            string[] parts = tag.Split('|');
            if (parts.Length >= 3)
            {
                day = parts[0];
                period = Enum.TryParse<DayPeriod>(parts[1], out var p) ? p : DayPeriod.Morning;
                slotKey = parts[2];
            }
        }

        if (!string.IsNullOrWhiteSpace(day))
        {
            var preview = tab.HoverMoveTarget(day, period, slotKey);
            tab.SyncGridModelStates(GridModel);
            if (preview?.IsAllowed == true)
            {
                e.Effects = DragDropEffects.Move;
            }
        }
        e.Handled = true;
    }

    private void OnCellDrop(object sender, DragEventArgs e)
    {
        OnCellDragOver(sender, e);
        // Explicit confirmation required: Drop sets/keeps the target hovered/previewed
        // without auto-committing the move.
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
                else if (sender is FrameworkElement { Tag: string tag })
                {
                    string[] parts = tag.Split('|');
                    if (parts.Length >= 3)
                    {
                        string day = parts[0];
                        DayPeriod period = Enum.TryParse<DayPeriod>(parts[1], out var p) ? p : DayPeriod.Morning;
                        string slotKey = parts[2];
                        var vmCell = tab.GetCell(day, period, slotKey);
                        if (vmCell is not null)
                        {
                            tab.OpenAddLessonDialog(vmCell);
                            e.Handled = true;
                            return;
                        }
                    }
                }
            }
        }

        FocusNavigationDirection? direction = e.Key switch
        {
            Key.Left => FocusNavigationDirection.Left,
            Key.Right => FocusNavigationDirection.Right,
            Key.Up => FocusNavigationDirection.Up,
            Key.Down => FocusNavigationDirection.Down,
            _ => null,
        };
        if (direction is { } focusDirection && sender is UIElement focused)
        {
            e.Handled = focused.MoveFocus(new TraversalRequest(focusDirection));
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
