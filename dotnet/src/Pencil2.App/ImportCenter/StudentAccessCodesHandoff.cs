// One-time, in-memory hand-off between the student access codes card in the
// Import Center and the access codes page. Workbook entries (which include
// passwords) live only in this session-scoped store until the target page
// takes them exactly once; navigation parameters carry nothing but an opaque
// correlation id, so navigation history and logs never contain workbook data.
using Pencil2.App.Services.Pilot;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;

namespace Pencil2.App.ImportCenter;

/// <summary>
/// Navigation parameter that opens the student access codes card. Carries only
/// an opaque correlation id: never entries, passwords, or file contents.
/// </summary>
public sealed record StudentAccessCodesNavigationRequest(Guid HandoffId);

/// <summary>Session identity a hand-off was produced under (user, cycle, data school year).</summary>
public sealed record StudentAccessCodesContextStamp(
    long UserId, string CycleCode, string SchoolYear, CorrectionSessionStamp? SessionStamp = null)
{
    public bool Matches(StudentAccessCodesContextStamp? other) =>
        other is not null
        && UserId == other.UserId
        && string.Equals(CycleCode, other.CycleCode, StringComparison.OrdinalIgnoreCase)
        && string.Equals(SchoolYear, other.SchoolYear, StringComparison.Ordinal)
        && SessionStamp == other.SessionStamp;
}

/// <summary>Loaded access-code entries awaiting the single take by the access codes page.</summary>
public sealed record StudentAccessCodesPayload(
    IReadOnlyList<StudentAccessEntry> Entries,
    string FileLabel,
    StudentAccessCodesContextStamp Stamp);

/// <summary>
/// Access gate shared by the import-center card and the access codes page
/// header: the actor must be able to open the Import Center AND the access
/// codes page. Ordinary page access is enough — the local card writes nothing
/// to the database, so no ImportWrite capability is required.
/// </summary>
public static class StudentAccessCodesAccess
{
    public const string ImportCenterPageId = "settings-imports";
    public const string StudentAccessCodesPageId = "students-access-codes";

    public static bool CanUse(ActorContext? actor, PilotSessionState? pilotSession = null)
    {
        if (actor is null)
        {
            return false;
        }

        if (pilotSession is { IsPilotMode: true })
        {
            return pilotSession.Bootstrap is { } bootstrap
                && bootstrap.AllowedPages.Contains(ImportCenterPageId, StringComparer.OrdinalIgnoreCase)
                && bootstrap.AllowedPages.Contains(StudentAccessCodesPageId, StringComparer.OrdinalIgnoreCase)
                && bootstrap.SupportedPages.Contains(ImportCenterPageId, StringComparer.OrdinalIgnoreCase)
                && bootstrap.SupportedPages.Contains(StudentAccessCodesPageId, StringComparer.OrdinalIgnoreCase);
        }

        return AccessPolicy.IsAllowed(actor, Capability.PageView(ImportCenterPageId))
            && AccessPolicy.IsAllowed(actor, Capability.PageView(StudentAccessCodesPageId));
    }

    public static bool CanUse(IActorProvider? actorProvider, PilotSessionState? pilotSession = null) =>
        CanUse(CurrentOrNull(actorProvider), pilotSession);

    public static ActorContext? CurrentOrNull(IActorProvider? actorProvider)
    {
        if (actorProvider is null)
        {
            return null;
        }

        try
        {
            return actorProvider.Current;
        }
        catch (AuthorizationException)
        {
            return null;
        }
    }
}

/// <summary>
/// Session-scoped, single-use hand-off slots keyed by an opaque id. A take
/// removes the payload whether the context stamp matches or not, and callers
/// clear the slot on cancel, navigation failure, or page disposal so loaded
/// passwords never linger beyond the hand-off.
/// </summary>
public sealed class StudentAccessCodesHandoffStore
{
    private readonly object _sync = new();
    private readonly Dictionary<Guid, StudentAccessCodesPayload> _pending = [];

    public void Put(Guid handoffId, StudentAccessCodesPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        lock (_sync)
        {
            _pending[handoffId] = payload;
        }
    }

    public bool TryTake(Guid handoffId, StudentAccessCodesContextStamp currentStamp, out StudentAccessCodesPayload? payload)
    {
        ArgumentNullException.ThrowIfNull(currentStamp);
        lock (_sync)
        {
            if (!_pending.TryGetValue(handoffId, out payload))
            {
                return false;
            }

            _pending.Remove(handoffId);
            if (!payload.Stamp.Matches(currentStamp))
            {
                payload = null;
                return false;
            }

            return true;
        }
    }

    public void Clear(Guid handoffId)
    {
        lock (_sync)
        {
            _pending.Remove(handoffId);
        }
    }

    public void ClearAll()
    {
        lock (_sync)
        {
            _pending.Clear();
        }
    }

    internal bool Contains(Guid handoffId)
    {
        lock (_sync)
        {
            return _pending.ContainsKey(handoffId);
        }
    }
}

/// <summary>
/// Owns the import-center side of the access-code hand-off: the correlation
/// id adopted from navigation and the pending payload slot behind it. The
/// view-model keeps only presentation state (status/error/result text,
/// has-result flag, card count); every id/store transition goes through
/// here so the single-use and clear-on-abandon rules live in one place.
/// </summary>
public sealed class StudentAccessCodesHandoffCoordinator
{
    private StudentAccessCodesHandoffStore _store;

    public StudentAccessCodesHandoffCoordinator(StudentAccessCodesHandoffStore? store = null)
    {
        _store = store ?? new StudentAccessCodesHandoffStore();
    }

    public StudentAccessCodesHandoffStore Store => _store;

    /// <summary>Correlation id of the current hand-off, when navigation or a load established one.</summary>
    public Guid? CurrentId { get; private set; }

    /// <summary>Replaces the backing store (used when the host injects a shared store).</summary>
    public void ReplaceStore(StudentAccessCodesHandoffStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
    }

    /// <summary>Adopts the correlation id carried by a navigation request.</summary>
    public void Adopt(Guid handoffId) => CurrentId = handoffId;

    /// <summary>Returns the current id, minting one when a load has none yet.</summary>
    public Guid EnsureId() => CurrentId ??= Guid.NewGuid();

    /// <summary>Stores a loaded payload under the current (or a fresh) id.</summary>
    public Guid Put(StudentAccessCodesPayload payload)
    {
        Guid id = EnsureId();
        _store.Put(id, payload);
        return id;
    }

    /// <summary>
    /// Removes the pending payload but keeps the id, matching "clear the
    /// result" (reselection, file-picker cancel, session change mid-load).
    /// </summary>
    public void ClearPendingEntry()
    {
        if (CurrentId is Guid id)
        {
            _store.Clear(id);
        }
    }

    /// <summary>Removes the pending payload and forgets the id (abandoned hand-off).</summary>
    public void Reset()
    {
        ClearPendingEntry();
        CurrentId = null;
    }
}
