using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Pencil2.Infrastructure.Backup;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Backup;

/// <summary>M31/M32/M26: retention, same-second names, and staged restore.</summary>
public sealed class EncryptedBackupServiceRotationTests
{
    private sealed class FixedClock : TimeProvider
    {
        private readonly DateTimeOffset _now = new(2026, 10, 20, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;
    }

    private static async Task<string> CreateDatabaseAsync(string dir, byte[] key)
    {
        string dbPath = Path.Combine(dir, "pencil2.db");
        await using SqliteConnection connection = SqliteConnectionFactory.Create(dbPath);
        await SqliteConnectionFactory.ApplyKeyAndPragmasAsync(connection, key);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE probe (id INTEGER PRIMARY KEY);";
        await command.ExecuteNonQueryAsync();
        return dbPath;
    }

    private static async Task<int> CountRowsAsync(string dbPath, byte[] key)
    {
        await using SqliteConnection connection = SqliteConnectionFactory.Create(dbPath);
        await SqliteConnectionFactory.ApplyKeyAndPragmasAsync(connection, key);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM probe;";
        return Convert.ToInt32(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    private static async Task AddRowAsync(string dbPath, byte[] key, long id)
    {
        await using SqliteConnection connection = SqliteConnectionFactory.Create(dbPath);
        await SqliteConnectionFactory.ApplyKeyAndPragmasAsync(connection, key);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"INSERT INTO probe (id) VALUES ({id});";
        await command.ExecuteNonQueryAsync();
    }

    private static async Task WithTempDirectoryAsync(Func<string, Task> body)
    {
        string dir = Path.Combine(Path.GetTempPath(), "p2-backup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            await body(dir);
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

    [Fact]
    public Task TwoBackupsInTheSameSecondGetDistinctNames() => WithTempDirectoryAsync(async dir =>
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = await CreateDatabaseAsync(dir, key);
        var service = new EncryptedBackupService(
            dbPath, dir, () => (byte[])key.Clone(), new BackupOptions { KeepCount = 10 }, new FixedClock());

        BackupManifest first = await service.CreateBackupAsync();
        BackupManifest second = await service.CreateBackupAsync();

        Assert.NotEqual(first.FileName, second.FileName);
        string backupDir = Path.Combine(dir, "backups");
        Assert.True(File.Exists(Path.Combine(backupDir, first.FileName)));
        Assert.True(File.Exists(Path.Combine(backupDir, second.FileName)));
        Assert.EndsWith("_000002.db", second.FileName, StringComparison.Ordinal);
    });

    [Fact]
    public Task RotationDeletesOrphanDatabasesWithoutAReadableManifest() => WithTempDirectoryAsync(async dir =>
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = await CreateDatabaseAsync(dir, key);
        var service = new EncryptedBackupService(
            dbPath, dir, () => (byte[])key.Clone(), new BackupOptions { KeepCount = 2 }, new FixedClock());

        BackupManifest first = await service.CreateBackupAsync();
        string backupDir = Path.Combine(dir, "backups");
        string orphan = Path.Combine(backupDir, "20200101-000000.db");
        await File.WriteAllTextAsync(orphan, "not a database");
        await File.WriteAllTextAsync(orphan + ".manifest.json", "{not json");

        BackupManifest second = await service.CreateBackupAsync();

        Assert.False(File.Exists(orphan));
        Assert.False(File.Exists(orphan + ".manifest.json"));
        Assert.True(File.Exists(Path.Combine(backupDir, second.FileName)));
        Assert.True(File.Exists(Path.Combine(backupDir, first.FileName)));
    });

    [Fact]
    public Task KeepCountZeroStillKeepsTheBackupItJustCreated() => WithTempDirectoryAsync(async dir =>
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = await CreateDatabaseAsync(dir, key);
        var service = new EncryptedBackupService(
            dbPath, dir, () => (byte[])key.Clone(), new BackupOptions { KeepCount = 0 }, new FixedClock());

        BackupManifest first = await service.CreateBackupAsync();
        BackupManifest second = await service.CreateBackupAsync();

        string backupDir = Path.Combine(dir, "backups");
        Assert.True(File.Exists(Path.Combine(backupDir, second.FileName)));
        Assert.False(File.Exists(Path.Combine(backupDir, first.FileName)));
    });

    [Fact]
    public Task ValidationProbesATemporaryCopyAndLeavesNoSidecars() => WithTempDirectoryAsync(async dir =>
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = await CreateDatabaseAsync(dir, key);
        var service = new EncryptedBackupService(dbPath, dir, () => (byte[])key.Clone(), new BackupOptions(), new FixedClock());

        await AddRowAsync(dbPath, key, 1);
        BackupManifest backup = await service.CreateBackupAsync();
        string backupPath = Path.Combine(dir, "backups", backup.FileName);
        DateTime stamp = File.GetLastWriteTimeUtc(backupPath);

        BackupValidationResult result = await service.ValidateBackupAsync(backupPath);

        Assert.True(result.IsValid, result.Error);
        Assert.False(File.Exists(backupPath + "-wal"));
        Assert.False(File.Exists(backupPath + "-shm"));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(backupPath));
    });

    [Fact]
    public Task RestoreStagesTheCopyAndCleansTemporaryFiles() => WithTempDirectoryAsync(async dir =>
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = await CreateDatabaseAsync(dir, key);
        var service = new EncryptedBackupService(dbPath, dir, () => (byte[])key.Clone());

        await AddRowAsync(dbPath, key, 1);
        BackupManifest backup = await service.CreateBackupAsync();
        await AddRowAsync(dbPath, key, 2);
        Assert.Equal(2, await CountRowsAsync(dbPath, key));

        await service.RestoreBackupAsync(Path.Combine(dir, "backups", backup.FileName));

        Assert.Equal(1, await CountRowsAsync(dbPath, key));
        Assert.Empty(Directory.GetFiles(dir, "*.restore-*", SearchOption.TopDirectoryOnly));
        Assert.NotEmpty(Directory.GetFiles(dir, "*.pre-restore-*", SearchOption.TopDirectoryOnly));
    });
}
