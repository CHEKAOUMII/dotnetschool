using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.PostgreSql;

namespace Pencil2.Migrator;

/// <summary>
/// Migrates domain tables from a plaintext or SQLCipher-encrypted SQLite database
/// into PostgreSQL in deterministic foreign-key topological order.
/// </summary>
public sealed partial class SqliteToPostgresMigrator
{
    private readonly ILogger<SqliteToPostgresMigrator>? _logger;

    /// <summary>Initializes a new <see cref="SqliteToPostgresMigrator"/> instance.</summary>
    public SqliteToPostgresMigrator(ILogger<SqliteToPostgresMigrator>? logger = null)
    {
        _logger = logger;
    }

    /// <summary>
    /// Runs pre-flight checks and migrates the Pencil2 domain schema from SQLite to PostgreSQL.
    /// </summary>
    public Task<MigrationExecutionResult> MigrateAsync(
        MigrationOptions options,
        CancellationToken ct = default)
    {
        IModel model = SchemaTopologicalOrder.CreatePencil2Model();
        return MigrateCoreAsync(options, model, isDefaultPencil2Model: true, ct);
    }

    /// <summary>
    /// Runs pre-flight checks and migrates tables described by <paramref name="model"/> from SQLite to PostgreSQL.
    /// </summary>
    public Task<MigrationExecutionResult> MigrateAsync(
        MigrationOptions options,
        IModel model,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        return MigrateCoreAsync(options, model, isDefaultPencil2Model: false, ct);
    }

