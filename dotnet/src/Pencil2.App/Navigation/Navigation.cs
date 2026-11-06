// Ports main/auth/permissions.js (page registry + access checks) and the
// top-bar stage switcher contract from js/sidebar.js (buildCycleSwitcherOptions).
using System.Collections.Concurrent;
using Pencil2.Application.Auth;
using Pencil2.Application.Timetable;
using Pencil2.App.Timetable;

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
/// The role lists live in <see cref="RoleCapabilities"/> (Application); this
/// registry only adds App-specific cycle scopes and title keys.
/// </summary>
public sealed class PageRegistry
{
    public const string DeveloperRole = "developer";
    public const string AdminRole = "admin";

    private static readonly HashSet<string> AllScopePages = new(StringComparer.OrdinalIgnoreCase)
    {
        "index", "settings-school", "settings-imports", "settings-users",
        "settings-defaults", "settings-sync",
    };

    private readonly Dictionary<string, PageDescriptor> _pages;
    private readonly IPageAccessStore? _store;
    // Async access checks may finish on a worker thread while the UI reads the
    // cache through CanAccess/GetAllowedPages; the cache itself is thread-safe.
    private readonly ConcurrentDictionary<string, IReadOnlyList<string>> _overrideCache = new(StringComparer.OrdinalIgnoreCase);

