// Ports main/auth/permissions.js (page registry + access checks) and the
// top-bar stage switcher contract from js/sidebar.js (buildCycleSwitcherOptions).
using System.Collections.Concurrent;
using Pencil2.App.Settings;
using Pencil2.Application.Auth;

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
    PageCycleScope CycleScope = PageCycleScope.ActiveCycle,
    bool IsContextual = false)
{
    /// <summary>True for pages split per stage (carve-out flag from P0.1).</summary>
    public bool IsCarveOut => CycleScope == PageCycleScope.CarveOut;
}

/// <summary>
/// Optional restrictions supplied by the current server session. Null means
/// there is no additional restriction on the built-in roles for this page.
/// </summary>
public interface IPageAccessStore
{
    Task<IReadOnlyList<string>?> GetPageRolesAsync(string pageId, CancellationToken ct = default);

    /// <summary>H5/D5: all override rows, keyed by page, for the startup cache.</summary>
    Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> GetAllAsync(CancellationToken ct = default);
}

/// <summary>
/// Static page registry over the fixed role matrix (ADR 0004). Only the four
/// stored roles exist at runtime: there is no developer/admin bypass and no
/// legacy alias. Unknown, blank or retired values resolve to empty and see
/// nothing. The role lists live in <see cref="RoleCapabilities"/>
/// (Application); this registry only adds App-specific cycle scopes and
/// title keys. A pilot bootstrap may narrow the matrix through the override
/// cache, but no database row can widen it.
/// </summary>
public sealed class PageRegistry
{

    private static readonly HashSet<string> AllScopePages = new(StringComparer.OrdinalIgnoreCase)
    {
        "index", "settings-school", "settings-imports", "settings-users",
        OfficeDirectoryViewModel.PageId, "settings-sync",
        "staff-work-certificates", "staff-minutes",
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

    /// <summary>Canonical stored-role slug, or empty for blank, unknown, retired or internal values.</summary>
    public static string ResolveRole(string? role) => Roles.Normalize(role) ?? string.Empty;

    public static string NormalizePageId(string pageId)
    {
        string trimmed = pageId.Trim();
        return trimmed.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
            ? trimmed[..^5].ToLowerInvariant()
            : trimmed.ToLowerInvariant();
    }

    public bool CanAccess(string role, string pageId)
    {
        string r = ResolveRole(role);
        return r.Length > 0 && GetEffectiveRoles(NormalizePageId(pageId)).Contains(r);
    }

    public bool CanAccess(IReadOnlyCollection<string> roles, string pageId)
    {
        ArgumentNullException.ThrowIfNull(roles);
        foreach (string role in roles)
        {
            if (CanAccess(role, pageId))
            {
                return true;
            }
        }

        return false;
    }

    public async Task<bool> CanAccessAsync(string role, string pageId, CancellationToken ct = default)
    {
        string r = ResolveRole(role);
        if (r.Length == 0)
        {
            return false;
        }

        var roles = await GetEffectiveRolesAsync(NormalizePageId(pageId), ct).ConfigureAwait(false);
        return roles.Contains(r);
    }

    public IReadOnlyList<string> GetAllowedPages(string role)
    {
        string r = ResolveRole(role);
        if (r.Length == 0)
        {
            return [];
        }

        return _pages.Values.Where(p => !p.IsContextual && CanAccess(r, p.Id)).Select(p => p.Id).ToList();
    }

    public void InvalidateOverrideCache() => _overrideCache.Clear();

    /// <summary>
    /// Refreshes the override cache from the pilot bootstrap so the synchronous
    /// <see cref="CanAccess"/> / <see cref="GetAllowedPages"/> paths reflect the
    /// server-computed allowed pages for the current identity. The cache only
    /// narrows the fixed matrix; it is cleared on sign-out.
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
            string id = NormalizePageId(pageId);
            _overrideCache[id] = RestrictToMatrix(id, roles);
        }
    }

    private string[] RestrictToMatrix(string pageId, IReadOnlyList<string> roles) =>
        _pages.TryGetValue(pageId, out var page)
            ? roles.Where(page.Roles.Contains).ToArray()
            : [];

    private IReadOnlyCollection<string> GetEffectiveRoles(string pageId)
    {
        if (_overrideCache.TryGetValue(pageId, out var cached))
        {
            // Both cache writers already intersect the grant with the fixed matrix.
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
                _overrideCache[pageId] = RestrictToMatrix(pageId, rows);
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
            AllScopePages.Contains(id) ? PageCycleScope.All : PageCycleScope.ActiveCycle,
            IsContextual: id == "student-profile-prototype")),
        new("students-roster-preview", "Nav.students-roster-preview",
            RoleCapabilities.RolesForPage("settings-imports"), IsContextual: true),
        new(OfficeDirectoryViewModel.PageId, $"Nav.{OfficeDirectoryViewModel.PageId}",
            RoleCapabilities.RolesForPage("settings-users"), PageCycleScope.All),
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

