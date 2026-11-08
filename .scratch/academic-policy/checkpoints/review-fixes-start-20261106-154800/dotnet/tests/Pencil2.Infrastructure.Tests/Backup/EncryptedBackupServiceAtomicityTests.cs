using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Pencil2.Infrastructure.Backup;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Backup;

/// <summary>
/// Task 14: a backup is written to a partial file, validated read-only, and renamed
/// last; a failure at any step leaves no database artifact behind.
/// </summary>
public sealed class EncryptedBackupServiceAtomicityTests
{
    private sealed class FixedClock : TimeProvider
    {
        private readonly DateTimeOffset _now = new(2026, 10, 20, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;
    }

    private static async Task<(string Dir, string DbPath, byte[] Key)> CreateAsync()
    {
        string dir = Path.Combine(Path.GetTempPath(), "p2-atomic-" + Guid.NewGuid().ToString("N"));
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

    private static void AssertNoArtifacts(string dir)
    {
        string backupDir = Path.Combine(dir, "backups");
        if (!Directory.Exists(backupDir))
        {
            return;
        }

        string[] files = Directory.GetFiles(backupDir, "*", SearchOption.AllDirectories);
        Assert.DoesNotContain(files, path => path.EndsWith(".db", StringComparison.Ordinal));
        Assert.DoesNotContain(files, path => path.EndsWith(".partial", StringComparison.Ordinal));
        Assert.DoesNotContain(files, path => path.Contains(".manifest.json", StringComparison.Ordinal));
        Assert.DoesNotContain(files, path => path.EndsWith(".keys.json", StringComparison.Ordinal));
        Assert.DoesNotContain(files, path => path.EndsWith(".tmp", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CancelledBackupLeavesNoDatabaseOrPartialArtifact()
    {
        (string dir, string dbPath, byte[] key) = await CreateAsync();
        try
        {
            var service = new EncryptedBackupService(
                dbPath, dir, () => (byte[])key.Clone(), new BackupOptions(), new FixedClock());
            using var cancellation = new CancellationTokenSource();
            service.FaultInjection = step =>
            {
                if (string.Equals(step, "partial-written", StringComparison.Ordinal))
                {
                    cancellation.Cancel();
                }
            };

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => service.CreateBackupAsync(cancellation.Token));

            AssertNoArtifacts(dir);
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [Fact]
    public async Task FailedBackupLeavesNoDatabaseOrPartialArtifact()
    {
        (string dir, string dbPath, byte[] key) = await CreateAsync();
        try
        {
            var service = new EncryptedBackupService(
                dbPath, dir, () => (byte[])key.Clone(), new BackupOptions(), new FixedClock());
            service.FaultInjection = step =>
            {
                if (string.Equals(step, "partial-written", StringComparison.Ordinal))
                {
                    throw new IOException("injected backup failure");
                }
            };

            await Assert.ThrowsAsync<IOException>(() => service.CreateBackupAsync());

            AssertNoArtifacts(dir);
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [Fact]
    public async Task FailedBackupNeverLeavesATruncatedManifest()
    {
        (string dir, string dbPath, byte[] key) = await CreateAsync();
        try
        {
            var service = new EncryptedBackupService(
                dbPath, dir, () => (byte[])key.Clone(), new BackupOptions(), new FixedClock());
            service.FaultInjection = step =>
            {
                if (string.Equals(step, "manifest-temp-written", StringComparison.Ordinal))
                {
                    throw new IOException("injected manifest failure");
                }
            };

            await Assert.ThrowsAsync<IOException>(() => service.CreateBackupAsync());

            // The manifest is fsynced to a temp path and moved into place last, so
            // no final (or partially written) manifest can survive the failure.
            string backupDir = Path.Combine(dir, "backups");
            if (Directory.Exists(backupDir))
            {
                Assert.Empty(Directory.GetFiles(backupDir, "*manifest*", SearchOption.AllDirectories));
            }

            AssertNoArtifacts(dir);
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [Fact]
    public async Task FailureAfterTheRenameRemovesTheDatabaseAndItsManifest()
    {
        (string dir, string dbPath, byte[] key) = await CreateAsync();
        try
        {
            var service = new EncryptedBackupService(
                dbPath, dir, () => (byte[])key.Clone(), new BackupOptions(), new FixedClock());
            service.FaultInjection = step =>
            {
                if (string.Equals(step, "renamed", StringComparison.Ordinal))
                {
                    throw new IOException("injected post-rename failure");
                }
            };

            await Assert.ThrowsAsync<IOException>(() => service.CreateBackupAsync());

            AssertNoArtifacts(dir);
        }
        finally
        {
            Cleanup(dir);
        }
    }
}
