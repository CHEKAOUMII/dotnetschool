using System.Windows;
using System.Windows.Controls;

namespace Pencil2.UI.Controls;

/// <summary>Attached placeholder text for TextBox, PasswordBox and ComboBox templates.</summary>
public static class Placeholder
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(Placeholder), new PropertyMetadata(string.Empty));

    private static readonly DependencyPropertyKey HasPasswordPropertyKey = DependencyProperty.RegisterAttachedReadOnly(
        "HasPassword", typeof(bool), typeof(Placeholder), new PropertyMetadata(false));

    public static readonly DependencyProperty HasPasswordProperty = HasPasswordPropertyKey.DependencyProperty;

    /// <summary>Set to true (by the implicit PasswordBox style) to keep <see cref="HasPasswordProperty"/> current.</summary>
    public static readonly DependencyProperty TrackPasswordProperty = DependencyProperty.RegisterAttached(
        "TrackPassword", typeof(bool), typeof(Placeholder), new PropertyMetadata(false, OnTrackPasswordChanged));

    public static string GetText(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (string)element.GetValue(TextProperty);
    }

    public static void SetText(DependencyObject element, string value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(TextProperty, value);
    }

    public static bool GetHasPassword(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (bool)element.GetValue(HasPasswordProperty);
    }

    public static bool GetTrackPassword(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (bool)element.GetValue(TrackPasswordProperty);
    }

    public static void SetTrackPassword(DependencyObject element, bool value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(TrackPasswordProperty, value);
    }

    private static void OnTrackPasswordChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not PasswordBox box)
        {
            return;
        }

        box.PasswordChanged -= OnPasswordChanged;
        if ((bool)e.NewValue)
        {
            box.PasswordChanged += OnPasswordChanged;
            Update(box);
        }
    }

    private static void OnPasswordChanged(object sender, RoutedEventArgs e) => Update((PasswordBox)sender);

    private static void Update(PasswordBox box) => box.SetValue(HasPasswordPropertyKey, box.Password.Length > 0);
}
