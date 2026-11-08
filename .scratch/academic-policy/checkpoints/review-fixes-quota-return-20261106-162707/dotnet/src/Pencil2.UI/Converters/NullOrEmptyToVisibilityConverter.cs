using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Pencil2.UI.Converters;

/// <summary>
/// Visible when the value is not null/empty (strings, collections, sequences); with
/// <see cref="Invert"/> visible when it is empty.
/// </summary>
public sealed class NullOrEmptyToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool empty = value switch
        {
            null => true,
            string s => s.Length == 0,
            System.Collections.ICollection c => c.Count == 0,
            System.Collections.IEnumerable e => !e.Cast<object>().Any(),
            _ => false,
        };
        bool visible = Invert ? empty : !empty;
        return visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException("NullOrEmptyToVisibilityConverter is one-way.");
}
