using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Pencil2.Infrastructure.Encryption;

SqliteConnectionFactory.EnsureInitialized();
string root = Path.Combine(Path.GetTempPath(), "pencil2-navigation-diagnostic-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
byte[] key = RandomNumberGenerator.GetBytes(32);
foreach (bool encrypted in new[] { false, true })
{
    string db = Path.Combine(root, encrypted ? "encrypted.db" : "plaintext.db");
    using (var connection = SqliteConnectionFactory.Create(db))
    {
        SqliteConnectionFactory.ApplyKeyAndPragmas(connection, encrypted ? key : null);
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE fixture(id INTEGER PRIMARY KEY, value TEXT); INSERT INTO fixture(value) VALUES ('fixture');";
        command.ExecuteNonQuery();
    }
    for (int pass = 1; pass <= 3; pass++)
    {
        var watch = Stopwatch.StartNew();
        int synchronousCompletions = 0;
        for (int n = 0; n < 20; n++)
        {
            using var connection = SqliteConnectionFactory.Create(db);
            Task setup = SqliteConnectionFactory.ApplyKeyAndPragmasAsync(connection, encrypted ? key : null);
            if (setup.IsCompleted) synchronousCompletions++;
            await setup;
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM fixture";
            await command.ExecuteScalarAsync();
        }
        Console.WriteLine($"encrypted={encrypted}, pass={pass}, repeated_opens=20, elapsed_ms={watch.Elapsed.TotalMilliseconds:F1}, synchronous_setups={synchronousCompletions}/20");
    }
    using (var connection = SqliteConnectionFactory.Create(db))
    {
        SqliteConnectionFactory.ApplyKeyAndPragmas(connection, encrypted ? key : null);
        var watch = Stopwatch.StartNew();
        for (int n = 0; n < 20; n++)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM fixture";
            await command.ExecuteScalarAsync();
        }
        Console.WriteLine($"encrypted={encrypted}, retained_connection_queries=20, elapsed_ms={watch.Elapsed.TotalMilliseconds:F1}");
    }
}
SqliteConnection.ClearAllPools();
CryptographicOperations.ZeroMemory(key);
Directory.Delete(root, recursive: true);
