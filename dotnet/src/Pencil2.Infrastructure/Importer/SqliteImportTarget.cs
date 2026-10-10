// F10: IImportTarget over the (encrypted) EF database. One transaction for the whole run:
// nothing is visible unless CommitAsync succeeds; disposing without commit rolls back.
// Rows are written with INSERT OR REPLACE by primary key (idempotent re-runs). Only columns
// that exist in the target are written; everything skipped is recorded so the caller can
// report it (never silent): SkippedTables (no target table yet) and DroppedColumns.

using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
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

    public async Task BeginTableAsync(string table, IReadOnlyList<string> columns, CancellationToken ct = default)
    {
        await EnsureOpenAsync(ct).ConfigureAwait(false);
        (_targetColumns, _notNullDefaults) = await ReadTargetColumnsAsync(table, ct).ConfigureAwait(false);
        _skipCurrent = _targetColumns.Count == 0;
        if (_skipCurrent)
        {
            _skippedTables[table] = 0;
            _writeColumns = [];
            return;
        }

        _writeColumns = columns.Where(_targetColumns.Contains).ToList();
        // Target NOT NULL columns absent from the source still need a (counted) neutral value.
        foreach (string required in _notNullDefaults.Keys)
        {
            if (!_writeColumns.Contains(required))
            {
                _writeColumns.Add(required);
            }
        }

        List<string> dropped = columns.Where(c => !_targetColumns.Contains(c)).ToList();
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

        string sql = $"INSERT OR REPLACE INTO \"{table}\" ({string.Join(", ", cols.Select(c => $"\"{c}\""))}) " +
                     $"VALUES ({string.Join(", ", cols.Select((_, i) => "$p" + i.ToString(CultureInfo.InvariantCulture)))});";
        foreach (IReadOnlyDictionary<string, object?> row in rows)
        {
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
    /// (plan F10 backfill rule). Everything else is copied verbatim.
    /// </summary>
    private object? ValueFor(string table, string column, IReadOnlyDictionary<string, object?> row)
    {
        row.TryGetValue(column, out object? value);
        if (value is not null)
        {
            return value;
        }

        switch (column)
        {
            case "created_at":
                return _importTime;
            case "updated_at":
                return row.GetValueOrDefault("created_at") ?? _importTime;
        }

        // NULL coercion (plan F10): Electron columns are mostly nullable, the target model
        // is stricter. A NULL for a NOT NULL column becomes a neutral value and is counted.
        if (_notNullDefaults.TryGetValue(column, out string? neutral))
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

    private async Task<(HashSet<string> Columns, Dictionary<string, string> NotNullNeutral)> ReadTargetColumnsAsync(
        string table, CancellationToken ct)
    {
        HashSet<string> result = new(StringComparer.Ordinal);
        Dictionary<string, string> neutral = new(StringComparer.Ordinal);
        await using DbCommand cmd = _db!.Database.GetDbConnection().CreateCommand();
        cmd.Transaction = _tx!.GetDbTransaction();
        cmd.CommandText = $"PRAGMA table_info(\"{table.Replace("\"", "\"\"", StringComparison.Ordinal)}\");";
        await using DbDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            string name = reader.GetString(1);
            result.Add(name);
            bool notNull = reader.GetInt32(3) != 0;
            bool hasDefault = !reader.IsDBNull(4);
            bool isPk = reader.GetInt32(5) != 0;
            if (notNull && !hasDefault && !isPk)
            {
                string type = reader.IsDBNull(2) ? string.Empty : reader.GetString(2).ToUpperInvariant();
                neutral[name] = type.Contains("INT", StringComparison.Ordinal)
                    || type.Contains("REAL", StringComparison.Ordinal)
                    || type.Contains("NUM", StringComparison.Ordinal) ? "0" : string.Empty;
            }
        }

        return (result, neutral);
    }
}
