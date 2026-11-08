using System.Windows.Controls;
using System.Windows.Input;

namespace Pencil2.App.Students.Views;

public partial class StudentsListView : UserControl
{
    public StudentsListView()
    {
        InitializeComponent();
        // Data loading is driven by the shell through IPageActivation, not by
        // Loaded: WPF reuses this view when the page is re-shown after a
        // year/cycle switch, so Loaded would not fire for the new view-model.
        PreviewKeyDown += OnPreviewKeyDown;
        SearchBox.KeyDown += OnSearchBoxKeyDown;
        StudentsGrid.MouseDoubleClick += OnGridDoubleClick;
    }

    private void OnGridDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is StudentsListViewModel vm && vm.Selected is not null &&
            vm.OpenCardCommand.CanExecute(vm.Selected))
        {
            vm.OpenCardCommand.Execute(vm.Selected);
            e.Handled = true;
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            SearchBox.FocusInput();
            SearchBox.SelectAll();
            e.Handled = true;
        }
    }

    private void OnSearchBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is StudentsListViewModel vm &&
            vm.SearchCommand.CanExecute(null))
        {
            vm.SearchCommand.Execute(null);
            e.Handled = true;
        }
    }
}