/// <summary>Result of evaluating a workflow-specific navigation leave guard.</summary>
public enum NavigationLeaveDecision
{
    /// <summary>Guard does not claim this transition; continue to remaining guards and IDirtyAware.</summary>
    Continue,
    /// <summary>Guard explicitly permits leaving without running the default IDirtyAware prompt.</summary>
    Allow,
    /// <summary>Guard blocked leaving; cancel the navigation or context switch.</summary>
    Block,
}

/// <summary>Transition details supplied to <see cref="INavigationLeaveGuard"/>.</summary>
public sealed record NavigationLeaveContext(
    string? CurrentPageId,
    object? CurrentViewModel,
    string? DestinationPageId,
    string? ResolvedDestinationPageId);

/// <summary>Workflow leave guard consulted before leaving a page, switching session context, or closing.</summary>
public interface INavigationLeaveGuard
{
    Task<NavigationLeaveDecision> EvaluateAsync(
        NavigationLeaveContext context,
        CancellationToken ct = default);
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
    Task<bool> RefreshAfterLeaveAsync(CancellationToken ct = default) => RefreshAsync(ct);
    Task<bool> RefreshAsync(CancellationToken ct = default) =>
        CurrentPageId is null ? Task.FromResult(false) : NavigateAsync(CurrentPageId, (CurrentViewModel as INavigationTarget)?.NavigationParameter, ct);
    Task<bool> GoBackAsync(CancellationToken ct = default) => Task.FromResult(false);
    void ResetSession() { }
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
/// Checked application page router: enforces page access policies and module availability
/// before evaluating custom leave guards and <see cref="IDirtyAware"/> prompts, tracks back-stack
/// history for <see cref="GoBackAsync"/>, and disposes replaced view-models on transition.
/// </summary>
public sealed class NavigationService : INavigationService
{
    private readonly Services.IMessageService _messages;
    private readonly Services.ILocalizer _localizer;
    private readonly PageRegistry _registry;
    private readonly Services.IModuleAvailability _availability;
    private readonly IActorProvider _actorProvider;
    private readonly IReadOnlyList<INavigationLeaveGuard> _leaveGuards;
    private readonly Dictionary<string, Func<object>> _factories = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string TargetId, object? Parameter)> _aliases = new(StringComparer.OrdinalIgnoreCase);
    private string? _currentRequestedPageId;
    private (string PageId, object? Parameter)? _previous;
    private int _sessionGeneration;

    public NavigationService(
        Services.IMessageService messages,
        Services.ILocalizer localizer,
        PageRegistry registry,
        Services.IModuleAvailability availability,
        IActorProvider actorProvider,
        IEnumerable<INavigationLeaveGuard>? leaveGuards = null)
    {
        _messages = messages ?? throw new ArgumentNullException(nameof(messages));
        _localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _availability = availability ?? throw new ArgumentNullException(nameof(availability));
        _actorProvider = actorProvider ?? throw new ArgumentNullException(nameof(actorProvider));
        _leaveGuards = leaveGuards?.ToArray() ?? [];
    }

