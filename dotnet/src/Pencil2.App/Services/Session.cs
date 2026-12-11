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
using Pencil2.App.Services.Pilot;
using Pencil2.Domain.Calendar;
using Serilog;

namespace Pencil2.App.Services;

/// <summary>
/// Single source of truth for "who is logged in and which cycle/school-year is active".
/// Implements the actor + cycle + school-year seams the view-models and shell consume.
/// </summary>
public sealed class AppSession : IActorProvider, ICycleProvider, ISchoolYearProvider, ISchoolYearActivationHooks, ICorrectionSession, ICorrectionSessionEvents, IDestinationSwitchCoordinator, ISessionSwitchGate, IDisposable
{
    private static readonly (string Code, string Label, string Capability)[] Catalog =
    [
        (CycleCodes.Collegial, "الثانوي الإعدادي", "supported"),
        (CycleCodes.Qualifiant, "الثانوي التأهيلي", "supported"),
        (CycleCodes.Primary, "الابتدائي", "preview"),
    ];

    internal static string? GetCycleLabel(string? cycleCode) => Catalog
        .FirstOrDefault(cycle => string.Equals(cycle.Code, cycleCode, StringComparison.OrdinalIgnoreCase)).Label;

    private readonly SessionContext _session;
    private readonly Func<long, Task<IReadOnlyList<string>>> _loadCycleAccess;
    // This type is a singleton; repositories are transient and must not be
    // captured for the process lifetime. The factories resolve one per use.
    private readonly Func<IStudentRepository>? _studentRepoFactory;
    private readonly TimeProvider _clock;
    private readonly ISchoolCalendar? _calendar;
    private readonly PilotSessionState? _pilotSession;

    private IReadOnlyList<string> _allowed = [];
    private readonly object _destinationSync = new();
    private SessionDestination _destination;
    private long _contextGeneration;
    // Serializes combined destination switches so a late completion can never
    // publish an older destination over a newer one.
    private readonly SemaphoreSlim _destinationGate = new(1, 1);
    private int _preparingCount;

    public CorrectionSessionStamp CorrectionStamp
    {
        get
        {
            lock (_destinationSync)
            {
                return new CorrectionSessionStamp(_session.Generation, _contextGeneration, _destination.SchoolYear);
            }
        }
    }

    private readonly List<Func<string, CancellationToken, Task>> _activationHandlers = [];

    public AppSession(
        SessionContext session,
        Func<long, Task<IReadOnlyList<string>>> loadCycleAccess,
        Func<IStudentRepository>? studentRepoFactory = null,
        TimeProvider? clock = null,
        ISchoolCalendar? calendar = null,
        PilotSessionState? pilotSession = null)
    {
        _session = session;
        _session.Changed += NotifyContextChanged;
        _loadCycleAccess = loadCycleAccess;
        _studentRepoFactory = studentRepoFactory;
        _clock = clock ?? TimeProvider.System;
        _calendar = calendar;
        _pilotSession = pilotSession;
    }

    private IStudentRepository? StudentRepo => _studentRepoFactory?.Invoke();

    public SessionUser? User => _session.Current;

    public string? ActiveCycle => PublishedDestination.CycleCode;

    public string? ActiveSchoolYear => PublishedDestination.SchoolYear;

