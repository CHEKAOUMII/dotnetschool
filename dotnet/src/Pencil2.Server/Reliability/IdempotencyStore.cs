using System.Collections.Concurrent;

namespace Pencil2.Server.Reliability;

public sealed record StoredIdempotentOutcome(
    string OperationId,
    long UserId,
    string RouteKey,
    string RequestHash,
    int StatusCode,
    string ContentType,
    string ResponseBodyJson,
    DateTimeOffset RecordedAtUtc);

public enum IdempotencyLookupStatus
{
    NotFound,
    Hit,
    PayloadMismatch,
    InFlight,
}

public sealed record IdempotencyClaimResult(
    IdempotencyLookupStatus Status,
    StoredIdempotentOutcome? Outcome);

public interface IOperationIdempotencyStore
{
    Task<IdempotencyClaimResult> TryBeginAsync(
        string operationId,
        long userId,
        string routeKey,
        string requestHash,
        CancellationToken ct = default);

    Task CompleteAsync(
        string operationId,
        long userId,
        string routeKey,
        StoredIdempotentOutcome outcome,
        CancellationToken ct = default);

    Task AbandonAsync(
        string operationId,
        long userId,
        string routeKey,
        CancellationToken ct = default);
}

public sealed class InMemoryOperationIdempotencyStore(TimeProvider clock) : IOperationIdempotencyStore
{
    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly ConcurrentDictionary<IdempotencyKey, Entry> _entries = new();

    public Task<IdempotencyClaimResult> TryBeginAsync(
        string operationId,
        long userId,
        string routeKey,
        string requestHash,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(routeKey);
        ArgumentNullException.ThrowIfNull(requestHash);

        if (ct.IsCancellationRequested)
        {
            return Task.FromCanceled<IdempotencyClaimResult>(ct);
        }

        IdempotencyKey key = new(userId, routeKey, operationId);

        while (true)
        {
            Entry inFlight = new(isInFlight: true, requestHash, outcome: null);
            if (_entries.TryAdd(key, inFlight))
            {
                return Task.FromResult(new IdempotencyClaimResult(IdempotencyLookupStatus.NotFound, null));
            }

            if (!_entries.TryGetValue(key, out Entry? existing))
            {
                continue;
            }

            if (existing.IsInFlight)
            {
                return Task.FromResult(new IdempotencyClaimResult(IdempotencyLookupStatus.InFlight, null));
            }

            if (string.Equals(existing.RequestHash, requestHash, StringComparison.Ordinal))
            {
                return Task.FromResult(new IdempotencyClaimResult(IdempotencyLookupStatus.Hit, existing.Outcome));
            }

            return Task.FromResult(new IdempotencyClaimResult(IdempotencyLookupStatus.PayloadMismatch, null));
        }
    }

    public Task CompleteAsync(
        string operationId,
        long userId,
        string routeKey,
        StoredIdempotentOutcome outcome,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(routeKey);
        ArgumentNullException.ThrowIfNull(outcome);

        if (ct.IsCancellationRequested)
        {
            return Task.FromCanceled(ct);
        }

        StoredIdempotentOutcome storedOutcome = outcome.RecordedAtUtc == default
            ? outcome with { RecordedAtUtc = _clock.GetUtcNow() }
            : outcome;

        IdempotencyKey key = new(userId, routeKey, operationId);
        Entry completed = new(isInFlight: false, storedOutcome.RequestHash, storedOutcome);
        _entries[key] = completed;

        return Task.CompletedTask;
    }

    public Task AbandonAsync(
        string operationId,
        long userId,
        string routeKey,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(routeKey);

        if (ct.IsCancellationRequested)
        {
            return Task.FromCanceled(ct);
        }

        IdempotencyKey key = new(userId, routeKey, operationId);
        if (_entries.TryGetValue(key, out Entry? existing) && existing.IsInFlight)
        {
            _entries.TryRemove(new KeyValuePair<IdempotencyKey, Entry>(key, existing));
        }

        return Task.CompletedTask;
    }

    private readonly record struct IdempotencyKey(long UserId, string RouteKey, string OperationId);

    private sealed class Entry(
        bool isInFlight,
        string requestHash,
        StoredIdempotentOutcome? outcome)
    {
        public bool IsInFlight { get; } = isInFlight;

        public string RequestHash { get; } = requestHash;

        public StoredIdempotentOutcome? Outcome { get; } = outcome;
    }
}
