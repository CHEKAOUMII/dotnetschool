using System.Globalization;
using System.Windows.Controls;
using System.Windows.Data;

namespace Pencil2.App.Absences.Views;

public partial class AbsenceAnalyticsView : UserControl
{
    public AbsenceAnalyticsView()
    {
        InitializeComponent();
    }
}

public sealed class AnalyticsBandMaxConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not double max)
        {
            return string.Empty;
        }

        return double.IsPositiveInfinity(max)
            ? "أكثر"
            : $"{max.ToString("0.##", culture)}%";
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
