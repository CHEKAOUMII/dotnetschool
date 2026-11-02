using System.Collections;
using System.Windows;
using System.Windows.Controls;

namespace Pencil2.UI.Controls;

/// <summary>Horizontal row of <see cref="StatCard"/> tiles built from <see cref="StatCardData"/> items.</summary>
public class StatCardRow : Control
{
    public static readonly DependencyProperty CardsProperty = DependencyProperty.Register(
        nameof(Cards), typeof(IEnumerable), typeof(StatCardRow), new PropertyMetadata(null));

    static StatCardRow() =>
        DefaultStyleKeyProperty.OverrideMetadata(typeof(StatCardRow), new FrameworkPropertyMetadata(typeof(StatCardRow)));

    public IEnumerable? Cards
    {
        get => (IEnumerable?)GetValue(CardsProperty);
        set => SetValue(CardsProperty, value);
    }
}
