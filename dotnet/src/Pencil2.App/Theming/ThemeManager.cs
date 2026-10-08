// F3: light/dark theme manager. Tokens live in Themes.xaml (light values,
// ported from css/tailwind-input.css); dark overrides are applied by key.
// Choice is persisted to %LOCALAPPDATA%\Pencil2\settings.json.
using System.Text.Json;
using System.Windows;
using System.Windows.Media;

namespace Pencil2.App.Theming;

public enum AppTheme
{
    Light,
    Dark,
}

public sealed class ThemeManager
{
    // Dark overrides for the core surface/text/brand keys. All pairs were
    // picked to keep WCAG AA contrast (4.5:1) for body text on surfaces.
    private static readonly IReadOnlyDictionary<string, Color> DarkOverrides =
        new Dictionary<string, Color>
        {
            ["Pencil.Surface"] = Color.FromRgb(0x1E, 0x29, 0x3B),
            ["Pencil.SurfaceAlt"] = Color.FromRgb(0x0F, 0x17, 0x2A),
            ["Pencil.Sidebar"] = Color.FromRgb(0x18, 0x22, 0x36),
            ["Pencil.TextMain"] = Color.FromRgb(0xE2, 0xE8, 0xF0),
            ["Pencil.TextMuted"] = Color.FromRgb(0x94, 0xA3, 0xB8),
            ["Pencil.TextLight"] = Color.FromRgb(0x64, 0x74, 0x8B),
            ["Pencil.Primary"] = Color.FromRgb(0x9A, 0xAA, 0xCA),
            ["Pencil.PrimaryDark"] = Color.FromRgb(0x7C, 0x8F, 0xB3),
            ["Pencil.PrimaryLight"] = Color.FromRgb(0xBD, 0xC8, 0xE2),
            ["Pencil.Accent"] = Color.FromRgb(0x3B, 0x47, 0x63),
            ["Pencil.FocusRing"] = Color.FromArgb(0x2E, 0x9A, 0xAA, 0xCA),
        };

    private readonly string _settingsPath;

    public ThemeManager()
        : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Pencil2", "settings.json"))
    {
    }

    public ThemeManager(string settingsPath)
    {
        _settingsPath = settingsPath;
        (Current, ReducedMotion) = Load();
    }

    public AppTheme Current { get; private set; }

    /// <summary>When true, transitions/animations are disabled (reduced-motion flag).</summary>
    public bool ReducedMotion { get; set; }

    public void SetTheme(AppTheme theme)
    {
        Current = theme;
        Apply(System.Windows.Application.Current?.Resources);
        Save();
    }

    public void Toggle() => SetTheme(Current == AppTheme.Light ? AppTheme.Dark : AppTheme.Light);

    /// <summary>
    /// Applies the current theme to a resource dictionary. Light restores the
    /// XAML values; dark overwrites the core keys (originals are cached once).
    /// </summary>
    public void Apply(ResourceDictionary? resources)
    {
        if (resources is null)
        {
            return;
        }

        if (!resources.Contains("_Pencil.LightBackup"))
        {
            var backup = new ResourceDictionary();
            foreach (string key in DarkOverrides.Keys)
            {
                if (resources.Contains(key))
                {
                    backup[key] = resources[key];
                }
            }

            resources["_Pencil.LightBackup"] = backup;
        }

        var light = (ResourceDictionary)resources["_Pencil.LightBackup"];
        foreach (var (key, color) in DarkOverrides)
        {
            if (Current == AppTheme.Dark)
            {
                resources[key] = new SolidColorBrush(color);
            }
            else if (light.Contains(key))
            {
                resources[key] = light[key];
            }
        }
    }

    private (AppTheme Theme, bool ReducedMotion) Load()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(_settingsPath));
                var root = doc.RootElement;
                var theme = root.TryGetProperty("theme", out var t) && t.GetString() == "dark"
                    ? AppTheme.Dark
                    : AppTheme.Light;
                bool reduced = root.TryGetProperty("reducedMotion", out var r) && r.GetBoolean();
                return (theme, reduced);
            }
        }
        catch (Exception)
        {
            // Corrupt settings fall back to light theme; never crash startup.
        }

        return (AppTheme.Light, false);
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath)!);
            string json = JsonSerializer.Serialize(new
            {
                theme = Current == AppTheme.Dark ? "dark" : "light",
                reducedMotion = ReducedMotion,
            });
            File.WriteAllText(_settingsPath, json);
        }
        catch (Exception)
        {
            // Persistence is best-effort; the in-memory theme still applies.
        }
    }
}
