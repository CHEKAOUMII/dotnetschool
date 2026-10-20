using System.IO;
using System.Windows;
using System.Windows.Media;
using Pencil2.App.Theming;
using Xunit;

namespace Pencil2.App.Tests.Theming;

/// <summary>M1: the persisted theme is applied on startup and restore works.</summary>
public sealed class ThemeManagerTests
{
    [Fact]
    public void ApplyUsesThePersistedDarkThemeAndRestoresLight()
    {
        string path = Path.Combine(Path.GetTempPath(), "pencil2-theme-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, "{\"theme\":\"dark\"}");
        try
        {
            var themes = new ThemeManager(path);
            var resources = new ResourceDictionary
            {
                ["Pencil.Surface"] = new SolidColorBrush(Colors.White),
            };

            themes.Apply(resources);
            Assert.Equal(
                Color.FromRgb(0x1E, 0x29, 0x3B),
                ((SolidColorBrush)resources["Pencil.Surface"]).Color);

            themes.SetTheme(AppTheme.Light);
            themes.Apply(resources);
            Assert.Equal(Colors.White, ((SolidColorBrush)resources["Pencil.Surface"]).Color);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
