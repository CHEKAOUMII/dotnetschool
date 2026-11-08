using System.Windows;

namespace Pencil2.UI.Controls;

/// <summary>Attached selection state used by Ui.Card (Primary border + mist background) and Ui.DropZone (drag-over).</summary>
public static class Selection
{
    public static readonly DependencyProperty IsSelectedProperty = DependencyProperty.RegisterAttached(
        "IsSelected", typeof(bool), typeof(Selection), new PropertyMetadata(false));

    public static bool GetIsSelected(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (bool)element.GetValue(IsSelectedProperty);
    }

    public static void SetIsSelected(DependencyObject element, bool value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(IsSelectedProperty, value);
    }
}
