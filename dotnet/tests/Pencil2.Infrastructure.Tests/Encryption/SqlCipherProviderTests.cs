using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Encryption;

public sealed class SqlCipherProviderTests
{
    [Fact]
    public void CipherVersionIsReported()
    {
        SqliteConnectionFactory.EnsureInitialized();
        using SqliteConnection connection = SqliteConnectionFactory.Create(":memory:");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "PRAGMA cipher_version;";
        string? version = Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        Assert.False(string.IsNullOrEmpty(version));
    }

    [Fact]
    public void EncryptedFileRoundTripRequiresKey()
    {
        SqliteConnectionFactory.EnsureInitialized();
        byte[] key = RandomNumberGenerator.GetBytes(32);
        byte[] wrongKey = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), "pencil2-cipher-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            using (SqliteConnection connection = SqliteConnectionFactory.Create(dbPath))
            {
                SqliteConnectionFactory.ApplyKeyAndPragmas(connection, key);
                using SqliteCommand command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE probe (id INTEGER PRIMARY KEY, name TEXT); INSERT INTO probe (name) VALUES ('ok');";
                command.ExecuteNonQuery();
            }

            using (SqliteConnection connection = SqliteConnectionFactory.Create(dbPath))
            {
                SqliteConnectionFactory.ApplyKeyAndPragmas(connection, key);
                using SqliteCommand command = connection.CreateCommand();
                command.CommandText = "SELECT name FROM probe;";
                string? name = Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture);
                Assert.Equal("ok", name);
            }

            // Pooled connections retain their key: purge so the wrong key is really tried.
            SqliteConnection.ClearAllPools();
            using (SqliteConnection connection = SqliteConnectionFactory.Create(dbPath))
            {
                Assert.Throws<SqliteException>(() => SqliteConnectionFactory.ApplyKeyAndPragmas(connection, wrongKey));
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            string[] suffixes = ["", "-wal", "-shm", "-journal"];
            foreach (string suffix in suffixes)
            {
                string path = dbPath + suffix;
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
        }
    }
}
