using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Server.Monitoring;

/// <summary>
/// Singleton reader for <see cref="QueryInsights"/>: the top 10 statement shapes
/// by cumulative execution time for the current database (optional
/// <c>pg_stat_statements</c>, never its query text) and the top 10 trusted-schema
/// user tables by cumulative sequential scans (<c>pg_stat_user_tables</c>).
/// Each section fails independently to null (unavailable) without discarding the
/// other; an empty list means a successful read that found nothing. The two
/// fixed PostgreSQL commands take no arguments and share one short deadline and
/// one short-lived context borrowed from <c>dbFactory</c> — no
/// DbContext is ever stored or reused. Caller cancellation propagates; only the
/// aggregates in <see cref="QueryInsights"/> leave the database.
/// </summary>
public sealed class QueryInsightsReader(
    IDbContextFactory<Pencil2DbContext>? dbFactory = null)
{
    private static readonly TimeSpan DatabaseTimeout = TimeSpan.FromSeconds(2);
    private const int MaxRows = 10;
    private const int MaxIdentifierLength = 63;

    // pg_stat_statements is optional (an extension the app role may not read).
    // One row per (user, dbid, queryid, toplevel) collapses to one row per
    // numeric queryid for the current database: calls and time are summed,
    // the mean is the calls-weighted total/calls (never a sum of means), and
    // the max is the largest single-execution time. No query text is selected.
    private const string QueriesSql = """
        SELECT queryid,
               sum(calls),
               sum(total_exec_time),
               sum(total_exec_time) / sum(calls)::double precision,
               max(max_exec_time)
          FROM public.pg_stat_statements(false)
         WHERE dbid = (SELECT oid FROM pg_database WHERE datname = current_database())
           AND queryid IS NOT NULL
         GROUP BY queryid
        HAVING sum(calls) > 0
         ORDER BY sum(total_exec_time) DESC NULLS LAST, queryid ASC
         LIMIT 10
        """;

    // Trusted schema identifiers only: the default application schema plus an
    // ASCII identifier shape for the table name, re-checked in C# below.
    private const string TablesSql = """
        SELECT relname, seq_scan, coalesce(idx_scan, 0), seq_tup_read
          FROM pg_stat_user_tables
         WHERE schemaname = 'public'
           AND relname ~ '^[A-Za-z_][A-Za-z0-9_]*$'
           AND length(relname) <= 63
         ORDER BY seq_scan DESC, seq_tup_read DESC, relname ASC
         LIMIT 10
        """;

    public async Task<QueryInsights> ReadAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (dbFactory is null)
        {
            return new QueryInsights(null, null);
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
            return new QueryInsights(null, null);
        }

        await using (db)
        {
            if (!db.Database.IsNpgsql())
            {
                return new QueryInsights(null, null);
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
                return new QueryInsights(null, null);
            }

            IReadOnlyList<QueryInsight>? queries = await ReadQueriesAsync(
                connection, deadline.Token, ct).ConfigureAwait(false);
            IReadOnlyList<TableInsight>? tables = await ReadTablesAsync(
                connection, deadline.Token, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return new QueryInsights(queries, tables);
        }
    }

    private static async Task<IReadOnlyList<QueryInsight>?> ReadQueriesAsync(
        DbConnection connection, CancellationToken deadlineToken, CancellationToken ct)
    {
        // Avoid a PostgreSQL error on every refresh when the extension is not installed.
        const string check = "SELECT to_regprocedure('public.pg_stat_statements(boolean)') IS NOT NULL";
        var available = await ReadRowsAsync(connection, check, deadlineToken, ct).ConfigureAwait(false);
        if (available is not [[true]])
        {
            return null;
        }

        List<object?[]>? rows = await ReadRowsAsync(
            connection, QueriesSql, deadlineToken, ct).ConfigureAwait(false);
        return rows is null ? null : MapQueryRows(rows);
    }

    private static async Task<IReadOnlyList<TableInsight>?> ReadTablesAsync(
        DbConnection connection, CancellationToken deadlineToken, CancellationToken ct)
    {
        List<object?[]>? rows = await ReadRowsAsync(
            connection, TablesSql, deadlineToken, ct).ConfigureAwait(false);
        return rows is null ? null : MapTableRows(rows);
    }

    // Materialisation is capped at MaxRows even though the fixed SQL already
    // limits and orders: a misbehaving result cannot grow memory without bound.
    private static async Task<List<object?[]>?> ReadRowsAsync(
        DbConnection connection, string sql, CancellationToken deadlineToken, CancellationToken ct)
    {
        try
        {
            await using DbCommand command = connection.CreateCommand();
            command.CommandText = sql;
            command.CommandTimeout = 2;
            await using DbDataReader reader = await command.ExecuteReaderAsync(deadlineToken)
                .ConfigureAwait(false);
            var rows = new List<object?[]>();
            while (await reader.ReadAsync(deadlineToken).ConfigureAwait(false))
            {
                if (rows.Count >= MaxRows)
                {
                    break;
                }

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
    /// Validates raw query rows (queryid, calls, totalMs, meanMs, maxMs), drops
    /// any row with a missing, non-numeric, negative, or non-finite value, and
    /// returns at most the top <see cref="MaxRows"/> by total time (numeric
    /// query ID breaks ties), so the bound holds even if the SQL limit did not.
    /// </summary>
    internal static IReadOnlyList<QueryInsight> MapQueryRows(IEnumerable<object?[]> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var mapped = new List<QueryInsight>();
        foreach (object?[] row in rows)
        {
            if (row is { Length: 5 }
                && ToQueryId(row[0]) is { } queryId
                && ToInt64(row[1]) is { } calls && calls > 0
                && ToDouble(row[2]) is { } totalMs && totalMs >= 0
                && ToDouble(row[3]) is { } meanMs && meanMs >= 0
                && ToDouble(row[4]) is { } maxMs && maxMs >= 0)
            {
                mapped.Add(new QueryInsight(queryId, calls, totalMs, meanMs, maxMs));
            }
        }

        mapped.Sort(static (left, right) =>
        {
            int byTotal = right.TotalMs.CompareTo(left.TotalMs);
            return byTotal != 0
                ? byTotal
                : long.Parse(left.QueryId, CultureInfo.InvariantCulture)
                    .CompareTo(long.Parse(right.QueryId, CultureInfo.InvariantCulture));
        });
        if (mapped.Count > MaxRows)
        {
            mapped.RemoveRange(MaxRows, mapped.Count - MaxRows);
        }

        return mapped;
    }

    /// <summary>
    /// Validates raw table rows (table, seqScans, indexScans, seqRows) against
    /// the trusted-identifier rule, drops any row with a missing or negative
    /// count, and returns at most the top <see cref="MaxRows"/> by sequential
    /// scans (sequential rows read, then name, break ties).
    /// </summary>
    internal static IReadOnlyList<TableInsight> MapTableRows(IEnumerable<object?[]> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var mapped = new List<TableInsight>();
        foreach (object?[] row in rows)
        {
            if (row is { Length: 4 }
                && row[0] is string table && IsTrustedTableName(table)
                && ToInt64(row[1]) is { } seqScans && seqScans >= 0
                && ToInt64(row[2]) is { } indexScans && indexScans >= 0
                && ToInt64(row[3]) is { } seqRows && seqRows >= 0)
            {
                mapped.Add(new TableInsight(table, seqScans, indexScans, seqRows));
            }
        }

        mapped.Sort(static (left, right) =>
        {
            int byScans = right.SeqScans.CompareTo(left.SeqScans);
            if (byScans != 0)
            {
                return byScans;
            }

            int byRows = right.SeqRows.CompareTo(left.SeqRows);
            return byRows != 0 ? byRows : string.CompareOrdinal(left.Table, right.Table);
        });
        if (mapped.Count > MaxRows)
        {
            mapped.RemoveRange(MaxRows, mapped.Count - MaxRows);
        }

        return mapped;
    }

    /// <summary>
    /// A table name is trusted only as a plain ASCII identifier of at most 63
    /// characters (the PostgreSQL identifier limit): a letter or underscore,
    /// then letters, digits, or underscores. Anything else — spaces,
    /// punctuation, quoting, or non-ASCII text — is dropped rather than shown.
    /// </summary>
    internal static bool IsTrustedTableName(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaxIdentifierLength)
        {
            return false;
        }

        if (!IsAsciiLetter(value[0]) && value[0] != '_')
        {
            return false;
        }

        foreach (char c in value.AsSpan(1))
        {
            if (!IsAsciiLetter(c) && !IsAsciiDigit(c) && c != '_')
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsAsciiLetter(char c) => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z';

    private static bool IsAsciiDigit(char c) => c is >= '0' and <= '9';

    private static string? ToQueryId(object? value)
    {
        try
        {
            return value switch
            {
                null or DBNull => null,
                string text => long.TryParse(
                        text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long parsed)
                    ? parsed.ToString(CultureInfo.InvariantCulture)
                    : null,
                _ => Convert.ToInt64(value, CultureInfo.InvariantCulture)
                    .ToString(CultureInfo.InvariantCulture)
            };
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or InvalidOperationException or OverflowException)
        {
            return null;
        }
    }

    private static long? ToInt64(object? value)
    {
        try
        {
            return value is null or DBNull ? null : Convert.ToInt64(value, CultureInfo.InvariantCulture);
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
