// Ports main/auth/permissions.js (page registry + access checks) and the
// top-bar stage switcher contract from js/sidebar.js (buildCycleSwitcherOptions).
namespace Pencil2.App.Navigation;

/// <summary>Which school cycles a page applies to.</summary>
public enum PageCycleScope
{
    /// <summary>Page is cycle-agnostic (settings, dashboard).</summary>
    All,
    /// <summary>Page operates on the single active cycle.</summary>
    ActiveCycle,
    /// <summary>Page shows per-cycle data side by side (carve-out pages).</summary>
    CarveOut,
}

/// <summary>
/// One navigable page: id, localized title key, allowed roles, cycle scope.
/// Role slugs and page ids mirror <c>PAGE_PERMISSIONS</c> in permissions.js.
/// </summary>
public sealed record PageDescriptor(
    string Id,
    string TitleKey,
    IReadOnlySet<string> Roles,
    PageCycleScope CycleScope = PageCycleScope.ActiveCycle)
{
    /// <summary>True for pages split per stage (carve-out flag from P0.1).</summary>
    public bool IsCarveOut => CycleScope == PageCycleScope.CarveOut;
}

/// <summary>
/// Optional DB override source for page roles (ports the page_role_access
/// table lookup in permissions.js). Returns null when no row exists for a page.
/// </summary>
public interface IPageAccessStore
{
    Task<IReadOnlyList<string>?> GetPageRolesAsync(string pageId, CancellationToken ct = default);

    /// <summary>H5/D5: all override rows, keyed by page, for the startup cache.</summary>
    Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> GetAllAsync(CancellationToken ct = default);
}

/// <summary>
/// Static page registry with the exact role matrix from permissions.js.
/// 'developer' and 'admin' bypass all checks; legacy aliases
/// director/staff resolve to 'principal'. Empty role set = bypass-only page.
/// </summary>
public sealed class PageRegistry
{
    public const string DeveloperRole = "developer";
    public const string AdminRole = "admin";