    public string? CurrentPageId { get; private set; }
    public bool CanGoBack => _previous is not null;

    public object? CurrentViewModel { get; private set; }

    public IReadOnlyCollection<string> RegisteredPageIds => _factories.Keys;

    public event EventHandler<string>? Navigated;

    public void ResetSession()
    {
        _sessionGeneration++;
        // Cached page grants belong to the previous identity; drop them so the
        // next sign-in re-derives access from the fixed matrix and bootstrap.
        _registry.InvalidateOverrideCache();
        IDisposable? previous = CurrentViewModel as IDisposable;
        CurrentViewModel = null;
        CurrentPageId = null;
        _currentRequestedPageId = null;
        _previous = null;
        previous?.Dispose();
    }

    public void RegisterFactory(string pageId, Func<object> viewModelFactory) =>
        _factories[PageRegistry.NormalizePageId(pageId)] = viewModelFactory;

    public void RegisterAlias(string aliasPageId, string targetPageId, object? parameter = null) =>
        _aliases[PageRegistry.NormalizePageId(aliasPageId)] = (PageRegistry.NormalizePageId(targetPageId), parameter);

    public Task<bool> CanLeaveAsync(CancellationToken ct = default) =>
        CanLeaveCoreAsync(destinationPageId: null, resolvedDestinationPageId: null, ct);

    public Task<bool> CanNavigateToAsync(string pageId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(pageId))
        {
            return CanLeaveAsync(ct);
        }

