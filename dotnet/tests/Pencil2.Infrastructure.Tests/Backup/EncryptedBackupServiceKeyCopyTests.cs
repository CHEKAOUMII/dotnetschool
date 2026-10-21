using System.IO;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Pencil2.Infrastructure.Backup;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Backup;

/// <summary>H8: every backup carries its own copy of keys.json, and rotation removes it.</summary>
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
            byte[] key = RandomNumberGenerator.GetBytes(32);
            string dbPath = Path.Combine(dir, "pencil2.db");
            await using (SqliteConnection connection = SqliteConnectionFactory.Create(dbPath))
            {
                await SqliteConnectionFactory.ApplyKeyAndPragmasAsync(connection, key);
                await using SqliteCommand command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE probe (id INTEGER PRIMARY KEY);";
                await command.ExecuteNonQueryAsync();
            }

            string keysPath = Path.Combine(dir, "keys.json");
            await File.WriteAllTextAsync(keysPath, "{\"version\":1}");
            var clock = new FakeClock();
            var service = new EncryptedBackupService(
                dbPath, dir, () => (byte[])key.Clone(), new BackupOptions { KeepCount = 1 }, clock, keysPath);

            BackupManifest first = await service.CreateBackupAsync();
            string backupDir = Path.Combine(dir, "backups");
            string firstKeys = Path.Combine(backupDir, first.FileName + ".keys.json");
            Assert.True(File.Exists(firstKeys));
            Assert.Equal("{\"version\":1}", await File.ReadAllTextAsync(firstKeys));

            clock.Advance(TimeSpan.FromSeconds(1));
            BackupManifest second = await service.CreateBackupAsync();
            string secondKeys = Path.Combine(backupDir, second.FileName + ".keys.json");
            Assert.True(File.Exists(secondKeys));
            Assert.Equal("{\"version\":1}", await File.ReadAllTextAsync(secondKeys));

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
}
