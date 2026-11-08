// Composition-root glue: session -> actor/cycle/audit-user adapters and the
// prompts adapter that view-models use (IUserPrompts over IMessageService).
using Pencil2.App.Navigation;
using Pencil2.App.Students;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Repositories;

using Pencil2.Application.Calendar;
using Pencil2.Application.SettingsMin;
using Serilog;

namespace Pencil2.App.Services;

/// <summary>
/// Single source of truth for "who is logged in and which cycle/school-year is active".
/// Implements the actor + cycle + school-year seams the view-models and shell consume.
/// </summary>
public sealed class AppSession : IActorProvider, ICycleProvider, ISchoolYearProvider, ISchoolYearActivationHooks
{
    private static readonly (string Code, string Label, string Capability)[] Catalog =
    [
        (CycleCodes.Collegial, "الثانوي الإعدادي", "supported"),
        (CycleCodes.Qualifiant, "الثانوي التأهيلي", "supported"),
        (CycleCodes.Primary, "الابتدائي", "preview"),
    ];

    private readonly SessionContext _session;
    private readonly Func<long, Task<IReadOnlyList<string>>> _loadCycleAccess;
    // This type is a singleton; repositories are transient and must not be
    // captured for the process lifetime. The factories resolve one per use.
    private readonly Func<ISchoolIdentityStore>? _identityStoreFactory;
    private readonly Func<IStudentRepository>? _studentRepoFactory;
    private readonly TimeProvider _clock;
    private readonly ISchoolCalendar? _calendar;

    private IReadOnlyList<string> _allowed = [];
    private string? _active;
    private readonly object _schoolYearSync = new();
    private string? _activeSchoolYear;
    private int _schoolYearRevision;

    // Last school year observed in the identity store. GetActiveAsync adopts the
    // stored year only when it differs from this (a real external change), so a
    // session-only switch (non-admin, not persisted) is not reverted on read.
    private string? _lastStoreSchoolYear;

    private readonly List<Func<string, CancellationToken, Task>> _activationHandlers = [];

    public AppSession(
        SessionContext session,
        Func<long, Task<IReadOnlyList<string>>> loadCycleAccess,
        Func<ISchoolIdentityStore>? identityStoreFactory = null,
        Func<IStudentRepository>? studentRepoFactory = null,
        TimeProvider? clock = null,
        ISchoolCalendar? calendar = null)
    {
        _session = session;
        _loadCycleAccess = loadCycleAccess;
        _identityStoreFactory = identityStoreFactory;
        _studentRepoFactory = studentRepoFactory;
        _clock = clock ?? TimeProvider.System;
        _calendar = calendar;
    }

    private ISchoolIdentityStore? IdentityStore => _identityStoreFactory?.Invoke();

    private IStudentRepository? StudentRepo => _studentRepoFactory?.Invoke();

    public SessionUser? User => _session.Current;

    public string? ActiveCycle => _active;

    public string? ActiveSchoolYear
    {
        get
        {
            lock (_schoolYearSync)
            {
                return _activeSchoolYear;
            }
        }
    }

    /// <summary>Resolves the cycles the signed-in user may use and picks the first supported one, plus resolves active school year.</summary>
    public async Task InitializeAfterLoginAsync(CancellationToken ct = default)
    {
        SessionUser user = _session.Current ?? throw new InvalidOperationException("No signed-in user.");
        IReadOnlyList<string> rows = await _loadCycleAccess(user.Id).ConfigureAwait(true);
        _allowed = CycleAccess.HasFullCycleAccess(user.Role)
            ? Catalog.Select(c => c.Code).ToList()
            : rows.Where(CycleCodes.IsKnown).ToList();
        _active = _allowed.FirstOrDefault(c => Catalog.Any(k => k.Code == c && k.Capability == "supported"));

        ISchoolIdentityStore? identityStore = IdentityStore;
        string? storedYear = null;
        SchoolIdentity? identity = null;
        if (identityStore is not null)
        {
            identity = await identityStore.GetAsync(ct).ConfigureAwait(true);
            string candidate = identity.SchoolYear?.Trim() ?? string.Empty;
            if (IsValidSchoolYear(candidate))
            {
                storedYear = candidate;
            }
        }

        string fallback = ComputeCurrentAcademicYear(_clock);
        string defaultYear = fallback;
        if (_calendar is not null)
        {
            await _calendar.RefreshAsync(ct).ConfigureAwait(true);
            defaultYear = _calendar.Snapshot.ResolveDefaultYear(storedYear, _clock.GetLocalNow(), fallback);
        }
        else if (!string.IsNullOrEmpty(storedYear))
        {
            defaultYear = storedYear;
        }

        lock (_schoolYearSync)
        {
            _activeSchoolYear = defaultYear;
            _schoolYearRevision++;
        }
        if (user.Role.Equals("admin", StringComparison.OrdinalIgnoreCase) && identityStore is not null && identity is not null && !string.Equals(identity.SchoolYear?.Trim(), defaultYear, StringComparison.Ordinal))
        {
            await identityStore.SaveAsync(identity with { SchoolYear = defaultYear }, ct).ConfigureAwait(true);
        }
        lock (_schoolYearSync)
        {
            _lastStoreSchoolYear = user.Role.Equals("admin", StringComparison.OrdinalIgnoreCase) ? defaultYear : identity?.SchoolYear;
            _schoolYearRevision++;
        }
    }

