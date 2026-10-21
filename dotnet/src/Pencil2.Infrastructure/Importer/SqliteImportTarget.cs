// F10: IImportTarget over the (encrypted) EF database. One transaction for the whole run:
// nothing is visible unless CommitAsync succeeds; disposing without commit rolls back.
// Rows are written with INSERT .. ON CONFLICT DO UPDATE by primary key (idempotent
// re-runs; step 2a replaced INSERT OR REPLACE, which deletes the conflicting parent
// row first and fails under FK Restrict once children exist). Only columns
// that exist in the target are written; everything skipped is recorded so the caller can
// report it (never silent): SkippedTables (no target table yet) and DroppedColumns.
// Source tables/columns with a rename entry in ImportTables are resolved to their
// target names before writing (step-2a cycles decision: institution_cycles -> cycles).
//
// Legacy edge cases (gated review block):
// - A NOT NULL foreign-key column is never neutral-coerced; the row is rejected.
// - Alternate UNIQUE keys are checked before the insert and reported as row rejects,
//   never as a `UNIQUE constraint failed` abort.
// - One bad row is caught per statement and reported with table/key context (H23).
// - Enum converters are validated against the model's own provider domain (H24).

using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Importer.LookupResolve;

namespace Pencil2.Infrastructure.Importer;

public sealed class SqliteImportTarget : IImportTarget, IAsyncDisposable
{
    private const ulong FnvOffsetBasis = 14695981039346656037UL;
    private const ulong FnvPrime = 1099511628211UL;

    private readonly IDbContextFactory<Pencil2DbContext> _factory;
    private readonly string _importTime;
    private readonly TimeProvider _clock;
    private readonly ICurrentUser? _currentUser;
    private Pencil2DbContext? _db;
    private IDbContextTransaction? _tx;
    private HashSet<string> _targetColumns = new(StringComparer.Ordinal);
    private HashSet<string> _notNullColumns = new(StringComparer.Ordinal);
    private Dictionary<string, string> _notNullDefaults = new(StringComparer.Ordinal);
    private HashSet<string> _foreignKeyColumns = new(StringComparer.Ordinal);
    private List<NaturalKey> _naturalKeys = [];
    private Dictionary<string, EnumDomain> _enumDomains = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyDictionary<string, ImportColumnKind>> _columnKinds =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _nullCoercions = new(StringComparer.Ordinal);
    private bool _skipCurrent;
    private readonly Dictionary<string, long> _skippedTables = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _droppedColumns = new(StringComparer.Ordinal);
    private long _importedRows;
    private long _rejectedRows;
    private List<string> _writeColumns = [];
    private Dictionary<string, string> _sourceByTarget = new(StringComparer.Ordinal);
    private List<string> _pkColumns = [];
    private string _targetTable = string.Empty;
    // LOOKUP-COERCION-2B-START (step 2b owns this field + property + the WriteBatch
    // guard below: lookup-bound NULLs quarantine, never neutrally coerce)
    private readonly Dictionary<string, long> _lookupQuarantinedRows = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _quarantinedKeys = new(StringComparer.Ordinal);
    // LOOKUP-COERCION-2B-END

    public SqliteImportTarget(
        IDbContextFactory<Pencil2DbContext> factory,
        TimeProvider clock,
        ICurrentUser? currentUser = null)
    {
        _factory = factory;
        _clock = clock;
        _currentUser = currentUser;
        _importTime = clock.GetUtcNow().UtcDateTime.ToString(TimestampNormalizer.Format, CultureInfo.InvariantCulture);
    }

    /// <summary>Source tables with no target table yet, with the number of rows that were NOT written.</summary>
    public IReadOnlyDictionary<string, long> SkippedTables => _skippedTables;

    /// <summary>
    /// Per table: NULL source values coerced to a neutral value for NOT NULL
    /// target columns, plus blank values in nullable FK columns written as NULL.
    /// </summary>
    public IReadOnlyDictionary<string, long> NullCoercions => _nullCoercions;

