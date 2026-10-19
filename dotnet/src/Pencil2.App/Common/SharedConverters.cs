// Shared staff/students reconstruction (§4 + §5.1): value converters used by
// the reconstructed lists. Brushes resolve through the theme dictionary
// (DynamicResource equivalent); when no theme is loaded (unit tests) a frozen
// fallback brush in the same hue is returned so converters never return null.
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace Pencil2.App.Common;

/// <summary>Theme brush lookup with a test-safe frozen fallback.</summary>
public static class ThemeBrushes
{
    public static Brush Get(string resourceKey, Color fallback)
    {
        if (System.Windows.Application.Current?.TryFindResource(resourceKey) is Brush themed)
        {
            return themed;
        }

        var brush = new SolidColorBrush(fallback);
        brush.Freeze();
        return brush;
    }
}

/// <summary>
/// Grade colour bands (§5.1: ≥16 / ≥14 / ≥12 / ≥10 / else). Accepts double,
/// decimal, int and numeric strings; unparsable input maps to the lowest band.
/// </summary>
public sealed class GradeColorConverter : IValueConverter
{
    public static string BandKey(double grade) => grade switch
    {
        >= 16 => "Pencil.GradeExcellent",
        >= 14 => "Pencil.GradeGood",
        >= 12 => "Pencil.GradeAverage",
        >= 10 => "Pencil.Warning",
        _ => "Pencil.GradePoor",
    };

    public static Color FallbackColor(double grade) => grade switch
    {
        >= 16 => Color.FromRgb(0x4C, 0xAF, 0x50),
        >= 14 => Color.FromRgb(0x8B, 0xC3, 0x4A),
        >= 12 => Color.FromRgb(0xFF, 0x98, 0x00),
        >= 10 => Color.FromRgb(0xC1, 0x8A, 0x33),
        _ => Color.FromRgb(0xF4, 0x43, 0x36),
    };

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        double grade = Coerce(value);
        return ThemeBrushes.Get(BandKey(grade), FallbackColor(grade));
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException("GradeColorConverter is one-way.");

    private static double Coerce(object? value) => value switch
    {
        double d => d,
        float f => f,
        decimal m => (double)m,
        int i => i,
        long l => l,
        string s when double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out double parsed) => parsed,
        _ => double.NegativeInfinity,
    };
}

/// <summary>Gender code to Arabic label (§5.1: M→ذكر, F→أنثى, unknown→"-").</summary>
public sealed class GenderLabelConverter : IValueConverter
{
    public static string ToLabel(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return "-";
        }

        return code.Trim().ToUpperInvariant() switch
        {
            "M" => "ذكر",
            "F" => "أنثى",
            _ => "-",
        };
    }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        ToLabel(value as string);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException("GenderLabelConverter is one-way.");
}

public sealed class InverseBooleanConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is bool b ? !b : DependencyProperty.UnsetValue;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is bool b ? !b : DependencyProperty.UnsetValue;
}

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
