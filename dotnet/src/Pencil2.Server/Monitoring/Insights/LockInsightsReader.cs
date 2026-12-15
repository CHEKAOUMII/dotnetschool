using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Server.Monitoring;

/// <summary>
/// Singleton reader for <see cref="LockInsights"/>: up to 10 current lock edges
/// (waiting pid blocked by blocking pid, longest current lock wait first) and
/// up to 10 transactions in the current database older than 30 seconds (oldest
/// first). Each section fails independently to null (unavailable) without
/// discarding the other; an empty list means a successful read that found
/// nothing. The two fixed PostgreSQL commands take no arguments and share one
/// short deadline and one short-lived context borrowed from <c>dbFactory</c> —
/// no DbContext is ever stored or reused. Caller cancellation propagates; only
/// the ids and durations in <see cref="LockInsights"/> leave the database.
/// </summary>
public sealed class LockInsightsReader(
    IDbContextFactory<Pencil2DbContext>? dbFactory = null)
{
    private static readonly TimeSpan DatabaseTimeout = TimeSpan.FromSeconds(2);
    private const int MaxRows = 10;
    private const int CommandTimeoutSeconds = 2;

    // One row per (waiting pid, blocking pid) pair in the current database.
    // pg_blocking_pids is the authoritative lock-manager edge list; the wait
    // duration comes from the waiting backend's ungranted pg_locks waitstart
    // (the actual lock wait start, PostgreSQL 14+), aggregated per waiting pid
    // so a backend waiting on several blockers still yields one wait start.
    // waitstart can briefly be null while the wait is being recorded, hence
    // the nullable wait_ms. Ordered longest current wait first.
    private const string LocksSql = """
        SELECT a.pid AS waiting_pid,
               blocking.blocking_pid AS blocking_pid,
               CASE WHEN waits.waitstart IS NULL THEN NULL
                    ELSE extract(epoch FROM (clock_timestamp() - waits.waitstart)) * 1000.0 END AS wait_ms
          FROM pg_stat_activity AS a
          CROSS JOIN LATERAL (SELECT DISTINCT unnest(pg_blocking_pids(a.pid)) AS blocking_pid) AS blocking
          LEFT JOIN (
                SELECT pid, min(waitstart) AS waitstart
                  FROM pg_locks
                 WHERE NOT granted
                 GROUP BY pid
               ) AS waits ON waits.pid = a.pid
         WHERE a.datid = (SELECT oid FROM pg_database WHERE datname = current_database())
           AND a.wait_event_type = 'Lock'
         ORDER BY wait_ms DESC NULLS LAST, waiting_pid ASC, blocking_pid ASC
         LIMIT 10
        """;

    // Client-backend transactions (by xact_start) already older than 30
    // seconds in the current database, oldest first. Restricting to client
    // backends keeps long-lived background workers attached to this database
    // (autovacuum, logical replication) from crowding out application
    // transactions. The probe backend's own statement transaction started
    // effectively now, so it is excluded by the age filter.
    private const string TransactionsSql = """
        SELECT a.pid AS pid,
               extract(epoch FROM (clock_timestamp() - a.xact_start)) * 1000.0 AS age_ms,
               CASE WHEN a.state IN ('idle in transaction', 'idle in transaction (aborted)')
                    THEN true ELSE false END AS idle
          FROM pg_stat_activity AS a
         WHERE a.datid = (SELECT oid FROM pg_database WHERE datname = current_database())
           AND a.backend_type = 'client backend'
           AND a.xact_start IS NOT NULL
           AND a.xact_start < clock_timestamp() - interval '30 seconds'
         ORDER BY a.xact_start ASC, a.pid ASC
         LIMIT 10
        """;

    public async Task<LockInsights> ReadAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (dbFactory is null)
        {
            return new LockInsights(null, null);
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(DatabaseTimeout);
        Pencil2DbContext db;
        try
        {
            db = await dbFactory.CreateDbContextAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException or TimeoutException
            or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            return new LockInsights(null, null);
        }

        await using (db)
        {
            if (!db.Database.IsNpgsql())
            {
                return new LockInsights(null, null);
            }

            DbConnection connection;
            try
            {
                connection = db.Database.GetDbConnection();
                await connection.OpenAsync(deadline.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is DbException or InvalidOperationException or TimeoutException
                or OperationCanceledException)
            {
                ct.ThrowIfCancellationRequested();
                return new LockInsights(null, null);
            }

            IReadOnlyList<LockEdge>? locks = await ReadLocksAsync(
                connection, deadline.Token, ct).ConfigureAwait(false);
            IReadOnlyList<LongTransaction>? transactions = await ReadTransactionsAsync(
                connection, deadline.Token, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return new LockInsights(locks, transactions);
        }
    }

    private static async Task<IReadOnlyList<LockEdge>?> ReadLocksAsync(
        DbConnection connection, CancellationToken deadlineToken, CancellationToken ct)
    {
        List<object?[]>? rows = await ReadRowsAsync(
            connection, LocksSql, deadlineToken, ct).ConfigureAwait(false);
        return rows is null ? null : MapLockRows(rows);
    }

    private static async Task<IReadOnlyList<LongTransaction>?> ReadTransactionsAsync(
        DbConnection connection, CancellationToken deadlineToken, CancellationToken ct)
    {
        List<object?[]>? rows = await ReadRowsAsync(
            connection, TransactionsSql, deadlineToken, ct).ConfigureAwait(false);
        return rows is null ? null : MapLongTransactionRows(rows);
    }

    // Materialisation is capped at MaxRows even though the fixed SQL already
    // limits and orders: a misbehaving result cannot grow memory without bound.
    // Any database, timeout, or shape failure discards the whole list to null
    // rather than returning a partial result presented as complete.
    private static async Task<List<object?[]>?> ReadRowsAsync(
        DbConnection connection, string sql, CancellationToken deadlineToken, CancellationToken ct)
    {
        try
        {
            await using DbCommand command = connection.CreateCommand();
            command.CommandText = sql;
            command.CommandTimeout = CommandTimeoutSeconds;
            await using DbDataReader reader = await command.ExecuteReaderAsync(deadlineToken)
                .ConfigureAwait(false);
            var rows = new List<object?[]>();
            while (rows.Count < MaxRows
                && await reader.ReadAsync(deadlineToken).ConfigureAwait(false))
            {
                object[] values = new object[reader.FieldCount];
                _ = reader.GetValues(values);
                rows.Add(values);
            }

            return rows;
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException or TimeoutException
            or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>
    /// Validates raw lock rows (waitingPid, blockingPid, waitMs), drops any row
    /// with a missing or non-positive pid, and returns at most the top
    /// <see cref="MaxRows"/> by current lock wait (waiting pid, then blocking
    /// pid, break ties), so the bound holds even if the SQL limit did not. A
    /// missing, negative, or non-finite wait becomes a null
    /// <see cref="LockEdge.WaitMs"/> on an otherwise valid edge — never a
    /// fabricated duration — and null waits sort last; the wait itself comes
    /// from the lock's actual <c>pg_locks.waitstart</c>, never from
    /// <c>query_start</c> or <c>xact_start</c>.
    /// </summary>
    internal static IReadOnlyList<LockEdge> MapLockRows(IEnumerable<object?[]> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var mapped = new List<LockEdge>();
        foreach (object?[] row in rows)
        {
            if (row is { Length: 3 }
                && ToInt32(row[0]) is { } waitingPid && waitingPid > 0
                && ToInt32(row[1]) is { } blockingPid && blockingPid > 0)
            {
                double? waitMs = ToDouble(row[2]);
                if (waitMs is < 0)
                {
                    waitMs = null;
                }

                mapped.Add(new LockEdge(waitingPid, blockingPid, waitMs));
            }
        }

        mapped.Sort(static (left, right) =>
        {
            double leftWait = left.WaitMs ?? double.NegativeInfinity;
            double rightWait = right.WaitMs ?? double.NegativeInfinity;
            int byWait = rightWait.CompareTo(leftWait);
            if (byWait != 0)
            {
                return byWait;
            }

            int byWaiting = left.WaitingPid.CompareTo(right.WaitingPid);
            return byWaiting != 0
                ? byWaiting
                : left.BlockingPid.CompareTo(right.BlockingPid);
        });
        if (mapped.Count > MaxRows)
        {
            mapped.RemoveRange(MaxRows, mapped.Count - MaxRows);
        }

        return mapped;
    }

    /// <summary>
    /// Validates raw transaction rows (pid, ageMs, idle), drops any row with a
    /// missing or non-positive pid, a missing, negative, or non-finite age, or
    /// a non-boolean idle flag, and returns at most the top
    /// <see cref="MaxRows"/> by transaction age (pid breaks ties), so the bound
    /// holds even if the SQL limit did not. Age is non-nullable in the
    /// contract, so an unusable age discards the row instead of inventing one.
    /// </summary>
    internal static IReadOnlyList<LongTransaction> MapLongTransactionRows(IEnumerable<object?[]> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var mapped = new List<LongTransaction>();
        foreach (object?[] row in rows)
        {
            if (row is { Length: 3 }
                && ToInt32(row[0]) is { } pid && pid > 0
                && ToDouble(row[1]) is { } ageMs && ageMs >= 0
                && row[2] is bool idle)
            {
                mapped.Add(new LongTransaction(pid, ageMs, idle));
            }
        }

        mapped.Sort(static (left, right) =>
        {
            int byAge = right.AgeMs.CompareTo(left.AgeMs);
            return byAge != 0 ? byAge : left.Pid.CompareTo(right.Pid);
        });
        if (mapped.Count > MaxRows)
        {
            mapped.RemoveRange(MaxRows, mapped.Count - MaxRows);
        }

        return mapped;
    }

    private static int? ToInt32(object? value)
    {
        try
        {
            return value is null or DBNull ? null : Convert.ToInt32(value, CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or InvalidOperationException or OverflowException)
        {
            return null;
        }
    }

    private static double? ToDouble(object? value)
    {
        try
        {
            if (value is null or DBNull)
            {
                return null;
            }

            double result = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            return double.IsFinite(result) ? result : null;
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or InvalidOperationException or OverflowException)
        {
            return null;
        }
    }
}