    /// <summary>Per table: source columns that have no target column (data not carried over).</summary>
    public IReadOnlyDictionary<string, List<string>> DroppedColumns => _droppedColumns;

    // LOOKUP-COERCION-2B-START (step 2b owns this property)
    /// <summary>
    /// Per table: rows quarantined because a NULL/empty value for a NOT NULL
    /// lookup-bound column must never neutrally coerce (§4 empty-is-NULL).
    /// The count is decremented when a later pass (section backfill) writes the
    /// recovered row, so the report never over-counts drops (C3d).
    /// </summary>
    public IReadOnlyDictionary<string, long> LookupQuarantinedRows => _lookupQuarantinedRows;
    // LOOKUP-COERCION-2B-END

    public async Task BeginTableAsync(string table, IReadOnlyList<string> columns, CancellationToken ct = default)
    {
        await EnsureOpenAsync(ct).ConfigureAwait(false);
        _targetTable = ImportTables.TargetTableFor(table);
        TargetMetadata metadata = await ReadTargetMetadataAsync(_targetTable, ct).ConfigureAwait(false);
        _targetColumns = metadata.Columns;
        _notNullColumns = metadata.NotNullColumns;
        _notNullDefaults = metadata.NotNullDefaults;
        _foreignKeyColumns = metadata.ForeignKeyColumns;
        _naturalKeys = metadata.NaturalKeys;
        _enumDomains = metadata.EnumDomains;
        _pkColumns = metadata.PkColumns;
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
        // Foreign keys are excluded from the neutral defaults: their absence is a
        // counted quarantine (lookup-bound) or a per-row reject (H23), never a fake ''/0.
        foreach (string required in _notNullDefaults.Keys)
        {
            if (!_writeColumns.Contains(required))
            {
                _writeColumns.Add(required);
            }
        }

        foreach (string fk in _foreignKeyColumns)
        {
            if (_notNullColumns.Contains(fk) && !_writeColumns.Contains(fk))
            {
                _writeColumns.Add(fk);
            }
        }

        List<string> dropped = columns.Where(c => !_targetColumns.Contains(ImportTables.TargetColumnFor(table, c))).ToList();
        if (dropped.Count > 0)
        {
            _droppedColumns[table] = dropped;
        }
    }

