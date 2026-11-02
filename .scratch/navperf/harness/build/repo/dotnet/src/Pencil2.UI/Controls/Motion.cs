using System.Windows;

namespace Pencil2.UI.Controls;

/// <summary>Inheritable reduced-motion flag; styles bind it to the Pencil.ReducedMotion resource.</summary>
public static class Motion
{
    public static readonly DependencyProperty IsReducedProperty = DependencyProperty.RegisterAttached(
        "IsReduced", typeof(bool), typeof(Motion),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetIsReduced(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (bool)element.GetValue(IsReducedProperty);
    }

    public static void SetIsReduced(DependencyObject element, bool value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(IsReducedProperty, value);
    }
}