    public SessionDestination PublishedDestination
    {
        get
        {
            lock (_destinationSync)
            {
                return _destination;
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
        string? activeCycle = _allowed.FirstOrDefault(c => Catalog.Any(k => k.Code == c && k.Capability == "supported"));

        string defaultYear = _pilotSession is { IsPilotMode: true }
            && !string.IsNullOrWhiteSpace(_pilotSession.DefaultSchoolYear)
            ? _pilotSession.DefaultSchoolYear!
            : ComputeCurrentAcademicYear(_clock);

        if (_pilotSession is { IsPilotMode: true })
        {
            _pilotSession.SyncDestination(activeCycle, defaultYear);
            await _pilotSession.RefreshBootstrapAsync(ct).ConfigureAwait(true);
        }

        if (_calendar is not null)
        {
            await _calendar.RefreshAsync(ct).ConfigureAwait(true);
        }

        PublishDestination(new SessionDestination(defaultYear, activeCycle));
    }

    /// <summary>Updates allowed cycles from the refreshed pilot session without clearing destination unless required.</summary>
    public void SyncPilotAllowedCycles(IReadOnlyList<string> allowedCycles)
    {
        SessionUser? user = _session.Current;
        if (user is null)
        {
            return;
        }

        _allowed = CycleAccess.HasFullCycleAccess(user.Role)
            ? Catalog.Select(c => c.Code).ToList()
            : allowedCycles.Where(CycleCodes.IsKnown).Distinct(StringComparer.Ordinal).ToList();
        if (ActiveCycle is { } activeCycle && !_allowed.Contains(activeCycle))
        {
            string? newCycle = _allowed.FirstOrDefault(cycle =>
                Catalog.Any(option => option.Code == cycle && option.Capability == "supported"));
            _pilotSession?.SyncDestination(newCycle, ActiveSchoolYear);
            PublishDestination(new SessionDestination(ActiveSchoolYear, newCycle));
        }
    }

    public static string ComputeCurrentAcademicYear(TimeProvider clock) =>
        SchoolYearCalendar.FromTimeProvider(clock);

    public ActorContext Current
    {
        get
        {
            SessionUser user = _session.Current
                ?? throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, string.Empty);
            return new ActorContext(user.Id, ActiveCycle ?? string.Empty, new HashSet<string>(StringComparer.Ordinal) { user.Role }, user.Name);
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

    public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult(ActiveCycle);

    public Task SetActiveAsync(string cycleCode, CancellationToken ct = default)
    {
        if (!_allowed.Contains(cycleCode))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, string.Empty);
        }

        return SetActiveCycleCoreAsync(cycleCode, ct);
    }

    private async Task SetActiveCycleCoreAsync(string cycleCode, CancellationToken ct)
    {
        // Year-only and cycle-only entry points delegate through the same
        // prepare-before-publish rules as the combined destination switch.
        DestinationSwitchOutcome outcome = await SwitchDestinationAsync(
            new SessionDestination(null, cycleCode),
            static _ => Task.FromResult(true),
            ct).ConfigureAwait(true);
        ThrowIfProviderFailure(outcome, ct);
    }

    /// <summary>True while a destination switch is preparing; the old pair is still published.</summary>
    public bool IsPreparing => Volatile.Read(ref _preparingCount) > 0;

    public event Action<SessionDestination>? DestinationPreparing;

    /// <summary>
    /// Combined destination switch owned by the session: validate and check access,
    /// run the shell's dirty-page prompt, prepare (calendar refresh + activation
    /// hooks) while the old pair stays published, then publish the complete pair
    /// once. Switches are serialized so a late completion cannot restore an older
    /// destination.
    /// </summary>
    public async Task<DestinationSwitchOutcome> SwitchDestinationAsync(
        SessionDestination target,
        Func<CancellationToken, Task<bool>> dirtyPagePrompt,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dirtyPagePrompt);
        try
        {
            await _destinationGate.WaitAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            SessionDestination current = PublishedDestination;
            return new DestinationSwitchOutcome(
                DestinationSwitchStatus.Cancelled, current.SchoolYear, current.CycleCode);
        }
        try
        {
            long originLogin = _session.Generation;
            SessionDestination current = PublishedDestination;
            string? currentYear = current.SchoolYear;
            string? currentCycle = current.CycleCode;

            string? targetYear = string.IsNullOrWhiteSpace(target.SchoolYear) ? null : target.SchoolYear.Trim();
            string? targetCycle = string.IsNullOrWhiteSpace(target.CycleCode) ? null : target.CycleCode.Trim();

            // Validate the destination and check cycle access before the shell
            // asks the page to leave.
            string? validatedYear = null;
            if (targetYear is not null && !TryValidateSchoolYear(targetYear, out validatedYear))
            {
                return new DestinationSwitchOutcome(
                    DestinationSwitchStatus.Rejected, currentYear, currentCycle, "INVALID_SCHOOL_YEAR");
            }

            if (targetCycle is not null && !_allowed.Contains(targetCycle))
            {
                return new DestinationSwitchOutcome(
                    DestinationSwitchStatus.Rejected, currentYear, currentCycle, "CYCLE_NOT_ALLOWED");
            }

            string effectiveYear = targetYear is not null
                ? validatedYear!
                : currentYear ?? ComputeCurrentAcademicYear(_clock);
            string? effectiveCycle = targetCycle ?? currentCycle;
            bool yearChanges = !string.Equals(currentYear, effectiveYear, StringComparison.OrdinalIgnoreCase);
            bool cycleChanges = !string.Equals(currentCycle, effectiveCycle, StringComparison.OrdinalIgnoreCase);
            if (!yearChanges && !cycleChanges)
            {
                return new DestinationSwitchOutcome(DestinationSwitchStatus.Unchanged, currentYear, currentCycle);
            }

            // The shell owns the dirty-page prompt; recheck session ownership after it.
            bool leaveAllowed;
            try
            {
                leaveAllowed = await dirtyPagePrompt(ct).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return new DestinationSwitchOutcome(DestinationSwitchStatus.Cancelled, currentYear, currentCycle);
            }

            if (!leaveAllowed)
            {
                return new DestinationSwitchOutcome(
                    DestinationSwitchStatus.Cancelled, currentYear, currentCycle, "PROMPT_DECLINED");
            }

            if (_session.Generation != originLogin)
            {
                return new DestinationSwitchOutcome(
                    DestinationSwitchStatus.Cancelled, currentYear, currentCycle, "SESSION_CHANGED");
            }

            if (targetCycle is not null && !_allowed.Contains(targetCycle))
            {
                return new DestinationSwitchOutcome(
                    DestinationSwitchStatus.Rejected, currentYear, currentCycle, "CYCLE_NOT_ALLOWED");
            }

            // Preparation state: the old pair stays published while calendar refresh
            // and activation hooks run. Pending import previews are invalidated on
            // DestinationPreparing, and new outgoing-context actions are refused at
            // admission through IsPreparing.
            Volatile.Write(ref _preparingCount, 1);
            try
            {
                DestinationPreparing?.Invoke(current);
                ct.ThrowIfCancellationRequested();
                if (_session.Generation != originLogin)
                {
                    return new DestinationSwitchOutcome(
                        DestinationSwitchStatus.Cancelled, currentYear, currentCycle, "SESSION_CHANGED");
                }

                // The remote calendar and bootstrap describe the school. Keep them until the next
                // configuration refresh and publish the new request destination only after preparation.
                if (yearChanges && _pilotSession is not { IsPilotMode: true } && _calendar is not null)
                {
                    // A calendar read failure stops the switch: the original
                    // destination remains published.
                    await _calendar.RefreshAsync(ct).ConfigureAwait(true);
                }

                if (yearChanges)
                {
                    // Awaited (not fire-and-forget) so the shell's page refresh that
                    // follows the switch sees the work these handlers do. A failing
                    // handler is logged and never blocks the switch (best-effort
                    // stage-rule provisioning).
                    foreach (Func<string, CancellationToken, Task> handler in _activationHandlers.ToArray())
                    {
                        try
                        {
                            await handler(effectiveYear, ct).ConfigureAwait(true);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            Log.Warning(ex, "School-year activation handler failed for {SchoolYear}", effectiveYear);
                        }
                    }
                }

                // Recheck session ownership and cancellation before publishing.
                ct.ThrowIfCancellationRequested();
                if (_session.Generation != originLogin)
                {
                    return new DestinationSwitchOutcome(
                        DestinationSwitchStatus.Cancelled, currentYear, currentCycle, "SESSION_CHANGED");
                }
            }
            catch (OperationCanceledException)
            {
                return new DestinationSwitchOutcome(DestinationSwitchStatus.Cancelled, currentYear, currentCycle);
            }
            catch (Exception ex)
            {
                Log.Warning(
                    ex,
                    "Destination preparation failed; keeping the published destination {SchoolYear}/{CycleCode}",
                    currentYear,
                    currentCycle);
                return new DestinationSwitchOutcome(
                    DestinationSwitchStatus.PreparationFailed, currentYear, currentCycle, "PREPARATION_FAILED", ex);
            }
            _pilotSession?.SyncDestination(effectiveCycle, effectiveYear);
            PublishDestination(new SessionDestination(effectiveYear, effectiveCycle));
            if (yearChanges)
            {
                ActiveYearChanged?.Invoke(effectiveYear);
            }

            return new DestinationSwitchOutcome(DestinationSwitchStatus.Applied, effectiveYear, effectiveCycle);
        }
        finally
        {
            Volatile.Write(ref _preparingCount, 0);
            _destinationGate.Release();
        }
    }