    public async Task<ImportBatchResult> WriteBatchAsync(
        string table, IReadOnlyList<IReadOnlyDictionary<string, object?>> rows, CancellationToken ct = default)
    {
        if (_skipCurrent)
        {
            _skippedTables[table] += rows.Count;
            return new ImportBatchResult(0, []);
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
        var rejects = new List<ImportReject>();
        var recoveredKeys = new List<string>();
        long written = 0;
        foreach (IReadOnlyDictionary<string, object?> row in rows)
        {
            // LOOKUP-COERCION-2B-START (step 2b owns this block)
            string? quarantineColumn = LookupResolve.LookupImportProvenance.FindQuarantineColumn(
                table, cols, row, _notNullColumns, _sourceByTarget);
            if (quarantineColumn is not null)
            {
                MarkQuarantined(table, row);
                rejects.Add(new ImportReject(
                    table,
                    $"quarantined: lookup column '{quarantineColumn}' is empty",
                    LegacyKey(row),
                    $"column={quarantineColumn}"));
                continue;
            }
            // LOOKUP-COERCION-2B-END

            string? missingForeignKey = MissingNotNullForeignKey(table, cols, row);
            if (missingForeignKey is not null)
            {
                rejects.Add(new ImportReject(
                    table,
                    $"quarantined: foreign key column '{missingForeignKey}' is empty",
                    LegacyKey(row),
                    $"column={missingForeignKey}"));
                continue;
            }

            string? invalidEnum = FindInvalidEnum(table, cols, row);
            if (invalidEnum is not null)
            {
                rejects.Add(new ImportReject(
                    table,
                    $"invalid converted value for '{invalidEnum}'",
                    LegacyKey(row),
                    $"column={invalidEnum}"));
                continue;
            }

            ImportReject? naturalKeyConflict = await FindNaturalKeyConflictAsync(table, row, cols, ct)
                .ConfigureAwait(false);
            if (naturalKeyConflict is not null)
            {
                rejects.Add(naturalKeyConflict);
                continue;
            }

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

            try
            {
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                written++;
                if (RecoverQuarantined(table, row))
                {
                    recoveredKeys.Add(RowKey(row));
                }
            }
            catch (SqliteException ex)
            {
                // H23: one bad row is a report entry, not an aborted school-wide import.
                rejects.Add(new ImportReject(
                    table,
                    $"target rejected row: {ex.Message}",
                    LegacyKey(row),
                    $"sqlite={ex.SqliteErrorCode}"));
            }
        }

        _importedRows += written;
        _rejectedRows += rejects.Count;
        return new ImportBatchResult(written, rejects) { RecoveredRowKeys = recoveredKeys };
    }

    /// <summary>
    /// INSERT with a PK conflict target: re-runs update the same row instead of
    /// deleting + re-inserting it (REPLACE semantics would trip FK Restrict once
    /// children exist). created_at is insert-only so re-runs preserve the original
    /// timestamp; every other non-PK column refreshes from the source row.
    /// Alternate UNIQUE keys are pre-checked per row (FindNaturalKeyConflictAsync)
    /// and reported as rejects, so a violation never aborts the run (H22/H23).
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
            // Task 7: one Imported row per committed Electron import, written
            // inside the import transaction so it disappears on rollback.
            await WriteImportAuditRowAsync(ct).ConfigureAwait(false);
            await _tx.CommitAsync(ct).ConfigureAwait(false);
            await _tx.DisposeAsync().ConfigureAwait(false);
            _tx = null;
        }
    }

    private async Task WriteImportAuditRowAsync(CancellationToken ct)
    {
        var summary = new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["importedRows"] = _importedRows,
            ["rejectedRows"] = _rejectedRows,
            ["skippedTables"] = _skippedTables.Count,
            ["skippedRows"] = _skippedTables.Values.Sum(),
            ["nullCoercions"] = _nullCoercions.Values.Sum(),
            ["droppedColumns"] = _droppedColumns.Values.Sum(columns => (long)columns.Count),
        };

        _db!.AuditLog.Add(new AuditLogEntry
        {
            UtcAt = _clock.GetUtcNow().UtcDateTime,
            ActorUserId = _currentUser?.UserId,
            Action = AuditAction.Imported,
            EntityType = "ImportRun",
            EntityId = "ElectronDb",
            CycleCode = null,
            BeforeJson = null,
            AfterJson = JsonSerializer.Serialize(summary),
            Reason = "Electron database import",
        });
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task RollbackAsync(CancellationToken ct = default)
    {
        if (_tx is null)
        {
            return;
        }

        await _tx.RollbackAsync(ct).ConfigureAwait(false);
        await _tx.DisposeAsync().ConfigureAwait(false);
        _tx = null;
    }

    public async ValueTask DisposeAsync()
    {
        await RollbackAsync(CancellationToken.None).ConfigureAwait(false);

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
    private object? ValueFor(string table, string targetColumn, IReadOnlyDictionary<string, object?> row) =>
        ResolveValue(table, targetColumn, row, countCoercion: true);

    private object? ResolveValue(
        string table, string targetColumn, IReadOnlyDictionary<string, object?> row, bool countCoercion)
    {
        string sourceColumn = _sourceByTarget.GetValueOrDefault(targetColumn, targetColumn);
        row.TryGetValue(sourceColumn, out object? value);

        // §4 empty-is-NULL: a blank legacy value in a nullable FK column means
        // "no reference". Writing '' would make SQLite check the composite FK
        // against a parent key that cannot exist (e.g. sections.stream_code '').
        if (value is string blank
            && string.IsNullOrWhiteSpace(blank)
            && _foreignKeyColumns.Contains(targetColumn)
            && !_notNullColumns.Contains(targetColumn))
        {
            if (countCoercion)
            {
                _nullCoercions[table] = _nullCoercions.GetValueOrDefault(table) + 1;
            }

            return null;
        }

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
            // H22: legacy students.code is nullable; a surrogate keeps NULL-coded
            // students from all colliding on the (code, school_year) unique key.
            case "code" when string.Equals(_targetTable, "students", StringComparison.Ordinal):
                return LegacyStudentCode(row);
        }

        // NULL coercion (plan F10): Electron columns are mostly nullable, the target model
        // is stricter. A NULL for a NOT NULL column becomes a neutral value and is counted.
        // Foreign keys are excluded in ReadTargetMetadataAsync: they reject instead.
        if (_notNullDefaults.TryGetValue(targetColumn, out string? neutral))
        {
            if (countCoercion)
            {
                _nullCoercions[table] = _nullCoercions.GetValueOrDefault(table) + 1;
            }

            return neutral == "0" ? 0L : neutral;
        }

        return null;
    }

    private string LegacyStudentCode(IReadOnlyDictionary<string, object?> row)
    {
        object? id = row.GetValueOrDefault(_sourceByTarget.GetValueOrDefault("id", "id"));
        if (id is not null && !string.IsNullOrWhiteSpace(Convert.ToString(id, CultureInfo.InvariantCulture)))
        {
            return "LEGACY-" + Convert.ToString(id, CultureInfo.InvariantCulture);
        }

        return "LEGACY-H" + StableRowHash(row).ToString("X16", CultureInfo.InvariantCulture);
    }

    private string? MissingNotNullForeignKey(
        string table, IReadOnlyList<string> columns, IReadOnlyDictionary<string, object?> row)
    {
        foreach (string column in _foreignKeyColumns)
        {
            if (!_notNullColumns.Contains(column) || !columns.Contains(column))
            {
                continue;
            }

            if (IsEmpty(ResolveValue(table, column, row, countCoercion: false)))
            {
                return column;
            }
        }

        return null;
    }

    private string? FindInvalidEnum(
        string table, IReadOnlyList<string> columns, IReadOnlyDictionary<string, object?> row)
    {
        foreach (var (column, domain) in _enumDomains)
        {
            if (!columns.Contains(column))
            {
                continue;
            }

            object? value = ResolveValue(table, column, row, countCoercion: false);
            if (value is null)
            {
                continue;
            }

            string text = (Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty).Trim();
            if (!domain.Allowed.Contains(text))
            {
                return column;
            }
        }

        return null;
    }

    private async Task<ImportReject?> FindNaturalKeyConflictAsync(
        string table, IReadOnlyDictionary<string, object?> row, IReadOnlyList<string> columns, CancellationToken ct)
    {
        if (_naturalKeys.Count == 0 || _pkColumns.Count == 0)
        {
            return null;
        }

        foreach (NaturalKey key in _naturalKeys)
        {
            if (!key.Columns.All(columns.Contains))
            {
                continue;
            }

            object?[] values = new object?[key.Columns.Count];
            bool hasNull = false;
            for (int i = 0; i < key.Columns.Count; i++)
            {
                values[i] = ResolveValue(table, key.Columns[i], row, countCoercion: false);
                hasNull |= values[i] is null;
            }

            if (hasNull)
            {
                continue; // SQLite treats NULLs in a unique key as distinct.
            }

            await using DbCommand cmd = _db!.Database.GetDbConnection().CreateCommand();
            cmd.Transaction = _tx!.GetDbTransaction();
            string where = string.Join(" AND ", key.Columns.Select(
                (c, i) => $"{Quote(c)} = $k{i.ToString(CultureInfo.InvariantCulture)}"));
            cmd.CommandText = $"SELECT {string.Join(", ", _pkColumns.Select(Quote))} FROM {Quote(_targetTable)} " +
                              $"WHERE {where}{(key.Filter is null ? string.Empty : $" AND ({key.Filter})")} LIMIT 1;";
            for (int i = 0; i < values.Length; i++)
            {
                DbParameter p = cmd.CreateParameter();
                p.ParameterName = "$k" + i.ToString(CultureInfo.InvariantCulture);
                p.Value = values[i]!;
                cmd.Parameters.Add(p);
            }

            await using DbDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                continue;
            }

            bool sameRow = true;
            for (int i = 0; i < _pkColumns.Count; i++)
            {
                object? existing = reader.IsDBNull(i) ? null : reader.GetValue(i);
                object? incoming = ResolveValue(table, _pkColumns[i], row, countCoercion: false);
                if (!string.Equals(
                        Convert.ToString(existing, CultureInfo.InvariantCulture),
                        Convert.ToString(incoming, CultureInfo.InvariantCulture),
                        StringComparison.Ordinal))
                {
                    sameRow = false;
                    break;
                }
            }

            if (sameRow)
            {
                continue; // The PK upsert refreshes the same row.
            }

            return new ImportReject(
                table,
                $"duplicate natural key ({string.Join(", ", key.Columns)})",
                LegacyKey(row),
                "target row already exists under a different primary key");
        }

        return null;
    }

    private void MarkQuarantined(string table, IReadOnlyDictionary<string, object?> row)
    {
        _lookupQuarantinedRows[table] = _lookupQuarantinedRows.GetValueOrDefault(table) + 1;
        HashSet<string> keys = _quarantinedKeys.GetOrAdd(table);
        keys.Add(RowKey(row));
    }

    private bool RecoverQuarantined(string table, IReadOnlyDictionary<string, object?> row)
    {
        if (!_quarantinedKeys.TryGetValue(table, out HashSet<string>? keys)
            || !keys.Remove(RowKey(row)))
        {
            return false;
        }

        long count = _lookupQuarantinedRows.GetValueOrDefault(table);
        if (count > 0)
        {
            _lookupQuarantinedRows[table] = count - 1;
        }

        if (keys.Count == 0)
        {
            _quarantinedKeys.Remove(table);
        }

        return true;
    }

    private string RowKey(IReadOnlyDictionary<string, object?> row)
    {
        object? id = row.GetValueOrDefault(_sourceByTarget.GetValueOrDefault("id", "id"));
        if (id is not null)
        {
            return Convert.ToString(id, CultureInfo.InvariantCulture) ?? string.Empty;
        }

        return "H" + StableRowHash(row).ToString("X16", CultureInfo.InvariantCulture);
    }

    private string? LegacyKey(IReadOnlyDictionary<string, object?> row)
    {
        object? id = row.GetValueOrDefault(_sourceByTarget.GetValueOrDefault("id", "id"));
        if (id is not null)
        {
            return Convert.ToString(id, CultureInfo.InvariantCulture);
        }

        object? code = row.GetValueOrDefault(_sourceByTarget.GetValueOrDefault("code", "code"));
        return code is null ? null : Convert.ToString(code, CultureInfo.InvariantCulture);
    }

    private static bool IsEmpty(object? value) =>
        value is null || (value is string text && string.IsNullOrWhiteSpace(text));

    private static ulong StableRowHash(IReadOnlyDictionary<string, object?> row)
    {
        ulong hash = FnvOffsetBasis;
        foreach (var (key, value) in row.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            string text = $"{key}={Convert.ToString(value, CultureInfo.InvariantCulture)}\u0000";
            foreach (byte b in System.Text.Encoding.UTF8.GetBytes(text))
            {
                hash ^= b;
                hash *= FnvPrime;
            }
        }

        return hash;
    }

    private async Task EnsureContextAsync(CancellationToken ct)
    {
        _db ??= await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
    }

    private async Task EnsureOpenAsync(CancellationToken ct)
    {
        if (_tx is not null)
        {
            return;
        }

        await EnsureContextAsync(ct).ConfigureAwait(false);
        await _db!.Database.OpenConnectionAsync(ct).ConfigureAwait(false);
        _tx = await _db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyDictionary<string, ImportColumnKind>> GetColumnKindsAsync(
        string sourceTable, IReadOnlyList<string> columns, CancellationToken ct = default)
    {
        if (_columnKinds.TryGetValue(sourceTable, out IReadOnlyDictionary<string, ImportColumnKind>? cached))
        {
            return cached;
        }

        await EnsureContextAsync(ct).ConfigureAwait(false);
        string targetTable = ImportTables.TargetTableFor(sourceTable);
        IEntityType? entity = FindEntityType(targetTable);
        var kinds = new Dictionary<string, ImportColumnKind>(StringComparer.Ordinal);
        foreach (string sourceColumn in columns)
        {
            string targetColumn = ImportTables.TargetColumnFor(sourceTable, sourceColumn);
            IProperty? property = entity?.GetProperties().FirstOrDefault(
                p => string.Equals(p.GetColumnName(), targetColumn, StringComparison.Ordinal));
            Type? clrType = property is null
                ? null
                : Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
            ImportColumnKind kind = clrType == typeof(DateTime)
                ? ImportColumnKind.Timestamp
                : clrType == typeof(DateOnly)
                    ? ImportColumnKind.Date
                    : ImportTables.IsTimestampColumn(sourceTable, sourceColumn)
                        ? ImportColumnKind.Timestamp
                        : ImportColumnKind.None;
            kinds[sourceColumn] = kind;
        }

        _columnKinds[sourceTable] = kinds;
        return kinds;
    }

    private async Task<TargetMetadata> ReadTargetMetadataAsync(string table, CancellationToken ct)
    {
        var columns = new HashSet<string>(StringComparer.Ordinal);
        var notNullColumns = new HashSet<string>(StringComparer.Ordinal);
        var notNullDefaults = new Dictionary<string, string>(StringComparer.Ordinal);
        var pk = new List<(string Name, int Order)>();

        await using (DbCommand cmd = _db!.Database.GetDbConnection().CreateCommand())
        {
            cmd.Transaction = _tx!.GetDbTransaction();
            cmd.CommandText = $"PRAGMA table_info({Quote(table)});";
            await using DbDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                string name = reader.GetString(1);
                columns.Add(name);
                bool notNull = reader.GetInt32(3) != 0;
                bool hasDefault = !reader.IsDBNull(4);
                int pkOrder = reader.GetInt32(5);
                bool isPk = pkOrder != 0;
                if (isPk)
                {
                    pk.Add((name, pkOrder));
                }

                if (notNull)
                {
                    notNullColumns.Add(name);
                    if (!hasDefault && !isPk)
                    {
                        string type = reader.IsDBNull(2) ? string.Empty : reader.GetString(2).ToUpperInvariant();
                        notNullDefaults[name] = type.Contains("INT", StringComparison.Ordinal)
                            || type.Contains("REAL", StringComparison.Ordinal)
                            || type.Contains("NUM", StringComparison.Ordinal) ? "0" : string.Empty;
                    }
                }
            }
        }

        var foreignKeys = new HashSet<string>(StringComparer.Ordinal);
        if (columns.Count > 0)
        {
            await using DbCommand cmd = _db!.Database.GetDbConnection().CreateCommand();
            cmd.Transaction = _tx!.GetDbTransaction();
            cmd.CommandText = $"PRAGMA foreign_key_list({Quote(table)});";
            await using DbDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                // PRAGMA foreign_key_list columns: id, seq, table, from, to, on_update, on_delete, match.
                foreignKeys.Add(reader.GetString(3));
            }
        }

        // Never fill a fake ''/0 into a foreign-key column; missing values reject the row.
        foreach (string fk in foreignKeys)
        {
            notNullDefaults.Remove(fk);
        }

        // H22: the legacy student_files.school_year is nullable, but the target
        // natural key (student_id, doc_key, school_year) treats '' as a real year.
        // A NULL cannot be repaired meaningfully, so the row is reported instead.
        if (string.Equals(table, "student_files", StringComparison.Ordinal))
        {
            notNullDefaults.Remove("school_year");
        }

        IEntityType? entity = FindEntityType(table);
        List<NaturalKey> naturalKeys = ReadNaturalKeys(entity, pk);
        Dictionary<string, EnumDomain> enumDomains = ReadEnumDomains(entity);
        return new TargetMetadata(
            columns,
            notNullColumns,
            notNullDefaults,
            foreignKeys,
            naturalKeys,
            enumDomains,
            pk.OrderBy(p => p.Order).Select(p => p.Name).ToList());
    }

    private IEntityType? FindEntityType(string table) =>
        _db!.Model.GetEntityTypes().FirstOrDefault(
            e => string.Equals(e.GetTableName(), table, StringComparison.Ordinal));

    private static List<NaturalKey> ReadNaturalKeys(IEntityType? entity, List<(string Name, int Order)> pk)
    {
        var result = new List<NaturalKey>();
        if (entity is null)
        {
            return result;
        }

        var pkColumns = new HashSet<string>(pk.Select(p => p.Name), StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (IKey key in entity.GetKeys())
        {
            if (key.IsPrimaryKey())
            {
                continue;
            }

            AddNaturalKey(result, seen, key.Properties.Select(p => p.GetColumnName() ?? p.Name), filter: null, pkColumns);
        }

        foreach (IIndex index in entity.GetIndexes())
        {
            if (!index.IsUnique)
            {
                continue;
            }

            AddNaturalKey(
                result, seen, index.Properties.Select(p => p.GetColumnName() ?? p.Name), index.GetFilter(), pkColumns);
        }

        return result;
    }

    private static void AddNaturalKey(
        List<NaturalKey> result,
        HashSet<string> seen,
        IEnumerable<string> columns,
        string? filter,
        HashSet<string> pkColumns)
    {
        List<string> list = columns.ToList();
        if (list.Count == 0 || list.All(pkColumns.Contains))
        {
            return; // The primary key already guarantees this uniqueness.
        }

        string fingerprint = string.Join("\0", list) + "|" + (filter ?? string.Empty);
        if (seen.Add(fingerprint))
        {
            result.Add(new NaturalKey(list, filter));
        }
    }

    private static Dictionary<string, EnumDomain> ReadEnumDomains(IEntityType? entity)
    {
        var result = new Dictionary<string, EnumDomain>(StringComparer.Ordinal);
        if (entity is null)
        {
            return result;
        }

        foreach (IProperty property in entity.GetProperties())
        {
            Type clrType = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
            if (!clrType.IsEnum)
            {
                continue;
            }

            string? column = property.GetColumnName();
            var converter = property.GetValueConverter();
            if (column is null || converter is null)
            {
                continue;
            }

            var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (object enumValue in Enum.GetValues(clrType))
            {
                object? provider = converter.ConvertToProvider(enumValue);
                if (provider is not null)
                {
                    allowed.Add((Convert.ToString(provider, CultureInfo.InvariantCulture) ?? string.Empty).Trim());
                }
            }

            if (allowed.Count > 0)
            {
                result[column] = new EnumDomain(allowed);
            }
        }

        return result;
    }

    private sealed record NaturalKey(IReadOnlyList<string> Columns, string? Filter);

    private sealed record EnumDomain(IReadOnlySet<string> Allowed);

    private sealed record TargetMetadata(
        HashSet<string> Columns,
        HashSet<string> NotNullColumns,
        Dictionary<string, string> NotNullDefaults,
        HashSet<string> ForeignKeyColumns,
        List<NaturalKey> NaturalKeys,
        Dictionary<string, EnumDomain> EnumDomains,
        List<string> PkColumns);
}
