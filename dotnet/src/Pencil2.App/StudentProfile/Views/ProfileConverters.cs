using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Pencil2.Domain.Profile;
using Pencil2.UI.Controls;
using Pencil2.UI.Theming;

namespace Pencil2.App.StudentProfile.Views;

public sealed class GuidanceArcConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not double score || !double.IsFinite(score) || score <= 0)
        {
            return Geometry.Empty;
        }
        double fraction = Math.Clamp(score, 0, 100) / 100;
        double angle = Math.PI * (1 - fraction);
        Point end = new(60 + 50 * Math.Cos(angle), 60 - 50 * Math.Sin(angle));
        StreamGeometry geometry = new();
        using (StreamGeometryContext context = geometry.Open())
        {
            context.BeginFigure(new Point(10, 60), false, false);
            context.ArcTo(end, new Size(50, 50), 0, false, SweepDirection.Clockwise, true, false);
        }
        geometry.Freeze();
        return geometry;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class ProfileRiskChipStyleConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        string key = value is not RiskLevel ? "Ui.Chip.Neutral" : value is RiskLevel.Critical ? "Ui.Chip.Danger"
            : value is RiskLevel.Risk ? "Ui.Chip.Warning" : "Ui.Chip.Success";
        return System.Windows.Application.Current?.TryFindResource(key) ?? DependencyProperty.UnsetValue;
    }
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class ProfileRiskBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        (string key, Color fallback) = value switch
        {
            RiskLevel.Critical => ("Pencil.Danger", Color.FromRgb(0xB9, 0x1C, 0x47)),
            RiskLevel.Risk => ("Pencil.Warning", Color.FromRgb(0x9A, 0x4A, 0x12)),
            RiskLevel.Normal => ("Pencil.Success", Color.FromRgb(0x0F, 0x76, 0x6E)),
            _ => ("Pencil.Neutral", Color.FromRgb(0x47, 0x55, 0x69)),
        };
        return ThemeBrushes.Get(key, fallback);
    }
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class ProfileStatusChipStyleConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        string key = (value as string) switch
        {
            "active" => "Ui.Chip.Success",
            "dropout" or "expelled" => "Ui.Chip.Danger",
            "not_enrolled" or "inactive" => "Ui.Chip.Warning",
            "transferred_in" => "Ui.Chip.Info",
            _ => "Ui.Chip.Neutral",
        };
        return System.Windows.Application.Current?.TryFindResource(key) ?? DependencyProperty.UnsetValue;
    }
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class ProfilePassingChipStyleConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        string key = (value as string) switch
        {
            "ناجح" => "Ui.Chip.Success",
            "غير ناجح" => "Ui.Chip.Danger",
            _ => "Ui.Chip.Neutral",
        };
        return System.Windows.Application.Current?.TryFindResource(key) ?? DependencyProperty.UnsetValue;
    }
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class ProfileAbsenceSeverityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is double hours && hours > 10 ? StatSeverity.Warning : StatSeverity.Neutral;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class ProfileRiskLevelConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is RiskLevel level ? RiskLevelLabels.Label(level) : "غير منطبق";
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class ProfileStatusLabelConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => (value as string) switch
    {
        "active" => "متمدرس", "dropout" => "منقطع", "expelled" => "مفصول",
        "not_enrolled" => "غير ملتحق", "transferred_in" => "وافد", "inactive" => "غير نشط",
        string text when text.Length > 0 => text, _ => "—",
    };
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class ProfileRegistrationLabelConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => (value as string) switch
    {
        "new" => "جديد", string text when text.Length > 0 => text, _ => "—",
    };
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class ProfileCommandAvailableConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is System.Windows.Input.ICommand;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
