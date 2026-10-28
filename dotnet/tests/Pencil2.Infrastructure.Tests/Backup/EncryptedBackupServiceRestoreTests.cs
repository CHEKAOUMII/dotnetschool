using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Pencil2.Infrastructure.Backup;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Backup;

/// <summary>Task 5: a rotated key must not orphan older backups.</summary>
public sealed class EncryptedBackupServiceRestoreTests
{
    private static string NewDataDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "p2-restore-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void CreateDatabase(string dbPath, byte[] key, string? schemaMigration = null)
    {
        using SqliteConnection connection = SqliteConnectionFactory.Create(dbPath);
        SqliteConnectionFactory.ApplyKeyAndPragmas(connection, key);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE probe (id INTEGER PRIMARY KEY); INSERT INTO probe (id) VALUES (1);";
        command.ExecuteNonQuery();

        if (schemaMigration is not null)
        {
            command.CommandText =
                "CREATE TABLE __EFMigrationsHistory (MigrationId TEXT NOT NULL PRIMARY KEY, ProductVersion TEXT NOT NULL);" +
                $"INSERT INTO __EFMigrationsHistory VALUES ('{schemaMigration}', '10.0.0');";
            command.ExecuteNonQuery();
        }
    }

    private static int CountRows(string dbPath, byte[] key)
    {
        using SqliteConnection connection = SqliteConnectionFactory.Create(dbPath);
        SqliteConnectionFactory.ApplyKeyAndPragmas(connection, key);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM probe;";
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static void Cleanup(string dir)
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

    [Fact]
    public async Task BackupMadeBeforeRotationRestoresAndOpensWithTheCurrentKey()
    {
        string dir = NewDataDir();
        string dbPath = Path.Combine(dir, "pencil2.db");
        try
        {
            string keyFilePath = Path.Combine(dir, "keys.json");
            var keys = new DatabaseKeyManager(dir, dbPath: dbPath);
            keys.Initialize("Old-passw0rd!");
            byte[] oldKey = keys.UnlockWithDpapi();
            CreateDatabase(dbPath, oldKey);

            var beforeRotation = new EncryptedBackupService(
                dbPath, dir, () => (byte[])oldKey.Clone(), keyFilePath: keyFilePath);
            BackupManifest backup = await beforeRotation.CreateBackupAsync();
            string backupPath = Path.Combine(dir, "backups", backup.FileName);

            // The password change rotates the live DB key; the backup keeps the
            // old key and the keys.json copy captured at backup time.
            keys.ChangePassword(oldKey, "New-passw0rd!");
            byte[] newKey = keys.UnlockWithPassword("New-passw0rd!");

            var afterRotation = new EncryptedBackupService(
                dbPath, dir, () => (byte[])newKey.Clone(), keyFilePath: keyFilePath);
            BackupValidationResult validation = await afterRotation.ValidateBackupAsync(backupPath);
            Assert.True(validation.IsValid, validation.Error);

            await afterRotation.RestoreBackupAsync(backupPath);

            Assert.True(SqliteConnectionFactory.TryValidateKey(dbPath, newKey));
            Assert.False(SqliteConnectionFactory.TryValidateKey(dbPath, oldKey));
            Assert.Equal(1, CountRows(dbPath, newKey));
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [Fact]
    public async Task RestoreRefusesABackupFromANewerSchema()
    {
        string dir = NewDataDir();
        string dbPath = Path.Combine(dir, "pencil2.db");
        try
        {
            byte[] key = RandomNumberGenerator.GetBytes(32);
            CreateDatabase(dbPath, key, schemaMigration: "20990101000000_Future");
            var service = new EncryptedBackupService(dbPath, dir, () => (byte[])key.Clone());
            BackupManifest backup = await service.CreateBackupAsync();
            string backupPath = Path.Combine(dir, "backups", backup.FileName);

            BackupValidationResult validation = await service.ValidateBackupAsync(backupPath);

            Assert.False(validation.IsValid);
            Assert.Contains("newer", validation.Error, StringComparison.OrdinalIgnoreCase);
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.RestoreBackupAsync(backupPath));
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [Fact]
    public async Task RestoreRefusesABackupWithAnUnknownOlderDatedMigration()
    {
        string dir = NewDataDir();
        string dbPath = Path.Combine(dir, "pencil2.db");
        try
        {
            byte[] key = RandomNumberGenerator.GetBytes(32);
            CreateDatabase(dbPath, key, schemaMigration: "20000101000000_Unknown");
            var service = new EncryptedBackupService(dbPath, dir, () => (byte[])key.Clone());
            BackupManifest backup = await service.CreateBackupAsync();
            string backupPath = Path.Combine(dir, "backups", backup.FileName);

            BackupValidationResult validation = await service.ValidateBackupAsync(backupPath);

            Assert.False(validation.IsValid);
            Assert.Contains("unknown", validation.Error, StringComparison.OrdinalIgnoreCase);
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.RestoreBackupAsync(backupPath));
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [Fact]
    public async Task TamperedSidecarIsRefusedCleanly()
    {
        string dir = NewDataDir();
        string dbPath = Path.Combine(dir, "pencil2.db");
        try
        {
            string keyFilePath = Path.Combine(dir, "keys.json");
            var keys = new DatabaseKeyManager(dir, dbPath: dbPath);
            keys.Initialize("Old-passw0rd!");
            byte[] oldKey = keys.UnlockWithDpapi();
            CreateDatabase(dbPath, oldKey);

            var beforeRotation = new EncryptedBackupService(
                dbPath, dir, () => (byte[])oldKey.Clone(), keyFilePath: keyFilePath);
            BackupManifest backup = await beforeRotation.CreateBackupAsync();
            string backupPath = Path.Combine(dir, "backups", backup.FileName);

            keys.ChangePassword(oldKey, "New-passw0rd!");
            byte[] newKey = keys.UnlockWithPassword("New-passw0rd!");

            var afterRotation = new EncryptedBackupService(
                dbPath, dir, () => (byte[])newKey.Clone(), keyFilePath: keyFilePath);

            // The intact sidecar is what makes the pre-rotation backup usable.
            BackupValidationResult intact = await afterRotation.ValidateBackupAsync(backupPath);
            Assert.True(intact.IsValid, intact.Error);

            // Truncated/tampered sidecar: valid JSON shape, unusable slots.
            await File.WriteAllTextAsync(backupPath + ".keys.json", "{\"Version\":2}");
            BackupValidationResult validation = await afterRotation.ValidateBackupAsync(backupPath);

            Assert.False(validation.IsValid);
            Assert.NotNull(validation.Error);
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => afterRotation.RestoreBackupAsync(backupPath));
        }
        finally
        {
            Cleanup(dir);
        }
    }
}