    private static readonly Dictionary<string, string> RoleAliases =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["director"] = "principal",
            ["staff"] = "principal",
        };

    private static readonly string[] AllStaff =
    [
        "principal", "supervisor", "external-guardian", "internal-guardian",
        "admin-assistant", "educational-specialist", "social-specialist", "teacher", "viewer",
    ];

    private readonly Dictionary<string, PageDescriptor> _pages;
    private readonly IPageAccessStore? _store;
    private readonly Dictionary<string, IReadOnlyList<string>> _overrideCache = new(StringComparer.OrdinalIgnoreCase);

    public PageRegistry(IPageAccessStore? store = null)
    {
        _store = store;
        _pages = BuildDefaults().ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyCollection<PageDescriptor> Pages => _pages.Values;

    public static string ResolveRole(string role) =>
        RoleAliases.TryGetValue(role, out string? mapped) ? mapped : role;

    public static string NormalizePageId(string pageId) =>
        pageId.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
            ? pageId[..^5].ToLowerInvariant()
            : pageId.ToLowerInvariant();

    public bool CanAccess(string role, string pageId)
    {
        string r = ResolveRole(role);
        if (r is DeveloperRole or AdminRole)
        {
            return true;
        }

        return GetEffectiveRoles(NormalizePageId(pageId)).Contains(r);
    }

    public async Task<bool> CanAccessAsync(string role, string pageId, CancellationToken ct = default)
    {
        string r = ResolveRole(role);
        if (r is DeveloperRole or AdminRole)
        {
            return true;
        }

        var roles = await GetEffectiveRolesAsync(NormalizePageId(pageId), ct).ConfigureAwait(false);
        return roles.Contains(r);
    }

    public IReadOnlyList<string> GetAllowedPages(string role)
    {
        string r = ResolveRole(role);
        if (r is DeveloperRole or AdminRole)
        {
            return [.. _pages.Keys];
        }

        return _pages.Values.Where(p => CanAccess(r, p.Id)).Select(p => p.Id).ToList();
    }

    public void InvalidateOverrideCache() => _overrideCache.Clear();

    /// <summary>
    /// H5/D5: loads every <c>page_role_access</c> row once at startup so the
    /// synchronous <see cref="CanAccess"/> / <see cref="GetAllowedPages"/> paths
    /// enforce imported overrides (they previously never saw the table).
    /// </summary>
    public async Task LoadOverridesAsync(CancellationToken ct = default)
    {
        if (_store is null)
        {
            return;
        }

        IReadOnlyDictionary<string, IReadOnlyList<string>> rows =
            await _store.GetAllAsync(ct).ConfigureAwait(true);
        _overrideCache.Clear();
        foreach ((string pageId, IReadOnlyList<string> roles) in rows)
        {
            _overrideCache[NormalizePageId(pageId)] = roles;
        }
    }

    private IReadOnlyCollection<string> GetEffectiveRoles(string pageId)
    {
        if (_overrideCache.TryGetValue(pageId, out var cached))
        {
            return cached;
        }

        return _pages.TryGetValue(pageId, out var page) ? page.Roles : [];
    }

    private async Task<IReadOnlyCollection<string>> GetEffectiveRolesAsync(string pageId, CancellationToken ct)
    {
        if (_store is not null && !_overrideCache.ContainsKey(pageId))
        {
            var rows = await _store.GetPageRolesAsync(pageId, ct).ConfigureAwait(false);
            if (rows is not null)
            {
                _overrideCache[pageId] = rows;
            }
        }

        return GetEffectiveRoles(pageId);
    }

    private static PageDescriptor[] BuildDefaults()
    {
        PageDescriptor P(string id, string[] roles, PageCycleScope scope = PageCycleScope.ActiveCycle) =>
            new(id, $"Nav.{id}", new HashSet<string>(roles, StringComparer.OrdinalIgnoreCase), scope);
        string[] all = AllStaff;
        string[] grades = new[] { "principal", "supervisor", "external-guardian", "educational-specialist", "teacher", "viewer" };
        string[] register = new[] { "principal", "supervisor", "external-guardian", "admin-assistant" };
        string[] correspond = new[] { "principal", "supervisor", "external-guardian", "internal-guardian", "admin-assistant" };
        return
        [
            P("index", all, PageCycleScope.All),
            P("students-list", all),
            P("students-files", all),
            P("students-register", register),
            P("students-movement", register),
            P("students-status", register),
            P("students-orientation", ["principal", "supervisor", "external-guardian", "admin-assistant", "educational-specialist", "viewer"]),
            P("student-profile-prototype", all),
            P("student-support", ["principal", "supervisor", "external-guardian", "internal-guardian", "admin-assistant", "educational-specialist", "social-specialist", "viewer"]),
            P("absence-students", all),
            P("absence-weekly", all),
            P("absence-analytics", all),
            P("absence-correspondence", correspond),
            P("grades-sheets", grades),
            P("exam-papers", []),
            P("grades-results", grades),
            P("results-hub", grades),
            P("exams-schedule", []),
            P("exams-rooms", []),
            P("exams-proctors", []),
            P("exams-tests", []),
            P("teachers-list", ["principal", "supervisor", "external-guardian", "internal-guardian", "admin-assistant", "viewer"]),
            P("inspectors", ["principal", "supervisor", "external-guardian"]),
            P("teachers-schedule", ["principal", "supervisor", "external-guardian", "internal-guardian", "admin-assistant", "educational-specialist", "social-specialist", "viewer"]),
            P("teachers-performance", ["principal", "supervisor", "external-guardian", "admin-assistant", "viewer"]),
            P("teachers-absence", ["principal", "supervisor", "external-guardian", "internal-guardian", "admin-assistant", "educational-specialist", "viewer"]),
            P("staff-attendance", ["principal", "supervisor", "external-guardian", "internal-guardian", "admin-assistant", "viewer"]),
            P("staff-daily-report", ["principal", "supervisor", "external-guardian", "internal-guardian", "admin-assistant", "viewer"]),
            P("timetable", all),
            P("timetable-teachers", ["principal", "supervisor", "external-guardian", "internal-guardian", "admin-assistant", "educational-specialist", "social-specialist", "viewer"]),
            P("timetable-students", all),
            P("timetable-rooms", ["principal", "supervisor", "external-guardian", "internal-guardian", "admin-assistant", "educational-specialist", "social-specialist", "viewer"]),
            P("timetable-redistribution", ["principal", "supervisor", "admin-assistant"]),
            P("compensation-tracking", ["principal", "supervisor", "external-guardian", "admin-assistant", "viewer"]),
            P("tracking-teachers-performance", ["principal", "supervisor", "external-guardian", "admin-assistant", "viewer"]),
            P("analytics", ["principal", "supervisor", "external-guardian", "internal-guardian", "admin-assistant", "educational-specialist", "social-specialist", "viewer"]),
            P("reports-forms", ["principal", "supervisor", "external-guardian", "internal-guardian", "admin-assistant", "educational-specialist", "social-specialist"]),
            P("reports-certificates", ["principal", "supervisor", "external-guardian", "admin-assistant"]),
            P("reports-semester", ["principal", "supervisor", "external-guardian", "admin-assistant", "educational-specialist"]),
            P("settings-school", ["principal", "external-guardian"], PageCycleScope.All),
            P("settings-imports", ["principal", "supervisor", "external-guardian"], PageCycleScope.All),
            P("settings-users", ["principal"], PageCycleScope.All),
            P("settings-defaults", ["principal"], PageCycleScope.All),
            P("app-admin", []),
            P("settings-license", []),
            P("settings-logs", []),
            P("settings-sync", ["principal", "supervisor", "external-guardian"], PageCycleScope.All),
        ];
    }
}

