using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Pencil2.UI.Controls;

namespace Pencil2.App.Timetable.Views;

public partial class TimetableView : UserControl
{
    public TimetableView()
    {
        InitializeComponent();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        ModifierKeys modifiers = Keyboard.Modifiers;
        bool isTextEntry = e.OriginalSource is TextBoxBase || Keyboard.FocusedElement is TextBoxBase;
        if (e.Key == Key.Escape && ActivePicker.IsDropDownOpen)
        {
            ActivePicker.Close();
            e.Handled = true;
        }
        else if (e.Key == Key.Oem2 && modifiers == ModifierKeys.Shift && !isTextEntry)
        {
            ToggleShortcuts();
            e.Handled = true;
        }
        else if ((e.Key == Key.K && modifiers == ModifierKeys.Control)
            || (e.Key == Key.Oem2 && modifiers == ModifierKeys.None && !isTextEntry))
        {
            ActivePicker.BringIntoView();
            ActivePicker.Open();
            e.Handled = true;
        }
        else if (DataContext is TimetableViewModel vm)
        {
            e.Handled = vm.HandleShortcutKey(e.Key, modifiers, isTextEntry);
        }
    }

    private LookupPicker ActivePicker => ScheduleTabs.SelectedIndex switch
    {
        (int)TimetableTab.Students => ClassPicker,
        (int)TimetableTab.Rooms => RoomPicker,
        _ => TeacherPicker,
    };

    private void ToggleShortcuts()
    {
        Expander shortcuts = ScheduleTabs.SelectedIndex switch
        {
            (int)TimetableTab.Students => ClassShortcuts,
            (int)TimetableTab.Rooms => RoomShortcuts,
            _ => TeacherShortcuts,
        };
        shortcuts.IsExpanded = !shortcuts.IsExpanded;
        if (shortcuts.IsExpanded)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => shortcuts.BringIntoView());
        }
    }

    private void OnShowIssues(object sender, RoutedEventArgs e)
    {
        if (!Scaffold.IsCompact)
        {
            return;
        }

        ContentControl panel = ScheduleTabs.SelectedIndex switch
        {
            (int)TimetableTab.Students => ClassIssuesPanel,
            (int)TimetableTab.Rooms => RoomIssuesPanel,
            _ => TeacherIssuesPanel,
        };
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => panel.BringIntoView());
    }

    private void OnFocusIssueClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: TimetableIssueItem issue })
        {
            return;
        }

        WeeklyTimetableGrid grid = ScheduleTabs.SelectedIndex switch
        {
            (int)TimetableTab.Students => ClassSchedule,
            (int)TimetableTab.Rooms => RoomSchedule,
            _ => TeacherSchedule,
        };
        if (!grid.FocusIssue(issue) && DataContext is TimetableViewModel viewModel)
        {
            viewModel.StatusMessage = "لا توجد خانة مرتبطة بهذا التنبيه في الجدول المعروض.";
        }
    }

    private void OnClearSelected(object sender, RoutedEventArgs e)
    {
        if (DataContext is TimetableViewModel vm && vm.ConfirmClearSelectedLessonsCommand.CanExecute(null))
        {
            vm.ConfirmClearSelectedLessonsCommand.Execute(null);
        }
    }

    private void OnSelectTeachersTabClick(object sender, RoutedEventArgs e) =>
        ScheduleTabs.SelectedIndex = (int)TimetableTab.Teachers;

    private void OnSelectStudentsTabClick(object sender, RoutedEventArgs e) =>
        ScheduleTabs.SelectedIndex = (int)TimetableTab.Students;

    private void OnSelectRoomsTabClick(object sender, RoutedEventArgs e)
    {
        if (!CanSelectRoomsTab())
        {
            return;
        }

        ScheduleTabs.SelectedIndex = (int)TimetableTab.Rooms;
    }

    private void OnScheduleTabsSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, ScheduleTabs))
        {
            return;
        }

        if (ScheduleTabs.SelectedIndex == (int)TimetableTab.Rooms
            && DataContext is TimetableViewModel vm
            && !vm.CanViewRooms)
        {
            ScheduleTabs.SelectedIndex = (int)TimetableTab.Teachers;
        }
    }

    private bool CanSelectRoomsTab()
    {
        if (RoomsTabButton.Visibility != Visibility.Visible || !RoomsTabButton.IsEnabled)
        {
            return false;
        }

        return DataContext is not TimetableViewModel vm || vm.CanViewRooms;
    }
}