    public PageRegistry(IPageAccessStore? store = null)
    {
        _store = store;
        _pages = BuildDefaults().ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyCollection<PageDescriptor> Pages => _pages.Values;

    public static string ResolveRole(string role) => Roles.ResolveRole(role);

    public static string NormalizePageId(string pageId) =>
        pageId.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
            ? pageId[..^5].ToLowerInvariant()
            : pageId.ToLowerInvariant();

    public bool CanAccess(string role, string pageId)
    {
        string r = ResolveRole(role);
        if (string.Equals(r, DeveloperRole, StringComparison.OrdinalIgnoreCase)
            || string.Equals(r, AdminRole, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return GetEffectiveRoles(NormalizePageId(pageId)).Contains(r);
    }

    public async Task<bool> CanAccessAsync(string role, string pageId, CancellationToken ct = default)
    {
        string r = ResolveRole(role);
        if (string.Equals(r, DeveloperRole, StringComparison.OrdinalIgnoreCase)
            || string.Equals(r, AdminRole, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var roles = await GetEffectiveRolesAsync(NormalizePageId(pageId), ct).ConfigureAwait(false);
        return roles.Contains(r);
    }

    public IReadOnlyList<string> GetAllowedPages(string role)
    {
        string r = ResolveRole(role);
        if (string.Equals(r, DeveloperRole, StringComparison.OrdinalIgnoreCase)
            || string.Equals(r, AdminRole, StringComparison.OrdinalIgnoreCase))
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
            var rows = await _store.GetPageRolesAsync(pageId, ct).ConfigureAwait(true);
            if (rows is not null)
            {
                _overrideCache[pageId] = rows;
            }
        }

        return GetEffectiveRoles(pageId);
    }

    private static PageDescriptor[] BuildDefaults() =>
    [
        .. RoleCapabilities.PageIds.Select(id => new PageDescriptor(
            id,
            $"Nav.{id}",
            RoleCapabilities.RolesForPage(id),
            AllScopePages.Contains(id) ? PageCycleScope.All : PageCycleScope.ActiveCycle)),
    ];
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

/// <summary>Receives navigation context before the shell activates a page.</summary>
public interface INavigationTarget
{
    object? NavigationParameter { get; }
    void SetNavigationParameter(object? parameter);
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

    /// <summary>The view-model rendered by the shell, or null before the first navigation.</summary>
    object? CurrentViewModel { get; }
    bool CanGoBack => false;

    /// <summary>Page ids that have a registered view-model factory (everything else cannot navigate).</summary>
    IReadOnlyCollection<string> RegisteredPageIds { get; }

    event EventHandler<string>? Navigated;
    void RegisterFactory(string pageId, Func<object> viewModelFactory);
    void RegisterAlias(string aliasPageId, string targetPageId, object? parameter = null) { }

    /// <summary>
    /// Asks the current page whether it can be left, running the unsaved-changes
    /// confirmation for <see cref="IDirtyAware"/> pages. Returns false on refusal.
    /// </summary>
    Task<bool> CanLeaveAsync(CancellationToken ct = default);
    Task<bool> CanNavigateToAsync(string pageId, CancellationToken ct = default) => CanLeaveAsync(ct);

    Task<bool> NavigateAsync(string pageId, CancellationToken ct = default);
    Task<bool> NavigateAsync(string pageId, object? parameter, CancellationToken ct = default) => NavigateAsync(pageId, ct);
    Task<bool> RefreshAsync(CancellationToken ct = default) =>
        CurrentPageId is null ? Task.FromResult(false) : NavigateAsync(CurrentPageId, (CurrentViewModel as INavigationTarget)?.NavigationParameter, ct);
    Task<bool> GoBackAsync(CancellationToken ct = default) => Task.FromResult(false);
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

/// <summary>
/// Default navigation: resolves the view-model from a registered factory and
/// exposes the dirty-page guard as <see cref="CanLeaveAsync"/> so the shell can
/// ask before switching context, navigating or closing.
/// </summary>
public sealed class NavigationService : INavigationService
{
    private readonly Services.IMessageService _messages;
    private readonly Services.ILocalizer _localizer;
    private readonly ITimetableWorkspaceSession? _timetableSession;
    private readonly Dictionary<string, Func<object>> _factories = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string TargetId, object? Parameter)> _aliases = new(StringComparer.OrdinalIgnoreCase);
    private (string PageId, object? Parameter)? _previous;

    public NavigationService(Services.IMessageService messages, Services.ILocalizer localizer,
        ITimetableWorkspaceSession? timetableSession = null)
    {
        _messages = messages;
        _localizer = localizer;
        _timetableSession = timetableSession;
    }

    public string? CurrentPageId { get; private set; }
    public bool CanGoBack => _previous is not null;

    public object? CurrentViewModel { get; private set; }

    public IReadOnlyCollection<string> RegisteredPageIds => _factories.Keys;

    public event EventHandler<string>? Navigated;

    public void RegisterFactory(string pageId, Func<object> viewModelFactory) =>
        _factories[PageRegistry.NormalizePageId(pageId)] = viewModelFactory;

    public void RegisterAlias(string aliasPageId, string targetPageId, object? parameter = null) =>
        _aliases[PageRegistry.NormalizePageId(aliasPageId)] = (PageRegistry.NormalizePageId(targetPageId), parameter);

    public async Task<bool> CanLeaveAsync(CancellationToken ct = default)
    {
        if (_timetableSession?.IsDirty == true
            && !await TimetableExitDialogHelper.ConfirmExitWithDialogAsync(_timetableSession, _messages, _localizer, ct).ConfigureAwait(true))
        {
            return false;
        }
        if (CurrentViewModel is IDirtyAware dirty && dirty.IsDirty)
        {
            var answer = await _messages.ConfirmAsync(new Services.ConfirmRequest(
                _localizer.GetString("Nav.UnsavedTitle"),
                _localizer.GetString(dirty.DirtyMessageKey),
                Services.ConfirmType.Warning), ct).ConfigureAwait(true);
            return answer.Confirmed;
        }

        return true;
    }

    public Task<bool> CanNavigateToAsync(string pageId, CancellationToken ct = default)
    {
        return _timetableSession?.IsInternalDestination(CurrentPageId) == true
            && _timetableSession.IsInternalDestination(pageId)
            ? Task.FromResult(true)
            : CanLeaveAsync(ct);
    }

    public Task<bool> RefreshAsync(CancellationToken ct = default)
    {
        if (CurrentPageId is null)
        {
            return Task.FromResult(false);
        }

        object? parameter = (CurrentViewModel as INavigationTarget)?.NavigationParameter;
        return NavigateCoreAsync(CurrentPageId, parameter, forceRecreate: true, ct);
    }

    public Task<bool> NavigateAsync(string pageId, CancellationToken ct = default) => NavigateAsync(pageId, null, ct);

    public Task<bool> NavigateAsync(string pageId, object? parameter, CancellationToken ct = default) =>
        NavigateCoreAsync(pageId, parameter, forceRecreate: false, ct);

    private Task<bool> NavigateCoreAsync(string pageId, object? parameter, bool forceRecreate, CancellationToken ct)
    {
        string id = PageRegistry.NormalizePageId(pageId);
        if (_aliases.TryGetValue(id, out var alias))
        {
            id = alias.TargetId;
            parameter ??= alias.Parameter;
        }

        if (!forceRecreate
            && CurrentPageId is not null
            && string.Equals(CurrentPageId, id, StringComparison.OrdinalIgnoreCase)
            && CurrentViewModel is INavigationTarget currentTarget)
        {
            currentTarget.SetNavigationParameter(parameter);
            return Task.FromResult(true);
        }
        if (!_factories.TryGetValue(id, out var factory))
        {
            return Task.FromResult(false);
        }

        object? previous = CurrentViewModel;
        object next = factory();
        if (next is INavigationTarget target)
        {
            target.SetNavigationParameter(parameter);
        }
        if (!forceRecreate && CurrentPageId is not null && !string.Equals(CurrentPageId, id, StringComparison.OrdinalIgnoreCase))
        {
            _previous = (CurrentPageId, (previous as INavigationTarget)?.NavigationParameter);
        }
        CurrentViewModel = next;
        CurrentPageId = id;
        Navigated?.Invoke(this, id);

        // The replaced page is unreachable from now on: release its pending
        // loads / subscriptions instead of leaving them alive in the background.
        if (previous is IDisposable disposable && !ReferenceEquals(previous, CurrentViewModel))
        {
            disposable.Dispose();
        }

        return Task.FromResult(true);
    }

    public async Task<bool> GoBackAsync(CancellationToken ct = default)
    {
        if (_previous is not { } previous || !await CanNavigateToAsync(previous.PageId, ct).ConfigureAwait(true))
        {
            return false;
        }
        return await NavigateAsync(previous.PageId, previous.Parameter, ct).ConfigureAwait(true);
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