/// <summary>
/// Page view-models that load their own data when shown. The shell calls
/// <see cref="ActivateAsync"/> after every navigation, including the
/// re-navigation that follows a school-year / cycle switch. Loading must not
/// hang off the view's Loaded event: WPF reuses the existing view when the next
/// content has the same view-model type, so Loaded never fires for the new VM.
/// </summary>
public interface IPageActivation
{
    Task ActivateAsync(CancellationToken ct = default);
}

/// <summary>Implemented by view-models with unsaved edits; blocks navigation until confirmed.</summary>
public interface IDirtyAware
{
    bool IsDirty { get; }
    string DirtyMessageKey { get; }
}

/// <summary>Navigation with a dirty-page guard (IDirtyAware + Confirm dialog).</summary>
public interface INavigationService
{
    string? CurrentPageId { get; }

    /// <summary>Page ids that have a registered view-model factory (everything else cannot navigate).</summary>
    IReadOnlyCollection<string> RegisteredPageIds { get; }

    event EventHandler<string>? Navigated;
    void RegisterFactory(string pageId, Func<object> viewModelFactory);
    Task<bool> NavigateAsync(string pageId, CancellationToken ct = default);
}

/// <summary>One row in the top-bar stage switcher.</summary>
public sealed record CycleOption(string CycleCode, string Label, bool IsSupported, bool IsSelected, bool IsDisabled);

/// <summary>Switcher visibility states: 0 cycles / 1 supported / 2+ supported.</summary>
public enum StageSwitcherState
{
    Hidden,
    OneSupported,
    Multiple,
}

/// <summary>Active-cycle source owned by the settings module (M0); navigation only consumes it.</summary>
public interface ICycleProvider
{
    Task<IReadOnlyList<(string CycleCode, string LabelAr, bool IsActive, string Capability)>> ListAsync(CancellationToken ct = default);
    Task<string?> GetActiveAsync(CancellationToken ct = default);
    Task SetActiveAsync(string cycleCode, CancellationToken ct = default);
}

/// <summary>Active school-year source; shell and import center consume it.</summary>
public interface ISchoolYearProvider
{
    Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default);
    Task<string?> GetActiveAsync(CancellationToken ct = default);
    Task SetActiveAsync(string schoolYear, CancellationToken ct = default);
    event Action<string>? ActiveYearChanged;
}

