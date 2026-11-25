using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Pencil2.Infrastructure.Backup;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Backup;

public sealed class PreMigrationBackupChainRetentionRegressionTests
{
    private const string Migration0024 = "20261115174147_0024_TeacherProfileDetails";
    private const string Migration0025 = "20261116223000_0025_SchemaDriftAndUniqueIndexesRevised";
    private const string Migration0026 = "20261116223500_0026_CompositeAnnualForeignKeysRevised";
    private const string Migration0027 = "20261120193854_0027_ResultsManagementPages";

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() =>
            new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);
    }

    [Fact]
    public async Task RetryKeepsTheFirstEncryptedPreMigrationRestorePointUntilTheChainCompletes()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "pencil2-backup-chain-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(directory, "pencil2.db");
        try
        {
            await SetSchemaAsync(dbPath, key, Migration0024);
            var service = new EncryptedBackupService(
                dbPath,
                directory,
                () => (byte[])key.Clone(),
                new BackupOptions
                {
                    KeepCount = 0,
                    KeepDailyDays = 0,
                    KeepPreMigration = 1,
                },
                new FixedClock(),
                latestSchemaVersion: Migration0027);

            BackupManifest first = await service.CreateBackupAsync(BackupReason.PreMigration);
            string firstPath = Path.Combine(directory, "backups", first.FileName);
            Assert.True(first.Encrypted);
            Assert.True((await service.ValidateBackupAsync(firstPath)).IsValid);

            await SetSchemaAsync(dbPath, key, Migration0025);
            BackupManifest retry = await service.CreateBackupAsync(BackupReason.PreMigration);

            Assert.True(File.Exists(firstPath));
            Assert.True(File.Exists(Path.Combine(directory, "backups", retry.FileName)));
            Assert.Equal(Migration0024, first.SchemaVersion);
            Assert.Equal(Migration0025, retry.SchemaVersion);

            await SetSchemaAsync(dbPath, key, Migration0026);
            await service.CreateBackupAsync(BackupReason.Routine);
            BackupManifest finalRetry = await service.CreateBackupAsync(BackupReason.PreMigration);
            Assert.True(File.Exists(firstPath));

            await SetSchemaAsync(dbPath, key, Migration0027);
            BackupManifest completed =
                await service.CreateBackupAsync(BackupReason.Routine);

            Assert.True(File.Exists(Path.Combine(directory, "backups", completed.FileName)));
            Assert.False(File.Exists(firstPath));
            Assert.True(File.Exists(Path.Combine(directory, "backups", finalRetry.FileName)));
        }
        finally
        {
            TestDb.ClearPoolsIn(directory);
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private static async Task SetSchemaAsync(string dbPath, byte[] key, string migrationId)
    {
        await using SqliteConnection connection = SqliteConnectionFactory.Create(dbPath);
        await SqliteConnectionFactory.ApplyKeyAndPragmasAsync(connection, key);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText =
            """
            CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
                "MigrationId" TEXT NOT NULL CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY,
                "ProductVersion" TEXT NOT NULL
            );
            DELETE FROM "__EFMigrationsHistory";
            INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
            VALUES ($migrationId, '10.0.0');
            """;
        command.Parameters.AddWithValue("$migrationId", migrationId);
        await command.ExecuteNonQueryAsync();
        await connection.CloseAsync();
        TestDb.ClearPool(dbPath);
    }
}