    private static bool TryValidateSchoolYear(string year, out string validated)
    {
        try
        {
            validated = StudentValidation.RequireSchoolYear(year);
            return true;
        }
        catch (StudentValidationException)
        {
            validated = string.Empty;
            return false;
        }
    }

    private static void ThrowIfProviderFailure(DestinationSwitchOutcome outcome, CancellationToken ct)
    {
        switch (outcome.Status)
        {
            case DestinationSwitchStatus.Applied:
            case DestinationSwitchStatus.Unchanged:
            case DestinationSwitchStatus.RefreshFailed:
                return;
            case DestinationSwitchStatus.Cancelled:
                throw new OperationCanceledException(ct);
            case DestinationSwitchStatus.Rejected:
                throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, string.Empty);
            case DestinationSwitchStatus.PreparationFailed:
                throw outcome.Error ?? new InvalidOperationException("Destination preparation failed.");
        }
    }

    public event Action? ContextChanged;

    private void NotifyContextChanged()
    {
        lock (_destinationSync)
        {
            _contextGeneration++;
        }

        ContextChanged?.Invoke();
    }

    private void PublishDestination(SessionDestination destination)
    {
        lock (_destinationSync)
        {
            _destination = destination;
            _contextGeneration++;
            Volatile.Write(ref _preparingCount, 0);
        }

        ContextChanged?.Invoke();
    }

    public event Action<string>? ActiveYearChanged;

    public Task SetActiveSchoolYearAsync(string schoolYear, CancellationToken ct = default) =>
        ((ISchoolYearProvider)this).SetActiveAsync(schoolYear, ct);

    Task<string?> ISchoolYearProvider.GetActiveAsync(CancellationToken ct) =>
        Task.FromResult(ActiveSchoolYear);

    Task<string?> Pencil2.Application.Staff.ISchoolYearProvider.GetActiveAsync(CancellationToken ct) =>
        Task.FromResult(ActiveSchoolYear);

    async Task ISchoolYearProvider.SetActiveAsync(string schoolYear, CancellationToken ct)
    {
        string validated = StudentValidation.RequireSchoolYear(schoolYear);
        DestinationSwitchOutcome outcome = await SwitchDestinationAsync(
            new SessionDestination(validated, null),
            static _ => Task.FromResult(true),
            ct).ConfigureAwait(true);
        ThrowIfProviderFailure(outcome, ct);
    }

    public void AddActivationHandler(Func<string, CancellationToken, Task> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _activationHandlers.Add(handler);
    }

    async Task<IReadOnlyList<string>> ISchoolYearProvider.ListAsync(CancellationToken ct)
    {
        var years = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string currentYear = SchoolYearCalendar.FromTimeProvider(_clock);
        var (curStart, _) = SchoolYearCalendar.ParseYears(currentYear);
        years.Add($"{curStart - 1}/{curStart}");
        years.Add(currentYear);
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

    public void Dispose()
    {
        _destinationGate.Dispose();
        GC.SuppressFinalize(this);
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
    private readonly ILocalizer? _localizer;

    public WpfUserPrompts(IMessageService messages, ILocalizer? localizer = null)
    {
        ArgumentNullException.ThrowIfNull(messages);
        _messages = messages;
        _localizer = localizer;
    }

    public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) =>
        ConfirmAsync(title, message, ConfirmType.Warning, ct);

    public async Task<bool> ConfirmAsync(
        string title,
        string message,
        ConfirmType type,
        CancellationToken ct = default)
    {
        string? confirmText = type == ConfirmType.Danger && _localizer is not null
            ? _localizer.GetString("DialogConfirmDanger")
            : null;
        ConfirmResult result = await _messages.ConfirmAsync(
                new ConfirmRequest(title, message, type, ConfirmText: confirmText),
                ct)
            .ConfigureAwait(true);
        return result.Confirmed;
    }

    public void Toast(string message, bool isError = false) =>
        _messages.Toast(message, isError ? MessageSeverity.Error : MessageSeverity.Success);
}
