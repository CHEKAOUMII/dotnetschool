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
    private readonly ISchoolIdentityStore? _identityStore;
    private readonly IStudentRepository? _studentRepo;
    private readonly TimeProvider _clock;

    private IReadOnlyList<string> _allowed = [];
    private string? _active;
    private string? _activeSchoolYear;

    // Last school year observed in the identity store. GetActiveAsync adopts the
    // stored year only when it differs from this (a real external change), so a
    // session-only switch (non-admin, not persisted) is not reverted on read.
    private string? _lastStoreSchoolYear;

    private readonly List<Func<string, CancellationToken, Task>> _activationHandlers = [];

    public AppSession(
        SessionContext session,
        Func<long, Task<IReadOnlyList<string>>> loadCycleAccess,
        ISchoolIdentityStore? identityStore = null,
        IStudentRepository? studentRepo = null,
        TimeProvider? clock = null)
    {
        _session = session;
        _loadCycleAccess = loadCycleAccess;
        _identityStore = identityStore;
        _studentRepo = studentRepo;
        _clock = clock ?? TimeProvider.System;
    }

    public SessionUser? User => _session.Current;

    public string? ActiveCycle => _active;

    public string? ActiveSchoolYear => _activeSchoolYear;

    /// <summary>Resolves the cycles the signed-in user may use and picks the first supported one, plus resolves active school year.</summary>
    public async Task InitializeAfterLoginAsync(CancellationToken ct = default)
    {
        SessionUser user = _session.Current ?? throw new InvalidOperationException("No signed-in user.");
        IReadOnlyList<string> rows = await _loadCycleAccess(user.Id).ConfigureAwait(true);
        _allowed = CycleAccess.HasFullCycleAccess(user.Role)
            ? Catalog.Select(c => c.Code).ToList()
            : rows.Where(CycleCodes.IsKnown).ToList();
        _active = _allowed.FirstOrDefault(c => Catalog.Any(k => k.Code == c && k.Capability == "supported"));

        if (_identityStore is not null)
        {
            SchoolIdentity identity = await _identityStore.GetAsync(ct).ConfigureAwait(true);
            string candidate = identity.SchoolYear?.Trim() ?? string.Empty;
            if (IsValidSchoolYear(candidate))
            {
                _activeSchoolYear = candidate;
                _lastStoreSchoolYear = identity.SchoolYear;
            }
            else
            {
                string computed = ComputeCurrentAcademicYear(_clock);
                _activeSchoolYear = computed;
                await _identityStore.SaveAsync(identity with { SchoolYear = computed }, ct).ConfigureAwait(true);
                _lastStoreSchoolYear = computed;
            }
        }
        else
        {
            _activeSchoolYear = ComputeCurrentAcademicYear(_clock);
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
            return new ActorContext(user.Id, _active ?? string.Empty, new HashSet<string>(StringComparer.Ordinal) { user.Role });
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
        if (_identityStore is not null)
        {
            try
            {
                SchoolIdentity identity = await _identityStore.GetAsync(ct).ConfigureAwait(false);
                bool storeChanged = !string.Equals(identity.SchoolYear, _lastStoreSchoolYear, StringComparison.OrdinalIgnoreCase);
                _lastStoreSchoolYear = identity.SchoolYear;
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
            catch
            {
                // Fall back to in-memory _activeSchoolYear if store read fails
            }
        }

        return _activeSchoolYear;
    }

    async Task ISchoolYearProvider.SetActiveAsync(string schoolYear, CancellationToken ct)
    {
        string validated = StudentValidation.RequireSchoolYear(schoolYear);
        _activeSchoolYear = validated;

        bool isAdmin = _session.Current?.Role.Equals("admin", StringComparison.OrdinalIgnoreCase) == true;
        if (isAdmin && _identityStore is not null)
        {
            SchoolIdentity identity = await _identityStore.GetAsync(ct).ConfigureAwait(true);
            await _identityStore.SaveAsync(identity with { SchoolYear = validated }, ct).ConfigureAwait(true);
            _lastStoreSchoolYear = validated;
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

        if (!string.IsNullOrWhiteSpace(_activeSchoolYear))
        {
            years.Add(_activeSchoolYear.Trim());
        }

        if (_studentRepo is not null)
        {
            IReadOnlyList<string> dbYears = await _studentRepo.ListSchoolYearsAsync(ct).ConfigureAwait(true);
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
    private readonly EfPageRoleAccessRepository _repo;

    public RepositoryPageAccessStore(EfPageRoleAccessRepository repo) => _repo = repo;

    public Task<IReadOnlyList<string>?> GetPageRolesAsync(string pageId, CancellationToken ct = default) =>
        _repo.GetPageRolesAsync(pageId, ct);

    public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> GetAllAsync(CancellationToken ct = default) =>
        _repo.GetAllAsync(ct);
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
