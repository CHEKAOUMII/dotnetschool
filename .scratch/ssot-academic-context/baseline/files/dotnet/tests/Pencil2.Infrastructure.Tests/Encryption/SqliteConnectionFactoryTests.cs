using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Encryption;

/// <summary>M: probe connections must not stay pooled; rekey folds the WAL first.</summary>
public sealed class SqliteConnectionFactoryTests
{
    private static string TempDb() =>
        Path.Combine(Path.GetTempPath(), "pencil2-factory-" + Guid.NewGuid().ToString("N") + ".db");

    private static async Task CreateAsync(string dbPath, byte[] key)
    {
        await using SqliteConnection connection = SqliteConnectionFactory.Create(dbPath);
        await SqliteConnectionFactory.ApplyKeyAndPragmasAsync(connection, key);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE probe (id INTEGER PRIMARY KEY, value TEXT);";
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> CountAsync(string dbPath, byte[] key)
    {
        await using SqliteConnection connection = SqliteConnectionFactory.Create(dbPath);
        await SqliteConnectionFactory.ApplyKeyAndPragmasAsync(connection, key);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM probe;";
        return Convert.ToInt64(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task TryValidateKeyLeavesNoPooledHandleBehind()
    {
        string dbPath = TempDb();
        byte[] key = RandomNumberGenerator.GetBytes(32);
        try
        {
            await CreateAsync(dbPath, key);
            TestDb.ClearPool(dbPath);

            Assert.True(SqliteConnectionFactory.TryValidateKey(dbPath, key));
            Assert.False(SqliteConnectionFactory.TryValidateKey(
                dbPath, RandomNumberGenerator.GetBytes(32)));

            // A pooled probe connection would keep the file locked on Windows.
            File.Delete(dbPath);
            Assert.False(File.Exists(dbPath));
        }
        finally
        {
            TestDb.ClearPool(dbPath);
            if (File.Exists(dbPath))
            {
                File.Delete(dbPath);
            }
        }
    }

    [Fact]
    public async Task RekeyCheckpointsTheWalSoCommittedRowsSurvive()
    {
        string dbPath = TempDb();
        byte[] oldKey = RandomNumberGenerator.GetBytes(32);
        byte[] newKey = RandomNumberGenerator.GetBytes(32);
        try
        {
            await CreateAsync(dbPath, oldKey);
            await using (SqliteConnection connection = SqliteConnectionFactory.Create(dbPath))
            {
                await SqliteConnectionFactory.ApplyKeyAndPragmasAsync(connection, oldKey);
                await using SqliteCommand insert = connection.CreateCommand();
                insert.CommandText = "INSERT INTO probe (value) VALUES ('wal-row');";
                await insert.ExecuteNonQueryAsync();
            }

            // Leave the row in the WAL; the rekey must checkpoint it first.
            SqliteConnectionFactory.Rekey(dbPath, oldKey, newKey);

            Assert.True(SqliteConnectionFactory.TryValidateKey(dbPath, newKey));
            Assert.False(SqliteConnectionFactory.TryValidateKey(dbPath, oldKey));
            Assert.Equal(1, await CountAsync(dbPath, newKey));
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
}
