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
using System.Text.RegularExpressions;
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

    private static readonly HashSet<string> TeacherAssignmentNullSafeColumns =
        new(StringComparer.Ordinal) { "level_code", "section", "subject_code" };

    private static readonly string[] TeacherAssignmentNaturalKeyColumns =
        ["teacher_id", "school_year", "cycle_code", "level_code", "section", "subject_code"];

    private static readonly Regex FilterAndSplitter = new(
        @"\s+AND\s+", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex FilterOrDetector = new(
        @"\bOR\b", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex FilterIsNotNull = new(
        @"^(?<col>""[^""]+""|\[[^\]]+\]|[A-Za-z_][A-Za-z0-9_]*)\s+IS\s+NOT\s+NULL$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex FilterIsNull = new(
        @"^(?<col>""[^""]+""|\[[^\]]+\]|[A-Za-z_][A-Za-z0-9_]*)\s+IS\s+NULL$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex FilterNotEmptyString = new(
        @"^(?<col>""[^""]+""|\[[^\]]+\]|[A-Za-z_][A-Za-z0-9_]*)\s*(?:<>|!=)\s*''$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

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
    private readonly Dictionary<string, long> _orphanedFkCoercions = new(StringComparer.Ordinal);
    private bool _skipCurrent;
    private readonly Dictionary<string, long> _skippedTables = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _droppedColumns = new(StringComparer.Ordinal);
    private long _importedRows;
    private long _rejectedRows;
    private List<string> _writeColumns = [];
    private DbCommand? _upsertCommand;
    private readonly List<PreparedProbe> _probeCommands = [];
    private int _commandBuildCount;
    private int _prepareCallCount;
    private Dictionary<string, string> _sourceByTarget = new(StringComparer.Ordinal);
    private List<string> _pkColumns = [];
    private string _targetTable = string.Empty;
    private DbCommand? _studentCycleLookupCommand;
    private readonly Dictionary<(string Code, string Year), string?> _studentCycleCache = new();
    private readonly Dictionary<IReadOnlyDictionary<string, object?>, string> _resolvedRowCycles = new(ReferenceEqualityComparer.Instance);
    private HashSet<(long Id, string SchoolYear)>? _existingStudents;
    private HashSet<(long Id, string SchoolYear)>? _existingTeachers;
    private HashSet<string>? _existingSubjectCodes;
    private HashSet<string>? _existingCycleCodes;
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

    /// <summary>
    /// Per table: non-empty optional FK references (missing parents or unrecognized
    /// optional cycle codes) coerced to NULL prior to insert.
    /// </summary>
    public IReadOnlyDictionary<string, long> OrphanedFkCoercions => _orphanedFkCoercions;

    /// <summary>Per table: source columns that have no target column (data not carried over).</summary>
    public IReadOnlyDictionary<string, List<string>> DroppedColumns => _droppedColumns;

    /// <summary>Task 20 benchmark counter: commands built (upserts, natural-key probes, unresolved flush).</summary>
    internal int CommandBuildCount => _commandBuildCount;

    /// <summary>Task 20 benchmark counter: commands sent through Prepare().</summary>
    internal int PrepareCallCount => _prepareCallCount;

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
        ClearPreparedCommands();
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

        if (_targetColumns.Contains("created_at") && !_writeColumns.Contains("created_at"))
        {
            _writeColumns.Add("created_at");
        }

        if (_targetColumns.Contains("updated_at") && !_writeColumns.Contains("updated_at"))
        {
            _writeColumns.Add("updated_at");
        }

        if (string.Equals(_targetTable, "students", StringComparison.Ordinal))
        {
            if (_targetColumns.Contains("normalized_full_name") && !_writeColumns.Contains("normalized_full_name"))
            {
                _writeColumns.Add("normalized_full_name");
            }

            if (_targetColumns.Contains("normalizer_version") && !_writeColumns.Contains("normalizer_version"))
            {
                _writeColumns.Add("normalizer_version");
            }
        }

        List<string> dropped = columns.Where(c => !_targetColumns.Contains(ImportTables.TargetColumnFor(table, c))).ToList();
        if (dropped.Count > 0)
        {
            _droppedColumns[table] = dropped;
        }

        await LoadParentKeyCachesAsync(ct).ConfigureAwait(false);
        await PrepareTableCommandsAsync(ct).ConfigureAwait(false);
    }

    public async Task<ImportBatchResult> WriteBatchAsync(
        string table, IReadOnlyList<IReadOnlyDictionary<string, object?>> rows, CancellationToken ct = default)
    {
        if (_skipCurrent)
        {
            _skippedTables[table] += rows.Count;
            return new ImportBatchResult(0, []);
        }

        if (table is "student_profile_data" or "student_profile_data_v2" or "student_risk_snapshot")
        {
            return await WriteProfileBatchAsync(table, rows, ct).ConfigureAwait(false);
        }

        DbCommand upsert = _upsertCommand
            ?? throw new InvalidOperationException($"No writable columns for target table '{_targetTable}'.");
        List<string> cols = _writeColumns;
        var rejects = new List<ImportReject>();
        var recoveredKeys = new List<string>();
        long written = 0;
        foreach (IReadOnlyDictionary<string, object?> row in rows)
        {
            if (string.Equals(_targetTable, "absences", StringComparison.Ordinal))
            {
                string cycleCol = _sourceByTarget.GetValueOrDefault("cycle_code", "cycle_code");
                object? cycleVal = row.TryGetValue(cycleCol, out object? cv) ? cv : null;
                string? cycleStr = Convert.ToString(cycleVal, CultureInfo.InvariantCulture)?.Trim();
                if (string.IsNullOrEmpty(cycleStr))
                {
                    string studentCodeCol = _sourceByTarget.GetValueOrDefault("student_code", "student_code");
                    string yearCol = _sourceByTarget.GetValueOrDefault("school_year", "school_year");
                    string code = Convert.ToString(row.GetValueOrDefault(studentCodeCol), CultureInfo.InvariantCulture)?.Trim() ?? string.Empty;
                    string year = Convert.ToString(row.GetValueOrDefault(yearCol), CultureInfo.InvariantCulture)?.Trim() ?? string.Empty;

                    string? resolved = await LookupStudentCycleAsync(code, year, ct).ConfigureAwait(false);
                    if (resolved is null)
                    {
                        rejects.Add(new ImportReject(
                            table,
                            "CYCLE_UNRESOLVED: student enrollment missing for absence row",
                            LegacyKey(row),
                            "column=cycle_code"));
                        continue;
                    }

                    _resolvedRowCycles[row] = resolved;
                }
            }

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

            ImportReject? naturalKeyConflict = await FindNaturalKeyConflictAsync(table, row, ct)
                .ConfigureAwait(false);
            if (naturalKeyConflict is not null)
            {
                rejects.Add(naturalKeyConflict);
                continue;
            }

            for (int i = 0; i < cols.Count; i++)
            {
                upsert.Parameters[i].Value = ValueFor(table, cols[i], row) ?? DBNull.Value;
            }

            try
            {
                await upsert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                written++;
                if (RecoverQuarantined(table, row))
                {
                    recoveredKeys.Add(RowKey(row));
                }
            }
            catch (SqliteException ex)
            {
                // H23: one bad row is a report entry, not an aborted school-wide import.
                string reason = DbFailureClassifier.Classify(ex) switch
                {
                    DbFailure.Duplicate => "رفضت قاعدة البيانات المستهدفة السجل لتكرار قيمة فريدة.",
                    DbFailure.RelatedRecord => "رفضت قاعدة البيانات المستهدفة السجل لعدم توفر سجل مرتبط.",
                    DbFailure.InvalidData => "رفضت قاعدة البيانات المستهدفة السجل لمخالفة قيود البيانات.",
                    _ => "رفضت قاعدة البيانات المستهدفة السجل.",
                };
                rejects.Add(new ImportReject(
                    table,
                    reason,
                    LegacyKey(row),
                    $"sqlite={ex.SqliteErrorCode}"));
            }
        }

        _resolvedRowCycles.Clear();
        _importedRows += written;
        _rejectedRows += rejects.Count;
        return new ImportBatchResult(written, rejects) { RecoveredRowKeys = recoveredKeys };
    }

    private async Task<ImportBatchResult> WriteProfileBatchAsync(
        string table, IReadOnlyList<IReadOnlyDictionary<string, object?>> rows, CancellationToken ct)
    {
        bool snapshot = table == "student_risk_snapshot";
        await using DbCommand command = _db!.Database.GetDbConnection().CreateCommand();
        command.Transaction = _tx!.GetDbTransaction();
        command.CommandText = snapshot
            ? """
              INSERT INTO student_risk_snapshot (student_id, student_code, school_year, risk_score, risk_level, updated_by, created_at, updated_at)
              SELECT id, code, school_year, $score, $level, $user, $time, $time FROM students
              WHERE code = $code AND school_year = $year AND deleted_at IS NULL
              ON CONFLICT (student_code, school_year) WHERE deleted_at IS NULL DO UPDATE SET
                risk_score = excluded.risk_score, risk_level = excluded.risk_level,
                updated_by = excluded.updated_by, updated_at = excluded.updated_at
              WHERE student_risk_snapshot.student_id = excluded.student_id;
              """
            : """
              INSERT INTO student_profile_data (student_id, student_code, school_year, cycle_code, tab_key, data_json, updated_by, created_at, updated_at)
              SELECT id, code, school_year, cycle_code, $tab, $data, $user, $time, $time FROM students
              WHERE code = $code AND school_year = $year AND deleted_at IS NULL
                AND ($cycle IS NULL OR cycle_code = $cycle)
              ON CONFLICT (student_code, tab_key, school_year) WHERE deleted_at IS NULL DO UPDATE SET
                data_json = excluded.data_json, updated_by = excluded.updated_by, updated_at = excluded.updated_at
              WHERE student_profile_data.student_id = excluded.student_id AND student_profile_data.cycle_code = excluded.cycle_code;
              """;
        string[] names = snapshot ? ["$code", "$year", "$score", "$level", "$user", "$time"]
            : ["$code", "$year", "$cycle", "$tab", "$data", "$user", "$time"];
        foreach (string name in names)
        {
            DbParameter parameter = command.CreateParameter();
            parameter.ParameterName = name;
            command.Parameters.Add(parameter);
        }
        var rejects = new List<ImportReject>();
        long written = 0;
        foreach (var row in rows)
        {
            void Set(string name, object? value) => command.Parameters[name].Value = value ?? DBNull.Value;
            Set("$code", row.GetValueOrDefault("student_code"));
            Set("$year", row.GetValueOrDefault("school_year"));
            Set("$user", row.GetValueOrDefault("updated_by"));
            Set("$time", row.GetValueOrDefault("updated_at") ?? _importTime);
            if (snapshot)
            {
                Set("$score", row.GetValueOrDefault("risk_score"));
                Set("$level", row.GetValueOrDefault("risk_level"));
            }
            else
            {
                string? cycle = Convert.ToString(row.GetValueOrDefault("cycle_code"), CultureInfo.InvariantCulture);
                Set("$cycle", string.IsNullOrWhiteSpace(cycle) ? null : ImportTables.MapLegacyCycleCode(cycle));
                Set("$tab", row.GetValueOrDefault("tab_key"));
                Set("$data", row.GetValueOrDefault("data_json") ?? "{}");
            }
            try
            {
                if (await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 0)
                {
                    rejects.Add(new ImportReject(table, "student enrollment missing or cycle mismatch", LegacyKey(row), null));
                }
                else
                {
                    written++;
                }
            }
            catch (SqliteException)
            {
                rejects.Add(new ImportReject(table, "target rejected profile row", LegacyKey(row), null));
            }
        }
        _importedRows += written;
        _rejectedRows += rejects.Count;
        return new ImportBatchResult(written, rejects);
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

    /// <summary>
    /// Task 20: one prepared upsert plus one prepared natural-key probe per table.
    /// Per-row work only assigns parameter values; it never compiles SQL.
    /// </summary>
    private async Task PrepareTableCommandsAsync(CancellationToken ct)
    {
        if (_writeColumns.Count == 0)
        {
            return;
        }

        try
        {
            _upsertCommand = await CreatePreparedCommandAsync(
                BuildUpsertSql(_targetTable, _writeColumns, _pkColumns), _writeColumns.Count, "$p", ct)
                .ConfigureAwait(false);

            if (_naturalKeys.Count == 0 || _pkColumns.Count == 0)
            {
                return;
            }

            foreach (NaturalKey key in _naturalKeys)
            {
                if (!key.Columns.All(c => _writeColumns.Contains(c) || (key.IsNullSafe(c) && _targetColumns.Contains(c))))
                {
                    continue;
                }

                string where = string.Join(" AND ", key.Columns.Select(
                    (c, i) => $"{Quote(c)} {(key.IsNullSafe(c) ? "IS" : "=")} $k{i.ToString(CultureInfo.InvariantCulture)}"));
                string sql = $"SELECT {string.Join(", ", _pkColumns.Select(Quote))} FROM {Quote(_targetTable)} " +
                             $"WHERE {where}{(key.Filter is null ? string.Empty : $" AND ({key.Filter})")} LIMIT 1;";
                DbCommand probe = await CreatePreparedCommandAsync(sql, key.Columns.Count, "$k", ct)
                    .ConfigureAwait(false);
                _probeCommands.Add(new PreparedProbe(key, probe));
            }
        }
        catch
        {
            ClearPreparedCommands();
            throw;
        }
    }

    private async Task<DbCommand> CreatePreparedCommandAsync(
        string sql, int parameterCount, string prefix, CancellationToken ct)
    {
        DbCommand command = _db!.Database.GetDbConnection().CreateCommand();
        try
        {
            command.Transaction = _tx!.GetDbTransaction();
            command.CommandText = sql;
            for (int i = 0; i < parameterCount; i++)
            {
                DbParameter parameter = command.CreateParameter();
                parameter.ParameterName = prefix + i.ToString(CultureInfo.InvariantCulture);
                command.Parameters.Add(parameter);
            }

            await command.PrepareAsync(ct).ConfigureAwait(false);
            _commandBuildCount++;
            _prepareCallCount++;
            return command;
        }
        catch
        {
            await command.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private void ClearPreparedCommands()
    {
        _upsertCommand?.Dispose();
        _upsertCommand = null;
        _studentCycleLookupCommand?.Dispose();
        _studentCycleLookupCommand = null;
        foreach (PreparedProbe probe in _probeCommands)
        {
            probe.Command.Dispose();
        }

        _probeCommands.Clear();
        _existingStudents = null;
        _existingTeachers = null;
        _existingSubjectCodes = null;
        _existingCycleCodes = null;
    }

    /// <summary>
    /// Task 20: unresolved-reference rows use the import connection/transaction,
    /// so they commit or roll back with the imported rows. The upsert preserves
    /// reviewed statuses exactly like <see cref="EfUnresolvedReferenceStore"/>:
    /// inserts land pending, re-runs refresh evidence only while pending.
    /// </summary>
    public async Task WriteUnresolvedAsync(
        IReadOnlyList<UnresolvedReferenceRow> rows, CancellationToken ct = default)
    {
        if (rows.Count == 0)
        {
            return;
        }

        await EnsureOpenAsync(ct).ConfigureAwait(false);
        await using DbCommand command = _db!.Database.GetDbConnection().CreateCommand();
        command.Transaction = _tx!.GetDbTransaction();
        command.CommandText =
            """
            INSERT INTO unresolved_reference
              (entity_type, entity_row_id, column_name, raw_text, suggested_canonical, score,
               status, reviewed_by, reviewed_at, created_at, updated_at)
            VALUES ($u0, $u1, $u2, $u3, $u4, $u5, 'pending', NULL, NULL, $u6, $u6)
            ON CONFLICT (entity_type, entity_row_id, column_name)
            WHERE deleted_at IS NULL DO UPDATE SET
              raw_text = excluded.raw_text,
              suggested_canonical = excluded.suggested_canonical,
              score = excluded.score,
              updated_at = excluded.updated_at
            WHERE unresolved_reference.status = 'pending';
            """;
        SqliteType[] types =
        [
            SqliteType.Text,
            SqliteType.Integer,
            SqliteType.Text,
            SqliteType.Text,
            SqliteType.Text,
            SqliteType.Real,
            SqliteType.Text,
        ];
        var parameters = new SqliteParameter[types.Length];
        for (int i = 0; i < parameters.Length; i++)
        {
            var parameter = new SqliteParameter
            {
                ParameterName = "$u" + i.ToString(CultureInfo.InvariantCulture),
                SqliteType = types[i],
            };
            command.Parameters.Add(parameter);
            parameters[i] = parameter;
        }

        await command.PrepareAsync(ct).ConfigureAwait(false);
        _commandBuildCount++;
        _prepareCallCount++;
        foreach (UnresolvedReferenceRow row in rows)
        {
            parameters[0].Value = row.EntityType;
            parameters[1].Value = row.EntityRowId;
            parameters[2].Value = row.ColumnName;
            parameters[3].Value = row.RawText;
            parameters[4].Value = row.SuggestedCanonical ?? (object)DBNull.Value;
            parameters[5].Value = row.Score ?? (object)DBNull.Value;
            parameters[6].Value = _importTime;
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    public Task CompleteTableAsync(string table, CancellationToken ct = default)
    {
        ClearPreparedCommands();
        return Task.CompletedTask;
    }

    public async Task CommitAsync(CancellationToken ct = default)
    {
        ClearPreparedCommands();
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
            ["orphanedFkCoercions"] = _orphanedFkCoercions.Values.Sum(),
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
        ClearPreparedCommands();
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

    private async Task<string?> LookupStudentCycleAsync(string code, string year, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(year))
        {
            return null;
        }

        var key = (code, year);
        if (_studentCycleCache.TryGetValue(key, out string? cached))
        {
            return cached;
        }

        if (_studentCycleLookupCommand is null)
        {
            _studentCycleLookupCommand = _db!.Database.GetDbConnection().CreateCommand();
            _studentCycleLookupCommand.Transaction = _tx!.GetDbTransaction();
            _studentCycleLookupCommand.CommandText =
                "SELECT cycle_code FROM students WHERE code = $code AND school_year = $year AND deleted_at IS NULL LIMIT 1";
            DbParameter pCode = _studentCycleLookupCommand.CreateParameter();
            pCode.ParameterName = "$code";
            _studentCycleLookupCommand.Parameters.Add(pCode);
            DbParameter pYear = _studentCycleLookupCommand.CreateParameter();
            pYear.ParameterName = "$year";
            _studentCycleLookupCommand.Parameters.Add(pYear);
        }

        _studentCycleLookupCommand.Parameters["$code"].Value = code;
        _studentCycleLookupCommand.Parameters["$year"].Value = year;
        object? scalar = await _studentCycleLookupCommand.ExecuteScalarAsync(ct).ConfigureAwait(false);
        string? cycle = scalar is not null && scalar is not DBNull
            ? Convert.ToString(scalar, CultureInfo.InvariantCulture)?.Trim()
            : null;

        if (string.IsNullOrEmpty(cycle))
        {
            cycle = null;
        }

        _studentCycleCache[key] = cycle;
        return cycle;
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

        if (string.Equals(_targetTable, "timetable_data", StringComparison.Ordinal)
            && string.Equals(targetColumn, "cycle_code", StringComparison.Ordinal))
        {
            // Also covers NULL/blank legacy values: the target is NOT NULL and an
            // empty cycle would silently hide the timetable from every reader.
            return ImportTables.MapLegacyCycleCode(
                Convert.ToString(value, CultureInfo.InvariantCulture));
        }

        if (string.Equals(_targetTable, "absences", StringComparison.Ordinal)
            && string.Equals(targetColumn, "cycle_code", StringComparison.Ordinal))
        {
            string? rawCycle = value is null ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
            if (!string.IsNullOrWhiteSpace(rawCycle))
            {
                return ImportTables.MapLegacyCycleCode(rawCycle);
            }

            if (_resolvedRowCycles.TryGetValue(row, out string? resolved))
            {
                return string.IsNullOrWhiteSpace(resolved) ? resolved : ImportTables.MapLegacyCycleCode(resolved);
            }
        }

        if ((string.Equals(_targetTable, "correspondence", StringComparison.Ordinal)
                || string.Equals(_targetTable, "compensation_tracking", StringComparison.Ordinal))
            && string.Equals(targetColumn, "cycle_code", StringComparison.Ordinal))
        {
            if (value is null)
            {
                return null;
            }

            string? rawCycle = Convert.ToString(value, CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(rawCycle))
            {
                return null;
            }

            string mapped = ImportTables.MapLegacyCycleCode(rawCycle);
            if (_existingCycleCodes is not null && !_existingCycleCodes.Contains(mapped))
            {
                if (countCoercion)
                {
                    _orphanedFkCoercions[table] = _orphanedFkCoercions.GetValueOrDefault(table) + 1;
                }

                return null;
            }

            return mapped;
        }

        if (value is not null)
        {
            if (IsOrphanedOptionalForeignKey(table, targetColumn, value, row))
            {
                if (countCoercion)
                {
                    _orphanedFkCoercions[table] = _orphanedFkCoercions.GetValueOrDefault(table) + 1;
                }

                return null;
            }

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
            case "level_code" when string.Equals(_targetTable, "subject_weight_rules", StringComparison.Ordinal):
                return "*";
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
        string table, IReadOnlyDictionary<string, object?> row, CancellationToken ct)
    {
        if (_probeCommands.Count == 0 || _pkColumns.Count == 0)
        {
            return null;
        }

        foreach (PreparedProbe probe in _probeCommands)
        {
            NaturalKey key = probe.Key;
            if (!MatchesFilter(table, key.Filter, row))
            {
                continue;
            }

            object?[] values = new object?[key.Columns.Count];
            bool hasNull = false;
            for (int i = 0; i < key.Columns.Count; i++)
            {
                string col = key.Columns[i];
                values[i] = ResolveValue(table, col, row, countCoercion: false);
                if (!key.IsNullSafe(col) && values[i] is null)
                {
                    hasNull = true;
                }
            }

            if (hasNull)
            {
                continue; // SQLite treats NULLs in a standard unique key as distinct.
            }

            for (int i = 0; i < values.Length; i++)
            {
                probe.Command.Parameters[i].Value = values[i] ?? DBNull.Value;
            }

            await using DbDataReader reader = await probe.Command.ExecuteReaderAsync(ct).ConfigureAwait(false);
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

    private async Task LoadParentKeyCachesAsync(CancellationToken ct)
    {
        bool isGrades = string.Equals(_targetTable, "grades", StringComparison.Ordinal);
        bool isStaffAttendance = string.Equals(_targetTable, "staff_attendance", StringComparison.Ordinal);
        bool isCompensation = string.Equals(_targetTable, "compensation_tracking", StringComparison.Ordinal);
        bool isCorrespondence = string.Equals(_targetTable, "correspondence", StringComparison.Ordinal);

        if (isGrades && _writeColumns.Contains("student_id"))
        {
            // Include soft-deleted parents: SQLite FKs still reference soft-deleted rows.
            _existingStudents = await LoadIdYearSetAsync("students", ct).ConfigureAwait(false);
        }

        if ((isGrades || isStaffAttendance || isCompensation) && _writeColumns.Contains("teacher_id"))
        {
            _existingTeachers = await LoadIdYearSetAsync("teachers", ct).ConfigureAwait(false);
        }

        if (isGrades && _writeColumns.Contains("subject_code"))
        {
            _existingSubjectCodes = await LoadStringSetAsync("education_subjects", ct).ConfigureAwait(false);
        }

        if ((isCorrespondence || isCompensation) && _writeColumns.Contains("cycle_code"))
        {
            _existingCycleCodes = await LoadStringSetAsync("cycles", ct).ConfigureAwait(false);
        }
    }

    private async Task<HashSet<(long Id, string SchoolYear)>> LoadIdYearSetAsync(
        string parentTable, CancellationToken ct)
    {
        var set = new HashSet<(long Id, string SchoolYear)>();
        await using DbCommand cmd = _db!.Database.GetDbConnection().CreateCommand();
        cmd.Transaction = _tx!.GetDbTransaction();
        cmd.CommandText = string.Equals(parentTable, "students", StringComparison.Ordinal)
            ? "SELECT id, school_year FROM students WHERE school_year IS NOT NULL;"
            : "SELECT id, school_year FROM teachers WHERE school_year IS NOT NULL;";
        await using DbDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            if (!reader.IsDBNull(0) && !reader.IsDBNull(1))
            {
                set.Add((reader.GetInt64(0), reader.GetString(1)));
            }
        }

        return set;
    }

    private async Task<HashSet<string>> LoadStringSetAsync(string parentTable, CancellationToken ct)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        await using DbCommand cmd = _db!.Database.GetDbConnection().CreateCommand();
        cmd.Transaction = _tx!.GetDbTransaction();
        cmd.CommandText = string.Equals(parentTable, "cycles", StringComparison.Ordinal)
            ? "SELECT code FROM cycles;"
            : "SELECT subject_code FROM education_subjects;";
        await using DbDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            if (!reader.IsDBNull(0))
            {
                set.Add(reader.GetString(0));
            }
        }

        return set;
    }

    private bool IsOrphanedOptionalForeignKey(
        string table, string targetColumn, object value, IReadOnlyDictionary<string, object?> row)
    {
        if (string.Equals(_targetTable, "grades", StringComparison.Ordinal)
            && string.Equals(targetColumn, "student_id", StringComparison.Ordinal)
            && _existingStudents is not null)
        {
            string? schoolYear = Convert.ToString(
                ResolveValue(table, "school_year", row, countCoercion: false),
                CultureInfo.InvariantCulture);
            return !TryParseInt64(value, out long studentId)
                || string.IsNullOrEmpty(schoolYear)
                || !_existingStudents.Contains((studentId, schoolYear));
        }

        if ((string.Equals(_targetTable, "grades", StringComparison.Ordinal)
                || string.Equals(_targetTable, "staff_attendance", StringComparison.Ordinal)
                || string.Equals(_targetTable, "compensation_tracking", StringComparison.Ordinal))
            && string.Equals(targetColumn, "teacher_id", StringComparison.Ordinal)
            && _existingTeachers is not null)
        {
            string? schoolYear = Convert.ToString(
                ResolveValue(table, "school_year", row, countCoercion: false),
                CultureInfo.InvariantCulture);
            return !TryParseInt64(value, out long teacherId)
                || string.IsNullOrEmpty(schoolYear)
                || !_existingTeachers.Contains((teacherId, schoolYear));
        }

        if (string.Equals(_targetTable, "grades", StringComparison.Ordinal)
            && string.Equals(targetColumn, "subject_code", StringComparison.Ordinal)
            && _existingSubjectCodes is not null)
        {
            string? subjectCode = Convert.ToString(value, CultureInfo.InvariantCulture);
            return string.IsNullOrEmpty(subjectCode) || !_existingSubjectCodes.Contains(subjectCode);
        }

        return false;
    }

    private bool MatchesFilter(string table, string? filter, IReadOnlyDictionary<string, object?> row)
    {
        if (string.IsNullOrWhiteSpace(filter) || FilterOrDetector.IsMatch(filter))
        {
            return true;
        }

        foreach (string rawClause in FilterAndSplitter.Split(filter))
        {
            string clause = rawClause.Trim();
            while (clause.StartsWith('(') && clause.EndsWith(')'))
            {
                clause = clause[1..^1].Trim();
            }

            if (clause.Length == 0)
            {
                continue;
            }

            Match notNullMatch = FilterIsNotNull.Match(clause);
            if (notNullMatch.Success)
            {
                string col = UnquoteIdentifier(notNullMatch.Groups["col"].Value);
                if (ResolveValue(table, col, row, countCoercion: false) is null)
                {
                    return false;
                }

                continue;
            }

            Match nullMatch = FilterIsNull.Match(clause);
            if (nullMatch.Success)
            {
                string col = UnquoteIdentifier(nullMatch.Groups["col"].Value);
                if (ResolveValue(table, col, row, countCoercion: false) is not null)
                {
                    return false;
                }

                continue;
            }

            Match notEmptyMatch = FilterNotEmptyString.Match(clause);
            if (notEmptyMatch.Success)
            {
                string col = UnquoteIdentifier(notEmptyMatch.Groups["col"].Value);
                object? val = ResolveValue(table, col, row, countCoercion: false);
                if (val is null || string.Equals(Convert.ToString(val, CultureInfo.InvariantCulture), string.Empty, StringComparison.Ordinal))
                {
                    return false;
                }

                continue;
            }
        }

        return true;
    }

    private static string UnquoteIdentifier(string identifier)
    {
        if ((identifier.StartsWith('"') && identifier.EndsWith('"'))
            || (identifier.StartsWith('[') && identifier.EndsWith(']')))
        {
            return identifier[1..^1].Replace("\"\"", "\"", StringComparison.Ordinal);
        }

        return identifier;
    }

    private static bool TryParseInt64(object value, out long result)
    {
        switch (value)
        {
            case long l:
                result = l;
                return true;
            case int i:
                result = i;
                return true;
            case short s:
                result = s;
                return true;
            case byte b:
                result = b;
                return true;
            case sbyte sb:
                result = sb;
                return true;
            case uint ui:
                result = ui;
                return true;
            case ushort us:
                result = us;
                return true;
            case ulong ul when ul <= long.MaxValue:
                result = (long)ul;
                return true;
            case string str:
                return long.TryParse(str.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
            default:
                result = 0;
                return false;
        }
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

        // Staff-rebuild tables (§4.4): the generic TEXT neutral '' would fail the
        // enum-domain validation (or produce a meaningless status). NULL there
        // means "legacy column default", so coerce to the legacy default and let
        // the NullCoercions count report it like any other fill.
        if (string.Equals(table, "staff_attendance", StringComparison.Ordinal))
        {
            notNullDefaults["type"] = Domain.Staff.AttendanceTypeCodes.Absence;
            notNullDefaults["absence_period"] = Domain.Staff.AbsencePeriodCodes.FullDay;
        }
        else if (string.Equals(table, "inspectors", StringComparison.Ordinal))
        {
            notNullDefaults["status"] = "نشط";
        }

        IEntityType? entity = FindEntityType(table);
        List<NaturalKey> naturalKeys = ReadNaturalKeys(table, entity, pk);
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

    private static List<NaturalKey> ReadNaturalKeys(
        string table, IEntityType? entity, List<(string Name, int Order)> pk)
    {
        var result = new List<NaturalKey>();
        var pkColumns = new HashSet<string>(pk.Select(p => p.Name), StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        // SQLite enforces ix_teacher_teaching_assignments_unique_scope via IFNULL(col, char(0))
        // rather than an EF HasIndex definition; register its NULL-safe probe explicitly.
        if (string.Equals(table, "teacher_teaching_assignments", StringComparison.Ordinal))
        {
            AddNaturalKey(
                result,
                seen,
                TeacherAssignmentNaturalKeyColumns,
                filter: null,
                pkColumns,
                TeacherAssignmentNullSafeColumns);
        }

        if (entity is null)
        {
            return result;
        }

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
        HashSet<string> pkColumns,
        IReadOnlySet<string>? nullSafeColumns = null)
    {
        List<string> list = columns.ToList();
        if (list.Count == 0
            || list.All(pkColumns.Contains)
            || (pkColumns.Count > 0 && pkColumns.IsSubsetOf(list)))
        {
            return; // The primary key already guarantees this uniqueness (e.g. (id, school_year) alternate keys).
        }

        string fingerprint = string.Join("\0", list) + "|" + (filter ?? string.Empty);
        if (seen.Add(fingerprint))
        {
            result.Add(new NaturalKey(list, filter, nullSafeColumns));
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

    private sealed record NaturalKey(
        IReadOnlyList<string> Columns,
        string? Filter,
        IReadOnlySet<string>? NullSafeColumns = null)
    {
        public bool IsNullSafe(string column) =>
            NullSafeColumns is not null && NullSafeColumns.Contains(column);
    }

    private sealed record PreparedProbe(NaturalKey Key, DbCommand Command);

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
