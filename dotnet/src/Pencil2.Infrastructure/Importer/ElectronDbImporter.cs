using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.Absences;
using Pencil2.Infrastructure.Data.Grades;
using Microsoft.EntityFrameworkCore;
using Pencil2.Infrastructure.Encryption;
using Pencil2.Infrastructure.Migrations;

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
    private readonly IServiceProvider? _services;

    public ElectronDbImporter(TimeProvider clock) : this(clock, null) { }

    public ElectronDbImporter(
        TimeProvider clock,
        LookupResolve.ILookupResolveStage? resolveStage = null,
        IServiceProvider? services = null)
    {
        _clock = clock;
        ResolveStage = resolveStage;
        _services = services;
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

        try
        {
            return await ImportCoreAsync(options, target, ct).ConfigureAwait(false);
        }
        catch
        {
            // H20: a failure must release the write transaction (and its RESERVED
            // lock) immediately, not when the caller eventually disposes the target.
            await target.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<ImportReport> ImportAsync(ImportOptions options, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        IServiceProvider services = _services
            ?? throw new InvalidOperationException("This importer has no service provider to create an import target.");
        await using SqliteImportTarget target = ActivatorUtilities.CreateInstance<SqliteImportTarget>(services);
        return await ImportAsync(options, target, ct).ConfigureAwait(false);
    }

    private async Task<ImportReport> ImportCoreAsync(
        ImportOptions options, IImportTarget target, CancellationToken ct)
    {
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

        if (!options.DryRun && ResolveStage is not null)
        {
            // Task 20: the worklist snapshot must share the import transaction,
            // so a failed flush rolls the imported rows back instead of losing it.
            await ResolveStage.FlushUnresolvedAsync(target, ct).ConfigureAwait(false);
        }

        List<string> postCommitWarnings = [];
        if (!options.DryRun)
        {
            await target.CommitAsync(ct).ConfigureAwait(false);
            // The import brings in suffix-style grade rows; fill their new key in a
            // separate context after the import transaction. Best-effort (design §6.2).
            string? gradeWarning = await BackfillGradeAssessmentsAsync(ct).ConfigureAwait(false);
            if (gradeWarning is not null)
            {
                postCommitWarnings.Add(gradeWarning);
            }

            string? absenceWarning = await BackfillAbsenceDaysAsync(ct).ConfigureAwait(false);
            if (absenceWarning is not null)
            {
                postCommitWarnings.Add(absenceWarning);
            }
        }

        // RESOLVE-2B-START (step 2b owns this block: flush unresolved rows +
        // mapping report. The mapping report runs in dry-run; the unresolved
        // snapshot does not (H19: a dry run never writes the live database).
        if (ResolveStage is not null)
        {
            await ResolveStage.CompleteAsync(options.ReportDirectory, options.DryRun, ct).ConfigureAwait(false);
        }
        // RESOLVE-2B-END
        var report = new ImportReport(
            started, _clock.GetUtcNow(), options.SourceDbPath, sourceVersion, options.DryRun,
            tableResults, rejects)
        {
            PostCommitWarnings = postCommitWarnings,
        };

        if (!string.IsNullOrEmpty(options.ReportDirectory))
        {
            await WriteReportsAsync(options.ReportDirectory!, report, ct).ConfigureAwait(false);
        }

        return report;
    }

    private async Task<string?> BackfillGradeAssessmentsAsync(CancellationToken ct)
    {
        AmbientDbScope? scope = _services?.GetService<AmbientDbScope>();
        if (scope is null)
        {
            return null; // target supplied by a caller that owns the database lifecycle
        }

        try
        {
            await using DbContextLease lease = scope.Lease();
            await GradeAssessmentBackfill.RunAsync(lease.Context, ct).ConfigureAwait(false);
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Best-effort: the next startup retries and logs the counts.
            return "GRADE_ASSESSMENT_BACKFILL_FAILED:" + ex.GetType().Name;
        }
    }

    private async Task<string?> BackfillAbsenceDaysAsync(CancellationToken ct)
    {
        AmbientDbScope? scope = _services?.GetService<AmbientDbScope>();
        if (scope is null)
        {
            return null;
        }

        try
        {
            await using DbContextLease lease = scope.Lease();
            await AbsenceDayBackfill.RunAsync(lease.Context, ct).ConfigureAwait(false);
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Best-effort: startup retries it (D-SF4).
            return "ABSENCE_DAYS_BACKFILL_FAILED:" + ex.GetType().Name;
        }
    }

    private static async Task<TableImportResult> ImportTableAsync(
        SqliteConnection connection, string table, ImportOptions options,
        IImportTarget target, List<ImportReject> rejects, string importTime, CancellationToken ct,
        LookupResolve.ILookupResolveStage? resolveStage = null)
    {
        var columns = await GetColumnsAsync(connection, table, ct).ConfigureAwait(false);
        IReadOnlyDictionary<string, ImportColumnKind> columnKinds =
            await target.GetColumnKindsAsync(table, columns, ct).ConfigureAwait(false);
        string? legacyKey = columns.Contains("id") ? "id" : (columns.Count > 0 ? columns[0] : null);
        int legacyKeyIndex = -1;
        if (legacyKey is not null)
        {
            for (int i = 0; i < columns.Count; i++)
            {
                if (string.Equals(columns[i], legacyKey, StringComparison.Ordinal))
                {
                    legacyKeyIndex = i;
                    break;
                }
            }
        }
        ulong checksum = FnvOffsetBasis;
        long sourceRows = 0, imported = 0, rejected = 0, targetRejected = 0;

        if (!options.DryRun)
        {
            await target.BeginTableAsync(table, columns, ct).ConfigureAwait(false);
        }

        var batch = new List<IReadOnlyDictionary<string, object?>>(options.BatchSize);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {string.Join(", ", columns.Select(Quote))} FROM {Quote(table)} ORDER BY ROWID;";
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            sourceRows++;
            var row = new Dictionary<string, object?>(StringComparer.Ordinal);
            bool bad = false;
            for (int i = 0; i < columns.Count; i++)
            {
                object? value = reader.IsDBNull(i) ? null : reader.GetValue(i);
                if (value is not null
                    && columnKinds.TryGetValue(columns[i], out ImportColumnKind kind)
                    && kind != ImportColumnKind.None)
                {
                    string? reason;
                    string? normalized = kind == ImportColumnKind.Date
                        ? TimestampNormalizer.NormalizeDate(value, out reason)
                        : TimestampNormalizer.Normalize(value, out reason);
                    if (reason is not null)
                    {
                        rejected++;
                        string? rejectedKey = legacyKeyIndex >= 0 && !reader.IsDBNull(legacyKeyIndex)
                            ? Convert.ToString(reader.GetValue(legacyKeyIndex), CultureInfo.InvariantCulture)
                            : null;
                        rejects.Add(new ImportReject(table, reason, rejectedKey, columns[i]));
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
            // Apply the migration mapping after checksumming the original source.
            // Dry runs and writes reject exactly the same unknown account roles.
            if (table == "users")
            {
                var (role, disable) = LegacyAccountRole.ConvertRole(row.GetValueOrDefault("role") as string);
                string? name = (row.GetValueOrDefault("name") as string)?.Trim();
                if (role is null || string.IsNullOrWhiteSpace(name))
                {
                    rejected++;
                    rejects.Add(new ImportReject(table,
                        role is null ? "Unknown account role" : "Blank username",
                        Convert.ToString(row.GetValueOrDefault("id"), CultureInfo.InvariantCulture),
                        role is null ? "role" : "name"));
                    continue;
                }

                row["role"] = role;
                row["name"] = name;
                row["email"] = Pencil2.Application.SettingsMin.AccountIdentifier.NormalizeOptional(
                    row.GetValueOrDefault("email") as string);
                if (string.IsNullOrWhiteSpace(row.GetValueOrDefault("full_name") as string))
                {
                    row["full_name"] = name;
                }

                row.TryAdd("revision", 0L);
                if (disable)
                {
                    row["disabled"] = 1L;
                }
            }

            // RESOLVE-2B-START (step 2b owns this block: per-row lookup resolution;
            // the checksum above still covers the pristine source row).
            // D-SP1 resolves a missing profile cycle from the imported enrollment in the target.
            bool profileCycleFromEnrollment = table == "student_profile_data"
                && string.IsNullOrWhiteSpace(Convert.ToString(row.GetValueOrDefault("cycle_code"), CultureInfo.InvariantCulture));
            if (resolveStage is not null && !profileCycleFromEnrollment
                && LookupResolve.LookupResolveTables.IsBoundTable(table) && !LookupResolve.LookupResolveTables.IsLookupPhase(table))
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
            if (options.DryRun)
            {
                imported++;
            }
            else
            {
                batch.Add(row);
                if (batch.Count >= options.BatchSize)
                {
                    ImportBatchResult written = await target.WriteBatchAsync(table, batch, ct).ConfigureAwait(false);
                    imported += written.WrittenRows;
                    targetRejected += written.Rejects.Count;
                    rejects.AddRange(written.Rejects);
                    batch.Clear();
                }
            }
        }

        if (!options.DryRun)
        {
            if (batch.Count > 0)
            {
                ImportBatchResult written = await target.WriteBatchAsync(table, batch, ct).ConfigureAwait(false);
                imported += written.WrittenRows;
                targetRejected += written.Rejects.Count;
                rejects.AddRange(written.Rejects);
            }

            await target.CompleteTableAsync(table, ct).ConfigureAwait(false);
        }

        // RESOLVE-2B-START (step 2b owns this block: order-independent post-copy
        // hook — per-table alias migration + section backfill).
        if (resolveStage is not null)
        {
            await resolveStage.OnTableCopiedAsync(connection, table, target, options.DryRun, ct).ConfigureAwait(false);
            if (string.Equals(table, "sections", StringComparison.Ordinal) && !options.DryRun)
            {
                // C3d: rows the backfill recovered are imported rows, not rejects;
                // drop their provisional quarantine entries so the counts match.
                IReadOnlyList<string> recovered = resolveStage.SectionBackfillRecoveredRowKeys;
                targetRejected -= RemoveRecoveredQuarantineRejects(rejects, recovered);
                imported += recovered.Count;
            }
        }
        // RESOLVE-2B-END
        return new TableImportResult(
            table, sourceRows, options.DryRun ? 0 : imported, rejected + targetRejected, checksum);
    }

    /// <summary>
    /// Drops quarantine rejects whose row the sections backfill later recovered.
    /// Returns the number of removed entries.
    /// </summary>
    private static int RemoveRecoveredQuarantineRejects(
        List<ImportReject> rejects, IReadOnlyList<string> recoveredRowKeys)
    {
        if (recoveredRowKeys.Count == 0)
        {
            return 0;
        }

        var keys = new HashSet<string>(recoveredRowKeys, StringComparer.Ordinal);
        return rejects.RemoveAll(r => string.Equals(r.Table, "sections", StringComparison.Ordinal)
            && r.LegacyKey is not null && keys.Contains(r.LegacyKey)
            && r.Reason.StartsWith("quarantined", StringComparison.Ordinal));
    }

    /// <summary>Standard FNV-1a 64 offset basis (H: matches external implementations).</summary>
    internal const ulong FnvOffsetBasis = 14695981039346656037UL;

    internal const ulong FnvPrime = 1099511628211UL;

    internal static string Quote(string identifier) =>
        "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private static ulong FoldRow(ulong hash, IReadOnlyDictionary<string, object?> row)
    {
        foreach (var (key, value) in row.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            string text = $"{key}={Convert.ToString(value, CultureInfo.InvariantCulture)}\u0000";
            foreach (byte b in Encoding.UTF8.GetBytes(text))
            {
                hash ^= b;
                hash *= FnvPrime;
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
        cmd.CommandText = $"PRAGMA table_info({Quote(table)});";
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
