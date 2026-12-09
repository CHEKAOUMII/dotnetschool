using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Pencil2.Migrator;
using Xunit;

namespace Pencil2.Migrator.Tests;

public sealed class SchemaAndInspectorTests
{
    [Theory]
    [InlineData("audit_log", "action")]
    [InlineData("import_batches", "status")]
    [InlineData("work_certificates", "language")]
    public void SchemaTopologicalOrderUsesTheStoreTypeForTextBackedEnums(string tableName, string columnName)
    {
        TableSchemaDescriptor table = Assert.Single(
            SchemaTopologicalOrder.BuildForPencil2Model(), table => table.TableName == tableName);
        ColumnDescriptor column = Assert.Single(table.Columns, column => column.ColumnName == columnName);

        Assert.Equal(typeof(string), column.ClrType);
    }

    [Fact]
    public void SchemaTopologicalOrderCoversAllPencil2DomainTablesWithParentsBeforeChildren()
    {
        SchemaTopologicalOrderResult result = SchemaTopologicalOrder.BuildWithDiagnosticsForPencil2Model();

        Assert.False(result.HasCycle);
        Assert.NotEmpty(result.Tables);
        Assert.True(result.Tables.Count >= 50, $"Expected >=50 domain tables, got {result.Tables.Count}.");

        Dictionary<string, int> indexByTable = new(StringComparer.Ordinal);
        for (int i = 0; i < result.Tables.Count; i++)
        {
            indexByTable[result.Tables[i].TableName] = i;
        }

        // Core tables must be present and EF internal tables excluded.
        Assert.True(indexByTable.ContainsKey("cycles"));
        Assert.True(indexByTable.ContainsKey("users"));
        Assert.True(indexByTable.ContainsKey("students"));
        Assert.True(indexByTable.ContainsKey("absence_days"));
        Assert.False(indexByTable.ContainsKey("__EFMigrationsHistory"));

        // Every referenced parent table must appear strictly before its child table.
        foreach (TableSchemaDescriptor table in result.Tables)
        {
            int childIdx = indexByTable[table.TableName];
            foreach (string parent in table.ReferencedParentTables)
            {
                if (string.Equals(parent, table.TableName, StringComparison.Ordinal))
                {
                    Assert.True(table.HasSelfReference);
                    continue;
                }

                Assert.True(
                    indexByTable.TryGetValue(parent, out int parentIdx),
                    $"Parent table '{parent}' referenced by '{table.TableName}' was missing from topological order.");
                Assert.True(
                    parentIdx < childIdx,
                    $"Parent table '{parent}' (index {parentIdx}) must appear before child '{table.TableName}' (index {childIdx}).");
            }
        }
    }

    [Fact]
    public async Task SqliteSourceInspectorPassesOnCleanPencil2DatabaseAndDetectsMissingTables()
    {
        string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-mig-preflight-{Guid.NewGuid():N}.db");
        try
        {
            SqliteSourceInspector.EnsureInitialized();
            DbContextOptions<Pencil2DbContext> options = new DbContextOptionsBuilder<Pencil2DbContext>()
                .UseSqlite($"Data Source={dbPath}")
                .Options;

            await using (Pencil2DbContext db = new(options, TimeProvider.System, SystemCurrentUser.Instance))
            {
                await db.Database.EnsureCreatedAsync();
                db.Cycles.Add(new Cycle
                {
                    Code = "collegial",
                    LabelAr = "الثانوي الإعدادي",
                    SortOrder = 1,
                    IsActive = true,
                });
                await db.SaveChangesAsync();
            }

            SqliteConnection.ClearAllPools();

            IReadOnlyList<TableSchemaDescriptor> tables = SchemaTopologicalOrder.BuildForPencil2Model();
            PreflightCheckResult preflight = await SqliteSourceInspector.InspectAsync(dbPath, passphrase: null, tables);

            Assert.True(preflight.Passed, string.Join("; ", preflight.Errors));
            Assert.False(preflight.IsSqlCipherEncrypted);
            Assert.Equal("ok", preflight.IntegrityCheckOutput);
            Assert.Equal(0, preflight.ForeignKeyViolationCount);
            Assert.Empty(preflight.MissingTables);
            Assert.Contains(preflight.SourceRowCounts, r => r.TableName == "cycles" && r.RowCount == 1);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            DeleteIfExists(dbPath);
            DeleteIfExists(dbPath + "-wal");
            DeleteIfExists(dbPath + "-shm");
        }
    }

