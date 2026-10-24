// F6 services: printing (IPrintService), keyboard shortcuts (ports the map in
// js/ux-enhancements.js), cascading filters (ports js/shared/filter-manager.js)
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

/// <summary>Print/preview/PDF with school letterhead (QuestPDF implementation lands in Infrastructure).</summary>
public interface IPrintService
{
    Task PreviewAsync(PrintDocument document, CancellationToken ct = default);
    Task<byte[]> ExportPdfAsync(PrintDocument document, CancellationToken ct = default);
    Task PrintAsync(PrintDocument document, string? printerName = null, CancellationToken ct = default);
}

public sealed record PrintDocument(
    string TitleKey,
    string TemplateKey,
    object Model,
    PageSize PageSize = PageSize.A4Portrait,
    bool Letterhead = true);

public enum PageSize
{
    A4Portrait,
    A4Landscape,
}

/// <summary>Placeholder until the QuestPDF renderer arrives; fails closed, never silently.</summary>
public sealed class NotConfiguredPrintService : IPrintService
{
    public Task PreviewAsync(PrintDocument document, CancellationToken ct = default) =>
        throw new NotSupportedException("Print preview is not configured yet (Reporting package).");

    public Task<byte[]> ExportPdfAsync(PrintDocument document, CancellationToken ct = default) =>
        throw new NotSupportedException("PDF export is not configured yet (Reporting package).");

    public Task PrintAsync(PrintDocument document, string? printerName = null, CancellationToken ct = default) =>
        throw new NotSupportedException("Printing is not configured yet (Reporting package).");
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

/// <summary>Current cascade selection (empty string = "all").</summary>
public sealed record FilterValues(string Level, string Class, string Subject, string Teacher)
{
    public static FilterValues Empty { get; } = new(string.Empty, string.Empty, string.Empty, string.Empty);
}

/// <summary>Data source seam for the cascade; implemented per module (M1/M6...).</summary>
public interface IFilterDataSource
{
    Task<IReadOnlyList<string>> GetLevelsAsync(string year, CancellationToken ct);
    Task<IReadOnlyList<string>> GetClassesAsync(string year, string level, CancellationToken ct);
    Task<IReadOnlyList<string>> GetSubjectsAsync(string year, string level, string className, CancellationToken ct);
    Task<IReadOnlyList<string>> GetTeachersAsync(string year, string level, string className, string subject, CancellationToken ct);
}

/// <summary>
/// Level → Section → Subject → Teacher cascading filter.
/// Ports FilterManager: placeholders, getValues/setValues/reset, load warnings.
/// </summary>
public interface IFilterManager
{
    FilterValues Values { get; }
    IReadOnlyDictionary<string, Exception> LoadWarnings { get; }
    event EventHandler<FilterValues>? Changed;
    Task InitializeAsync(IFilterDataSource source, string year, CancellationToken ct = default);
    Task SetValuesAsync(FilterValues values, CancellationToken ct = default);
    Task ResetAsync(CancellationToken ct = default);
    IReadOnlyList<string> Levels { get; }
    IReadOnlyList<string> Classes { get; }
    IReadOnlyList<string> Subjects { get; }
    IReadOnlyList<string> Teachers { get; }
}

public sealed class FilterManager : IFilterManager
{
    private IFilterDataSource? _source;
    private string _year = string.Empty;
    private readonly Dictionary<string, Exception> _warnings = new();

    public FilterValues Values { get; private set; } = FilterValues.Empty;
    public IReadOnlyDictionary<string, Exception> LoadWarnings => _warnings;
    public IReadOnlyList<string> Levels { get; private set; } = [];
    public IReadOnlyList<string> Classes { get; private set; } = [];
    public IReadOnlyList<string> Subjects { get; private set; } = [];
    public IReadOnlyList<string> Teachers { get; private set; } = [];

    public event EventHandler<FilterValues>? Changed;

    public async Task InitializeAsync(IFilterDataSource source, string year, CancellationToken ct = default)
    {
        _source = source;
        _year = year;
        Levels = await LoadAsync("levels", (s, c) => s.GetLevelsAsync(_year, c), ct).ConfigureAwait(false);
        await RefreshDownstreamAsync(ct).ConfigureAwait(false);
    }

    public async Task SetValuesAsync(FilterValues values, CancellationToken ct = default)
    {
        EnsureInitialized();
        Values = new FilterValues(
            Levels.Contains(values.Level) ? values.Level : string.Empty,
            string.Empty, string.Empty, string.Empty);
        Classes = await LoadAsync("classes", (s, c) => s.GetClassesAsync(_year, Values.Level, c), ct).ConfigureAwait(false);
        Values = Values with { Class = Classes.Contains(values.Class) ? values.Class : string.Empty };
        Subjects = await LoadAsync("subjects", (s, c) => s.GetSubjectsAsync(_year, Values.Level, Values.Class, c), ct).ConfigureAwait(false);
        Values = Values with { Subject = Subjects.Contains(values.Subject) ? values.Subject : string.Empty };
        Teachers = await LoadAsync("teachers", (s, c) => s.GetTeachersAsync(_year, Values.Level, Values.Class, Values.Subject, c), ct).ConfigureAwait(false);
        Values = Values with { Teacher = Teachers.Contains(values.Teacher) ? values.Teacher : string.Empty };
        Changed?.Invoke(this, Values);
    }

    public async Task ResetAsync(CancellationToken ct = default)
    {
        EnsureInitialized();
        Values = FilterValues.Empty;
        await RefreshDownstreamAsync(ct).ConfigureAwait(false);
        Changed?.Invoke(this, Values);
    }

    private async Task RefreshDownstreamAsync(CancellationToken ct)
    {
        Classes = await LoadAsync("classes", (s, c) => s.GetClassesAsync(_year, Values.Level, c), ct).ConfigureAwait(false);
        Subjects = await LoadAsync("subjects", (s, c) => s.GetSubjectsAsync(_year, Values.Level, Values.Class, c), ct).ConfigureAwait(false);
        Teachers = await LoadAsync("teachers", (s, c) => s.GetTeachersAsync(_year, Values.Level, Values.Class, Values.Subject, c), ct).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<string>> LoadAsync(
        string key,
        Func<IFilterDataSource, CancellationToken, Task<IReadOnlyList<string>>> load,
        CancellationToken ct)
    {
        try
        {
            var result = await load(_source!, ct).ConfigureAwait(false);
            _warnings.Remove(key);
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _warnings[key] = ex;
            return [];
        }
    }

    private void EnsureInitialized()
    {
        if (_source is null)
        {
            throw new InvalidOperationException("Call InitializeAsync before using the filter manager.");
        }
    }
}
