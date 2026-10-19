// F10: IImportTarget over the (encrypted) EF database. One transaction for the whole run:
// nothing is visible unless CommitAsync succeeds; disposing without commit rolls back.
// Rows are written with INSERT .. ON CONFLICT DO UPDATE by primary key (idempotent
// re-runs; step 2a replaced INSERT OR REPLACE, which deletes the conflicting parent
// row first and fails under FK Restrict once children exist). Only columns
// that exist in the target are written; everything skipped is recorded so the caller can
// report it (never silent): SkippedTables (no target table yet) and DroppedColumns.
// Source tables/columns with a rename entry in ImportTables are resolved to their
// target names before writing (step-2a cycles decision: institution_cycles -> cycles).

using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Importer;

public sealed class SqliteImportTarget : IImportTarget, IAsyncDisposable
{
    private readonly IDbContextFactory<Pencil2DbContext> _factory;
    private readonly string _importTime;
    private Pencil2DbContext? _db;
    private IDbContextTransaction? _tx;
    private HashSet<string> _targetColumns = new(StringComparer.Ordinal);
    private Dictionary<string, string> _notNullDefaults = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _nullCoercions = new(StringComparer.Ordinal);
    private bool _skipCurrent;
    private readonly Dictionary<string, long> _skippedTables = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _droppedColumns = new(StringComparer.Ordinal);
    private List<string> _writeColumns = [];
    private Dictionary<string, string> _sourceByTarget = new(StringComparer.Ordinal);
    private List<string> _pkColumns = [];
    private string _targetTable = string.Empty;
    // LOOKUP-COERCION-2B-START (step 2b owns this field + property + the WriteBatch
    // guard below: lookup-bound NULLs quarantine, never neutrally coerce)
    private readonly Dictionary<string, long> _lookupQuarantinedRows = new(StringComparer.Ordinal);
    // LOOKUP-COERCION-2B-END

    public SqliteImportTarget(IDbContextFactory<Pencil2DbContext> factory, TimeProvider clock)
    {
        _factory = factory;
        _importTime = clock.GetUtcNow().UtcDateTime.ToString(TimestampNormalizer.Format, CultureInfo.InvariantCulture);
    }

    /// <summary>Source tables with no target table yet, with the number of rows that were NOT written.</summary>
    public IReadOnlyDictionary<string, long> SkippedTables => _skippedTables;

    /// <summary>Per table: number of NULL source values coerced to a neutral value for NOT NULL target columns.</summary>
    public IReadOnlyDictionary<string, long> NullCoercions => _nullCoercions;

    /// <summary>Per table: source columns that have no target column (data not carried over).</summary>
    public IReadOnlyDictionary<string, List<string>> DroppedColumns => _droppedColumns;

    // LOOKUP-COERCION-2B-START (step 2b owns this property)
    /// <summary>
    /// Per table: rows quarantined because a NULL for a NOT NULL lookup-bound
    /// column must never neutrally coerce (§4 empty-is-NULL).
    /// </summary>
    public IReadOnlyDictionary<string, long> LookupQuarantinedRows => _lookupQuarantinedRows;
    // LOOKUP-COERCION-2B-END

    public async Task BeginTableAsync(string table, IReadOnlyList<string> columns, CancellationToken ct = default)
    {
        await EnsureOpenAsync(ct).ConfigureAwait(false);
        _targetTable = ImportTables.TargetTableFor(table);
        (_targetColumns, _notNullDefaults, _pkColumns) = await ReadTargetColumnsAsync(_targetTable, ct).ConfigureAwait(false);
        _skipCurrent = _targetColumns.Count == 0;
        _writeColumns = [];
        _sourceByTarget = new Dictionary<string, string>(StringComparer.Ordinal);
        if (_skipCurrent)
        {
            _skippedTables[table] = 0;
            return;
        }

        foreach (string source in columns)
        {
            string target = ImportTables.TargetColumnFor(table, source);
            if (_targetColumns.Contains(target) && !_writeColumns.Contains(target))
            {
                _writeColumns.Add(target);
                _sourceByTarget[target] = source;
            }
        }

        // Target NOT NULL columns absent from the source still need a (counted) neutral value.
        foreach (string required in _notNullDefaults.Keys)
        {
            if (!_writeColumns.Contains(required))
            {
                _writeColumns.Add(required);
            }
        }

        List<string> dropped = columns.Where(c => !_targetColumns.Contains(ImportTables.TargetColumnFor(table, c))).ToList();
        if (dropped.Count > 0)
        {
            _droppedColumns[table] = dropped;
        }
    }

