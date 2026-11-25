// F3: Smart 3-mode theme manager:
// - AppTheme.Light (default: مريح للعين — Low-glare Muted Pastel & Warm Off-White, Colors.Light.xaml)
// - AppTheme.Dark (ليلي دافئ — Warm Dark Slate, Colors.Dark.xaml)
// - AppTheme.Standard (قياسي — Standard Cool-White Light)
// Choice is persisted to %LOCALAPPDATA%\Pencil2\settings.json.
using System.IO;
using System.IO.Packaging;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;

namespace Pencil2.UI.Theming;

public enum AppTheme
{
    Light,
    Dark,
    Standard,
}

public sealed class ThemeManager
{
    private const string LightFile = "Colors.Light.xaml";
    private const string DarkFile = "Colors.Dark.xaml";
    private const string ThemesBase = "pack://application:,,,/Pencil2.UI;component/Themes/";

    private static readonly (string Key, Color Color)[] StandardOverrides =
    [
        ("Pencil.Background", Color.FromRgb(0xF1, 0xF5, 0xF9)),
        ("Pencil.Surface", Color.FromRgb(0xFA, 0xFB, 0xFD)),
        ("Pencil.SurfaceAlt", Color.FromRgb(0xF1, 0xF5, 0xF9)),
        ("Pencil.Sidebar", Color.FromRgb(0xF8, 0xFA, 0xFC)),
        ("Pencil.Secondary", Color.FromRgb(0xF4, 0xF7, 0xFB)),
        ("Pencil.Border", Color.FromRgb(0xE2, 0xE8, 0xF0)),
        ("Pencil.BorderStrong", Color.FromRgb(0x64, 0x74, 0x8B)),
        ("Pencil.TextMain", Color.FromRgb(0x1E, 0x29, 0x3B)),
        ("Pencil.TextMuted", Color.FromRgb(0x47, 0x55, 0x69)),
        ("Pencil.TextLight", Color.FromRgb(0x52, 0x60, 0x77)),
        ("Pencil.Primary", Color.FromRgb(0x43, 0x53, 0xB5)),
        ("Pencil.PrimaryDark", Color.FromRgb(0x37, 0x44, 0x99)),
        ("Pencil.PrimaryLight", Color.FromRgb(0x63, 0x71, 0xC9)),
    ];

    private readonly string _settingsPath;
    private bool _reducedMotion;

    public static ThemeManager Shared { get; private set; } = new();

    public event EventHandler? ThemeChanged;

    public ThemeManager()
        : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Pencil2", "settings.json"))
    {
    }

    public ThemeManager(string settingsPath)
    {
        _settingsPath = settingsPath;
        (Current, _reducedMotion) = Load();
        Shared = this;
    }

    public AppTheme Current { get; private set; }

    public string CurrentLabel => GetThemeLabel(Current);

    public static string GetThemeLabel(AppTheme theme) => theme switch
    {
        AppTheme.Dark => "ليلي دافئ",
        AppTheme.Standard => "قياسي",
        _ => "مريح للعين",
    };

    /// <summary>When true, transitions/animations are disabled (reduced-motion flag).</summary>
    public bool ReducedMotion
    {
        get => _reducedMotion;
        set
        {
            _reducedMotion = value;
            ApplyMotion(System.Windows.Application.Current?.Resources);
        }
    }

    public void SetTheme(AppTheme theme)
    {
        Current = theme;
        Shared = this;
        Apply(System.Windows.Application.Current?.Resources);
        Save();
        ThemeChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Toggle() => SetTheme(Current == AppTheme.Light ? AppTheme.Dark : AppTheme.Light);

    public void CycleTheme() => SetTheme(Current switch
    {
        AppTheme.Light => AppTheme.Dark,
        AppTheme.Dark => AppTheme.Standard,
        _ => AppTheme.Light,
    });

    /// <summary>
    /// Applies the current theme to a resource dictionary by swapping its color
    /// dictionary. When none is merged yet, the right one is inserted at index 0.
    /// </summary>
    public void Apply(ResourceDictionary? resources)
    {
        if (resources is null)
        {
            return;
        }

        ApplyMotion(resources);

        // Registers the pack:// scheme when no Application exists yet (tests, startup).
        _ = PackUriHelper.UriSchemePack;
        string wanted = Current == AppTheme.Dark ? DarkFile : LightFile;
        var merged = resources.MergedDictionaries;
        int index = -1;
        for (int i = 0; i < merged.Count; i++)
        {
            string? source = merged[i].Source?.OriginalString;
            if (source is not null
                && (source.EndsWith(LightFile, StringComparison.OrdinalIgnoreCase)
                    || source.EndsWith(DarkFile, StringComparison.OrdinalIgnoreCase)))
            {
                index = i;
                break;
            }
        }

        if (Current != AppTheme.Standard
            && index >= 0
            && merged[index].Source!.OriginalString.EndsWith(wanted, StringComparison.OrdinalIgnoreCase)
            && merged[index]["Pencil.StandardModeMarker"] is null)
        {
            return;
        }

        var replacement = new ResourceDictionary { Source = new Uri(ThemesBase + wanted, UriKind.Absolute) };
        if (Current == AppTheme.Standard)
        {
            replacement["Pencil.StandardModeMarker"] = true;
            foreach (var (key, color) in StandardOverrides)
            {
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                replacement[key] = brush;
            }
        }

        if (index >= 0)
        {
            merged[index] = replacement;
        }
        else
        {
            merged.Insert(0, replacement);
        }
    }

    // Styles bind Motion.IsReduced to this resource (e.g. static indeterminate ProgressBar).
    private void ApplyMotion(ResourceDictionary? resources)
    {
        if (resources is not null)
        {
            resources["Pencil.ReducedMotion"] = _reducedMotion;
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
                string? rawTheme = root.TryGetProperty("theme", out var t) ? t.GetString() : null;
                AppTheme theme = rawTheme switch
                {
                    "dark" => AppTheme.Dark,
                    "standard" => AppTheme.Standard,
                    _ => AppTheme.Light,
                };
                bool reduced = root.TryGetProperty("reducedMotion", out var r) && r.GetBoolean();
                return (theme, reduced);
            }
        }
        catch (Exception)
        {
            // Corrupt settings fall back to default eye-care light theme; never crash startup.
        }

        return (AppTheme.Light, false);
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath)!);
            string themeValue = Current switch
            {
                AppTheme.Dark => "dark",
                AppTheme.Standard => "standard",
                _ => "light",
            };
            string json = JsonSerializer.Serialize(new
            {
                theme = themeValue,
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
