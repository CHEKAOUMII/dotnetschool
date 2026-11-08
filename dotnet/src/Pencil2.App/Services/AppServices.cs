// F6 services: keyboard shortcuts (ports the map in js/ux-enhancements.js)
// and localization (resx ar-first, plan F4).
using System.Globalization;
using System.Resources;
using System.Windows.Input;

namespace Pencil2.App.Services;

/// <summary>Arabic-first localizer over resx resources. Default culture is ar.</summary>
public interface ILocalizer
{
    CultureInfo CurrentCulture { get; set; }
    string GetString(string key);
    string GetString(string key, params object?[] args);

    /// <summary>Looks up a key without fabricating a placeholder when it is missing.</summary>
    bool TryGetString(string key, out string value);
}

public sealed class ResxLocalizer : ILocalizer
{
    private readonly ResourceManager _resources;

    public ResxLocalizer()
        : this(new ResourceManager("Pencil2.App.Resources.Strings", typeof(ResxLocalizer).Assembly))
    {
    }

    public ResxLocalizer(ResourceManager resources)
    {
        _resources = resources;
        CurrentCulture = new CultureInfo("ar");
    }

    public CultureInfo CurrentCulture { get; set; }

    public string GetString(string key) =>
        _resources.GetString(key, CurrentCulture) ?? $"!{key}!";

    public string GetString(string key, params object?[] args) =>
        string.Format(CurrentCulture, GetString(key), args);

    public bool TryGetString(string key, out string value)
    {
        string? localized = _resources.GetString(key, CurrentCulture);
        if (localized is null)
        {
            value = string.Empty;
            return false;
        }

        value = localized;
        return true;
    }
}

/// <summary>Global keyboard shortcuts. Defaults port js/ux-enhancements.js.</summary>
public interface IShortcutService
{
    void Register(string id, KeyGesture gesture, Action handler);
    bool Unregister(string id);
    IReadOnlyList<(string Id, KeyGesture Gesture)> List();
    bool TryHandle(KeyEventArgs e);
}

public sealed class ShortcutService : IShortcutService
{
    public const string SaveId = "save";
    public const string RefreshId = "refresh";
    public const string PrintPreviewId = "print-preview";
    public const string FocusSearchId = "focus-search";
    public const string ShowShortcutsId = "show-shortcuts";
    public const string CloseDialogId = "close-dialog";
    public const string QuickNavId = "quick-nav";

    private sealed record ShortcutEntry(string Id, KeyGesture Gesture, Action Handler);

    private readonly List<ShortcutEntry> _shortcuts = [];

    public ShortcutService()
    {
        Register(SaveId, new KeyGesture(Key.S, ModifierKeys.Control), () => { });
        Register(RefreshId, new KeyGesture(Key.F5), () => { });
        Register(PrintPreviewId, new KeyGesture(Key.P, ModifierKeys.Control), () => { });
        Register(FocusSearchId, new KeyGesture(Key.F, ModifierKeys.Control), () => { });
        Register(FocusSearchId, new KeyGesture(Key.Oem2), () => { });
        Register(ShowShortcutsId, new KeyGesture(Key.Oem2, ModifierKeys.Shift), () => { });
        Register(CloseDialogId, new KeyGesture(Key.Escape), () => { });
        Register(QuickNavId, new KeyGesture(Key.K, ModifierKeys.Control), () => { });
    }

    public void Register(string id, KeyGesture gesture, Action handler)
    {
        _shortcuts.RemoveAll(s => s.Id == id && s.Gesture.Key == gesture.Key && s.Gesture.Modifiers == gesture.Modifiers);
        _shortcuts.Add(new ShortcutEntry(id, gesture, handler));
    }

    public bool Unregister(string id) =>
        _shortcuts.RemoveAll(s => s.Id == id) > 0;

    public IReadOnlyList<(string Id, KeyGesture Gesture)> List() =>
        _shortcuts.Select(kv => (kv.Id, kv.Gesture)).ToList();

    public bool TryHandle(KeyEventArgs e)
    {
        foreach (var entry in _shortcuts)
        {
            if (entry.Gesture.Matches(null, e))
            {
                entry.Handler();
                e.Handled = true;
                return true;
            }
        }

        return false;
    }
}
