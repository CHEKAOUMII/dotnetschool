using System;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Encryption;

/// <summary>R4: key bytes go through the span API and are zeroed after use.</summary>
public sealed class KeyHygieneTests
{
    private static string TempDb() =>
        Path.Combine(Path.GetTempPath(), "pencil2-keyhygiene-" + Guid.NewGuid().ToString("N") + ".db");

    [Fact]
    public async Task KeyProviderBufferIsZeroedAfterTheConnectionOpens()
    {
        string dbPath = TempDb();
        byte[] key = RandomNumberGenerator.GetBytes(32);
        byte[]? handedOut = null;
        try
        {
            var interceptor = new SqlitePragmaInterceptor(
                () => handedOut = (byte[])key.Clone(),
                encryptionEnabled: true);

            var options = new DbContextOptionsBuilder<Pencil2DbContext>()
                .UseSqlite(SqliteConnectionFactory.BuildConnectionString(dbPath))
                .AddInterceptors(interceptor)
                .Options;
            await using var context = new Pencil2DbContext(options);
            await context.Database.OpenConnectionAsync();

            Assert.NotNull(handedOut);
            Assert.All(handedOut, b => Assert.Equal(0, b));
        }
        finally
        {
            TestDb.ClearPool(dbPath);
            foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
            {
                if (File.Exists(dbPath + suffix))
                {
                    File.Delete(dbPath + suffix);
                }
            }
        }
    }

    [Fact]
    public async Task KeyNeverAppearsInCommandText()
    {
        string dbPath = TempDb();
        byte[] key = RandomNumberGenerator.GetBytes(32);
        try
        {
            await using (var setup = SqliteConnectionFactory.Create(dbPath))
            {
                await SqliteConnectionFactory.ApplyKeyAndPragmasAsync(setup, key);
                await using var create = setup.CreateCommand();
                create.CommandText = "CREATE TABLE probe (id INTEGER PRIMARY KEY, name TEXT);";
                await create.ExecuteNonQueryAsync();
            }

            TestDb.ClearPool(dbPath);

            var capture = new SqlCapture();
            var options = new DbContextOptionsBuilder<Pencil2DbContext>()
                .UseSqlite(SqliteConnectionFactory.BuildConnectionString(dbPath))
                .AddInterceptors(
                    new SqlitePragmaInterceptor(() => (byte[])key.Clone(), encryptionEnabled: true),
                    capture)
                .Options;
            await using var context = new Pencil2DbContext(options);
            await context.Database.ExecuteSqlRawAsync("SELECT COUNT(*) FROM probe;");

            Assert.NotEmpty(capture.Commands);
            string joined = string.Join("\n", capture.Commands);
            Assert.DoesNotContain("PRAGMA key", joined, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("PRAGMA rekey", joined, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Convert.ToHexString(key), joined, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TestDb.ClearPool(dbPath);
            foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
            {
                if (File.Exists(dbPath + suffix))
                {
                    File.Delete(dbPath + suffix);
                }
            }
        }
    }

    [Fact]
    public async Task WrongKeyStillFailsThroughTheSpanPath()
    {
        string dbPath = TempDb();
        byte[] key = RandomNumberGenerator.GetBytes(32);
        byte[] wrong = RandomNumberGenerator.GetBytes(32);
        try
        {
            await using (var create = SqliteConnectionFactory.Create(dbPath))
            {
                await SqliteConnectionFactory.ApplyKeyAndPragmasAsync(create, key);
                await using var command = create.CreateCommand();
                command.CommandText = "CREATE TABLE probe (id INTEGER PRIMARY KEY);";
                await command.ExecuteNonQueryAsync();
            }

            TestDb.ClearPool(dbPath);
            await using var probe = SqliteConnectionFactory.Create(dbPath);
            Assert.ThrowsAny<Microsoft.Data.Sqlite.SqliteException>(
                () => SqliteConnectionFactory.ApplyKeyAndPragmas(probe, wrong));
        }
        finally
        {
            TestDb.ClearPool(dbPath);
            foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
            {
                if (File.Exists(dbPath + suffix))
                {
                    File.Delete(dbPath + suffix);
                }
            }
        }
    }

    private sealed class SqlCapture : DbCommandInterceptor
    {
        public System.Collections.Generic.List<string> Commands { get; } = new();

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Commands.Add(command.CommandText);
            return base.ReaderExecuting(command, eventData, result);
        }

        public override InterceptionResult<int> NonQueryExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            Commands.Add(command.CommandText);
            return base.NonQueryExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            System.Threading.CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
