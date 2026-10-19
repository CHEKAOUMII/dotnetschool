// Shared staff/students reconstruction (§4): horizontal stat-tile row.
using System.Collections;
using System.Windows;
using System.Windows.Controls;

namespace Pencil2.App.Common;

public partial class StatCardRow : UserControl
{
    public static readonly DependencyProperty CardsProperty =
        DependencyProperty.Register(nameof(Cards), typeof(IEnumerable), typeof(StatCardRow),
            new PropertyMetadata(null));

    public StatCardRow()
    {
        InitializeComponent();
    }

    public IEnumerable? Cards
    {
        get => (IEnumerable?)GetValue(CardsProperty);
        set => SetValue(CardsProperty, value);
    }
}
