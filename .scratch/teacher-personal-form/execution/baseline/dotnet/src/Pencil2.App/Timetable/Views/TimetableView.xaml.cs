using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Pencil2.Application.Timetable;

namespace Pencil2.App.Timetable.Views;

public partial class TimetableView : UserControl
{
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

    private void OnExportButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.ContextMenu is not null)
        {
            btn.ContextMenu.PlacementTarget = btn;
            btn.ContextMenu.Placement = PlacementMode.Bottom;
            btn.ContextMenu.IsOpen = true;
        }
    }

    private void OnToggleHelpClick(object sender, RoutedEventArgs e)
    {
        TeacherHelp.IsExpanded = !TeacherHelp.IsExpanded;
    }

    private void OnClearSelected(object sender, RoutedEventArgs e)
    {
        if (DataContext is TimetableViewModel { TeacherTab: { } tab } && tab.ClearSelectedLessonsCommand.CanExecute(null))
        {
            Window? owner = Window.GetWindow(this);
            MessageBoxResult result = owner is not null
                ? MessageBox.Show(owner, "مسح الحصص المحددة بالكامل؟", "تأكيد", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign)
                : MessageBox.Show("مسح الحصص المحددة بالكامل؟", "تأكيد", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);

            if (result == MessageBoxResult.Yes)
            {
                tab.ClearSelectedLessonsCommand.Execute(null);
            }
        }
    }

}