    public async Task WriteBatchAsync(
        string table, IReadOnlyList<IReadOnlyDictionary<string, object?>> rows, CancellationToken ct = default)
    {
        if (_skipCurrent)
        {
            _skippedTables[table] += rows.Count;
            return;
        }

        DbConnection connection = _db!.Database.GetDbConnection();
        DbTransaction transaction = _tx!.GetDbTransaction();
        List<string> cols = _writeColumns.ToList();
        bool hasCreated = _targetColumns.Contains("created_at");
        bool hasUpdated = _targetColumns.Contains("updated_at");
        if (hasCreated && !cols.Contains("created_at"))
        {
            cols.Add("created_at");
        }

        if (hasUpdated && !cols.Contains("updated_at"))
        {
            cols.Add("updated_at");
        }

        if (string.Equals(_targetTable, "students", StringComparison.Ordinal))
        {
            if (_targetColumns.Contains("normalized_full_name") && !cols.Contains("normalized_full_name"))
            {
                cols.Add("normalized_full_name");
            }

            if (_targetColumns.Contains("normalizer_version") && !cols.Contains("normalizer_version"))
            {
                cols.Add("normalizer_version");
            }
        }

        string sql = BuildUpsertSql(_targetTable, cols, _pkColumns);
        foreach (IReadOnlyDictionary<string, object?> row in rows)
        {
            // LOOKUP-COERCION-2B-START (step 2b owns this block)
            if (LookupResolve.LookupImportProvenance.QuarantineRow(
                table, cols, row, _notNullDefaults, _sourceByTarget))
            {
                _lookupQuarantinedRows[table] = _lookupQuarantinedRows.GetValueOrDefault(table) + 1;
                continue;
            }
            // LOOKUP-COERCION-2B-END
            await using DbCommand cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = sql;
            for (int i = 0; i < cols.Count; i++)
            {
                DbParameter p = cmd.CreateParameter();
                p.ParameterName = "$p" + i.ToString(CultureInfo.InvariantCulture);
                p.Value = ValueFor(table, cols[i], row) ?? DBNull.Value;
                cmd.Parameters.Add(p);
            }

            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// INSERT with a PK conflict target: re-runs update the same row instead of
    /// deleting + re-inserting it (REPLACE semantics would trip FK Restrict once
    /// children exist). created_at is insert-only so re-runs preserve the original
    /// timestamp; every other non-PK column refreshes from the source row.
    /// </summary>
    internal static string BuildUpsertSql(string targetTable, IReadOnlyList<string> columns, IReadOnlyList<string> pkColumns)
    {
        string insert = $"INSERT INTO {Quote(targetTable)} ({string.Join(", ", columns.Select(Quote))}) " +
                        $"VALUES ({string.Join(", ", columns.Select((_, i) => "$p" + i.ToString(CultureInfo.InvariantCulture)))});";
        if (pkColumns.Count == 0)
        {
            return insert;
        }

        var pk = new HashSet<string>(pkColumns, StringComparer.Ordinal);
        List<string> refresh = columns.Where(c => !pk.Contains(c) && !string.Equals(c, "created_at", StringComparison.Ordinal)).ToList();
        string conflict = $" ON CONFLICT ({string.Join(", ", pkColumns.Select(Quote))}) ";
        return refresh.Count == 0
            ? insert.TrimEnd(';') + conflict + "DO NOTHING;"
            : insert.TrimEnd(';') + conflict + $"DO UPDATE SET {string.Join(", ", refresh.Select(c => $"{Quote(c)} = excluded.{Quote(c)}"))};";
    }

    private static string Quote(string identifier) =>
        "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    public Task CompleteTableAsync(string table, CancellationToken ct = default) => Task.CompletedTask;

    public async Task CommitAsync(CancellationToken ct = default)
    {
        if (_tx is not null)
        {
            await _tx.CommitAsync(ct).ConfigureAwait(false);
            await _tx.DisposeAsync().ConfigureAwait(false);
            _tx = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_tx is not null)
        {
            await _tx.RollbackAsync().ConfigureAwait(false);
            await _tx.DisposeAsync().ConfigureAwait(false);
            _tx = null;
        }

        if (_db is not null)
        {
            await _db.DisposeAsync().ConfigureAwait(false);
            _db = null;
        }
    }

    /// <summary>
    /// Timestamps: created_at falls back to the import time; updated_at to created_at
    /// (plan F10 backfill rule). Everything else is copied verbatim. Values are read
    /// from the row by SOURCE column name (renames resolved in BeginTableAsync).
    /// </summary>
    private object? ValueFor(string table, string targetColumn, IReadOnlyDictionary<string, object?> row)
    {
        string sourceColumn = _sourceByTarget.GetValueOrDefault(targetColumn, targetColumn);
        row.TryGetValue(sourceColumn, out object? value);
        if (value is not null)
        {
            return value;
        }

        switch (targetColumn)
        {
            case "created_at":
                return _importTime;
            case "updated_at":
                return row.GetValueOrDefault(_sourceByTarget.GetValueOrDefault("created_at", "created_at")) ?? _importTime;
            case "normalized_full_name" when string.Equals(_targetTable, "students", StringComparison.Ordinal):
            {
                string sourceFull = _sourceByTarget.GetValueOrDefault("full_name", "full_name");
                object? rawFull = row.GetValueOrDefault(sourceFull);
                return rawFull is null ? null : LookupNormalizer.Normalize(Convert.ToString(rawFull, CultureInfo.InvariantCulture) ?? string.Empty);
            }
            case "normalizer_version" when string.Equals(_targetTable, "students", StringComparison.Ordinal):
                return LookupNormalizer.Version;
        }

        // NULL coercion (plan F10): Electron columns are mostly nullable, the target model
        // is stricter. A NULL for a NOT NULL column becomes a neutral value and is counted.
        if (_notNullDefaults.TryGetValue(targetColumn, out string? neutral))
        {
            _nullCoercions[table] = _nullCoercions.GetValueOrDefault(table) + 1;
            return neutral == "0" ? 0L : neutral;
        }

        return null;
    }

    private async Task EnsureOpenAsync(CancellationToken ct)
    {
        if (_db is not null)
        {
            return;
        }

        _db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await _db.Database.OpenConnectionAsync(ct).ConfigureAwait(false);
        _tx = await _db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
    }

    private async Task<(HashSet<string> Columns, Dictionary<string, string> NotNullNeutral, List<string> PkColumns)> ReadTargetColumnsAsync(
        string table, CancellationToken ct)
    {
        HashSet<string> result = new(StringComparer.Ordinal);
        Dictionary<string, string> neutral = new(StringComparer.Ordinal);
        var pk = new List<(string Name, int Order)>();
        await using DbCommand cmd = _db!.Database.GetDbConnection().CreateCommand();
        cmd.Transaction = _tx!.GetDbTransaction();
        cmd.CommandText = $"PRAGMA table_info({Quote(table)});";
        await using DbDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            string name = reader.GetString(1);
            result.Add(name);
            bool notNull = reader.GetInt32(3) != 0;
            bool hasDefault = !reader.IsDBNull(4);
            int pkOrder = reader.GetInt32(5);
            bool isPk = pkOrder != 0;
            if (isPk)
            {
                pk.Add((name, pkOrder));
            }

            if (notNull && !hasDefault && !isPk)
            {
                string type = reader.IsDBNull(2) ? string.Empty : reader.GetString(2).ToUpperInvariant();
                neutral[name] = type.Contains("INT", StringComparison.Ordinal)
                    || type.Contains("REAL", StringComparison.Ordinal)
                    || type.Contains("NUM", StringComparison.Ordinal) ? "0" : string.Empty;
            }
        }

        return (result, neutral, pk.OrderBy(p => p.Order).Select(p => p.Name).ToList());
    }
}
