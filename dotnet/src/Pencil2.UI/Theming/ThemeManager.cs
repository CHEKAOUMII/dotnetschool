// Display mode and dashboard palette are saved together.
// - AppTheme.Light (default: مريح للعين — Low-glare Muted Pastel & Warm Off-White, Colors.Light.xaml)
// - AppTheme.Dark (ليلي دافئ — Warm Dark Slate, Colors.Dark.xaml)
// - AppTheme.Standard (قياسي — Standard Cool-White Light, Colors.Standard.xaml)
// Choice is persisted to %LOCALAPPDATA%\Pencil2\settings.json.
using System.IO;
using System.IO.Packaging;
using System.Text.Json;
using System.Windows;

namespace Pencil2.UI.Theming;

public enum AppTheme
{
    Light,
    Dark,
    Standard,
}

public enum AppPalette { Classic, Blue, Atlas, Plum }

public sealed class ThemeManager
{
    private const string LightFile = "Colors.Light.xaml";
    private const string ThemeFile = "Pencil.xaml";
    private const string ThemesBase = "pack://application:,,,/Pencil2.UI;component/Themes/";

    private readonly string _settingsPath;
    private readonly Action<string, Exception>? _logFailure;
    private bool _reducedMotion;

    public static ThemeManager Shared { get; } = new();

    public event EventHandler? ThemeChanged;

    public ThemeManager()
        : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Pencil2", "settings.json"))
    {
    }

    public ThemeManager(string settingsPath, Action<string, Exception>? logFailure = null,
        AppPalette initialPalette = AppPalette.Classic)
    {
        _settingsPath = settingsPath;
        _logFailure = logFailure;
        (Current, _reducedMotion, Palette) = Load(initialPalette);
    }

    public AppTheme Current { get; private set; }

    public AppPalette Palette { get; private set; }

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
            Save();
        }
    }

    public void SetTheme(AppTheme theme)
    {
        Current = theme;
        if (theme == AppTheme.Standard)
        {
            Palette = AppPalette.Classic;
        }
        Commit();
    }

    public void SetPalette(AppPalette palette)
    {
        if (!Enum.IsDefined(palette))
        {
            throw new ArgumentOutOfRangeException(nameof(palette));
        }
        Palette = palette;
        if (Current == AppTheme.Standard && palette != AppPalette.Classic)
        {
            Current = AppTheme.Light;
        }
        Commit();
    }

    private void Commit()
    {
        Apply(System.Windows.Application.Current?.Resources);
        Save();
        ThemeChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Toggle() => SetTheme(Current == AppTheme.Dark ? AppTheme.Light : AppTheme.Dark);

    public void CycleTheme() => SetTheme(Current switch
    {
        AppTheme.Light => AppTheme.Dark,
        AppTheme.Dark => AppTheme.Standard,
        _ => AppTheme.Light,
    });

    /// <summary>
    /// Applies the active palette to the supplied resource dictionary.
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
        string wanted = Palette == AppPalette.Classic
            ? $"Colors.{Current}.xaml"
            : $"Colors.{Palette}.{Current}.xaml";
        var merged = resources.MergedDictionaries;
        var theme = merged.FirstOrDefault(dictionary => HasSource(dictionary, ThemeFile));
        var activePalette = merged.FirstOrDefault(dictionary =>
            dictionary.Source?.OriginalString.StartsWith(ThemesBase + "Colors.", StringComparison.OrdinalIgnoreCase) == true);

        // WPF refreshes open windows when the application's own merged dictionaries change.
        // Pencil.xaml supplies the default light palette, and other modes override it here.
        if (theme is not null && wanted == LightFile)
        {
            if (activePalette is not null)
            {
                merged.Remove(activePalette);
            }

            return;
        }

        int paletteIndex = activePalette is null ? -1 : merged.IndexOf(activePalette);
        int themeIndex = theme is null ? -1 : merged.IndexOf(theme);
        if (activePalette is not null && paletteIndex > themeIndex)
        {
            if (!HasSource(activePalette, wanted))
            {
                merged[paletteIndex] = LoadPalette(wanted);
            }

            return;
        }

        var replacement = LoadPalette(wanted);
        if (activePalette is not null)
        {
            merged.RemoveAt(paletteIndex);
            themeIndex--;
        }

        merged.Insert(themeIndex + 1, replacement);
    }

    private static ResourceDictionary LoadPalette(string fileName) =>
        new() { Source = new Uri(ThemesBase + fileName, UriKind.Absolute) };

    private static bool HasSource(ResourceDictionary dictionary, string fileName) =>
        string.Equals(Path.GetFileName(dictionary.Source?.OriginalString), fileName, StringComparison.OrdinalIgnoreCase);

    // Styles bind Motion.IsReduced to this resource (e.g. static indeterminate ProgressBar).
    private void ApplyMotion(ResourceDictionary? resources)
    {
        if (resources is not null)
        {
            resources["Pencil.ReducedMotion"] = _reducedMotion;
        }
    }

    private (AppTheme Theme, bool ReducedMotion, AppPalette Palette) Load(AppPalette initialPalette)
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(_settingsPath));
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    throw new JsonException("Theme settings must be a JSON object.");
                }

                string? rawTheme = root.TryGetProperty("theme", out var t) && t.ValueKind == JsonValueKind.String
                    ? t.GetString()
                    : null;
                AppTheme theme = rawTheme switch
                {
                    "dark" => AppTheme.Dark,
                    "standard" => AppTheme.Standard,
                    _ => AppTheme.Light,
                };
                bool reduced = root.TryGetProperty("reducedMotion", out var r)
                    && r.ValueKind is JsonValueKind.True or JsonValueKind.False
                    && r.GetBoolean();
                AppPalette palette = theme != AppTheme.Standard &&
                    root.TryGetProperty("palette", out var value) && value.ValueKind == JsonValueKind.String &&
                    Enum.TryParse<AppPalette>(value.GetString(), true, out var parsed) && Enum.IsDefined(parsed)
                    ? parsed : AppPalette.Classic;
                return (theme, reduced, palette);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Corrupt or unreadable settings fall back to default eye-care light theme; never crash startup.
            _logFailure?.Invoke("Failed to load theme settings", ex);
        }

        return (AppTheme.Light, false, initialPalette);
    }

    private void Save()
    {
        try
        {
            string? dir = Path.GetDirectoryName(_settingsPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            string themeValue = Current switch
            {
                AppTheme.Dark => "dark",
                AppTheme.Standard => "standard",
                _ => "light",
            };
            string json = JsonSerializer.Serialize(new
            {
                theme = themeValue,
                palette = Palette.ToString().ToLowerInvariant(),
                reducedMotion = ReducedMotion,
            });
            File.WriteAllText(_settingsPath, json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Persistence is best-effort; the in-memory theme still applies.
            _logFailure?.Invoke("Failed to save theme settings", ex);
        }
    }
}
