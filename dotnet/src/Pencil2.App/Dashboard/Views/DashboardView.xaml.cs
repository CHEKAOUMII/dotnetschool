using System.Windows;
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

    private void SummaryCardsSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged)
        {
            // Include the icon, value, Arabic average badge and card margins.
            const double cardWidth = 310;
            SummaryCards.Columns = e.NewSize.Width switch
            {
                >= 4 * cardWidth => 4,
                >= 2 * cardWidth => 2,
                _ => 1,
            };
        }
    }
}
