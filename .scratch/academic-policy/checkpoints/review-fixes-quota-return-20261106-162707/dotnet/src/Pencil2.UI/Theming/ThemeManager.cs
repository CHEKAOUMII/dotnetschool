// F3: light/dark theme manager. Color tokens live in Themes/Colors.Light.xaml
// and Themes/Colors.Dark.xaml (identical key sets); switching theme swaps that
// merged dictionary, so DynamicResource consumers repaint.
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
}

public sealed class ThemeManager
{
    private const string LightFile = "Colors.Light.xaml";
    private const string DarkFile = "Colors.Dark.xaml";
    private const string ThemesBase = "pack://application:,,,/Pencil2.UI;component/Themes/";

    private readonly string _settingsPath;
    private bool _reducedMotion;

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
    }

    public AppTheme Current { get; private set; }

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
        Apply(System.Windows.Application.Current?.Resources);
        Save();
    }

    public void Toggle() => SetTheme(Current == AppTheme.Light ? AppTheme.Dark : AppTheme.Light);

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

        if (index >= 0 && merged[index].Source!.OriginalString.EndsWith(wanted, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var replacement = new ResourceDictionary { Source = new Uri(ThemesBase + wanted, UriKind.Absolute) };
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
