using System.Windows.Controls;
using Pencil2.Application.Students;

namespace Pencil2.App.Students.Views;

public partial class StudentsStatusView : UserControl
{
    public StudentsStatusView()
    {
        InitializeComponent();
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is StudentsStatusViewModel viewModel)
        {
            viewModel.SetSelectedRows(RowsGrid.SelectedItems.OfType<StudentWithStatus>());
        }
    }
}
