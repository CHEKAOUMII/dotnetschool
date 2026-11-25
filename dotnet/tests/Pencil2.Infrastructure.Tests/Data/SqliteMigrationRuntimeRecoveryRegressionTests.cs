using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class SqliteMigrationRuntimeRecoveryRegressionTests
{
    private const string Migration0025 = "20261116223000_0025_SchemaDriftAndUniqueIndexesRevised";
    private const string Migration0026 = "20261116223500_0026_CompositeAnnualForeignKeysRevised";
    private const string Migration0027 = "20261120193854_0027_ResultsManagementPages";

    [Theory]
    [InlineData(false, SqliteMigrationLockState.Occupied)]
    [InlineData(true, SqliteMigrationLockState.Unknown)]
    public async Task MigrationRunnerRejectsAnOccupiedOrUnknownLockPromptlyWithoutClearingIt(
        bool malformed,
        SqliteMigrationLockState expectedState)
    {
        string dbPath = CreatePath("lock");
        byte[] key = RandomNumberGenerator.GetBytes(32);
        var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), encryptionEnabled: true);
        try
        {
            await using (Pencil2DbContext setup = factory.CreateDbContext())
            {
                await setup.GetService<IMigrator>().MigrateAsync(Migration0025);
                await setup.Database.ExecuteSqlRawAsync(
                    """
                    DROP TABLE IF EXISTS "__EFMigrationsLock";
                    CREATE TABLE "__EFMigrationsLock" ("Mystery" TEXT);
                    INSERT INTO "__EFMigrationsLock" ("Mystery") VALUES ('unknown');
                    """);

                if (!malformed)
                {
                    await setup.Database.ExecuteSqlRawAsync(
                        """
                        DROP TABLE "__EFMigrationsLock";
                        CREATE TABLE "__EFMigrationsLock" (
                            "Id" INTEGER NOT NULL CONSTRAINT "PK___EFMigrationsLock" PRIMARY KEY,
                            "Timestamp" TEXT NOT NULL
                        );
                        INSERT INTO "__EFMigrationsLock" ("Id", "Timestamp")
                        VALUES (1, '2026-11-25T00:00:00+00:00');
                        """);
                }
            }

            await using Pencil2DbContext db = factory.CreateDbContext();
            await db.Database.OpenConnectionAsync();
            DbConnection connection = db.Database.GetDbConnection();
            var stopwatch = Stopwatch.StartNew();

            SqliteMigrationLockException failure =
                await Assert.ThrowsAsync<SqliteMigrationLockException>(() => SqliteMigrationRunner.MigrateAsync(db));

            stopwatch.Stop();
            Assert.Equal(expectedState, failure.State);
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), stopwatch.Elapsed.ToString());
            Assert.Equal(ConnectionState.Open, connection.State);
            Assert.Equal(1L, await ScalarAsync(connection, "PRAGMA foreign_keys;"));

            string unchangedSql = malformed
                ? """SELECT COUNT(*) FROM "__EFMigrationsLock" WHERE "Mystery" = 'unknown';"""
                : """SELECT COUNT(*) FROM "__EFMigrationsLock" WHERE "Id" = 1;""";
            Assert.Equal(1L, await ScalarAsync(connection, unchangedSql));
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task ControlledDowngradeRestoresForeignKeysAfterInjectedFailure()
    {
        string dbPath = CreatePath("downgrade");
        byte[] key = RandomNumberGenerator.GetBytes(32);
        var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), encryptionEnabled: true);
        try
        {
            await using (Pencil2DbContext setup = factory.CreateDbContext())
            {
                await setup.GetService<IMigrator>().MigrateAsync(Migration0026);
            }

            var interceptor = new FailOnFinalForeignKeyCheckInterceptor();
            await using Pencil2DbContext db = CreateInterceptedContext(dbPath, key, interceptor);
            await db.Database.OpenConnectionAsync();
            DbConnection connection = db.Database.GetDbConnection();

            InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(
                () => SqliteMigrationRunner.MigrateToAsync(db, Migration0025));

            Assert.True(interceptor.Triggered);
            Assert.Contains("Injected downgrade failure", failure.Message, StringComparison.Ordinal);
            Assert.Same(connection, db.Database.GetDbConnection());
            Assert.Equal(ConnectionState.Open, connection.State);
            Assert.Equal(1L, await ScalarAsync(connection, "PRAGMA foreign_keys;"));
            Assert.Contains(Migration0026, await db.Database.GetAppliedMigrationsAsync());
            Assert.Contains(Migration0027, await db.Database.GetPendingMigrationsAsync());
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    private static Pencil2DbContext CreateInterceptedContext(
        string dbPath,
        byte[] key,
        params IInterceptor[] interceptors)
    {
        SqliteConnectionFactory.AssertCipherProvider();
        var all = new List<IInterceptor>
        {
            new SqlitePragmaInterceptor(() => (byte[])key.Clone(), encryptionEnabled: true),
        };
        all.AddRange(interceptors);
        var options = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite(SqliteConnectionFactory.BuildConnectionString(dbPath))
            .AddInterceptors(all)
            .Options;
        return new Pencil2DbContext(options);
    }

    private static async Task<object?> ScalarAsync(DbConnection connection, string sql)
    {
        await using DbCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync();
    }

    private static string CreatePath(string label) =>
        Path.Combine(Path.GetTempPath(), $"pencil2-runtime-{label}-{Guid.NewGuid():N}.db");

    private static void DeleteDatabase(string dbPath)
    {
        TestDb.ClearPool(dbPath);
        foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
        {
            string path = dbPath + suffix;
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    private sealed class FailOnFinalForeignKeyCheckInterceptor : DbCommandInterceptor
    {
        public bool Triggered { get; private set; }

        private void Fail(DbCommand command)
        {
            if (!Triggered
                && command.CommandText.Contains("pragma_foreign_key_check", StringComparison.OrdinalIgnoreCase))
            {
                Triggered = true;
                throw new InvalidOperationException("Injected downgrade failure before final foreign key check.");
            }
        }

        public override InterceptionResult<int> NonQueryExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result)
        {
            Fail(command);
            return base.NonQueryExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            Fail(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            Fail(command);
            return base.ReaderExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Fail(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
