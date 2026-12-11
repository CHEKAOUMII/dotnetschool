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
    [Theory]
    [InlineData(AppPalette.Atlas)]
    [InlineData(AppPalette.Blue)]
    [InlineData(AppPalette.Plum)]
    public void DashboardPalettePersistsAcrossNightModeAndCanBeRemoved(AppPalette palette)
    {
        string path = Path.Combine(Path.GetTempPath(), $"pencil2-palette-{Guid.NewGuid():N}.json");
        try
        {
            WpfTestApp.Run(() =>
            {
                var themes = new ThemeManager(path);
                var resources = System.Windows.Application.Current.Resources;
                themes.Apply(resources);
                Color original = Assert.IsType<SolidColorBrush>(resources["Pencil.Primary"]).Color;
                try
                {
                    themes.SetPalette(palette);
                    Color day = Assert.IsType<SolidColorBrush>(resources["Pencil.Primary"]).Color;
                    Assert.NotEqual(original, day);
                    themes.Toggle();
                    var saved = new ThemeManager(path);
                    Assert.Equal(AppTheme.Dark, saved.Current);
                    Assert.Equal(palette, saved.Palette);
                    Assert.NotEqual(day, Assert.IsType<SolidColorBrush>(resources["Pencil.Primary"]).Color);
                    themes.Toggle();
                    Assert.Equal(day, Assert.IsType<SolidColorBrush>(resources["Pencil.Primary"]).Color);
                    themes.SetPalette(AppPalette.Classic);
                    Assert.Equal(original, Assert.IsType<SolidColorBrush>(resources["Pencil.Primary"]).Color);
                }
                finally
                {
                    themes.SetPalette(AppPalette.Classic);
                    themes.SetTheme(AppTheme.Light);
                }
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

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
                Color lightSurface = Surface(new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/Pencil2.UI;component/Themes/Colors.Light.xaml"),
                });
                Color darkSurface = Surface(new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/Pencil2.UI;component/Themes/Colors.Dark.xaml"),
                });
                try
                {
                    themes.Apply(resources);
                    Assert.Single(resources.MergedDictionaries);
                    Assert.Equal(darkSurface, Surface(resources));

                    themes.Toggle();
                    var other = new ResourceDictionary();
                    resources.MergedDictionaries.Add(other);
                    themes.Apply(resources);
                    Assert.Equal(lightSurface, Surface(resources));

                    // Swapping keeps the dictionary at the same index.
                    themes.Toggle();
                    themes.Apply(resources);
                    Assert.Equal(2, resources.MergedDictionaries.Count);
                    Assert.Same(other, resources.MergedDictionaries[1]);
                    Assert.Equal(darkSurface, Surface(resources));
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

    [Fact]
    public void CyclingPalettesUpdatesAnOpenWindowWithoutReplacingStyles()
    {
        string path = Path.Combine(Path.GetTempPath(), "pencil2-theme-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            WpfTestApp.Run(() =>
            {
                var themes = new ThemeManager(path);
                var app = System.Windows.Application.Current;
                themes.Apply(app.Resources);
                ResourceDictionary theme = Assert.Single(app.Resources.MergedDictionaries);
                Style style = Assert.IsType<Style>(app.FindResource("Ui.Window"));
                var window = new Window
                {
                    Width = 200,
                    Height = 100,
                    Left = -10000,
                    Top = -10000,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Style = style,
                };
                try
                {
                    window.Show();
                    Color light = Assert.IsType<SolidColorBrush>(window.Background).Color;
                    Color lightSuccess = Assert.IsType<SolidColorBrush>(app.FindResource("Pencil.Success")).Color;

                    themes.CycleTheme();
                    Color dark = Assert.IsType<SolidColorBrush>(window.Background).Color;
                    Assert.NotEqual(light, dark);
                    Assert.Equal(Assert.IsType<SolidColorBrush>(app.FindResource("Pencil.Background")).Color, dark);

                    themes.CycleTheme();
                    Color standard = Assert.IsType<SolidColorBrush>(window.Background).Color;
                    Assert.NotEqual(light, standard);
                    Assert.NotEqual(dark, standard);
                    Assert.Equal(Assert.IsType<SolidColorBrush>(app.FindResource("Pencil.Background")).Color, standard);
                    Assert.Equal(lightSuccess, Assert.IsType<SolidColorBrush>(app.FindResource("Pencil.Success")).Color);
                    Assert.Equal(AppTheme.Standard, new ThemeManager(path).Current);

                    themes.CycleTheme();
                    Assert.Equal(light, Assert.IsType<SolidColorBrush>(window.Background).Color);
                    Assert.Same(theme, Assert.Single(app.Resources.MergedDictionaries));
                    Assert.Same(style, app.FindResource("Ui.Window"));
                }
                finally
                {
                    window.Close();
                    themes.SetTheme(AppTheme.Light);
                }
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReducedMotionSetterPersistsAndRestoresFromSettings()
    {
        string path = Path.Combine(Path.GetTempPath(), "pencil2-theme-motion-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            WpfTestApp.Run(() =>
            {
                var themes = new ThemeManager(path) { ReducedMotion = true };
                Assert.True(themes.ReducedMotion);
                Assert.True(new ThemeManager(path).ReducedMotion);
            });
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Theory]
    [InlineData("{\"theme\":123,\"reducedMotion\":\"yes\"}")]
    [InlineData("[]")]
    [InlineData("null")]
    public void LoadHandlesInvalidSettingsShapeWithoutThrowing(string settingsJson)
    {
        string path = Path.Combine(Path.GetTempPath(), "pencil2-theme-badtypes-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, settingsJson);
        try
        {
            var themes = new ThemeManager(path);
            Assert.Equal(AppTheme.Light, themes.Current);
            Assert.False(themes.ReducedMotion);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void BareSettingsFileNameSavesWithoutDirectoryException()
    {
        string dir = Path.Combine(Path.GetTempPath(), "pencil2-theme-bare-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string previousDir = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = dir;
            WpfTestApp.Run(() =>
            {
                var themes = new ThemeManager("settings.json") { ReducedMotion = true };
                Assert.True(themes.ReducedMotion);
            });
            Assert.True(File.Exists(Path.Combine(dir, "settings.json")));
        }
        finally
        {
            Environment.CurrentDirectory = previousDir;
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Fact]
    public void InstanceConstructionAndSetThemeDoNotMutateSharedSingleton()
    {
        string path = Path.Combine(Path.GetTempPath(), "pencil2-theme-shared-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            WpfTestApp.Run(() =>
            {
                ThemeManager sharedBefore = ThemeManager.Shared;
                var isolated = new ThemeManager(path);
                try
                {
                    isolated.SetTheme(AppTheme.Dark);
                    Assert.Same(sharedBefore, ThemeManager.Shared);
                }
                finally
                {
                    isolated.SetTheme(AppTheme.Light);
                }
            });
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }
}
