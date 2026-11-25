using System.Windows;
using System.Windows.Media;

namespace Pencil2.UI.Theming;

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

public static class ThemeResource
{
    public static readonly DependencyProperty BackgroundKeyProperty =
        DependencyProperty.RegisterAttached(
            "BackgroundKey",
            typeof(string),
            typeof(ThemeResource),
            new PropertyMetadata(OnBackgroundKeyChanged));

    public static readonly DependencyProperty BorderKeyProperty =
        DependencyProperty.RegisterAttached(
            "BorderKey",
            typeof(string),
            typeof(ThemeResource),
            new PropertyMetadata(OnBorderKeyChanged));

    public static readonly DependencyProperty ForegroundKeyProperty =
        DependencyProperty.RegisterAttached(
            "ForegroundKey",
            typeof(string),
            typeof(ThemeResource),
            new PropertyMetadata(OnForegroundKeyChanged));

    public static string? GetBackgroundKey(DependencyObject element) =>
        (string?)element.GetValue(BackgroundKeyProperty);

    public static void SetBackgroundKey(DependencyObject element, string? value) =>
        element.SetValue(BackgroundKeyProperty, value);

    public static string? GetBorderKey(DependencyObject element) =>
        (string?)element.GetValue(BorderKeyProperty);

    public static void SetBorderKey(DependencyObject element, string? value) =>
        element.SetValue(BorderKeyProperty, value);

    public static string? GetForegroundKey(DependencyObject element) =>
        (string?)element.GetValue(ForegroundKeyProperty);

    public static void SetForegroundKey(DependencyObject element, string? value) =>
        element.SetValue(ForegroundKeyProperty, value);

    private static void OnBackgroundKeyChanged(
        DependencyObject target,
        DependencyPropertyChangedEventArgs e) =>
        BindDynamicBrush(target, System.Windows.Controls.Border.BackgroundProperty, e.NewValue);

    private static void OnBorderKeyChanged(
        DependencyObject target,
        DependencyPropertyChangedEventArgs e) =>
        BindDynamicBrush(target, System.Windows.Controls.Border.BorderBrushProperty, e.NewValue);

    private static void OnForegroundKeyChanged(
        DependencyObject target,
        DependencyPropertyChangedEventArgs e) =>
        BindDynamicBrush(target, System.Windows.Documents.TextElement.ForegroundProperty, e.NewValue);

    private static void BindDynamicBrush(
        DependencyObject target,
        DependencyProperty property,
        object? resourceKey)
    {
        if (target is not FrameworkElement element)
        {
            return;
        }

        if (resourceKey is string key && !string.IsNullOrWhiteSpace(key))
        {
            element.SetResourceReference(property, key);
            return;
        }

        element.ClearValue(property);
    }
}
