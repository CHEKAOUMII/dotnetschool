using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Pencil2.Infrastructure.Backup;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Backup;

public sealed class BackupSequenceAndTierTests
{
    private sealed class MutableClock(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset _utcNow = initial;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void SetUtcNow(DateTimeOffset utcNow) => _utcNow = utcNow;

        public void Advance(TimeSpan duration) => _utcNow = _utcNow.Add(duration);
    }

    private static async Task<string> CreateDatabaseAsync(string dir, byte[] key)
    {
        string dbPath = Path.Combine(dir, "pencil2.db");
        await using SqliteConnection connection = SqliteConnectionFactory.Create(dbPath);
        await SqliteConnectionFactory.ApplyKeyAndPragmasAsync(connection, key);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE probe (id INTEGER PRIMARY KEY); INSERT INTO probe (id) VALUES (1);";
        await command.ExecuteNonQueryAsync();
        return dbPath;
    }

    private static async Task WithTempDirectoryAsync(Func<string, Task> body)
    {
        string dir = Path.Combine(Path.GetTempPath(), "p2-seq-" + Guid.NewGuid().ToString("N"));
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
            }
        }
    }

    [Fact]
    public Task RotationKeepsNewBackupAfterClockMovesBack() => WithTempDirectoryAsync(async dir =>
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = await CreateDatabaseAsync(dir, key);
        var fakeClock = new MutableClock(new DateTimeOffset(2026, 10, 20, 12, 0, 0, TimeSpan.Zero));
        var options = new BackupOptions { KeepCount = 10, KeepDailyDays = 0, KeepPreMigration = 0 };
        var service = new EncryptedBackupService(dbPath, dir, () => (byte[])key.Clone(), options, fakeClock);

        // Create 10 backups at T
        string? oldestFileName = null;
        for (int i = 0; i < 10; i++)
        {
            fakeClock.Advance(TimeSpan.FromMinutes(1));
            BackupManifest m = await service.CreateBackupAsync();
            if (i == 0)
            {
                oldestFileName = m.FileName;
            }
        }

        string backupDir = Path.Combine(dir, "backups");
        Assert.NotNull(oldestFileName);
        Assert.True(File.Exists(Path.Combine(backupDir, oldestFileName)));

        // Move the system clock backward by 1 full day
        fakeClock.SetUtcNow(new DateTimeOffset(2026, 10, 19, 12, 0, 0, TimeSpan.Zero));

        // Create the 11th backup
        BackupManifest eleventh = await service.CreateBackupAsync();

        // The 11th backup must survive, and the lowest sequence backup (the first one) must be deleted
        Assert.True(File.Exists(Path.Combine(backupDir, eleventh.FileName)));
        Assert.False(File.Exists(Path.Combine(backupDir, oldestFileName)));
        Assert.Equal(11, eleventh.Sequence);
    });

    [Fact]
    public Task SequenceIncreasesAcrossServiceInstances() => WithTempDirectoryAsync(async dir =>
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = await CreateDatabaseAsync(dir, key);
        var fakeClock = new MutableClock(new DateTimeOffset(2026, 10, 20, 12, 0, 0, TimeSpan.Zero));
        var options = new BackupOptions { KeepCount = 10 };

        var service1 = new EncryptedBackupService(dbPath, dir, () => (byte[])key.Clone(), options, fakeClock);
        BackupManifest first = await service1.CreateBackupAsync();
        Assert.Equal(1, first.Sequence);

        var service2 = new EncryptedBackupService(dbPath, dir, () => (byte[])key.Clone(), options, fakeClock);
        BackupManifest second = await service2.CreateBackupAsync();
        Assert.Equal(2, second.Sequence);

        var service3 = new EncryptedBackupService(dbPath, dir, () => (byte[])key.Clone(), options, fakeClock);
        BackupManifest third = await service3.CreateBackupAsync();
        Assert.Equal(3, third.Sequence);
    });

    [Fact]
    public Task ManifestWithoutSequenceStillRotatesAndRestores() => WithTempDirectoryAsync(async dir =>
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = await CreateDatabaseAsync(dir, key);
        var fakeClock = new MutableClock(new DateTimeOffset(2026, 10, 20, 12, 0, 0, TimeSpan.Zero));
        var options = new BackupOptions { KeepCount = 2, KeepDailyDays = 0, KeepPreMigration = 0 };
        var service = new EncryptedBackupService(dbPath, dir, () => (byte[])key.Clone(), options, fakeClock);

        // Create a valid backup
        BackupManifest first = await service.CreateBackupAsync();
        string backupDir = Path.Combine(dir, "backups");
        string manifestPath = Path.Combine(backupDir, first.FileName + ".manifest.json");

        // Overwrite manifest with v1 shape (no Sequence, no Reason)
        string v1Json = JsonSerializer.Serialize(new
        {
            FileName = first.FileName,
            Sha256 = first.Sha256,
            CreatedUtc = first.CreatedUtc,
            Encrypted = first.Encrypted,
            SchemaVersion = first.SchemaVersion,
            AppVersion = first.AppVersion,
        });
        await File.WriteAllTextAsync(manifestPath, v1Json);

        // Validate should pass with v1 manifest
        string fullBackupPath = Path.Combine(backupDir, first.FileName);
        BackupValidationResult validation = await service.ValidateBackupAsync(fullBackupPath);
        Assert.True(validation.IsValid, validation.Error);
        Assert.NotNull(validation.Manifest);
        Assert.Equal(0, validation.Manifest.Sequence);
        Assert.Null(validation.Manifest.Reason);

        // ListBackups handles v1 manifest
        IReadOnlyList<BackupManifest> list = service.ListBackups();
        Assert.Single(list);
        Assert.Equal(0, list[0].Sequence);

        // Restore works with v1 manifest
        await service.RestoreBackupAsync(fullBackupPath);

        // Create 2 more backups to trigger rotation; v1 backup with sequence 0 should be rotated out
        fakeClock.Advance(TimeSpan.FromMinutes(1));
        BackupManifest second = await service.CreateBackupAsync();
        fakeClock.Advance(TimeSpan.FromMinutes(1));
        BackupManifest third = await service.CreateBackupAsync();

        Assert.True(File.Exists(Path.Combine(backupDir, third.FileName)));
        Assert.True(File.Exists(Path.Combine(backupDir, second.FileName)));
        Assert.False(File.Exists(fullBackupPath));
    });

    [Fact]
    public Task DbWithoutManifestSortsBelowNumberedSets() => WithTempDirectoryAsync(async dir =>
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = await CreateDatabaseAsync(dir, key);
        var fakeClock = new MutableClock(new DateTimeOffset(2026, 10, 20, 12, 0, 0, TimeSpan.Zero));
        var options = new BackupOptions { KeepCount = 2, KeepDailyDays = 0, KeepPreMigration = 0 };
        var service = new EncryptedBackupService(dbPath, dir, () => (byte[])key.Clone(), options, fakeClock);

        // Create 2 backups with sequence 1 and 2
        BackupManifest first = await service.CreateBackupAsync();
        fakeClock.Advance(TimeSpan.FromMinutes(1));
        BackupManifest second = await service.CreateBackupAsync();

        // Place an unnumbered database with no manifest with a filename that sorts alphabetically late
        string backupDir = Path.Combine(dir, "backups");
        string unnumberedDb = Path.Combine(backupDir, "pencil2-99999999-999999.db");
        await File.WriteAllTextAsync(unnumberedDb, "dummy content");

        // Create third backup; rotation should delete the unnumbered set before sequence 2 or 3
        fakeClock.Advance(TimeSpan.FromMinutes(1));
        BackupManifest third = await service.CreateBackupAsync();

        Assert.True(File.Exists(Path.Combine(backupDir, third.FileName)));
        Assert.True(File.Exists(Path.Combine(backupDir, second.FileName)));
        Assert.False(File.Exists(unnumberedDb));
    });

    [Fact]
    public Task PreMigrationSetSurvivesThirtyRoutineExits() => WithTempDirectoryAsync(async dir =>
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = await CreateDatabaseAsync(dir, key);
        var fakeClock = new MutableClock(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        var options = new BackupOptions { KeepCount = 10, KeepDailyDays = 14, KeepPreMigration = 3 };
        var service = new EncryptedBackupService(dbPath, dir, () => (byte[])key.Clone(), options, fakeClock);

        // Day 1: pre-migration backup
        BackupManifest preMigration = await service.CreateBackupAsync(BackupReason.PreMigration);
        string backupDir = Path.Combine(dir, "backups");
        string preMigrationPath = Path.Combine(backupDir, preMigration.FileName);
        Assert.True(File.Exists(preMigrationPath));

        // Advance day by day for 30 days, creating routine backups
        for (int day = 1; day <= 30; day++)
        {
            fakeClock.Advance(TimeSpan.FromDays(1));
            await service.CreateBackupAsync(BackupReason.Routine);
        }

        // Even after 30 routine backups across 30 days, the single pre-migration backup must survive
        Assert.True(File.Exists(preMigrationPath));
        Assert.True(File.Exists(preMigrationPath + ".manifest.json"));
    });
}
