// M5 students-list — value converters: gender label, grade-band brush, avatar
// brush + initial, option placeholders, sort glyphs, visibility helpers.
// Brushes resolve from the ThemeManager tokens (Themes.xaml) with built-in
// fallbacks so the page also renders in unit tests and the XAML designer.

using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Pencil2.Application.Students;

namespace Pencil2.App.Students;

/// <summary>Gender code → Arabic label (M → ذكر, F → أنثى, unknown → -).</summary>
public sealed class GenderLabelConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        StudentGender.Label(value as string);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>Grade value → theme brush per the legacy ≥16/≥14/≥12/≥10 thresholds.</summary>
public sealed class GradeBandBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        double? grade = value switch
        {
            double d => double.IsNaN(d) || double.IsInfinity(d) ? null : d,
            float f => (double)f,
            decimal m => (double)m,
            string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) => parsed,
            _ => null,
        };
        if (grade is null)
        {
            return DependencyProperty.UnsetValue;
        }

        StudentGradeBand band = StudentGradeBands.Classify(grade.Value);
        string key = band switch
        {
            StudentGradeBand.Excellent => "Pencil.GradeExcellent",
            StudentGradeBand.Good => "Pencil.Primary",
            StudentGradeBand.Average => "Pencil.GradeAverage",
            StudentGradeBand.Pass => "Pencil.Warning",
            _ => "Pencil.GradePoor",
        };
        return ThemeBrushes.Find(key) ?? new SolidColorBrush(FallbackColor(band));
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;

    private static Color FallbackColor(StudentGradeBand band) => band switch
    {
        StudentGradeBand.Excellent => Color.FromRgb(0x4C, 0xAF, 0x50),
        StudentGradeBand.Good => Color.FromRgb(0x42, 0x51, 0x6A),
        StudentGradeBand.Average => Color.FromRgb(0xFF, 0x98, 0x00),
        StudentGradeBand.Pass => Color.FromRgb(0xC1, 0x8A, 0x33),
        _ => Color.FromRgb(0xF4, 0x43, 0x36),
    };
}

/// <summary>Student name → stable avatar brush (legacy name-hash palette).</summary>
public sealed class AvatarBrushConverter : IValueConverter
{
    // Legacy --avatar-color-N palette stand-ins. These should become
    // Pencil.Avatar1..8 theme tokens (Themes.xaml is owned by the shell slice).
    private static readonly Color[] Palette =
    [
        Color.FromRgb(0x5B, 0x7F, 0xB9),
        Color.FromRgb(0x4F, 0x8F, 0x9E),
        Color.FromRgb(0x3F, 0x93, 0x6C),
        Color.FromRgb(0x8A, 0x6F, 0xB8),
        Color.FromRgb(0xC1, 0x8A, 0x33),
        Color.FromRgb(0xC4, 0x5C, 0x53),
        Color.FromRgb(0x7A, 0x8A, 0x99),
        Color.FromRgb(0x5A, 0x6E, 0x7F),
    ];

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        string name = value as string ?? string.Empty;
        int hash = 0;
        foreach (char ch in name)
        {
            hash = ch + ((hash << 5) - hash);
        }

        int index = Math.Abs(hash) % Palette.Length;
        return ThemeBrushes.Find("Pencil.Avatar" + (index + 1)) ?? new SolidColorBrush(Palette[index]);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>Full name → first-letter initial (legacy getInitial).</summary>
public sealed class InitialConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        string name = (value as string ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            return "?";
        }

        int end = name.IndexOf(' ');
        string first = end < 0 ? name : name[..end];
        return first[..1].ToUpper(CultureInfo.InvariantCulture);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>Empty option value → placeholder label (ComboBox "all" rows).</summary>
public sealed class EmptyOptionConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        string text = value as string ?? string.Empty;
        return text.Length == 0 ? parameter as string ?? "—" : text;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>Sort header glyph: ▲ / ▼ for the active column, empty otherwise.</summary>
public sealed class SortGlyphConverter : IMultiValueConverter
{
    public object Convert(object?[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        string active = values is { Length: >= 2 } ? values[0] as string ?? string.Empty : string.Empty;
        bool descending = values is { Length: >= 2 } && values[1] is true;
        string column = parameter as string ?? string.Empty;
        if (!string.Equals(active, column, StringComparison.Ordinal) || column.Length == 0)
        {
            return string.Empty;
        }

        return descending ? "▼" : "▲";
    }

    public object[] ConvertBack(object? value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Card → grades footnote: stored note, default unavailable text, or empty while loading.</summary>
public sealed class CardGradesNoteConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not StudentCardDto card)
        {
            return string.Empty;
        }

        if (!string.IsNullOrEmpty(card.GradesNote))
        {
            return card.GradesNote;
        }

        return card.GradesAvailable ? string.Empty : "النقط غير متوفرة";
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class InverseBooleanToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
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
            _ => false,
        };
        bool visible = Invert ? empty : !empty;
        return visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

internal static class ThemeBrushes
{
    /// <summary>Application/theme brush lookup that never throws (design-time safe).</summary>
    internal static Brush? Find(string key)
    {
        try
        {
            System.Windows.Application? app = System.Windows.Application.Current;
            if (app?.Resources is not null && app.Resources.Contains(key))
            {
                return app.Resources[key] as Brush;
            }
        }
        catch (Exception)
        {
            // No application host (unit tests, designer): fall back to built-ins.
        }

        return null;
    }
}
