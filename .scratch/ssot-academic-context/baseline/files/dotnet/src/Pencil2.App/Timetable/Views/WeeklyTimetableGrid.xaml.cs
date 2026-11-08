using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace Pencil2.App.Timetable.Views;

public sealed class DurationVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is string s && !string.IsNullOrWhiteSpace(s) && s != "1 س" && s != "1h")
        {
            return Visibility.Visible;
        }

        return Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public partial class WeeklyTimetableGrid : UserControl
{
    public static readonly DependencyProperty GridModelProperty =
        DependencyProperty.Register(
            nameof(GridModel),
            typeof(TimetableGridModel),
            typeof(WeeklyTimetableGrid),
            new PropertyMetadata(null));

    public WeeklyTimetableGrid()
    {
        InitializeComponent();
    }

    public TimetableGridModel? GridModel
    {
        get => (TimetableGridModel?)GetValue(GridModelProperty);
        set => SetValue(GridModelProperty, value);
    }
}
