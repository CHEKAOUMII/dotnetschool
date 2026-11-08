using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Pencil2.Application.Timetable;

namespace Pencil2.App.Timetable.Views;

public partial class TimetableView : UserControl
{
    private Point _dragOrigin;
    private Button? _dragSource;
    public TimetableView()
    {
        InitializeComponent();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Oem2 && Keyboard.Modifiers == ModifierKeys.Shift && Keyboard.FocusedElement is not TextBoxBase)
        {
            TeacherHelp.IsExpanded = !TeacherHelp.IsExpanded;
            e.Handled = true;
            return;
        }
        if ((e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control)
            || (e.Key == Key.Oem2 && Keyboard.Modifiers == ModifierKeys.None && Keyboard.FocusedElement is not TextBoxBase))
        {
            TeacherSearch.Focus();
            TeacherSearch.SelectAll();
            e.Handled = true;
            return;
        }
        if (DataContext is TimetableViewModel vm)
        {
            bool isTextEntry = e.OriginalSource is TextBoxBase || Keyboard.FocusedElement is TextBoxBase;
            e.Handled = vm.HandleShortcutKey(e.Key, Keyboard.Modifiers, isTextEntry);
        }
    }

    private void OnCellClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is TimetableViewModel { TeacherTab: { } tab } && sender is Button { DataContext: TimetableGridCellViewModel cell })
        {
            if (tab.IsMoving)
            {
                tab.HoverMoveTarget(cell.Day, cell.Period, cell.SlotKey);
            }
            else if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                tab.ToggleCellSelection(cell);
            }
            else
            {
                tab.SelectCell(cell);
            }
        }
    }

    private void OnCellDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is TimetableViewModel { TeacherTab: { } tab } && sender is Button { DataContext: TimetableGridCellViewModel cell })
        {
            if (tab.IsMoving)
            {
                return;
            }
            if (cell.Lesson is null)
            {
                tab.OpenAddLessonDialog(cell);
            }
            else
            {
                tab.OpenEditLessonDialog(cell.Lesson);
            }
        }
    }

    private void OnClearSelected(object sender, RoutedEventArgs e)
    {
        if (DataContext is TimetableViewModel { TeacherTab: { } tab } && tab.ClearSelectedLessonsCommand.CanExecute(null)
            && MessageBox.Show("مسح الحصص المحددة بالكامل؟", "تأكيد", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
        {
            tab.ClearSelectedLessonsCommand.Execute(null);
        }
    }

    private void OnEditCellActivity(object sender, RoutedEventArgs e)
    {
        if (DataContext is TimetableViewModel { TeacherTab: { } tab }
            && sender is MenuItem { DataContext: TimetableActivity activity })
        {
            tab.OpenEditLessonDialog(activity);
        }
    }

    private void OnCellMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragOrigin = e.GetPosition(this);
        _dragSource = sender as Button;
    }

    private void OnCellMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || !ReferenceEquals(sender, _dragSource)
            || sender is not Button { DataContext: TimetableGridCellViewModel cell } button
            || DataContext is not TimetableViewModel { TeacherTab: { CanEdit: true } tab })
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
        tab.StartMove(cell);
        if (tab.MovingActivity is { } activity)
        {
            DragDrop.DoDragDrop(button, new DataObject(typeof(TimetableActivity), activity), DragDropEffects.Move);
        }
    }

    private void OnCellDragOver(object sender, DragEventArgs e)
    {
        e.Effects = DragDropEffects.None;
        if (e.Data.GetDataPresent(typeof(TimetableActivity))
            && sender is Button { DataContext: TimetableGridCellViewModel cell }
            && DataContext is TimetableViewModel { TeacherTab: { IsMoving: true } tab })
        {
            if (tab.HoverMoveTarget(cell.Day, cell.Period, cell.SlotKey)?.IsAllowed == true)
            {
                e.Effects = DragDropEffects.Move;
            }
        }
        e.Handled = true;
    }

    private void OnCellDrop(object sender, DragEventArgs e)
    {
        OnCellDragOver(sender, e);
    }
}
