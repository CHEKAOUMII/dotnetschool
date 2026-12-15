using System.Text.Json.Serialization;

namespace Pencil2.Server.Monitoring;

/// <summary>
/// Point-in-time lock and long-transaction insights for the current PostgreSQL
/// database. Each list is independently nullable: null means that source was
/// unavailable (no database factory, a non-PostgreSQL provider, or a failed or
/// timed-out probe) and is never replaced by an invented value, while an empty
/// list means the probe succeeded and found nothing. The data is a current
/// snapshot at read time, not a cumulative counter since a statistics reset:
/// <see cref="Locks"/> is capped at 10 edges ordered by longest current lock
/// wait first, <see cref="Transactions"/> at 10 transactions ordered oldest
/// first. Only backend process ids and durations are exposed — never query
/// text, parameters, user names, or any other session identity.
/// </summary>
public sealed record LockInsights(
    [property: JsonPropertyName("locks"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] IReadOnlyList<LockEdge>? Locks,
    [property: JsonPropertyName("transactions"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] IReadOnlyList<LongTransaction>? Transactions);

/// <summary>
/// One current blocked-by edge: backend <see cref="WaitingPid"/> is waiting for
/// a lock held by backend <see cref="BlockingPid"/>. <see cref="WaitMs"/> is the
/// elapsed time since the waiting backend started waiting for its lock, taken
/// from that lock's actual <c>pg_locks.waitstart</c>; it is null when the wait
/// start is unavailable (PostgreSQL can report a null waitstart for a very
/// short period right after a wait begins) and is never derived from
/// <c>query_start</c> or <c>xact_start</c>. A waiting backend blocked by several
/// backends appears once per blocking backend, with the same wait time.
/// </summary>
public sealed record LockEdge(
    [property: JsonPropertyName("waitingPid"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] int WaitingPid,
    [property: JsonPropertyName("blockingPid"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] int BlockingPid,
    [property: JsonPropertyName("waitMs"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? WaitMs);

/// <summary>
/// One client-backend transaction in the current database that was already
/// older than 30 seconds at read time. <see cref="AgeMs"/> is measured from
/// <c>pg_stat_activity.xact_start</c>. <see cref="Idle"/> is true when the
/// backend is in a transaction but not executing a query ("idle in
/// transaction", including the aborted variant), and false while it is active.
/// </summary>
public sealed record LongTransaction(
    [property: JsonPropertyName("pid"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] int Pid,
    [property: JsonPropertyName("ageMs"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] double AgeMs,
    [property: JsonPropertyName("idle"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool Idle);
