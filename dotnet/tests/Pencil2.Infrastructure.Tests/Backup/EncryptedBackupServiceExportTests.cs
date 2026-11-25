using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Pencil2.Infrastructure.Backup;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Backup;

public sealed class EncryptedBackupServiceExportTests
{
    private sealed class FakeClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 11, 17, 17, 30, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now += delta;
    }

    private static (string Dir, string DbPath, string KeyPath, string RecoveryKey, byte[] Key) CreateEncryptedDataDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "p2-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string dbPath = Path.Combine(dir, "pencil2.db");
        string keyPath = Path.Combine(dir, "keys.json");
        var keys = new DatabaseKeyManager(dir, new EncryptionOptions { Pbkdf2Iterations = 10_000 }, dbPath: dbPath);
        string recoveryKey = keys.Initialize("Adm1n-passw0rd!");
        byte[] unlocked = keys.UnlockWithDpapi();

        using (SqliteConnection connection = SqliteConnectionFactory.Create(dbPath))
        {
            SqliteConnectionFactory.ApplyKeyAndPragmas(connection, unlocked);
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText =
                "CREATE TABLE __EFMigrationsHistory (MigrationId TEXT NOT NULL PRIMARY KEY, ProductVersion TEXT NOT NULL); "
                + $"INSERT INTO __EFMigrationsHistory (MigrationId, ProductVersion) VALUES ('{Pencil2.Infrastructure.Data.MigrationCatalog.LatestMigrationId}', '10.0.0'); "
                + "CREATE TABLE probe (id INTEGER PRIMARY KEY, label TEXT NOT NULL); "
                + "INSERT INTO probe (id, label) VALUES (1, 'portable-row');";
            command.ExecuteNonQuery();
        }

        return (dir, dbPath, keyPath, recoveryKey, unlocked);
    }

    private static void Cleanup(params string[] dirs)
    {
        foreach (string dir in dirs)
        {
            TestDb.ClearPoolsIn(dir);
            try
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, recursive: true);
                }
            }
            catch (IOException)
            {
                // Best effort when SQLite holds a handle momentarily
            }
        }
    }

    private static string ReadLabel(string dbPath, byte[] key)
    {
        using SqliteConnection connection = SqliteConnectionFactory.Create(dbPath);
        SqliteConnectionFactory.ApplyKeyAndPragmas(connection, key);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT label FROM probe WHERE id = 1;";
        return Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private static async Task BreakDpapiSlotAsync(string sidecarPath)
    {
        JsonObject root = JsonNode.Parse(await File.ReadAllTextAsync(sidecarPath))
            as JsonObject ?? throw new Xunit.Sdk.XunitException("sidecar is not a JSON object");
        root["DpapiWrappedKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(128));
        await File.WriteAllTextAsync(sidecarPath, root.ToJsonString());
    }

    [Fact]
    public async Task ExportBackupWritesPortableTripletAndRestoresOnCleanDestinationWithRecoveryKey()
    {
        (string sourceDir, string dbPath, string keyPath, string recoveryKey, byte[] sourceKey) = CreateEncryptedDataDir();
        string usbDir = Path.Combine(Path.GetTempPath(), "p2-export-usb-" + Guid.NewGuid().ToString("N"));
        string restoreDir = Path.Combine(Path.GetTempPath(), "p2-export-restore-" + Guid.NewGuid().ToString("N"));
        try
        {
            var clock = new FakeClock();
            var service = new EncryptedBackupService(
                dbPath, sourceDir, () => (byte[])sourceKey.Clone(), new BackupOptions(), clock, keyFilePath: keyPath);

            BackupManifest manifest = await service.ExportBackupAsync(usbDir);

            Assert.True(manifest.Encrypted);
            Assert.Equal(BackupReason.Manual, manifest.Reason);

            string exportedDbPath = Path.Combine(usbDir, manifest.FileName);
            string exportedManifestPath = exportedDbPath + ".manifest.json";
            string exportedKeysPath = exportedDbPath + ".keys.json";

            Assert.True(File.Exists(exportedDbPath));
            Assert.True(File.Exists(exportedManifestPath));
            Assert.True(File.Exists(exportedKeysPath));
            Assert.False(File.Exists(exportedDbPath + ".partial"));
            Assert.False(File.Exists(exportedDbPath + "-wal"));
            Assert.False(File.Exists(exportedDbPath + "-shm"));

            BackupValidationResult validation = await service.ValidateBackupAsync(exportedDbPath);
            Assert.True(validation.IsValid, validation.Error);

            JsonObject sidecar = JsonNode.Parse(await File.ReadAllTextAsync(exportedKeysPath))
                as JsonObject ?? throw new Xunit.Sdk.XunitException("sidecar is not a JSON object");
            Assert.NotNull(sidecar["Recovery"]);
            Assert.Null(sidecar["Password"]);

            // Simulate restoring from the user-chosen folder onto a brand-new Windows profile/PC.
            await BreakDpapiSlotAsync(exportedKeysPath);
            Directory.CreateDirectory(restoreDir);
            string restoredDbPath = Path.Combine(restoreDir, "pencil2.db");
            string restoredKeyPath = Path.Combine(restoreDir, "keys.json");
            var destKeys = new DatabaseKeyManager(restoreDir, new EncryptionOptions { Pbkdf2Iterations = 10_000 }, dbPath: restoredDbPath);
            var destService = new EncryptedBackupService(
                restoredDbPath, restoreDir, () => null, keyFilePath: restoredKeyPath);

            await destService.RestorePortableBackupAsync(exportedDbPath, recoveryKey, destKeys);

            byte[] restoredKey = destKeys.UnlockWithDpapi();
            Assert.Equal("portable-row", ReadLabel(restoredDbPath, restoredKey));
        }
        finally
        {
            Cleanup(sourceDir, usbDir, restoreDir);
        }
    }

    [Fact]
    public async Task ExportBackupPreservesAllPreExistingFilesWithoutRotatingUserFolder()
    {
        (string sourceDir, string dbPath, string keyPath, _, byte[] sourceKey) = CreateEncryptedDataDir();
        string usbDir = Path.Combine(Path.GetTempPath(), "p2-export-keep-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(usbDir);
        try
        {
            // Populate more than KeepCount (10) unrelated .db files plus .tmp/.partial/orphan files.
            var preExisting = new List<string>();
            for (int i = 1; i <= 15; i++)
            {
                string otherDb = Path.Combine(usbDir, $"other-archive-{i:00}.db");
                await File.WriteAllTextAsync(otherDb, $"archive-{i}");
                preExisting.Add(otherDb);
            }

            string scratchTmp = Path.Combine(usbDir, "notes.tmp");
            string otherPartial = Path.Combine(usbDir, "external.partial");
            string orphanManifest = Path.Combine(usbDir, "orphan.db.manifest.json");
            await File.WriteAllTextAsync(scratchTmp, "keep-tmp");
            await File.WriteAllTextAsync(otherPartial, "keep-partial");
            await File.WriteAllTextAsync(orphanManifest, "{\"keep\":true}");
            preExisting.AddRange([scratchTmp, otherPartial, orphanManifest]);

            var clock = new FakeClock();
            var service = new EncryptedBackupService(
                dbPath, sourceDir, () => (byte[])sourceKey.Clone(), new BackupOptions { KeepCount = 2 }, clock, keyFilePath: keyPath);

            BackupManifest first = await service.ExportBackupAsync(usbDir);
            BackupManifest second = await service.ExportBackupAsync(usbDir);

            Assert.NotEqual(first.FileName, second.FileName);
            Assert.True(second.Sequence > first.Sequence);
            Assert.True(File.Exists(Path.Combine(usbDir, first.FileName)));
            Assert.True(File.Exists(Path.Combine(usbDir, second.FileName)));

            foreach (string path in preExisting)
            {
                Assert.True(File.Exists(path), $"Pre-existing file was deleted: {path}");
            }
        }
        finally
        {
            Cleanup(sourceDir, usbDir);
        }
    }

    [Theory]
    [InlineData("partial-written")]
    [InlineData("manifest-temp-written")]
    [InlineData("manifest-written")]
    [InlineData("sidecar-written")]
    public async Task ExportBackupCleansUpOnlyItsOwnArtifactsOnFault(string step)
    {
        (string sourceDir, string dbPath, string keyPath, _, byte[] sourceKey) = CreateEncryptedDataDir();
        string usbDir = Path.Combine(Path.GetTempPath(), "p2-export-fault-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(usbDir);
        try
        {
            string untouchedFile = Path.Combine(usbDir, "keep-me.tmp");
            await File.WriteAllTextAsync(untouchedFile, "user-file");

            var service = new EncryptedBackupService(
                dbPath, sourceDir, () => (byte[])sourceKey.Clone(), new BackupOptions(), new FakeClock(), keyFilePath: keyPath)
            {
                FaultInjection = currentStep =>
                {
                    if (currentStep == step)
                    {
                        throw new IOException($"Simulated failure at {step}");
                    }
                },
            };

            await Assert.ThrowsAsync<IOException>(() => service.ExportBackupAsync(usbDir));

            string[] remaining = Directory.GetFiles(usbDir);
            Assert.Equal([untouchedFile], remaining);
        }
        finally
        {
            Cleanup(sourceDir, usbDir);
        }
    }

    [Fact]
    public async Task ExportBackupRejectsFileDestinationAndRequiresKeyFileWhenEncrypted()
    {
        (string sourceDir, string dbPath, string keyPath, _, byte[] sourceKey) = CreateEncryptedDataDir();
        string fileTarget = Path.Combine(Path.GetTempPath(), "p2-export-file-" + Guid.NewGuid().ToString("N") + ".txt");
        await File.WriteAllTextAsync(fileTarget, "not a directory");
        try
        {
            var service = new EncryptedBackupService(
                dbPath, sourceDir, () => (byte[])sourceKey.Clone(), keyFilePath: keyPath);

            await Assert.ThrowsAsync<IOException>(() => service.ExportBackupAsync(fileTarget));

            string missingKeyPath = Path.Combine(sourceDir, "missing-keys.json");
            var missingKeyService = new EncryptedBackupService(
                dbPath, sourceDir, () => (byte[])sourceKey.Clone(), keyFilePath: missingKeyPath);
            string targetDir = Path.Combine(sourceDir, "export-out");

            await Assert.ThrowsAsync<InvalidOperationException>(() => missingKeyService.ExportBackupAsync(targetDir));
        }
        finally
        {
            try
            {
                File.Delete(fileTarget);
            }
            catch (IOException)
            {
            }

            Cleanup(sourceDir);
        }
    }
}
