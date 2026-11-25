using System.Windows.Controls;

namespace Pencil2.App.Dashboard.Views;

// Data loading is driven by the shell through IPageActivation, not by Loaded:
// WPF reuses this view when the page is re-shown after a year/cycle switch.
public partial class DashboardView : UserControl
{
    public DashboardView()
    {
        InitializeComponent();
    }
}
