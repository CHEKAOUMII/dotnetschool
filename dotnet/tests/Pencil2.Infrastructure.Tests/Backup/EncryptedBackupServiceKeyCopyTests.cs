using System.IO;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Pencil2.Infrastructure.Backup;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Backup;

/// <summary>H8/R4 + D-RF3: every backup carries a portable key sidecar, and rotation removes it.</summary>
public sealed class EncryptedBackupServiceKeyCopyTests
{
    private sealed class FakeClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 10, 20, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now += delta;
    }

    [Fact]
    public async Task BackupWritesKeyCopyBesideTheFileAndRotationRemovesIt()
    {
        string dir = Path.Combine(Path.GetTempPath(), "p2-backup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string dbPath = Path.Combine(dir, "pencil2.db");
            string keysPath = Path.Combine(dir, "keys.json");
            var keys = new DatabaseKeyManager(dir, dbPath: dbPath);
            keys.Initialize("Backup-passw0rd!");
            byte[] key = keys.UnlockWithDpapi();
            await using (SqliteConnection connection = SqliteConnectionFactory.Create(dbPath))
            {
                await SqliteConnectionFactory.ApplyKeyAndPragmasAsync(connection, key);
                await using SqliteCommand command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE probe (id INTEGER PRIMARY KEY);";
                await command.ExecuteNonQueryAsync();
            }

            var clock = new FakeClock();
            var service = new EncryptedBackupService(
                dbPath, dir, () => keys.UnlockWithDpapi(), new BackupOptions { KeepCount = 1 }, clock, keysPath);

            BackupManifest first = await service.CreateBackupAsync();
            string backupDir = Path.Combine(dir, "backups");
            string firstKeys = Path.Combine(backupDir, first.FileName + ".keys.json");
            Assert.True(File.Exists(firstKeys));
            AssertPortableSidecar(await File.ReadAllTextAsync(firstKeys));

            clock.Advance(TimeSpan.FromSeconds(1));
            BackupManifest second = await service.CreateBackupAsync();
            string secondKeys = Path.Combine(backupDir, second.FileName + ".keys.json");
            Assert.True(File.Exists(secondKeys));
            AssertPortableSidecar(await File.ReadAllTextAsync(secondKeys));

            // The rotated backup loses its key copy along with the .db file.
            Assert.False(File.Exists(firstKeys));
            Assert.False(File.Exists(Path.Combine(backupDir, first.FileName)));
        }
        finally
        {
            TestDb.ClearPoolsIn(dir);
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
                // best effort: SQLite may still hold a handle briefly
            }
        }
    }

    private static void AssertPortableSidecar(string json)
    {
        JsonObject root = JsonNode.Parse(json) as JsonObject
            ?? throw new Xunit.Sdk.XunitException("sidecar is not a JSON object");
        Assert.NotNull(root["DpapiWrappedKey"]);
        Assert.NotNull(root["Recovery"]);
        Assert.Null(root["Password"]);
    }
}
