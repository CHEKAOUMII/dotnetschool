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