/// <summary>
/// Awaited work that must finish before a school-year switch completes (e.g. the
/// official stage rules of the new year). Handlers run inside
/// <see cref="ISchoolYearProvider.SetActiveAsync"/>, before
/// <see cref="ISchoolYearProvider.ActiveYearChanged"/> is raised, so pages the
/// shell re-opens after the switch already see the provisioned data.
/// </summary>
public interface ISchoolYearActivationHooks
{
    void AddActivationHandler(Func<string, CancellationToken, Task> handler);
}

/// <summary>
/// Default navigation: resolves the view-model from a registered factory,
/// asks <see cref="IDirtyAware"/> pages for confirmation before leaving.
/// </summary>
public sealed class NavigationService : INavigationService
{
    private readonly Services.IMessageService _messages;
    private readonly Services.ILocalizer _localizer;
    private readonly Dictionary<string, Func<object>> _factories = new(StringComparer.OrdinalIgnoreCase);

    public NavigationService(Services.IMessageService messages, Services.ILocalizer localizer)
    {
        _messages = messages;
        _localizer = localizer;
    }

    public string? CurrentPageId { get; private set; }

    public object? CurrentViewModel { get; private set; }

    public IReadOnlyCollection<string> RegisteredPageIds => _factories.Keys;

    public event EventHandler<string>? Navigated;

    public void RegisterFactory(string pageId, Func<object> viewModelFactory) =>
        _factories[PageRegistry.NormalizePageId(pageId)] = viewModelFactory;

    public async Task<bool> NavigateAsync(string pageId, CancellationToken ct = default)
    {
        string id = PageRegistry.NormalizePageId(pageId);
        if (CurrentViewModel is IDirtyAware dirty && dirty.IsDirty)
        {
            var answer = await _messages.ConfirmAsync(new Services.ConfirmRequest(
                _localizer.GetString("Nav.UnsavedTitle"),
                _localizer.GetString(dirty.DirtyMessageKey),
                Services.ConfirmType.Warning), ct).ConfigureAwait(true);
            if (!answer.Confirmed)
            {
                return false;
            }
        }

        if (!_factories.TryGetValue(id, out var factory))
        {
            return false;
        }

        object? previous = CurrentViewModel;
        CurrentViewModel = factory();
        CurrentPageId = id;
        Navigated?.Invoke(this, id);

        // The replaced page is unreachable from now on: release its pending
        // loads / subscriptions instead of leaving them alive in the background.
        if (previous is IDisposable disposable && !ReferenceEquals(previous, CurrentViewModel))
        {
            disposable.Dispose();
        }

        return true;
    }
}

/// <summary>
/// Pure switcher logic ported from buildCycleSwitcherOptions: every active
/// stage ships; preview («قيد الإعداد») rows are visible but disabled.
/// </summary>
public static class StageSwitcher
{
    public const string PreviewSuffixKey = "Switcher.PreviewSuffix";

    public static (StageSwitcherState State, IReadOnlyList<CycleOption> Options) Build(
        IEnumerable<(string CycleCode, string LabelAr, bool IsActive, string Capability)> cycles,
        string? activeCycleCode,
        Func<string, string> localize)
    {
        var options = cycles
            .Where(c => c.IsActive)
            .Select(c =>
            {
                bool supported = c.Capability == "supported";
                string label = string.IsNullOrWhiteSpace(c.LabelAr) ? c.CycleCode : c.LabelAr;
                return new CycleOption(
                    c.CycleCode,
                    supported ? label : $"{label} ({localize(PreviewSuffixKey)})",
                    supported,
                    supported && c.CycleCode == activeCycleCode,
                    !supported);
            })
            .ToList();
        int supportedCount = options.Count(o => o.IsSupported);
        var state = supportedCount switch
        {
            0 => StageSwitcherState.Hidden,
            1 => StageSwitcherState.OneSupported,
            _ => StageSwitcherState.Multiple,
        };
        return (state, options);
    }
}
