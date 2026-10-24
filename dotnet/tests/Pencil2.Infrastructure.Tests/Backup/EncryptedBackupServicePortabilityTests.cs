using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Pencil2.Infrastructure.Backup;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Backup;

/// <summary>
/// Task 14 / D-RF3: a backup sidecar carries the recovery slot as well as DPAPI,
/// so the backup restores on another PC/profile with the recovery key alone.
/// </summary>
public sealed class EncryptedBackupServicePortabilityTests
{
    private sealed class FakeClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 10, 20, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now += delta;
    }

    private sealed class FakeRecoveryKeyPrompt(string? recoveryKey) : IRecoveryKeyPrompt
    {
        public int Calls { get; private set; }

        public Task<string?> PromptAsync(string backupPath, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(recoveryKey);
        }
    }

    private static async Task<(string Dir, string DbPath, byte[] Key)> CreateAsync()
    {
        string dir = Path.Combine(Path.GetTempPath(), "p2-portable-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(dir, "pencil2.db");
        await using SqliteConnection connection = SqliteConnectionFactory.Create(dbPath);
        await SqliteConnectionFactory.ApplyKeyAndPragmasAsync(connection, key);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE probe (id INTEGER PRIMARY KEY); INSERT INTO probe (id) VALUES (1);";
        await command.ExecuteNonQueryAsync();
        return (dir, dbPath, key);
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

    private static int CountRows(string dbPath, byte[] key)
    {
        using SqliteConnection connection = SqliteConnectionFactory.Create(dbPath);
        SqliteConnectionFactory.ApplyKeyAndPragmas(connection, key);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM probe;";
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>Simulates another Windows profile: the DPAPI slot no longer unwraps.</summary>
    private static async Task BreakDpapiSlotAsync(string sidecarPath, CancellationToken cancellationToken = default)
    {
        JsonObject root = JsonNode.Parse(await File.ReadAllTextAsync(sidecarPath, cancellationToken))
            as JsonObject ?? throw new Xunit.Sdk.XunitException("sidecar is not a JSON object");
        root["DpapiWrappedKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(128));
        await File.WriteAllTextAsync(sidecarPath, root.ToJsonString(), cancellationToken);
    }

    private static async Task<(string Dir, string DbPath, string KeyPath, string RecoveryKey, string BackupPath)>
        CreateRotatedBackupAsync()
    {
        string dir = Path.Combine(Path.GetTempPath(), "p2-portable-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string dbPath = Path.Combine(dir, "pencil2.db");
        string keyPath = Path.Combine(dir, "keys.json");
        var keys = new DatabaseKeyManager(dir, dbPath: dbPath);
        string recoveryKey = keys.Initialize("Old-passw0rd!");
        byte[] oldKey = keys.UnlockWithDpapi();
        CreateDatabaseWithKey(dbPath, oldKey);

        var service = new EncryptedBackupService(
            dbPath, dir, () => (byte[])oldKey.Clone(), keyFilePath: keyPath);
        BackupManifest backup = await service.CreateBackupAsync();
        string backupPath = Path.Combine(dir, "backups", backup.FileName);

        keys.ChangePassword(oldKey, "New-passw0rd!");
        await BreakDpapiSlotAsync(backupPath + ".keys.json");
        return (dir, dbPath, keyPath, recoveryKey, backupPath);
    }

    private static void CreateDatabaseWithKey(string dbPath, byte[] key)
    {
        using SqliteConnection connection = SqliteConnectionFactory.Create(dbPath);
        SqliteConnectionFactory.ApplyKeyAndPragmas(connection, key);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE probe (id INTEGER PRIMARY KEY); INSERT INTO probe (id) VALUES (1);";
        command.ExecuteNonQuery();
    }

    [Fact]
    public async Task BackupRestoresWithRecoveryKeyWhenDpapiSlotIsUnusable()
    {
        (string dir, string dbPath, string keyPath, string recoveryKey, string backupPath) =
            await CreateRotatedBackupAsync();
        try
        {
            var keys = new DatabaseKeyManager(dir, dbPath: dbPath);
            byte[] newKey = keys.UnlockWithPassword("New-passw0rd!");
            var prompt = new FakeRecoveryKeyPrompt(recoveryKey);
            var service = new EncryptedBackupService(
                dbPath,
                dir,
                () => (byte[])newKey.Clone(),
                keyFilePath: keyPath,
                recoveryPrompt: prompt);

            await service.RestoreBackupAsync(backupPath);

            Assert.Equal(1, prompt.Calls);
            Assert.True(SqliteConnectionFactory.TryValidateKey(dbPath, newKey));
            Assert.Equal(1, CountRows(dbPath, newKey));
            Assert.Empty(Directory.GetFiles(dir, "*.restore-*", SearchOption.TopDirectoryOnly));
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [Fact]
    public async Task CancelledRecoveryPromptFailsRestoreCleanly()
    {
        (string dir, string dbPath, string keyPath, _, string backupPath) = await CreateRotatedBackupAsync();
        try
        {
            var keys = new DatabaseKeyManager(dir, dbPath: dbPath);
            byte[] newKey = keys.UnlockWithPassword("New-passw0rd!");
            var prompt = new FakeRecoveryKeyPrompt(null);
            var service = new EncryptedBackupService(
                dbPath,
                dir,
                () => (byte[])newKey.Clone(),
                keyFilePath: keyPath,
                recoveryPrompt: prompt);

            await Assert.ThrowsAsync<InvalidOperationException>(() => service.RestoreBackupAsync(backupPath));

            Assert.Equal(1, prompt.Calls);
            Assert.True(SqliteConnectionFactory.TryValidateKey(dbPath, newKey));
            Assert.Equal(1, CountRows(dbPath, newKey));
            Assert.Empty(Directory.GetFiles(dir, "*.restore-*", SearchOption.TopDirectoryOnly));
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [Fact]
    public async Task SidecarCarriesTheRecoverySlotAndNeverThePasswordSlot()
    {
        string dir = Path.Combine(Path.GetTempPath(), "p2-portable-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string dbPath = Path.Combine(dir, "pencil2.db");
            string keyPath = Path.Combine(dir, "keys.json");
            var keys = new DatabaseKeyManager(dir, dbPath: dbPath);
            keys.Initialize("Backup-passw0rd!");
            byte[] unlocked = keys.UnlockWithDpapi();
            CreateDatabaseWithKey(dbPath, unlocked);

            var service = new EncryptedBackupService(
                dbPath, dir, () => (byte[])unlocked.Clone(), keyFilePath: keyPath);
            BackupManifest backup = await service.CreateBackupAsync();
            string backupPath = Path.Combine(dir, "backups", backup.FileName);
            JsonObject sidecar = JsonNode.Parse(await File.ReadAllTextAsync(backupPath + ".keys.json"))
                as JsonObject ?? throw new Xunit.Sdk.XunitException("sidecar is not a JSON object");

            Assert.NotNull(sidecar["DpapiWrappedKey"]);
            Assert.NotNull(sidecar["Recovery"]);
            Assert.Null(sidecar["Password"]);
            if (sidecar["Pending"] is JsonObject pending)
            {
                Assert.Null(pending["Password"]);
                Assert.Null(pending["Recovery"]);
            }

            Assert.False(File.Exists(backupPath + "-wal"));
            Assert.False(File.Exists(backupPath + "-shm"));
            Assert.False(File.Exists(backupPath + ".partial"));
            Assert.True(SqliteConnectionFactory.TryValidateKey(backupPath, unlocked));
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [Fact]
    public async Task AfterFourRestoresOnlyThreePreRestoreCopiesRemain()
    {
        (string dir, string dbPath, byte[] key) = await CreateAsync();
        try
        {
            var clock = new FakeClock();
            var service = new EncryptedBackupService(
                dbPath, dir, () => (byte[])key.Clone(), new BackupOptions(), clock);
            BackupManifest backup = await service.CreateBackupAsync();
            string backupPath = Path.Combine(dir, "backups", backup.FileName);
            string[] stamps = new string[4];

            for (int index = 0; index < stamps.Length; index++)
            {
                clock.Advance(TimeSpan.FromSeconds(1));
                string stamp = clock.GetUtcNow().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                stamps[index] = stamp;
                await service.RestoreBackupAsync(backupPath);
            }

            string[] safetyCopies = Directory.GetFiles(dir, "pencil2.db.pre-restore-*")
                .Where(path => !path.EndsWith("-wal", StringComparison.Ordinal)
                    && !path.EndsWith("-shm", StringComparison.Ordinal)
                    && !path.EndsWith("-journal", StringComparison.Ordinal))
                .ToArray();

            Assert.Equal(3, safetyCopies.Length);
            Assert.DoesNotContain(safetyCopies, path => path.Contains(stamps[0], StringComparison.Ordinal));
            Assert.Contains(safetyCopies, path => path.Contains(stamps[1], StringComparison.Ordinal));
            Assert.Contains(safetyCopies, path => path.Contains(stamps[3], StringComparison.Ordinal));
        }
        finally
        {
            Cleanup(dir);
        }
    }
}