        string requestedId = PageRegistry.NormalizePageId(pageId);
        string targetId = _aliases.TryGetValue(requestedId, out var alias)
            ? alias.TargetId
            : requestedId;
        return CanLeaveCoreAsync(requestedId, targetId, ct);
    }

    private async Task<bool> CanLeaveCoreAsync(
        string? destinationPageId,
        string? resolvedDestinationPageId,
        CancellationToken ct)
    {
        var context = new NavigationLeaveContext(
            CurrentPageId,
            CurrentViewModel,
            destinationPageId,
            resolvedDestinationPageId);
        foreach (INavigationLeaveGuard guard in _leaveGuards)
        {
            NavigationLeaveDecision decision = await guard
                .EvaluateAsync(context, ct)
                .ConfigureAwait(true);
            if (decision == NavigationLeaveDecision.Block)
            {
                return false;
            }

            if (decision == NavigationLeaveDecision.Allow)
            {
                return true;
            }
        }

        if (CurrentViewModel is InputProtection.IProtectedPage protectedPage)
        {
            return await protectedPage.TryLeaveAsync(ct).ConfigureAwait(true);
        }

        if (CurrentViewModel is IDirtyAware { IsDirty: true } dirty)
        {
            var answer = await _messages.ConfirmAsync(new Services.ConfirmRequest(
                _localizer.GetString("Nav.UnsavedTitle"),
                _localizer.GetString(dirty.DirtyMessageKey),
                Services.ConfirmType.Warning), ct).ConfigureAwait(true);
            return answer.Confirmed;
        }

        return true;
    }

    public async Task<bool> RefreshAsync(CancellationToken ct = default) =>
        await CanLeaveAsync(ct).ConfigureAwait(true)
        && await RefreshAfterLeaveAsync(ct).ConfigureAwait(true);

    public Task<bool> RefreshAfterLeaveAsync(CancellationToken ct = default)
    {
        if (CurrentPageId is null)
        {
            return Task.FromResult(false);
        }

        string pageId = _currentRequestedPageId ?? CurrentPageId;
        object? parameter = (CurrentViewModel as INavigationTarget)?.NavigationParameter;
        return NavigateCoreAsync(pageId, parameter, forceRecreate: true, checkLeave: false, ct);
    }

    public Task<bool> NavigateAsync(string pageId, CancellationToken ct = default) => NavigateAsync(pageId, null, ct);

    public Task<bool> NavigateAsync(string pageId, object? parameter, CancellationToken ct = default) =>
        NavigateCoreAsync(pageId, parameter, forceRecreate: false, checkLeave: true, ct);

    private async Task<bool> NavigateCoreAsync(
        string pageId,
        object? parameter,
        bool forceRecreate,
        bool checkLeave,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(pageId))
        {
            _messages.Toast(
                _localizer.GetString("Nav.AccessDenied"),
                Services.MessageSeverity.Warning);
            return false;
        }

        string requestedId = PageRegistry.NormalizePageId(pageId);
        if (!TryGetActiveRoles(out IReadOnlyCollection<string> roles)
            || !_registry.CanAccess(roles, requestedId))
        {
            _messages.Toast(
                _localizer.GetString("Nav.AccessDenied"),
                Services.MessageSeverity.Warning);
            return false;
        }

        string targetId = requestedId;
        object? targetParameter = parameter;
        if (_aliases.TryGetValue(requestedId, out var alias))
        {
            targetId = alias.TargetId;
            targetParameter ??= alias.Parameter;
        }

        if (!string.Equals(targetId, requestedId, StringComparison.OrdinalIgnoreCase)
            && !_registry.CanAccess(roles, targetId))
        {
            _messages.Toast(
                _localizer.GetString("Nav.AccessDenied"),
                Services.MessageSeverity.Warning);
            return false;
        }

        if (!PageRegistrations.IsPageAvailable(targetId, _availability)
            || !_availability.IsPageAvailable(targetId)
            || !_availability.IsPageAvailable(requestedId)
            || !_factories.TryGetValue(targetId, out var factory))
        {
            _messages.Toast(
                _localizer.GetString("Nav.PageUnavailable"),
                Services.MessageSeverity.Warning);
            return false;
        }

        if (!forceRecreate
            && CurrentPageId is not null
            && string.Equals(CurrentPageId, targetId, StringComparison.OrdinalIgnoreCase)
            && CurrentViewModel is INavigationTarget currentTarget)
        {
            currentTarget.SetNavigationParameter(targetParameter);
            _currentRequestedPageId = requestedId;
            return true;
        }

        int sessionGeneration = _sessionGeneration;
        if (checkLeave
            && !await CanLeaveCoreAsync(requestedId, targetId, ct).ConfigureAwait(true))
        {
            return false;
        }

        if (sessionGeneration != _sessionGeneration || ct.IsCancellationRequested)
        {
            return false;
        }

        object? previous = CurrentViewModel;
        object next = factory();
        if (next is INavigationTarget target)
        {
            target.SetNavigationParameter(targetParameter);
        }

        if (!forceRecreate
            && CurrentPageId is not null
            && !string.Equals(CurrentPageId, targetId, StringComparison.OrdinalIgnoreCase))
        {
            _previous = (
                _currentRequestedPageId ?? CurrentPageId,
                (previous as INavigationTarget)?.NavigationParameter);
        }

        CurrentViewModel = next;
        CurrentPageId = targetId;
        _currentRequestedPageId = requestedId;
        Navigated?.Invoke(this, targetId);

        // The replaced page is unreachable from now on: release its pending
        // loads / subscriptions instead of leaving them alive in the background.
        if (previous is IDisposable disposable && !ReferenceEquals(previous, CurrentViewModel))
        {
            disposable.Dispose();
        }

        return true;
    }

    public Task<bool> GoBackAsync(CancellationToken ct = default)
    {
        if (_previous is not { } previous)
        {
            return Task.FromResult(false);
        }

        return NavigateAsync(previous.PageId, previous.Parameter, ct);
    }

    private bool TryGetActiveRoles(out IReadOnlyCollection<string> roles)
    {
        try
        {
            IReadOnlySet<string> actorRoles = _actorProvider.Current.Roles;
            if (actorRoles.Count > 0)
            {
                roles = actorRoles;
                return true;
            }
        }
        catch (AuthorizationException)
        {
            // Unauthenticated actor: fail closed.
        }

        roles = [];
        return false;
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