    private async Task<MigrationExecutionResult> MigrateCoreAsync(
        MigrationOptions options,
        IModel model,
        bool isDefaultPencil2Model,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.SqlitePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.PostgresConnectionString);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.BatchSize);

        SchemaTopologicalOrderResult topoResult = SchemaTopologicalOrder.BuildWithDiagnostics(model);
        if (topoResult.HasCycle)
        {
            return FailureResult(
                options.DryRun,
                [
                    "Schema contains a foreign-key dependency cycle across tables; migration cannot proceed safely: " +
                    string.Join("; ", topoResult.Warnings)
                ]);
        }

        IReadOnlyList<TableSchemaDescriptor> tables = topoResult.Tables;
        IReadOnlyDictionary<string, IReadOnlyList<SelfReferenceForeignKey>> selfFksByTable =
            SchemaTopologicalOrder.ExtractSelfReferenceForeignKeys(model);

        HashSet<string> allowedTables = tables
            .Select(static t => t.TableName)
            .ToHashSet(StringComparer.Ordinal);
        Dictionary<string, HashSet<string>> allowedColumnsByTable = BuildAllowedColumnsLookup(tables);

        if (_logger is not null)
        {
            LogMigrationStarted(_logger, options.DryRun, options.TruncateTarget, options.BatchSize, tables.Count);
        }

        SqliteKeyMode effectiveKeyMode = string.IsNullOrEmpty(options.SqlitePassphrase)
            ? SqliteKeyMode.None
            : options.KeyMode;

        string normalizedPgConnectionString =
            PostgresConnectionStringHelper.BuildConnectionString(options.PostgresConnectionString);

        List<TableCopySummary> summaries = new(tables.Count);
        long totalRowsCopied = 0;
        int sequencesSynchronized = 0;
        ReconciliationReport? reconciliationReport = null;

        try
        {
            if (!File.Exists(options.SqlitePath))
            {
                return FailureResult(options.DryRun, [$"Source SQLite database file was not found: '{options.SqlitePath}'."]);
            }

            bool isSqlCipherEncrypted = SqliteSourceInspector.IsFileSqlCipherEncrypted(options.SqlitePath);

            // Pin ONE read-only SQLite connection + read transaction across preflight, copy, AND in-transaction reconciliation
            // so all three stages observe a single consistent source database snapshot (ADR-0003).
            await using SqliteConnection sqliteConn = await SqliteSourceInspector
                .OpenSourceConnectionAsync(options.SqlitePath, options.SqlitePassphrase, effectiveKeyMode, ct)
                .ConfigureAwait(false);
            await using SqliteTransaction sqliteReadTx = (SqliteTransaction)await sqliteConn
                .BeginTransactionAsync(ct)
                .ConfigureAwait(false);

            PreflightCheckResult preflight = await SqliteSourceInspector
                .InspectOpenConnectionAsync(sqliteConn, isSqlCipherEncrypted, tables, ct)
                .ConfigureAwait(false);

            if (!preflight.Passed)
            {
                return FailureResult(options.DryRun, preflight.Errors);
            }

            if (_logger is not null)
            {
                LogPreflightPassed(_logger, tables.Count);
            }

            IReadOnlyDictionary<string, long> sqliteSequenceHighWaterMarks = await SqliteSourceInspector
                .ReadSequenceHighWaterMarksAsync(sqliteConn, ct)
                .ConfigureAwait(false);

            await using NpgsqlConnection pgConn = new(normalizedPgConnectionString);
            await pgConn.OpenAsync(ct).ConfigureAwait(false);

            List<string> missingPgTables = await FindMissingPostgresTablesAsync(pgConn, tables, ct)
                .ConfigureAwait(false);

            if (missingPgTables.Count > 0)
            {
                if (options.ApplyMigrations && !options.DryRun && isDefaultPencil2Model)
                {
                    await ApplyPencil2PostgresMigrationsAsync(normalizedPgConnectionString, ct)
                        .ConfigureAwait(false);
                    missingPgTables = await FindMissingPostgresTablesAsync(pgConn, tables, ct)
                        .ConfigureAwait(false);
                }

                if (missingPgTables.Count > 0)
                {
                    return FailureResult(
                        options.DryRun,
                        [
                            $"Target PostgreSQL database is missing {missingPgTables.Count} expected table(s): " +
                            $"{string.Join(", ", missingPgTables)}. Provision schema migrations under the migration-owner role " +
                            "(or pass --apply-migrations on a non-dry-run with owner privileges)."
                        ]);
                }
            }

            await using NpgsqlTransaction pgTx = await pgConn.BeginTransactionAsync(ct).ConfigureAwait(false);
            try
            {
                await ExecutePostgresNonQueryAsync(pgConn, pgTx, "SET CONSTRAINTS ALL DEFERRED;", ct)
                    .ConfigureAwait(false);

                if (options.TruncateTarget)
                {
                    await TruncateManifestAndInvalidateOperationalStateAsync(pgConn, pgTx, tables, allowedTables, ct)
                        .ConfigureAwait(false);
                }

                foreach (TableSchemaDescriptor table in tables)
                {
                    ct.ThrowIfCancellationRequested();

                    IReadOnlyList<SelfReferenceForeignKey> selfFks =
                        selfFksByTable.TryGetValue(table.TableName, out IReadOnlyList<SelfReferenceForeignKey>? foundSelfFks)
                            ? foundSelfFks
                            : [];

                    // Defer PostgreSQL sequence setval until AFTER 100% reconciliation passes inside the transaction.
                    TableCopySummary summary = await CopyTableAsync(
                        sqliteConn,
                        pgConn,
                        pgTx,
                        table,
                        selfFks,
                        allowedTables,
                        allowedColumnsByTable[table.TableName],
                        options.BatchSize,
                        dryRun: true,
                        ct).ConfigureAwait(false);

                    summaries.Add(summary);
                    totalRowsCopied += summary.RowsCopied;

                    if (_logger is not null)
                    {
                        LogTableCopied(_logger, summary.TableName, summary.RowsCopied);
                    }
                }

                // Force all deferred FK/unique checks BEFORE reconciling or committing (catches deferrable violations during dry-run too!).
                await ExecutePostgresNonQueryAsync(pgConn, pgTx, "SET CONSTRAINTS ALL IMMEDIATE;", ct)
                    .ConfigureAwait(false);

                // Mandatory in-transaction 100% reconciliation gating BOTH dry-run success and real commit (ADR-0003).
                List<ReconcileTableSpec> reconcileSpecs = tables
                    .Select(static t => new ReconcileTableSpec(
                        TableName: t.TableName,
                        OrderedColumns: t.Columns.Select(static c => c.ColumnName).ToArray(),
                        PrimaryKeyColumns: t.PrimaryKeyColumns,
                        ColumnClrTypes: t.Columns.ToDictionary(
                            static c => c.ColumnName,
                            static c => c.ClrType,
                            StringComparer.Ordinal)))
                    .ToList();

                reconciliationReport = await new MigrationReconciler()
                    .ReconcileAsync(sqliteConn, pgConn, reconcileSpecs, sqliteReadTx, pgTx, ct)
                    .ConfigureAwait(false);

                if (!reconciliationReport.Is100PercentMatch)
                {
                    await pgTx.RollbackAsync(ct).ConfigureAwait(false);
                    List<string> mismatchErrors = reconciliationReport.Tables
                        .Where(static t => !t.IsMatch)
                        .Select(static t => t.FirstMismatchDetail ?? $"Reconciliation mismatch in table '{t.TableName}'.")
                        .ToList();
                    return new MigrationExecutionResult(
                        Succeeded: false,
                        WasDryRun: options.DryRun,
                        TablesCopied: summaries.Count,
                        TotalRowsCopied: totalRowsCopied,
                        SequencesSynchronized: 0,
                        TableSummaries: summaries,
                        Errors: mismatchErrors,
                        Reconciliation: reconciliationReport);
                }

                if (options.DryRun)
                {
                    await pgTx.RollbackAsync(ct).ConfigureAwait(false);
                }
                else
                {
                    // Synchronize sequences using MAX(pk) and SQLite sqlite_sequence high-water mark AFTER 100% reconciliation passes.
                    List<TableCopySummary> updatedSummaries = new(summaries.Count);
                    for (int i = 0; i < tables.Count; i++)
                    {
                        TableSchemaDescriptor table = tables[i];
                        TableCopySummary current = summaries[i];
                        long? sqliteHighWater = sqliteSequenceHighWaterMarks.TryGetValue(table.TableName, out long seqVal)
                            ? seqVal
                            : null;
                        long? resetTo = await SynchronizeSequencesAsync(
                            pgConn,
                            pgTx,
                            table,
                            allowedTables,
                            allowedColumnsByTable[table.TableName],
                            dryRun: false,
                            ct,
                            sqliteHighWater).ConfigureAwait(false);
                        if (resetTo.HasValue)
                        {
                            sequencesSynchronized++;
                        }

                        updatedSummaries.Add(current with { SequenceResetTo = resetTo });
                    }

                    summaries = updatedSummaries;
                    await pgTx.CommitAsync(ct).ConfigureAwait(false);
                }
            }
            catch
            {
                try
                {
                    await pgTx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // Best-effort rollback on failure.
                }

                throw;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return FailureResult(options.DryRun, [SanitizeExceptionMessage(ex)]);
        }

        if (_logger is not null)
        {
            LogMigrationCompleted(
                _logger,
                options.DryRun,
                summaries.Count,
                totalRowsCopied,
                sequencesSynchronized);
        }

        return new MigrationExecutionResult(
            Succeeded: true,
            WasDryRun: options.DryRun,
            TablesCopied: summaries.Count,
            TotalRowsCopied: totalRowsCopied,
            SequencesSynchronized: sequencesSynchronized,
            TableSummaries: summaries,
            Errors: [],
            Reconciliation: reconciliationReport);
    }

    private static Dictionary<string, HashSet<string>> BuildAllowedColumnsLookup(
        IReadOnlyList<TableSchemaDescriptor> tables)
    {
        Dictionary<string, HashSet<string>> lookup = new(StringComparer.Ordinal);
        foreach (TableSchemaDescriptor table in tables)
        {
            HashSet<string> cols = table.Columns
                .Select(static c => c.ColumnName)
                .ToHashSet(StringComparer.Ordinal);
            lookup[table.TableName] = cols;
        }

        return lookup;
    }

    private static async Task ApplyPencil2PostgresMigrationsAsync(string connectionString, CancellationToken ct)
    {
        DbContextOptions<Pencil2DbContext> options = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.AddPostgreSqlMigrationsAssembly())
            .Options;

        await using Pencil2DbContext context = new(options, TimeProvider.System, SystemCurrentUser.Instance);
        await context.Database.MigrateAsync(ct).ConfigureAwait(false);
    }

    private static async Task<List<string>> FindMissingPostgresTablesAsync(
        NpgsqlConnection pgConn,
        IReadOnlyList<TableSchemaDescriptor> expectedTables,
        CancellationToken ct)
    {
        await using NpgsqlCommand cmd = pgConn.CreateCommand();
        cmd.CommandText =
            "SELECT table_name " +
            "FROM information_schema.tables " +
            "WHERE table_schema = 'public' AND table_type = 'BASE TABLE';";

        HashSet<string> existing = new(StringComparer.Ordinal);
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            if (!reader.IsDBNull(0))
            {
                existing.Add(reader.GetString(0));
            }
        }

        List<string> missing = [];
        foreach (TableSchemaDescriptor table in expectedTables)
        {
            if (!existing.Contains(table.TableName))
            {
                missing.Add(table.TableName);
            }
        }

        return missing;
    }

    private static readonly string[] ServerOperationalTablesToInvalidate =
    [
        "server_sessions",
        "server_user_session_generations",
        "server_idempotency_outcomes",
        "server_import_leases",
        "server_import_attempt_fences",
        "server_staged_uploads",
    ];

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Table identifiers are validated against EF Core IModel metadata allow-list or constant operational table list and quoted via QuoteIdentifier.")]
    private static async Task TruncateManifestAndInvalidateOperationalStateAsync(
        NpgsqlConnection pgConn,
        NpgsqlTransaction pgTx,
        IReadOnlyList<TableSchemaDescriptor> tables,
        IReadOnlySet<string> allowedTables,
        CancellationToken ct)
    {
        // Truncate the entire manifest in ONE schema-qualified RESTRICT statement (NEVER CASCADE) so any
        // unexpected out-of-manifest table referencing domain data immediately aborts the run.
        List<string> qualifiedTables = new(tables.Count + ServerOperationalTablesToInvalidate.Length);
        for (int i = tables.Count - 1; i >= 0; i--)
        {
            string tableName = tables[i].TableName;
            ValidateTableIdentifier(tableName, allowedTables);
            qualifiedTables.Add($"public.{SchemaTopologicalOrder.QuoteIdentifier(tableName)}");
        }

        // Also invalidate any existing server operational tables inside the same transaction so old bearer
        // tokens and idempotency records can NEVER resolve to newly imported accounts with reused numeric user IDs.
        HashSet<string> existingPublicTables = await ReadExistingPublicTablesAsync(pgConn, pgTx, ct)
            .ConfigureAwait(false);
        foreach (string opTable in ServerOperationalTablesToInvalidate)
        {
            if (existingPublicTables.Contains(opTable))
            {
                qualifiedTables.Add($"public.{SchemaTopologicalOrder.QuoteIdentifier(opTable)}");
            }
        }

        if (qualifiedTables.Count > 0)
        {
            string sql = $"TRUNCATE TABLE {string.Join(", ", qualifiedTables)} RESTART IDENTITY RESTRICT;";
            await ExecutePostgresNonQueryAsync(pgConn, pgTx, sql, ct).ConfigureAwait(false);
        }

        if (existingPublicTables.Contains("server_config_state"))
        {
            await ExecutePostgresNonQueryAsync(
                pgConn,
                pgTx,
                "INSERT INTO public.server_config_state (id, version, updated_at_utc) VALUES (1, 2, CURRENT_TIMESTAMP::text) " +
                "ON CONFLICT (id) DO UPDATE SET version = public.server_config_state.version + 1, updated_at_utc = EXCLUDED.updated_at_utc;",
                ct).ConfigureAwait(false);
        }
    }

    private static async Task<HashSet<string>> ReadExistingPublicTablesAsync(
        NpgsqlConnection pgConn,
        NpgsqlTransaction pgTx,
        CancellationToken ct)
    {
        await using NpgsqlCommand cmd = pgConn.CreateCommand();
        cmd.Transaction = pgTx;
        cmd.CommandText =
            "SELECT table_name FROM information_schema.tables " +
            "WHERE table_schema = 'public' AND table_type = 'BASE TABLE';";

        HashSet<string> existing = new(StringComparer.Ordinal);
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            if (!reader.IsDBNull(0))
            {
                existing.Add(reader.GetString(0));
            }
        }

        return existing;
    }

    private static async Task<TableCopySummary> CopyTableAsync(
        SqliteConnection sqliteConn,
        NpgsqlConnection pgConn,
        NpgsqlTransaction pgTx,
        TableSchemaDescriptor table,
        IReadOnlyList<SelfReferenceForeignKey> selfFks,
        HashSet<string> allowedTables,
        HashSet<string> allowedColumns,
        int batchSize,
        bool dryRun,
        CancellationToken ct)
    {
        ValidateTableIdentifier(table.TableName, allowedTables);

        HashSet<string> sqliteColumns = await ReadSqliteColumnsAsync(sqliteConn, table.TableName, allowedTables, ct)
            .ConfigureAwait(false);
        PostgresTableColumnInfo pgColumnInfo = await ReadPostgresColumnsAsync(pgConn, pgTx, table.TableName, ct)
            .ConfigureAwait(false);

        List<string> missingInSource = [];
        List<string> missingInTarget = [];
        List<ColumnDescriptor> copyColumns = new(table.Columns.Count);
        foreach (ColumnDescriptor column in table.Columns)
        {
            bool inSource = sqliteColumns.Contains(column.ColumnName);
            bool inTarget = pgColumnInfo.Columns.Contains(column.ColumnName);
            if (!inSource)
            {
                missingInSource.Add(column.ColumnName);
            }

            if (!inTarget)
            {
                missingInTarget.Add(column.ColumnName);
            }

            if (inSource && inTarget)
            {
                copyColumns.Add(column);
            }
        }

        if (missingInSource.Count > 0 || missingInTarget.Count > 0)
        {
            throw new InvalidOperationException(
                $"Schema mismatch in table '{table.TableName}': " +
                $"missing in source=[{string.Join(", ", missingInSource)}], " +
                $"missing in target=[{string.Join(", ", missingInTarget)}].");
        }

        if (copyColumns.Count == 0)
        {
            throw new InvalidOperationException(
                $"No intersecting columns found between SQLite and PostgreSQL for table '{table.TableName}'.");
        }

        string selectSql = BuildSqliteSelectSql(table, copyColumns, allowedTables, allowedColumns);
        string insertSql = BuildPostgresInsertSql(
            table.TableName,
            copyColumns,
            pgColumnInfo.HasIdentityColumn,
            allowedTables,
            allowedColumns);

        long rowsCopied;
        if (table.HasSelfReference && selfFks.Count > 0)
        {
            rowsCopied = await CopySelfReferencingTableAsync(
                sqliteConn,
                pgConn,
                pgTx,
                selectSql,
                insertSql,
                copyColumns,
                selfFks,
                batchSize,
                ct).ConfigureAwait(false);
        }
        else
        {
            rowsCopied = await CopyTableStreamingAsync(
                sqliteConn,
                pgConn,
                pgTx,
                selectSql,
                insertSql,
                copyColumns,
                batchSize,
                ct).ConfigureAwait(false);
        }

        long? sequenceResetTo = await SynchronizeSequencesAsync(
            pgConn,
            pgTx,
            table,
            allowedTables,
            allowedColumns,
            dryRun,
            ct).ConfigureAwait(false);

        return new TableCopySummary(table.TableName, rowsCopied, sequenceResetTo);
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Table identifier is validated against EF Core IModel metadata allow-list and quoted via QuoteIdentifier.")]
    private static async Task<HashSet<string>> ReadSqliteColumnsAsync(
        SqliteConnection sqliteConn,
        string tableName,
        IReadOnlySet<string> allowedTables,
        CancellationToken ct)
    {
        ValidateTableIdentifier(tableName, allowedTables);
        string quotedTable = SchemaTopologicalOrder.QuoteIdentifier(tableName);

        await using SqliteCommand command = sqliteConn.CreateCommand();
        command.CommandText = $"PRAGMA table_info({quotedTable});";

        HashSet<string> columns = new(StringComparer.Ordinal);
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            if (!reader.IsDBNull(1))
            {
                columns.Add(reader.GetString(1));
            }
        }

        return columns;
    }

    private static async Task<PostgresTableColumnInfo> ReadPostgresColumnsAsync(
        NpgsqlConnection pgConn,
        NpgsqlTransaction pgTx,
        string tableName,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = pgConn.CreateCommand();
        command.Transaction = pgTx;
        command.CommandText =
            "SELECT a.attname, a.attidentity::text " +
            "FROM pg_attribute a " +
            "INNER JOIN pg_class c ON c.oid = a.attrelid " +
            "INNER JOIN pg_namespace n ON n.oid = c.relnamespace " +
            "WHERE n.nspname = 'public' " +
            "AND c.relname = @tableName " +
            "AND a.attnum > 0 " +
            "AND NOT a.attisdropped " +
            "ORDER BY a.attnum;";
        command.Parameters.AddWithValue("@tableName", tableName);

        HashSet<string> columns = new(StringComparer.Ordinal);
        bool hasIdentityColumn = false;

        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            if (!reader.IsDBNull(0))
            {
                columns.Add(reader.GetString(0));
            }

            if (!reader.IsDBNull(1))
            {
                string attIdentity = reader.GetString(1);
                if (string.Equals(attIdentity, "a", StringComparison.Ordinal)
                    || string.Equals(attIdentity, "d", StringComparison.Ordinal))
                {
                    hasIdentityColumn = true;
                }
            }
        }

        return new PostgresTableColumnInfo(columns, hasIdentityColumn);
    }

    private static string BuildSqliteSelectSql(
        TableSchemaDescriptor table,
        List<ColumnDescriptor> copyColumns,
        HashSet<string> allowedTables,
        HashSet<string> allowedColumns)
    {
        ValidateTableIdentifier(table.TableName, allowedTables);

        StringBuilder sb = new();
        sb.Append("SELECT ");
        for (int i = 0; i < copyColumns.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(", ");
            }

            ValidateColumnIdentifier(copyColumns[i].ColumnName, allowedColumns);
            sb.Append(SchemaTopologicalOrder.QuoteIdentifier(copyColumns[i].ColumnName));
        }

        sb.Append(" FROM ");
        sb.Append(SchemaTopologicalOrder.QuoteIdentifier(table.TableName));

        HashSet<string> copyColSet = copyColumns
            .Select(static c => c.ColumnName)
            .ToHashSet(StringComparer.Ordinal);
        List<string> orderCols = table.PrimaryKeyColumns
            .Where(copyColSet.Contains)
            .ToList();

        if (orderCols.Count > 0)
        {
            sb.Append(" ORDER BY ");
            for (int i = 0; i < orderCols.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }

                ValidateColumnIdentifier(orderCols[i], allowedColumns);
                sb.Append(SchemaTopologicalOrder.QuoteIdentifier(orderCols[i]));
            }
        }

        sb.Append(';');
        return sb.ToString();
    }

    private static string BuildPostgresInsertSql(
        string tableName,
        List<ColumnDescriptor> copyColumns,
        bool hasIdentityColumn,
        HashSet<string> allowedTables,
        HashSet<string> allowedColumns)
    {
        ValidateTableIdentifier(tableName, allowedTables);

        StringBuilder sb = new();
        sb.Append("INSERT INTO public.");
        sb.Append(SchemaTopologicalOrder.QuoteIdentifier(tableName));
        sb.Append(" (");

        for (int i = 0; i < copyColumns.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(", ");
            }

            ValidateColumnIdentifier(copyColumns[i].ColumnName, allowedColumns);
            sb.Append(SchemaTopologicalOrder.QuoteIdentifier(copyColumns[i].ColumnName));
        }

        sb.Append(") ");
        if (hasIdentityColumn)
        {
            sb.Append("OVERRIDING SYSTEM VALUE ");
        }

        sb.Append("VALUES (");
        for (int i = 0; i < copyColumns.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(", ");
            }

            sb.Append("@p");
            sb.Append(i.ToString(CultureInfo.InvariantCulture));
        }

        sb.Append(");");
        return sb.ToString();
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "SELECT statement uses identifiers validated against EF Core IModel metadata and quoted via QuoteIdentifier.")]
    private static async Task<long> CopyTableStreamingAsync(
        SqliteConnection sqliteConn,
        NpgsqlConnection pgConn,
        NpgsqlTransaction pgTx,
        string selectSql,
        string insertSql,
        IReadOnlyList<ColumnDescriptor> copyColumns,
        int batchSize,
        CancellationToken ct)
    {
        await using SqliteCommand selectCommand = sqliteConn.CreateCommand();
        selectCommand.CommandText = selectSql;

        await using SqliteDataReader reader = await selectCommand.ExecuteReaderAsync(ct).ConfigureAwait(false);
        List<object[]> batch = new(batchSize);
        long totalRows = 0;

        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            object[] values = ReadAndConvertRow(reader, copyColumns);
            batch.Add(values);

            if (batch.Count >= batchSize)
            {
                await ExecuteInsertBatchAsync(pgConn, pgTx, insertSql, copyColumns, batch, ct)
                    .ConfigureAwait(false);
                totalRows += batch.Count;
                batch.Clear();
            }
        }

        if (batch.Count > 0)
        {
            await ExecuteInsertBatchAsync(pgConn, pgTx, insertSql, copyColumns, batch, ct)
                .ConfigureAwait(false);
            totalRows += batch.Count;
        }

        return totalRows;
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "SELECT statement uses identifiers validated against EF Core IModel metadata and quoted via QuoteIdentifier.")]
    private static async Task<long> CopySelfReferencingTableAsync(
        SqliteConnection sqliteConn,
        NpgsqlConnection pgConn,
        NpgsqlTransaction pgTx,
        string selectSql,
        string insertSql,
        IReadOnlyList<ColumnDescriptor> copyColumns,
        IReadOnlyList<SelfReferenceForeignKey> selfFks,
        int batchSize,
        CancellationToken ct)
    {
        List<object[]> rows = [];
        await using (SqliteCommand selectCommand = sqliteConn.CreateCommand())
        {
            selectCommand.CommandText = selectSql;
            await using SqliteDataReader reader = await selectCommand.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                rows.Add(ReadAndConvertRow(reader, copyColumns));
            }
        }

        if (rows.Count == 0)
        {
            return 0;
        }

        List<object[]> orderedRows = OrderSelfReferencingRowsTopologically(rows, copyColumns, selfFks);

        for (int offset = 0; offset < orderedRows.Count; offset += batchSize)
        {
            int count = Math.Min(batchSize, orderedRows.Count - offset);
            List<object[]> batch = orderedRows.GetRange(offset, count);
            await ExecuteInsertBatchAsync(pgConn, pgTx, insertSql, copyColumns, batch, ct)
                .ConfigureAwait(false);
        }

        return orderedRows.Count;
    }

    private static List<object[]> OrderSelfReferencingRowsTopologically(
        List<object[]> rows,
        IReadOnlyList<ColumnDescriptor> copyColumns,
        IReadOnlyList<SelfReferenceForeignKey> selfFks)
    {
        Dictionary<string, int> colIndexByName = new(StringComparer.Ordinal);
        for (int i = 0; i < copyColumns.Count; i++)
        {
            colIndexByName[copyColumns[i].ColumnName] = i;
        }

        int[] inDegree = new int[rows.Count];
        List<int>[] children = new List<int>[rows.Count];
        for (int i = 0; i < rows.Count; i++)
        {
            children[i] = [];
        }

        foreach (SelfReferenceForeignKey fk in selfFks)
        {
            if (!TryResolveColumnIndices(fk.ForeignKeyColumns, colIndexByName, out int[] fkIndices)
                || !TryResolveColumnIndices(fk.PrincipalKeyColumns, colIndexByName, out int[] principalIndices))
            {
                continue;
            }

            Dictionary<CompositeRowKey, int> principalLookup = new();
            for (int r = 0; r < rows.Count; r++)
            {
                if (TryBuildCompositeKey(rows[r], principalIndices, out CompositeRowKey? key))
                {
                    principalLookup.TryAdd(key!, r);
                }
            }

            for (int r = 0; r < rows.Count; r++)
            {
                if (!TryBuildCompositeKey(rows[r], fkIndices, out CompositeRowKey? fkKey))
                {
                    continue;
                }

                if (principalLookup.TryGetValue(fkKey!, out int parentIndex) && parentIndex != r)
                {
                    inDegree[r]++;
                    children[parentIndex].Add(r);
                }
            }
        }

        SortedSet<int> ready = [];
        for (int i = 0; i < rows.Count; i++)
        {
            if (inDegree[i] == 0)
            {
                ready.Add(i);
            }
        }

        bool[] visited = new bool[rows.Count];
        List<object[]> ordered = new(rows.Count);
        int nextFallback = 0;

        while (ordered.Count < rows.Count)
        {
            int nextIndex;
            if (ready.Count > 0)
            {
                nextIndex = ready.Min;
                ready.Remove(nextIndex);
            }
            else
            {
                while (visited[nextFallback])
                {
                    nextFallback++;
                }

                nextIndex = nextFallback;
            }

            if (visited[nextIndex])
            {
                continue;
            }

            visited[nextIndex] = true;
            ordered.Add(rows[nextIndex]);

            foreach (int childIndex in children[nextIndex])
            {
                if (visited[childIndex])
                {
                    continue;
                }

                inDegree[childIndex]--;
                if (inDegree[childIndex] == 0)
                {
                    ready.Add(childIndex);
                }
            }
        }

        return ordered;
    }

    private static bool TryResolveColumnIndices(
        IReadOnlyList<string> columnNames,
        Dictionary<string, int> colIndexByName,
        out int[] indices)
    {
        indices = new int[columnNames.Count];
        for (int i = 0; i < columnNames.Count; i++)
        {
            if (!colIndexByName.TryGetValue(columnNames[i], out int idx))
            {
                return false;
            }

            indices[i] = idx;
        }

        return true;
    }

    private static bool TryBuildCompositeKey(
        object[] row,
        int[] indices,
        out CompositeRowKey? key)
    {
        object[] values = new object[indices.Length];
        for (int i = 0; i < indices.Length; i++)
        {
            object value = row[indices[i]];
            if (value == DBNull.Value)
            {
                key = null;
                return false;
            }

            values[i] = value;
        }

        key = new CompositeRowKey(values);
        return true;
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Parameterized INSERT command uses identifiers validated against EF Core IModel metadata and quoted via QuoteIdentifier.")]
    private static async Task ExecuteInsertBatchAsync(
        NpgsqlConnection pgConn,
        NpgsqlTransaction pgTx,
        string insertSql,
        IReadOnlyList<ColumnDescriptor> copyColumns,
        List<object[]> batchRows,
        CancellationToken ct)
    {
        await using NpgsqlBatch batch = new(pgConn, pgTx);
        for (int r = 0; r < batchRows.Count; r++)
        {
            object[] rowValues = batchRows[r];
            NpgsqlBatchCommand cmd = new(insertSql);
            for (int c = 0; c < copyColumns.Count; c++)
            {
                NpgsqlParameter parameter = CreateTypedParameter(c, rowValues[c], copyColumns[c]);
                cmd.Parameters.Add(parameter);
            }

            batch.BatchCommands.Add(cmd);
        }

        await batch.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static object[] ReadAndConvertRow(
        SqliteDataReader reader,
        IReadOnlyList<ColumnDescriptor> copyColumns)
    {
        object[] values = new object[copyColumns.Count];
        for (int i = 0; i < copyColumns.Count; i++)
        {
            object raw = reader.IsDBNull(i) ? DBNull.Value : reader.GetValue(i);
            values[i] = ConvertSqliteValue(raw, copyColumns[i].ClrType);
        }

        return values;
    }

    private static object ConvertSqliteValue(object raw, Type targetClrType)
    {
        if (raw is DBNull)
        {
            return DBNull.Value;
        }

        Type targetType = Nullable.GetUnderlyingType(targetClrType) ?? targetClrType;
        if (targetType.IsEnum)
        {
            targetType = Enum.GetUnderlyingType(targetType);
        }

        if (targetType == typeof(bool))
        {
            return ConvertToBoolean(raw);
        }

        if (targetType == typeof(int))
        {
            return ConvertToInt32(raw);
        }

        if (targetType == typeof(long))
        {
            return ConvertToInt64(raw);
        }

        if (targetType == typeof(short))
        {
            return ConvertToInt16(raw);
        }

        if (targetType == typeof(byte))
        {
            return ConvertToByte(raw);
        }

        if (targetType == typeof(double))
        {
            return ConvertToDouble(raw);
        }

        if (targetType == typeof(float))
        {
            return ConvertToSingle(raw);
        }

        if (targetType == typeof(decimal))
        {
            return ConvertToDecimal(raw);
        }

        if (targetType == typeof(string))
        {
            return ConvertToString(raw);
        }

        if (targetType == typeof(byte[]))
        {
            return ConvertToByteArray(raw);
        }

        if (targetType == typeof(DateOnly))
        {
            return ConvertToDateOnly(raw);
        }

        if (targetType == typeof(TimeOnly))
        {
            return ConvertToTimeOnly(raw);
        }

        if (targetType == typeof(DateTime))
        {
            return ConvertToDateTime(raw);
        }

        if (targetType == typeof(DateTimeOffset))
        {
            return ConvertToDateTimeOffset(raw);
        }

        if (targetType == typeof(Guid))
        {
            return ConvertToGuid(raw);
        }

        return raw;
    }

    private static bool ConvertToBoolean(object raw) => raw switch
    {
        bool b => b,
        long l => l != 0,
        int i => i != 0,
        short s => s != 0,
        byte b => b != 0,
        double d => d != 0.0,
        string str when string.Equals(str.Trim(), "1", StringComparison.Ordinal)
            || string.Equals(str.Trim(), "true", StringComparison.OrdinalIgnoreCase) => true,
        string str when string.Equals(str.Trim(), "0", StringComparison.Ordinal)
            || string.Equals(str.Trim(), "false", StringComparison.OrdinalIgnoreCase) => false,
        string str => bool.Parse(str),
        _ => Convert.ToBoolean(raw, CultureInfo.InvariantCulture),
    };

    private static int ConvertToInt32(object raw) => raw switch
    {
        int i => i,
        long l => checked((int)l),
        short s => s,
        byte b => b,
        double d => checked((int)d),
        string str => int.Parse(str, NumberStyles.Integer, CultureInfo.InvariantCulture),
        _ => Convert.ToInt32(raw, CultureInfo.InvariantCulture),
    };

    private static long ConvertToInt64(object raw) => raw switch
    {
        long l => l,
        int i => i,
        short s => s,
        byte b => b,
        double d => checked((long)d),
        string str => long.Parse(str, NumberStyles.Integer, CultureInfo.InvariantCulture),
        _ => Convert.ToInt64(raw, CultureInfo.InvariantCulture),
    };

    private static short ConvertToInt16(object raw) => raw switch
    {
        short s => s,
        long l => checked((short)l),
        int i => checked((short)i),
        byte b => b,
        string str => short.Parse(str, NumberStyles.Integer, CultureInfo.InvariantCulture),
        _ => Convert.ToInt16(raw, CultureInfo.InvariantCulture),
    };

    private static byte ConvertToByte(object raw) => raw switch
    {
        byte b => b,
        long l => checked((byte)l),
        int i => checked((byte)i),
        short s => checked((byte)s),
        string str => byte.Parse(str, NumberStyles.Integer, CultureInfo.InvariantCulture),
        _ => Convert.ToByte(raw, CultureInfo.InvariantCulture),
    };

    private static double ConvertToDouble(object raw) => raw switch
    {
        double d => d,
        float f => f,
        long l => l,
        int i => i,
        decimal m => (double)m,
        string str => double.Parse(str, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture),
        _ => Convert.ToDouble(raw, CultureInfo.InvariantCulture),
    };

    private static float ConvertToSingle(object raw) => raw switch
    {
        float f => f,
        double d => (float)d,
        long l => l,
        int i => i,
        string str => float.Parse(str, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture),
        _ => Convert.ToSingle(raw, CultureInfo.InvariantCulture),
    };

    private static decimal ConvertToDecimal(object raw) => raw switch
    {
        decimal m => m,
        long l => l,
        int i => i,
        double d => Convert.ToDecimal(d, CultureInfo.InvariantCulture),
        string str => decimal.Parse(str, NumberStyles.Number, CultureInfo.InvariantCulture),
        _ => Convert.ToDecimal(raw, CultureInfo.InvariantCulture),
    };

    private static string ConvertToString(object raw) => raw switch
    {
        string str => str,
        byte[] bytes => Convert.ToBase64String(bytes),
        _ => Convert.ToString(raw, CultureInfo.InvariantCulture) ?? string.Empty,
    };

    private static byte[] ConvertToByteArray(object raw) => raw switch
    {
        byte[] bytes => bytes,
        string str => Encoding.UTF8.GetBytes(str),
        _ => throw new InvalidCastException($"Cannot convert value of type '{raw.GetType().FullName}' to byte[]."),
    };

    private static DateOnly ConvertToDateOnly(object raw)
    {
        switch (raw)
        {
            case DateOnly dateOnly:
                return dateOnly;
            case DateTime dateTime:
                return DateOnly.FromDateTime(dateTime);
            case string str:
                if (DateOnly.TryParseExact(str, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly exact))
                {
                    return exact;
                }

                if (DateOnly.TryParse(str, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly parsed))
                {
                    return parsed;
                }

                DateTime parsedDateTime = DateTime.Parse(
                    str,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
                return DateOnly.FromDateTime(parsedDateTime);
            default:
                throw new InvalidCastException($"Cannot convert value of type '{raw.GetType().FullName}' to DateOnly.");
        }
    }

    private static TimeOnly ConvertToTimeOnly(object raw) => raw switch
    {
        TimeOnly timeOnly => timeOnly,
        DateTime dateTime => TimeOnly.FromDateTime(dateTime),
        string str => TimeOnly.Parse(str, CultureInfo.InvariantCulture),
        _ => throw new InvalidCastException($"Cannot convert value of type '{raw.GetType().FullName}' to TimeOnly."),
    };

    private static DateTime ConvertToDateTime(object raw) => raw switch
    {
        DateTime dt => dt.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(dt, DateTimeKind.Utc)
            : dt.ToUniversalTime(),
        string str => DateTime.Parse(
            str,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal),
        long unixSeconds => DateTimeOffset.FromUnixTimeSeconds(unixSeconds).UtcDateTime,
        _ => throw new InvalidCastException($"Cannot convert value of type '{raw.GetType().FullName}' to DateTime."),
    };

    private static DateTimeOffset ConvertToDateTimeOffset(object raw) => raw switch
    {
        DateTimeOffset dto => dto.ToUniversalTime(),
        DateTime dt => new DateTimeOffset(
            dt.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(dt, DateTimeKind.Utc) : dt.ToUniversalTime()),
        string str => DateTimeOffset.Parse(
            str,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal),
        _ => throw new InvalidCastException($"Cannot convert value of type '{raw.GetType().FullName}' to DateTimeOffset."),
    };

    private static Guid ConvertToGuid(object raw) => raw switch
    {
        Guid g => g,
        string str => Guid.Parse(str),
        byte[] bytes when bytes.Length == 16 => new Guid(bytes),
        _ => throw new InvalidCastException($"Cannot convert value of type '{raw.GetType().FullName}' to Guid."),
    };

    private static NpgsqlParameter CreateTypedParameter(
        int parameterIndex,
        object value,
        ColumnDescriptor column)
    {
        NpgsqlDbType dbType = ResolveNpgsqlDbType(column.ClrType);
        return new NpgsqlParameter($"@p{parameterIndex}", dbType)
        {
            Value = value,
        };
    }

    private static NpgsqlDbType ResolveNpgsqlDbType(Type clrType)
    {
        Type unwrapped = Nullable.GetUnderlyingType(clrType) ?? clrType;
        if (unwrapped.IsEnum)
        {
            unwrapped = Enum.GetUnderlyingType(unwrapped);
        }

        if (unwrapped == typeof(bool))
        {
            return NpgsqlDbType.Boolean;
        }

        if (unwrapped == typeof(int))
        {
            return NpgsqlDbType.Integer;
        }

        if (unwrapped == typeof(long))
        {
            return NpgsqlDbType.Bigint;
        }

        if (unwrapped == typeof(short) || unwrapped == typeof(byte))
        {
            return NpgsqlDbType.Smallint;
        }

        if (unwrapped == typeof(double))
        {
            return NpgsqlDbType.Double;
        }

        if (unwrapped == typeof(float))
        {
            return NpgsqlDbType.Real;
        }

        if (unwrapped == typeof(decimal))
        {
            return NpgsqlDbType.Numeric;
        }

        if (unwrapped == typeof(string))
        {
            return NpgsqlDbType.Text;
        }

        if (unwrapped == typeof(byte[]))
        {
            return NpgsqlDbType.Bytea;
        }

        if (unwrapped == typeof(DateOnly))
        {
            return NpgsqlDbType.Date;
        }

        if (unwrapped == typeof(TimeOnly))
        {
            return NpgsqlDbType.Time;
        }

        if (unwrapped == typeof(DateTime) || unwrapped == typeof(DateTimeOffset))
        {
            return NpgsqlDbType.TimestampTz;
        }

        if (unwrapped == typeof(Guid))
        {
            return NpgsqlDbType.Uuid;
        }

        return NpgsqlDbType.Unknown;
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Table and column identifiers are validated against EF Core IModel metadata allow-lists and quoted via QuoteIdentifier.")]
    private static async Task<long?> SynchronizeSequencesAsync(
        NpgsqlConnection pgConn,
        NpgsqlTransaction pgTx,
        TableSchemaDescriptor table,
        IReadOnlySet<string> allowedTables,
        IReadOnlySet<string> allowedColumns,
        bool dryRun,
        CancellationToken ct,
        long? sqliteSequenceHighWaterMark = null)
    {
        ValidateTableIdentifier(table.TableName, allowedTables);
        string quotedTable = SchemaTopologicalOrder.QuoteIdentifier(table.TableName);
        string qualifiedTable = $"public.{quotedTable}";
        string regclassLiteral = qualifiedTable;

        long? resetTo = null;
        foreach (ColumnDescriptor column in table.Columns)
        {
            if (!column.IsIdentityOrAutoIncrement)
            {
                continue;
            }

            ValidateColumnIdentifier(column.ColumnName, allowedColumns);

            string? seqName;
            await using (NpgsqlCommand seqCmd = pgConn.CreateCommand())
            {
                seqCmd.Transaction = pgTx;
                seqCmd.CommandText = "SELECT pg_get_serial_sequence(@tableRegclass, @columnName);";
                seqCmd.Parameters.AddWithValue("@tableRegclass", regclassLiteral);
                seqCmd.Parameters.AddWithValue("@columnName", column.ColumnName);
                object? seqObj = await seqCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                seqName = seqObj is DBNull or null ? null : Convert.ToString(seqObj, CultureInfo.InvariantCulture);
            }

            if (string.IsNullOrWhiteSpace(seqName))
            {
                continue;
            }

            string quotedPkCol = SchemaTopologicalOrder.QuoteIdentifier(column.ColumnName);
            await using NpgsqlCommand maxCmd = pgConn.CreateCommand();
            maxCmd.Transaction = pgTx;
            maxCmd.CommandText = $"SELECT MAX({quotedPkCol}) FROM {qualifiedTable};";
            object? maxObj = await maxCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            long? liveMax = maxObj is null or DBNull
                ? null
                : Convert.ToInt64(maxObj, CultureInfo.InvariantCulture);

            long? effectiveHighWater = (liveMax, sqliteSequenceHighWaterMark) switch
            {
                (long a, long b) => Math.Max(a, b),
                (long a, null) => a,
                (null, long b) when b > 0 => b,
                _ => null,
            };

            if (dryRun)
            {
                // DryRun leaves target sequences untouched (setval is non-transactional in PostgreSQL).
                resetTo = effectiveHighWater ?? 1L;
            }
            else
            {
                await using NpgsqlCommand setvalCmd = pgConn.CreateCommand();
                setvalCmd.Transaction = pgTx;
                setvalCmd.CommandText = "SELECT setval(@seqName, @targetVal, @isCalled);";
                setvalCmd.Parameters.AddWithValue("@seqName", seqName);
                setvalCmd.Parameters.AddWithValue("@targetVal", effectiveHighWater ?? 1L);
                setvalCmd.Parameters.AddWithValue("@isCalled", effectiveHighWater.HasValue);
                object? setvalObj = await setvalCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                resetTo = Convert.ToInt64(setvalObj, CultureInfo.InvariantCulture);
            }
        }

        return resetTo;
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Only called with constant SQL or EF-metadata-validated quoted identifiers.")]
    private static async Task ExecutePostgresNonQueryAsync(
        NpgsqlConnection pgConn,
        NpgsqlTransaction pgTx,
        string sql,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = pgConn.CreateCommand();
        command.Transaction = pgTx;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static void ValidateTableIdentifier(string tableName, IReadOnlySet<string> allowedTables)
    {
        if (!allowedTables.Contains(tableName))
        {
            throw new InvalidOperationException($"Table '{tableName}' is not present in the EF Core model.");
        }
    }

    private static void ValidateColumnIdentifier(string columnName, IReadOnlySet<string> allowedColumns)
    {
        if (!allowedColumns.Contains(columnName))
        {
            throw new InvalidOperationException($"Column '{columnName}' is not present in the EF Core model.");
        }
    }

    private static MigrationExecutionResult FailureResult(bool wasDryRun, IReadOnlyList<string> errors) =>
        new(
            Succeeded: false,
            WasDryRun: wasDryRun,
            TablesCopied: 0,
            TotalRowsCopied: 0,
            SequencesSynchronized: 0,
            TableSummaries: [],
            Errors: errors);

    private static string SanitizeExceptionMessage(Exception ex) => ex switch
    {
        PostgresException pgEx =>
            $"PostgreSQL error {pgEx.SqlState} on table '{pgEx.TableName ?? "unknown"}' " +
            $"(constraint '{pgEx.ConstraintName ?? "none"}', column '{pgEx.ColumnName ?? "none"}').",
        SqliteException sqliteEx =>
            $"SQLite error {sqliteEx.SqliteErrorCode} (extended {sqliteEx.SqliteExtendedErrorCode}).",
        NpgsqlException npgEx =>
            $"PostgreSQL connection or execution failure ({npgEx.SqlState ?? "unknown"}).",
        InvalidOperationException or ArgumentException =>
            $"{ex.GetType().Name}: {ex.Message}",
        _ => $"{ex.GetType().Name} occurred during migration.",
    };

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Starting SQLite to PostgreSQL migration (DryRun={DryRun}, TruncateTarget={TruncateTarget}, BatchSize={BatchSize}, TableCount={TableCount}).")]
    private static partial void LogMigrationStarted(
        ILogger logger,
        bool dryRun,
        bool truncateTarget,
        int batchSize,
        int tableCount);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Pre-flight checks passed for {TableCount} domain tables.")]
    private static partial void LogPreflightPassed(
        ILogger logger,
        int tableCount);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Copied table {TableName}: {RowsCopied} row(s).")]
    private static partial void LogTableCopied(
        ILogger logger,
        string tableName,
        long rowsCopied);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Completed migration (DryRun={DryRun}, TablesCopied={TablesCopied}, TotalRowsCopied={TotalRowsCopied}, SequencesSynchronized={SequencesSynchronized}).")]
    private static partial void LogMigrationCompleted(
        ILogger logger,
        bool dryRun,
        int tablesCopied,
        long totalRowsCopied,
        int sequencesSynchronized);

    private sealed record PostgresTableColumnInfo(
        HashSet<string> Columns,
        bool HasIdentityColumn);

    private sealed class CompositeRowKey : IEquatable<CompositeRowKey>
    {
        private readonly object[] _values;
        private readonly int _hashCode;

        public CompositeRowKey(object[] values)
        {
            _values = values;
            HashCode hash = new();
            for (int i = 0; i < values.Length; i++)
            {
                hash.Add(values[i]);
            }

            _hashCode = hash.ToHashCode();
        }

        public bool Equals(CompositeRowKey? other)
        {
            if (other is null || _values.Length != other._values.Length)
            {
                return false;
            }

            for (int i = 0; i < _values.Length; i++)
            {
                if (!Equals(_values[i], other._values[i]))
                {
                    return false;
                }
            }

            return true;
        }

        public override bool Equals(object? obj) => Equals(obj as CompositeRowKey);

        public override int GetHashCode() => _hashCode;
    }
}