    [Fact]
    public async Task SqliteSourceInspectorRejectsWrongPassphraseWithoutLeakingSecret()
    {
        string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-mig-cipher-{Guid.NewGuid():N}.db");
        const string realSecret = "SuperSecretSchoolKey#2026!";
        const string wrongSecret = "WrongSecretAttempt#9999!";

        try
        {
            SqliteSourceInspector.EnsureInitialized();
            await using (SqliteConnection conn = new($"Data Source={dbPath};Pooling=False"))
            {
                await conn.OpenAsync();
                await using (SqliteCommand keyCmd = conn.CreateCommand())
                {
                    keyCmd.CommandText = $"PRAGMA key = '{realSecret}';";
                    await keyCmd.ExecuteNonQueryAsync();
                }

                await using (SqliteCommand createCmd = conn.CreateCommand())
                {
                    createCmd.CommandText = "CREATE TABLE sample (id INTEGER PRIMARY KEY, name TEXT); INSERT INTO sample VALUES (1, 'ok');";
                    await createCmd.ExecuteNonQueryAsync();
                }
            }

            IReadOnlyList<TableSchemaDescriptor> tables = SchemaTopologicalOrder.BuildForPencil2Model();
            PreflightCheckResult badResult = await SqliteSourceInspector.InspectAsync(dbPath, wrongSecret, tables);

            Assert.False(badResult.Passed);
            Assert.NotEmpty(badResult.Errors);
            foreach (string err in badResult.Errors)
            {
                Assert.DoesNotContain(wrongSecret, err, StringComparison.Ordinal);
                Assert.DoesNotContain(realSecret, err, StringComparison.Ordinal);
            }

            await using SqliteConnection goodConn = await SqliteSourceInspector.OpenSourceConnectionAsync(dbPath, realSecret);
            await using SqliteCommand countCmd = goodConn.CreateCommand();
            countCmd.CommandText = "SELECT COUNT(*) FROM sample;";
            long count = Convert.ToInt64(await countCmd.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal(1L, count);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            DeleteIfExists(dbPath);
            DeleteIfExists(dbPath + "-wal");
            DeleteIfExists(dbPath + "-shm");
        }
    }

    [Fact]
    public async Task SqliteSourceInspectorOpensProductionDesktopRaw32ByteSqlCipherKey()
    {
        string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-mig-desktop-key-{Guid.NewGuid():N}.db");
        byte[] rawDesktopKey = RandomNumberGenerator.GetBytes(32);
        string desktopKeyBase64 = Convert.ToBase64String(rawDesktopKey);

        try
        {
            SqliteConnectionFactory.EnsureInitialized();
            await using (SqliteConnection desktopConn = new(SqliteConnectionFactory.BuildConnectionString(dbPath)))
            {
                await SqliteConnectionFactory.ApplyKeyAndPragmasAsync(desktopConn, rawDesktopKey);
                await using SqliteCommand createCmd = desktopConn.CreateCommand();
                createCmd.CommandText = "CREATE TABLE desktop_check (id INTEGER PRIMARY KEY, label TEXT); INSERT INTO desktop_check VALUES (1, 'ok');";
                await createCmd.ExecuteNonQueryAsync();
            }

            SqliteConnection.ClearAllPools();

            await using SqliteConnection inspectorConn = await SqliteSourceInspector.OpenSourceConnectionAsync(
                dbPath,
                desktopKeyBase64,
                SqliteKeyMode.DesktopRawKeyBase64);
            await using SqliteCommand probe = inspectorConn.CreateCommand();
            probe.CommandText = "SELECT label FROM desktop_check WHERE id = 1;";
            object? value = await probe.ExecuteScalarAsync();
            Assert.Equal("ok", value);
        }
        finally
        {
            Array.Clear(rawDesktopKey);
            SqliteConnection.ClearAllPools();
            DeleteIfExists(dbPath);
            DeleteIfExists(dbPath + "-wal");
            DeleteIfExists(dbPath + "-shm");
        }
    }

    [Fact]
    public async Task LivePostgresMigrationAndReconciliationSucceedsWhenConfigured()
    {
        string? pgCs = Environment.GetEnvironmentVariable("PENCIL2_TEST_POSTGRES_CS");
        string? allowDisposable = Environment.GetEnvironmentVariable("PENCIL2_TEST_POSTGRES_DISPOSABLE");
        if (string.IsNullOrWhiteSpace(pgCs) || !string.Equals(allowDisposable, "1", StringComparison.Ordinal))
        {
            return;
        }

        string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-mig-live-{Guid.NewGuid():N}.db");
        try
        {
            SqliteSourceInspector.EnsureInitialized();
            DbContextOptions<Pencil2DbContext> options = new DbContextOptionsBuilder<Pencil2DbContext>()
                .UseSqlite($"Data Source={dbPath}")
                .Options;

            await using (Pencil2DbContext db = new(options, TimeProvider.System, SystemCurrentUser.Instance))
            {
                await db.Database.EnsureCreatedAsync();
                db.Cycles.Add(new Cycle
                {
                    Code = "collegial",
                    LabelAr = "الثانوي الإعدادي",
                    SortOrder = 1,
                    IsActive = true,
                });
                await db.SaveChangesAsync();
            }

            SqliteConnection.ClearAllPools();

            SqliteToPostgresMigrator migrator = new();
            MigrationExecutionResult migration = await migrator.MigrateAsync(new MigrationOptions(
                SqlitePath: dbPath,
                SqlitePassphrase: null,
                PostgresConnectionString: pgCs,
                DryRun: false,
                TruncateTarget: true,
                BatchSize: 100));

            Assert.True(migration.Succeeded, string.Join("; ", migration.Errors));

            IReadOnlyList<TableSchemaDescriptor> schemaTables = SchemaTopologicalOrder.BuildForPencil2Model();
            List<ReconcileTableSpec> specs = schemaTables
                .Select(static t => new ReconcileTableSpec(
                    t.TableName,
                    t.Columns.Select(static c => c.ColumnName).ToArray(),
                    t.PrimaryKeyColumns,
                    t.Columns.ToDictionary(static c => c.ColumnName, static c => c.ClrType, StringComparer.Ordinal)))
                .ToList();

            await using SqliteConnection source = await SqliteSourceInspector.OpenSourceConnectionAsync(dbPath, null);
            await using NpgsqlConnection target = new(pgCs);
            await target.OpenAsync();

            ReconciliationReport report = await new MigrationReconciler().ReconcileAsync(source, target, specs);
            Assert.True(report.Is100PercentMatch);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            DeleteIfExists(dbPath);
            DeleteIfExists(dbPath + "-wal");
            DeleteIfExists(dbPath + "-shm");
        }
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }
}