    public static string ComputeCurrentAcademicYear(TimeProvider clock)
    {
        DateTimeOffset now = clock.GetLocalNow();
        int year = now.Year;
        int startYear = now.Month >= 9 ? year : year - 1;
        return $"{startYear}/{startYear + 1}";
    }

    private static bool IsValidSchoolYear(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        try
        {
            StudentValidation.RequireSchoolYear(value);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public ActorContext Current
    {
        get
        {
            SessionUser user = _session.Current
                ?? throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, string.Empty);
            return new ActorContext(user.Id, _active ?? string.Empty, new HashSet<string>(StringComparer.Ordinal) { user.Role }, user.Name);
        }
    }

    public Task<IReadOnlyList<(string CycleCode, string LabelAr, bool IsActive, string Capability)>> ListAsync(
        CancellationToken ct = default)
    {
        IReadOnlyList<(string, string, bool, string)> list = Catalog
            .Where(c => _allowed.Contains(c.Code))
            .Select(c => (c.Code, c.Label, true, c.Capability))
            .ToList();
        return Task.FromResult(list);
    }

    public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult(_active);

    public Task SetActiveAsync(string cycleCode, CancellationToken ct = default)
    {
        if (!_allowed.Contains(cycleCode))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, string.Empty);
        }

        _active = cycleCode;
        return Task.CompletedTask;
    }

    public event Action<string>? ActiveYearChanged;

    public Task SetActiveSchoolYearAsync(string schoolYear, CancellationToken ct = default) =>
        ((ISchoolYearProvider)this).SetActiveAsync(schoolYear, ct);

    async Task<string?> ISchoolYearProvider.GetActiveAsync(CancellationToken ct)
    {
        ISchoolIdentityStore? identityStore = IdentityStore;
        if (identityStore is not null)
        {
            try
            {
                int revision;
                lock (_schoolYearSync)
                {
                    revision = _schoolYearRevision;
                }

                SchoolIdentity identity = await Task.Run(() => identityStore.GetAsync(ct), ct).ConfigureAwait(true);
                ct.ThrowIfCancellationRequested();
                lock (_schoolYearSync)
                {
                    if (revision != _schoolYearRevision)
                    {
                        return _activeSchoolYear;
                    }

                    bool storeChanged = !string.Equals(identity.SchoolYear, _lastStoreSchoolYear, StringComparison.OrdinalIgnoreCase);
                    _lastStoreSchoolYear = identity.SchoolYear;
                    if (storeChanged)
                    {
                        _schoolYearRevision++;
                    }

                    if (storeChanged &&
                        !string.IsNullOrWhiteSpace(identity.SchoolYear) &&
                        !string.Equals(identity.SchoolYear, _activeSchoolYear, StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            string validated = StudentValidation.RequireSchoolYear(identity.SchoolYear);
                            if (!string.Equals(validated, _activeSchoolYear, StringComparison.OrdinalIgnoreCase))
                            {
                                _activeSchoolYear = validated;
                            }
                        }
                        catch (StudentValidationException)
                        {
                            // Ignore invalid identity year
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Fall back to in-memory _activeSchoolYear if store read fails
                Log.Warning(ex, "Failed to read identity store for school year {Year}", ActiveSchoolYear);
            }
        }

        return ActiveSchoolYear;
    }

    async Task ISchoolYearProvider.SetActiveAsync(string schoolYear, CancellationToken ct)
    {
        string validated = StudentValidation.RequireSchoolYear(schoolYear);
        int revision;
        lock (_schoolYearSync)
        {
            revision = ++_schoolYearRevision;
            _activeSchoolYear = validated;
        }

        bool isAdmin = _session.Current?.Role.Equals("admin", StringComparison.OrdinalIgnoreCase) == true;
        ISchoolIdentityStore? identityStore = IdentityStore;
        if (isAdmin && identityStore is not null)
        {
            SchoolIdentity identity = await identityStore.GetAsync(ct).ConfigureAwait(true);
            await identityStore.SaveAsync(identity with { SchoolYear = validated }, ct).ConfigureAwait(true);
            lock (_schoolYearSync)
            {
                if (revision == _schoolYearRevision)
                {
                    _lastStoreSchoolYear = validated;
                    _schoolYearRevision++;
                }
            }
        }

        if (_calendar is not null)
        {
            try
            {
                await _calendar.RefreshAsync(ct).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Warning(ex, "School-year calendar refresh failed on year switch to {SchoolYear}", validated);
            }
        }

        // Awaited (not fire-and-forget) so the shell's page refresh that follows
        // the switch sees the work these handlers do. A failing handler is logged
        // and never blocks the switch.
        foreach (Func<string, CancellationToken, Task> handler in _activationHandlers.ToArray())
        {
            try
            {
                await handler(validated, ct).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Warning(ex, "School-year activation handler failed for {SchoolYear}", validated);
            }
        }

        ActiveYearChanged?.Invoke(validated);
    }

    public void AddActivationHandler(Func<string, CancellationToken, Task> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _activationHandlers.Add(handler);
    }

    async Task<IReadOnlyList<string>> ISchoolYearProvider.ListAsync(CancellationToken ct)
    {
        var years = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        DateTimeOffset now = _clock.GetLocalNow();
        int curStart = now.Month >= 9 ? now.Year : now.Year - 1;
        years.Add($"{curStart - 1}/{curStart}");
        years.Add($"{curStart}/{curStart + 1}");
        years.Add($"{curStart + 1}/{curStart + 2}");

        string? activeSchoolYear = ActiveSchoolYear;
        if (!string.IsNullOrWhiteSpace(activeSchoolYear))
        {
            years.Add(activeSchoolYear.Trim());
        }

        IStudentRepository? studentRepo = StudentRepo;
        if (studentRepo is not null)
        {
            IReadOnlyList<string> dbYears = await studentRepo.ListSchoolYearsAsync(ct).ConfigureAwait(true);
            foreach (string y in dbYears)
            {
                if (!string.IsNullOrWhiteSpace(y))
                {
                    years.Add(y.Trim());
                }
            }
        }

        return years.OrderByDescending(y => y, StringComparer.Ordinal).ToList();
    }
}

/// <summary>Audit attribution: the signed-in user (null actor before login).</summary>
public sealed class SessionCurrentUser : ICurrentUser
{
    private readonly SessionContext _session;

    public SessionCurrentUser(SessionContext session) => _session = session;

    public long? UserId => _session.Current?.Id;

    public string? UserName => _session.Current?.Name ?? "system";
}

public sealed class RepositoryPageAccessStore : IPageAccessStore
{
    private readonly Func<EfPageRoleAccessRepository> _repoFactory;

    public RepositoryPageAccessStore(Func<EfPageRoleAccessRepository> repoFactory) =>
        _repoFactory = repoFactory ?? throw new ArgumentNullException(nameof(repoFactory));

    public Task<IReadOnlyList<string>?> GetPageRolesAsync(string pageId, CancellationToken ct = default) =>
        _repoFactory().GetPageRolesAsync(pageId, ct);

    public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> GetAllAsync(CancellationToken ct = default) =>
        _repoFactory().GetAllAsync(ct);
}

public sealed class WpfUserPrompts : IUserPrompts
{
    private readonly IMessageService _messages;
    private readonly ILocalizer _localizer;

    public WpfUserPrompts(IMessageService messages, ILocalizer localizer)
    {
        _messages = messages;
        _localizer = localizer;
    }

    public async Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default)
    {
        ConfirmResult result = await _messages.ConfirmAsync(new ConfirmRequest(title, message, ConfirmType.Warning), ct)
            .ConfigureAwait(true);
        return result.Confirmed;
    }

    public void Toast(string message, bool isError = false) =>
        _messages.Toast(message, isError ? MessageSeverity.Error : MessageSeverity.Success);
}
