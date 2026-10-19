using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Pencil2.Infrastructure.Encryption;

namespace Pencil2.Infrastructure.Importer;

/// <summary>
/// F10 importer: opens the source Electron DB strictly read-only, validates it,
/// copies tables in dependency order with timestamp normalization, and emits a
/// rejects report. Never mutates the source; never writes a plaintext copy.
/// </summary>
public sealed class ElectronDbImporter : IElectronDbImporter
{
    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };

    private readonly TimeProvider _clock;

    public ElectronDbImporter(TimeProvider clock) : this(clock, null) { }

    public ElectronDbImporter(TimeProvider clock, LookupResolve.ILookupResolveStage? resolveStage)
    {
        _clock = clock;
        ResolveStage = resolveStage;
    }

    // RESOLVE-2B-START (step 2b owns this block: C5 resolve-stage hook)
    /// <summary>
    /// Optional step-2b lookup resolve stage (aliases, resolve, report, worklist).
    /// Null (default) preserves legacy behavior exactly.
    /// </summary>
    public LookupResolve.ILookupResolveStage? ResolveStage { get; set; }
    // RESOLVE-2B-END

    public async Task<ImportReport> ImportAsync(
        ImportOptions options, IImportTarget target, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(target);

        // Production startup ordering: pin the SQLCipher provider before any
        // SQLite handle opens (App startup does the same first).
        SqliteConnectionFactory.EnsureInitialized();
        var started = _clock.GetUtcNow();
        string importTime = started.UtcDateTime.ToString(TimestampNormalizer.Format, CultureInfo.InvariantCulture);

        if (!File.Exists(options.SourceDbPath))
        {
            throw new InvalidOperationException($"Source DB not found: {options.SourceDbPath}");
        }

        string connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = options.SourceDbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Shared,
        }.ToString();

        var tableResults = new List<TableImportResult>();
        var rejects = new List<ImportReject>();

        using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);

        string? integrity;
        try
        {
            integrity = await ScalarAsync(connection, "PRAGMA integrity_check;", ct).ConfigureAwait(false);
        }
        catch (SqliteException ex)
        {
            // Encrypted or non-database file: the Electron source is always plaintext.
            throw new InvalidOperationException(
                $"Source DB is not a readable plaintext Electron database: {options.SourceDbPath}", ex);
        }

        if (!string.Equals(integrity, "ok", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Source DB failed integrity_check: {integrity}");
        }

        int sourceVersion = await GetSchemaVersionAsync(connection, ct).ConfigureAwait(false);
        if (sourceVersion < options.ExpectedSchemaVersion)
        {
            throw new InvalidOperationException(
                $"Source schema version {sourceVersion} is older than expected {options.ExpectedSchemaVersion}.");
        }

        var sourceTables = await GetSourceTablesAsync(connection, ct).ConfigureAwait(false);
        foreach (string? unknown in sourceTables.Where(t => !ImportTables.OrderedTables.Contains(t, StringComparer.Ordinal)))
        {
            if (!ImportTables.IsDropped(unknown))
            {
                rejects.Add(new ImportReject(unknown, "Unknown table skipped (not in import order, not in DROP set)", null, null));
            }
        }

        // RESOLVE-2B-START (step 2b owns this block: C5 resolve-stage hook).
        // The stage runs after lookups/sections/aliases load, before child rows.
        // Table order is untouched; the hook fires at the first non-lookup table.
        // (Per-table alias migration + section backfill run in OnTableCopiedAsync,
        // so they are order-independent; lookups-only sources skip only the
        // order-free globals, which real full-DB sources always reach.)
        bool resolveHookRan = false;
        // RESOLVE-2B-END
        foreach (string table in ImportTables.OrderedTables)
        {
            // RESOLVE-2B-START (step 2b owns this block)
            if (!resolveHookRan && !LookupResolve.LookupResolveTables.IsLookupPhase(table))
            {
                resolveHookRan = true;
                if (ResolveStage is not null)
                {
                    await ResolveStage.OnLookupsLoadedAsync(connection, target, options.DryRun, ct).ConfigureAwait(false);
                }
            }
            // RESOLVE-2B-END
            ct.ThrowIfCancellationRequested();
            if (!sourceTables.Contains(table))
            {
                continue; // Source without this table: nothing to copy.
            }

            tableResults.Add(await ImportTableAsync(
                connection, table, options, target, rejects, importTime, ct, ResolveStage).ConfigureAwait(false));
        }

        if (!options.DryRun)
        {
            await target.CommitAsync(ct).ConfigureAwait(false);
        }

        // RESOLVE-2B-START (step 2b owns this block: flush unresolved rows +
        // mapping report; runs in dry-run too).
        if (ResolveStage is not null)
        {
            await ResolveStage.CompleteAsync(options.ReportDirectory, ct).ConfigureAwait(false);
        }
        // RESOLVE-2B-END
        var report = new ImportReport(
            started, _clock.GetUtcNow(), options.SourceDbPath, sourceVersion, options.DryRun,
            tableResults, rejects);

        if (!string.IsNullOrEmpty(options.ReportDirectory))
        {
            await WriteReportsAsync(options.ReportDirectory!, report, ct).ConfigureAwait(false);
        }

        return report;
    }

    private static async Task<TableImportResult> ImportTableAsync(
        SqliteConnection connection, string table, ImportOptions options,
        IImportTarget target, List<ImportReject> rejects, string importTime, CancellationToken ct,
        LookupResolve.ILookupResolveStage? resolveStage = null)
    {
        var columns = await GetColumnsAsync(connection, table, ct).ConfigureAwait(false);
        string? legacyKey = columns.Contains("id") ? "id" : (columns.Count > 0 ? columns[0] : null);
        ulong checksum = 1469598103934665603UL; // FNV-1a 64 offset basis
        long sourceRows = 0, imported = 0, rejected = 0;

        if (!options.DryRun)
        {
            await target.BeginTableAsync(table, columns, ct).ConfigureAwait(false);
        }

        var batch = new List<IReadOnlyDictionary<string, object?>>(options.BatchSize);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {string.Join(", ", columns.Select(c => $"\"{c}\""))} FROM \"{table}\" ORDER BY ROWID;";
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            sourceRows++;
            var row = new Dictionary<string, object?>(StringComparer.Ordinal);
            bool bad = false;
            for (int i = 0; i < columns.Count; i++)
            {
                object? value = reader.IsDBNull(i) ? null : reader.GetValue(i);
                if (value is not null && ImportTables.IsTimestampColumn(table, columns[i]))
                {
                    string? normalized = TimestampNormalizer.Normalize(value, out string? reason);
                    if (reason is not null)
                    {
                        rejected++;
                        rejects.Add(new ImportReject(table, reason, legacyKey is null ? null : Convert.ToString(row.GetValueOrDefault(legacyKey), System.Globalization.CultureInfo.InvariantCulture), columns[i]));
                        bad = true;
                        break;
                    }
                    value = normalized;
                }
                row[columns[i]] = value;
            }
            if (bad)
            {
                continue;
            }

            checksum = FoldRow(checksum, row);
            // RESOLVE-2B-START (step 2b owns this block: per-row lookup resolution;
            // the checksum above still covers the pristine source row).
            if (resolveStage is not null && LookupResolve.LookupResolveTables.IsBoundTable(table) && !LookupResolve.LookupResolveTables.IsLookupPhase(table))
            {
                LookupResolve.LookupRowOutcome outcome = resolveStage.ResolveRow(table, row);
                if (!outcome.Keep)
                {
                    rejected++;
                    rejects.Add(outcome.Reject!);
                    continue;
                }
            }
            // RESOLVE-2B-END
            imported++;
            if (!options.DryRun)
            {
                batch.Add(row);
                if (batch.Count >= options.BatchSize)
                {
                    await target.WriteBatchAsync(table, batch, ct).ConfigureAwait(false);
                    batch.Clear();
                }
            }
        }

        if (!options.DryRun)
        {
            if (batch.Count > 0)
            {
                await target.WriteBatchAsync(table, batch, ct).ConfigureAwait(false);
            }

            await target.CompleteTableAsync(table, ct).ConfigureAwait(false);
        }

        // RESOLVE-2B-START (step 2b owns this block: order-independent post-copy
        // hook — per-table alias migration + section backfill).
        if (resolveStage is not null)
        {
            await resolveStage.OnTableCopiedAsync(connection, table, target, options.DryRun, ct).ConfigureAwait(false);
        }
        // RESOLVE-2B-END
        return new TableImportResult(table, sourceRows, options.DryRun ? 0 : imported, rejected, checksum);
    }

    private static ulong FoldRow(ulong hash, IReadOnlyDictionary<string, object?> row)
    {
        foreach (var (key, value) in row.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            string text = $"{key}={Convert.ToString(value, CultureInfo.InvariantCulture)}\u0000";
            foreach (byte b in Encoding.UTF8.GetBytes(text))
            {
                hash ^= b;
                hash *= 1099511628211UL;
            }
        }
        return hash;
    }

    private static async Task<string?> ScalarAsync(SqliteConnection connection, string sql, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        object? result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return Convert.ToString(result, CultureInfo.InvariantCulture);
    }

    private static async Task<int> GetSchemaVersionAsync(SqliteConnection connection, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COALESCE(MAX(version), 0) FROM schema_migrations;";
        try
        {
            object? result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            return Convert.ToInt32(result, CultureInfo.InvariantCulture);
        }
        catch (SqliteException)
        {
            return 0;
        }
    }

    private static async Task<HashSet<string>> GetSourceTablesAsync(SqliteConnection connection, CancellationToken ct)
    {
        var tables = new HashSet<string>(StringComparer.Ordinal);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%';";
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            tables.Add(reader.GetString(0));
        }

        return tables;
    }

    private static async Task<IReadOnlyList<string>> GetColumnsAsync(
        SqliteConnection connection, string table, CancellationToken ct)
    {
        var columns = new List<string>();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info(\"{table}\");";
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            columns.Add(reader.GetString(1));
        }

        return columns;
    }

    private static async Task WriteReportsAsync(string directory, ImportReport report, CancellationToken ct)
    {
        Directory.CreateDirectory(directory);
        string json = JsonSerializer.Serialize(report, IndentedJson);
        await File.WriteAllTextAsync(Path.Combine(directory, "import-report.json"), json, ct).ConfigureAwait(false);

        var md = new StringBuilder();
        md.AppendLine("# Electron import report");
        md.AppendLine();
        md.AppendLine(CultureInfo.InvariantCulture,
            $"- Source: `{report.SourceDbPath}` (schema v{report.SourceSchemaVersion})");
        md.AppendLine(CultureInfo.InvariantCulture,
            $"- Finished: {report.FinishedAtUtc:O} (dry run: {report.DryRun})");
        md.AppendLine(CultureInfo.InvariantCulture,
            $"- Rows: {report.TotalImportedRows}/{report.TotalSourceRows} imported, {report.TotalRejectedRows} rejected");
        md.AppendLine();
        md.AppendLine("| Table | Source | Imported | Rejected | Checksum |");
        md.AppendLine("|---|---|---|---|---|");
        foreach (var t in report.Tables)
        {
            md.AppendLine(CultureInfo.InvariantCulture,
                $"| {t.Table} | {t.SourceRows} | {t.ImportedRows} | {t.RejectedRows} | {t.Checksum:X16} |");
        }

        if (report.Rejects.Count > 0)
        {
            md.AppendLine();
            md.AppendLine("## Rejects");
            foreach (var r in report.Rejects.Take(500))
            {
                md.AppendLine(CultureInfo.InvariantCulture,
                    $"- `{r.Table}` key={r.LegacyKey ?? "?"}: {r.Reason}{(r.Detail is null ? "" : $" ({r.Detail})")}");
            }

            if (report.Rejects.Count > 500)
            {
                md.AppendLine(CultureInfo.InvariantCulture, $"- …and {report.Rejects.Count - 500} more (see JSON).");
            }
        }
        await File.WriteAllTextAsync(Path.Combine(directory, "import-report.md"), md.ToString(), ct).ConfigureAwait(false);
    }
}
