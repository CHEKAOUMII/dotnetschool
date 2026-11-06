using Pencil2.Domain.Calendar;

namespace Pencil2.Application.Auth;

public sealed record CorrectionSessionStamp(long LoginGeneration, long ContextGeneration, string? SelectedYear);

public interface ICorrectionSession : IActorProvider
{
    CorrectionSessionStamp CorrectionStamp { get; }
}

/// <summary>
/// Optional real session notification surface. A view model that keeps an editor open
/// can subscribe to invalidate it when login, role, cycle, or selected year changes.
/// </summary>
public interface ICorrectionSessionEvents
{
    event Action? ContextChanged;
}

public sealed record CorrectionTarget(
    string EntityType, string EntityId, string? RelatedSection = null, string? InputDigest = null,
    bool SectionSpecified = false);

public sealed record CorrectionOperation(
    string Name, string SchoolYear, string CycleCode, Capability Capability, CorrectionTarget Target);

/// <summary>Coordinates a caller-confirmed operation; the UI is responsible for obtaining confirmation.</summary>
public sealed class CorrectionExecution(ICorrectionSession session, TimeProvider clock)
{
    public PendingCorrection Prepare(CorrectionOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation.Name);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation.Target.EntityType);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation.Target.EntityId);
        string year = SchoolYearCalendar.ValidateSchoolYear(operation.SchoolYear);
        if (string.CompareOrdinal(year, SchoolYearCalendar.FromTimeProvider(clock)) >= 0)
        {
            throw new InvalidOperationException("Historical corrections require a previous school year.");
        }

        CorrectionSessionStamp stamp = session.CorrectionStamp;
        ActorContext actor = session.Current;
        AccessPolicy.Require(actor, Capability.YearReopen);
        AccessPolicy.Require(actor, operation.Capability);
        if (AccessPolicy.RequireCycle(actor) != operation.CycleCode || stamp.SelectedYear != year
            || session.CorrectionStamp != stamp)
        {
            throw new InvalidOperationException("The correction destination does not match the session.");
        }

        return new PendingCorrection(session, operation, actor.UserId, stamp);
    }
}

public sealed class PendingCorrection : IDisposable
{
    private readonly ICorrectionSession _session;
    private readonly CorrectionOperation _operation;
    private readonly long _actorId;
    private readonly CorrectionSessionStamp _stamp;
    private int _consumed;

    internal PendingCorrection(ICorrectionSession session, CorrectionOperation operation, long actorId, CorrectionSessionStamp stamp)
    {
        _session = session;
        _operation = operation;
        _actorId = actorId;
        _stamp = stamp;
    }

    public ConfirmedCorrection Confirm(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (Interlocked.Exchange(ref _consumed, 1) != 0)
        {
            throw new InvalidOperationException("The correction confirmation was already used.");
        }

        var correction = new ConfirmedCorrection(_session, _operation, _actorId, _stamp, reason.Trim());
        correction.RequireValid();
        return correction;
    }

    public void Dispose() => Interlocked.Exchange(ref _consumed, 1);
}

public sealed class ConfirmedCorrection : IDisposable
{
    private static readonly AsyncLocal<ConfirmedCorrection?> Ambient = new();
    private readonly ICorrectionSession _session;
    private readonly long _actorId;
    private readonly CorrectionSessionStamp _stamp;
    private int _consumed;
    private int _closed;
    private CancellationToken _cancellation;

    internal ConfirmedCorrection(
        ICorrectionSession session, CorrectionOperation operation, long actorId, CorrectionSessionStamp stamp, string reason)
    {
        _session = session;
        Operation = operation;
        _actorId = actorId;
        _stamp = stamp;
        Reason = reason;
    }

    public static ConfirmedCorrection? Current => Ambient.Value;
    public CorrectionOperation Operation { get; }
    public string Reason { get; }
    public long ActorId => _actorId;

    public void RequireValid()
    {
        _cancellation.ThrowIfCancellationRequested();
        ActorContext actor = _session.Current;
        if (Volatile.Read(ref _closed) != 0 || actor.UserId != _actorId || actor.CycleCode != Operation.CycleCode
            || _session.CorrectionStamp != _stamp
            || !AccessPolicy.IsAllowed(actor, Capability.YearReopen)
            || !AccessPolicy.IsAllowed(actor, Operation.Capability))
        {
            throw new InvalidOperationException("The correction confirmation no longer matches the session.");
        }
    }

    public bool Matches(CorrectionOperation operation)
    {
        RequireValid();
        return Operation == operation;
    }

    public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (Interlocked.Exchange(ref _consumed, 1) != 0 || Ambient.Value is not null)
        {
            throw new InvalidOperationException("The correction confirmation was already used or another correction is active.");
        }

        _cancellation = ct;
        try
        {
            RequireValid();
            Ambient.Value = this;
            return await action(ct).ConfigureAwait(false);
        }
        finally
        {
            Dispose();
            if (ReferenceEquals(Ambient.Value, this))
            {
                Ambient.Value = null;
            }
        }
    }

    public async Task ExecuteAsync(Func<CancellationToken, Task> action, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        await ExecuteAsync(async token =>
        {
            await action(token).ConfigureAwait(false);
            return 0;
        }, ct).ConfigureAwait(false);
    }

    public void Dispose() => Interlocked.Exchange(ref _closed, 1);
}
