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
    // Dark overrides. Every foreground-capable key clears WCAG AA (4.5:1) for
    // body text on all three dark surfaces (worst case is Pencil.Surface).
    // Verified min ratios on Pencil.Surface: TextMain 11.87, TextMuted 5.71,
    // TextLight 5.50, Primary 6.25, PrimaryDark 5.09, PrimaryLight 8.72,
    // Success 6.50, Warning 4.84 (light value kept), Danger 5.31, Info 6.21,
    // Neutral 5.75, GradeExcellent 5.26 (kept), GradeGood 6.97 (kept),
    // GradeAverage 6.79 (kept), GradePoor 4.90, Export 6.02.
    private static readonly IReadOnlyDictionary<string, Color> DarkOverrides =
        new Dictionary<string, Color>
        {
            ["Pencil.Surface"] = Color.FromRgb(0x1E, 0x29, 0x3B),
            ["Pencil.SurfaceAlt"] = Color.FromRgb(0x0F, 0x17, 0x2A),
            ["Pencil.Sidebar"] = Color.FromRgb(0x18, 0x22, 0x36),
            ["Pencil.Secondary"] = Color.FromRgb(0x23, 0x2E, 0x45),
            ["Pencil.TextMain"] = Color.FromRgb(0xE2, 0xE8, 0xF0),
            ["Pencil.TextMuted"] = Color.FromRgb(0x94, 0xA3, 0xB8),
            ["Pencil.TextLight"] = Color.FromRgb(0x8F, 0xA0, 0xB8),
            ["Pencil.Primary"] = Color.FromRgb(0x9A, 0xAA, 0xCA),
            ["Pencil.PrimaryDark"] = Color.FromRgb(0x87, 0x99, 0xBB),
            ["Pencil.PrimaryLight"] = Color.FromRgb(0xBD, 0xC8, 0xE2),
            ["Pencil.Success"] = Color.FromRgb(0x5F, 0xBF, 0x8F),
            ["Pencil.Danger"] = Color.FromRgb(0xDA, 0x85, 0x7C),
            ["Pencil.Info"] = Color.FromRgb(0x6F, 0xB3, 0xC4),
            ["Pencil.Neutral"] = Color.FromRgb(0x9A, 0xA3, 0xB2),
            ["Pencil.GradePoor"] = Color.FromRgb(0xE5, 0x73, 0x73),
            ["Pencil.Export"] = Color.FromRgb(0x55, 0xB9, 0x81),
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
