using System.Windows;
using System.Windows.Controls;

namespace Pencil2.App.Students.Views;

public partial class StudentAccessCodesView : UserControl
{
    public StudentAccessCodesView() => InitializeComponent();

    private void OpenExportFormats(object sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu } button)
        {
            menu.PlacementTarget = button;
            menu.IsOpen = true;
        }
    }
}
