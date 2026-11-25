using System.Globalization;
using System.Windows.Data;

namespace Pencil2.App.Teachers;

public sealed class AssignmentConfidenceSelectionConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        string.Equals(value as string, parameter as string, StringComparison.Ordinal);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true && parameter is string confidence ? confidence : Binding.DoNothing;
}
