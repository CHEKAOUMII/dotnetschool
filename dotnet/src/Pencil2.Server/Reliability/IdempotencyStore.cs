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
