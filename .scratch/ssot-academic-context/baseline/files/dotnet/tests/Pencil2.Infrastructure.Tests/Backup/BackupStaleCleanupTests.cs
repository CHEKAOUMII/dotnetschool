using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Pencil2.Infrastructure.Backup;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Backup;

public sealed class BackupStaleCleanupTests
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
        string dir = Path.Combine(Path.GetTempPath(), "p2-stale-" + Guid.NewGuid().ToString("N"));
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
    public Task CreateBackupRemovesPartialFromEarlierRun() => WithTempDirectoryAsync(async dir =>
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = await CreateDatabaseAsync(dir, key);
        var fakeClock = new MutableClock(new DateTimeOffset(2026, 10, 20, 12, 0, 0, TimeSpan.Zero));
        var service = new EncryptedBackupService(dbPath, dir, () => (byte[])key.Clone(), new BackupOptions(), fakeClock);

        string backupDir = Path.Combine(dir, "backups");
        Directory.CreateDirectory(backupDir);

        string stalePartial = Path.Combine(backupDir, "pencil2-stale.db.partial");
        string staleWal = Path.Combine(backupDir, "pencil2-stale.db.partial-wal");
        string staleShm = Path.Combine(backupDir, "pencil2-stale.db.partial-shm");
        string staleTmp = Path.Combine(backupDir, "pencil2-stale.manifest.json.tmp");

        await File.WriteAllTextAsync(stalePartial, "stale partial db content");
        await File.WriteAllTextAsync(staleWal, "stale wal content");
        await File.WriteAllTextAsync(staleShm, "stale shm content");
        await File.WriteAllTextAsync(staleTmp, "stale tmp manifest content");

        BackupManifest backup = await service.CreateBackupAsync();

        Assert.True(File.Exists(Path.Combine(backupDir, backup.FileName)));
        Assert.False(File.Exists(stalePartial));
        Assert.False(File.Exists(staleWal));
        Assert.False(File.Exists(staleShm));
        Assert.False(File.Exists(staleTmp));
    });

    [Fact]
    public Task CreateBackupRemovesOrphanManifestAndSidecar() => WithTempDirectoryAsync(async dir =>
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = await CreateDatabaseAsync(dir, key);
        var fakeClock = new MutableClock(new DateTimeOffset(2026, 10, 20, 12, 0, 0, TimeSpan.Zero));
        var service = new EncryptedBackupService(dbPath, dir, () => (byte[])key.Clone(), new BackupOptions(), fakeClock);

        string backupDir = Path.Combine(dir, "backups");
        Directory.CreateDirectory(backupDir);

        string orphanManifest = Path.Combine(backupDir, "pencil2-missing.db.manifest.json");
        string orphanKeys = Path.Combine(backupDir, "pencil2-missing.db.keys.json");

        await File.WriteAllTextAsync(orphanManifest, "{}");
        await File.WriteAllTextAsync(orphanKeys, "{}");

        BackupManifest backup = await service.CreateBackupAsync();

        Assert.True(File.Exists(Path.Combine(backupDir, backup.FileName)));
        Assert.False(File.Exists(orphanManifest));
        Assert.False(File.Exists(orphanKeys));
    });

    [Fact]
    public Task CreateBackupKeepsCompleteSets() => WithTempDirectoryAsync(async dir =>
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = await CreateDatabaseAsync(dir, key);
        var fakeClock = new MutableClock(new DateTimeOffset(2026, 10, 20, 12, 0, 0, TimeSpan.Zero));
        var service = new EncryptedBackupService(dbPath, dir, () => (byte[])key.Clone(), new BackupOptions { KeepCount = 10 }, fakeClock);

        BackupManifest first = await service.CreateBackupAsync();
        fakeClock.Advance(TimeSpan.FromMinutes(1));
        BackupManifest second = await service.CreateBackupAsync();

        string backupDir = Path.Combine(dir, "backups");
        Assert.True(File.Exists(Path.Combine(backupDir, first.FileName)));
        Assert.True(File.Exists(Path.Combine(backupDir, first.FileName + ".manifest.json")));
        Assert.True(File.Exists(Path.Combine(backupDir, second.FileName)));
        Assert.True(File.Exists(Path.Combine(backupDir, second.FileName + ".manifest.json")));
    });

    [Fact]
    public Task StartupRemovesStaleRestoreStaging() => WithTempDirectoryAsync(async dir =>
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = await CreateDatabaseAsync(dir, key);
        var service = new EncryptedBackupService(dbPath, dir, () => (byte[])key.Clone());

        string stagingFile = $"{dbPath}.restore-testguid";
        string stagingWal = $"{dbPath}.restore-testguid-wal";
        string stagingShm = $"{dbPath}.restore-testguid-shm";

        await File.WriteAllTextAsync(stagingFile, "staging db copy");
        await File.WriteAllTextAsync(stagingWal, "staging wal");
        await File.WriteAllTextAsync(stagingShm, "staging shm");

        service.SweepStaleRestoreStaging();

        Assert.False(File.Exists(stagingFile));
        Assert.False(File.Exists(stagingWal));
        Assert.False(File.Exists(stagingShm));
        Assert.True(File.Exists(dbPath));
    });

    [Fact]
    public Task CancelledBackupLeavesNoArtifacts() => WithTempDirectoryAsync(async dir =>
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = await CreateDatabaseAsync(dir, key);
        var fakeClock = new MutableClock(new DateTimeOffset(2026, 10, 20, 12, 0, 0, TimeSpan.Zero));
        var service = new EncryptedBackupService(dbPath, dir, () => (byte[])key.Clone(), new BackupOptions(), fakeClock);

        using var cts = new CancellationTokenSource();
        service.FaultInjection = step =>
        {
            if (string.Equals(step, "partial-written", StringComparison.Ordinal))
            {
                cts.Cancel();
            }
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.CreateBackupAsync(cts.Token));

        string backupDir = Path.Combine(dir, "backups");
        if (Directory.Exists(backupDir))
        {
            string[] files = Directory.GetFiles(backupDir, "*", SearchOption.AllDirectories);
            Assert.Empty(files);
        }
    });

    [Fact]
    public Task CharacterizeVacuumIntoCancellationBehavior() => WithTempDirectoryAsync(async dir =>
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = await CreateDatabaseAsync(dir, key);
        string targetPath = Path.Combine(dir, "vacuum-target.db");

        await using SqliteConnection connection = SqliteConnectionFactory.Create(dbPath);
        await SqliteConnectionFactory.ApplyKeyAndPragmasAsync(connection, key);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = $"VACUUM INTO '{targetPath.Replace("'", "''", StringComparison.Ordinal)}';";

        // Record characterization: passing an already-cancelled CancellationToken to ExecuteNonQueryAsync
        // throws OperationCanceledException before sending SQL to SQLite.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cmd.ExecuteNonQueryAsync(cts.Token));
        Assert.False(File.Exists(targetPath));
    });
}
