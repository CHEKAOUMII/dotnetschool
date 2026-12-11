using System.Globalization;
using System.Windows.Data;
using Pencil2.Application.Students;

namespace Pencil2.App.Students;

/// <summary>
/// Formats source/destination sections into a single scannable movement label:
/// "من X", "إلى Y", or "X ← Y" in RTL reading flow.
/// </summary>
public sealed class MovementSectionDisplayConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not StudentMovementRow row)
        {
            return string.Empty;
        }

        string from = (row.FromSection ?? string.Empty).Trim();
        string to = (row.ToSection ?? string.Empty).Trim();
        if (from.Length > 0 && to.Length > 0)
        {
            return $"{from} \u2190 {to}";
        }

        if (from.Length > 0)
        {
            return $"من {from}";
        }

        if (to.Length > 0)
        {
            return $"إلى {to}";
        }

        return string.Empty;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>
/// Formats stored movement dates (yyyy-MM-dd or dd/MM/yyyy) to dd/MM/yyyy for table display.
/// </summary>
public sealed class MovementDateDisplayConverter : IValueConverter
{
    private static readonly string[] AcceptedFormats = ["yyyy-M-d", "d-M-yyyy"];

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        string text = (value as string ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return string.Empty;
        }

        string normalized = text.Replace('/', '-');
        if (DateOnly.TryParseExact(
                normalized,
                AcceptedFormats,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out DateOnly parsed))
        {
            return parsed.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        }

        return text;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
