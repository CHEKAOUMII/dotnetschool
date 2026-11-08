using System.IO;
using System.Windows;
using System.Windows.Media;
using Pencil2.App.Tests.TestSupport;
using Pencil2.UI.Theming;
using Xunit;

namespace Pencil2.App.Tests.Theming;

/// <summary>M1: the persisted theme is applied on startup and swapping works.</summary>
[Collection(WpfUiCollectionDefinition.Name)]
public sealed class ThemeManagerTests
{
    private static Color Surface(ResourceDictionary resources) =>
        ((SolidColorBrush)resources["Pencil.Surface"]).Color;

    [Fact]
    public void ApplyInsertsThePersistedDarkThemeAndSwapsBackToLight()
    {
        string path = Path.Combine(Path.GetTempPath(), "pencil2-theme-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, "{\"theme\":\"dark\"}");
        try
        {
            WpfTestApp.Run(() =>
            {
                var themes = new ThemeManager(path);
                var resources = new ResourceDictionary();
                try
                {
                    themes.Apply(resources);
                    Assert.Single(resources.MergedDictionaries);
                    Assert.Equal(Color.FromRgb(0x1E, 0x29, 0x3B), Surface(resources));

                    themes.Toggle();
                    var other = new ResourceDictionary();
                    resources.MergedDictionaries.Add(other);
                    themes.Apply(resources);
                    Assert.Equal(Color.FromRgb(0xFF, 0xFE, 0xFB), Surface(resources));

                    // Swapping keeps the dictionary at the same index.
                    themes.Toggle();
                    themes.Apply(resources);
                    Assert.Equal(2, resources.MergedDictionaries.Count);
                    Assert.Same(other, resources.MergedDictionaries[1]);
                    Assert.Equal(Color.FromRgb(0x1E, 0x29, 0x3B), Surface(resources));
                }
                finally
                {
                    // SetTheme also touches the shared test Application; leave it light.
                    themes.SetTheme(AppTheme.Light);
                }
            });
        }
        finally
        {
            File.Delete(path);
        }
    }
}
