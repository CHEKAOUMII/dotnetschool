using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Services;
using Pencil2.App.Settings;
using Pencil2.App.Startup;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Backup;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.App.Tests.Startup;

/// <summary>H7: a schema upgrade on an existing database always has a restore point.</summary>
public sealed class PreMigrationBackupTests
{
    private const string AdminPassword = "AdminPassword123!";

    /// <summary>Leaves a known applied migration behind so the current migrations are pending.</summary>
    private static async Task MakeKnownMigrationPendingAsync(string dbPath, byte[] key)
    {
        await using SqliteConnection connection = SqliteConnectionFactory.Create(dbPath);
        await SqliteConnectionFactory.ApplyKeyAndPragmasAsync(connection, key);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText =
            "DELETE FROM __EFMigrationsHistory; " +
            "INSERT INTO __EFMigrationsHistory (MigrationId, ProductVersion) " +
            "VALUES ('20261021034657_0001_Baseline', '10.0.0');";
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task PendingMigrationOnExistingDatabaseTakesBackupFirst()
    {
        using TestHost host = new();
        StartupCoordinator startup = host.Services.GetRequiredService<StartupCoordinator>();
        await host.Services.GetRequiredService<IFirstRunSetup>()
            .CreateInitialAdminAsync("admin", string.Empty, AdminPassword);

        byte[] key = host.Services.GetRequiredService<DatabaseKeySource>().Key!;
        await MakeKnownMigrationPendingAsync(host.DbPath, key);

        // Re-applying migrations over the existing schema must fail; the backup
        // has to be on disk anyway, proving it ran before the migration.
        await Assert.ThrowsAnyAsync<Exception>(() => startup.MigrateAsync());

        string backupDir = Path.Combine(host.DataDir, "backups");
        Assert.True(Directory.Exists(backupDir));
        string[] backups = Directory.GetFiles(backupDir, "pencil2-backup-*.db");
        Assert.NotEmpty(backups);
        Assert.NotEmpty(Directory.GetFiles(backupDir, "pencil2-backup-*.db.keys.json"));
    }

    [Fact]
    public async Task FreshDatabaseDoesNotTakePreMigrationBackup()
    {
        using TestHost host = new();
        StartupCoordinator startup = host.Services.GetRequiredService<StartupCoordinator>();

        await startup.MigrateAsync();

        string backupDir = Path.Combine(host.DataDir, "backups");
        if (Directory.Exists(backupDir))
        {
            Assert.Empty(Directory.GetFiles(backupDir, "pencil2-backup-*.db"));
        }
    }

    [Fact]
    public async Task BackupFailureAbortsTheMigration()
    {
        string dir = Path.Combine(Path.GetTempPath(), "p2-premigrate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            IConfiguration config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DbPath"] = Path.Combine(dir, "pencil2.db"),
                ["Encryption:Enabled"] = "true",
            }).Build();
            ServiceCollection services = new();
            AppHostFactory.ConfigureServices(services, config);
            services.AddSingleton<IBackupService>(new ThrowingBackupService());
            using ServiceProvider provider = services.BuildServiceProvider(
                new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = false });

            StartupCoordinator startup = provider.GetRequiredService<StartupCoordinator>();
            await provider.GetRequiredService<IFirstRunSetup>()
                .CreateInitialAdminAsync("admin", string.Empty, AdminPassword);
            byte[] key = provider.GetRequiredService<DatabaseKeySource>().Key!;
            await MakeKnownMigrationPendingAsync(Path.Combine(dir, "pencil2.db"), key);

            BusinessRuleException failure = await Assert.ThrowsAsync<BusinessRuleException>(
                () => startup.MigrateAsync());
            Assert.Equal("PRE_MIGRATION_BACKUP_FAILED", failure.Code);
            Assert.IsType<IOException>(failure.InnerException);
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

    [Theory]
    [InlineData("20990101000000_Fake_Future")]
    [InlineData("20000101000000_Fake_Older")]
    public async Task UnknownAppliedMigrationIsRefusedBeforeBackupOrMigration(string migrationId)
    {
        using TestHost host = new();
        StartupCoordinator startup = host.Services.GetRequiredService<StartupCoordinator>();
        await host.Services.GetRequiredService<IFirstRunSetup>()
            .CreateInitialAdminAsync("admin", string.Empty, AdminPassword);

        byte[] key = host.Services.GetRequiredService<DatabaseKeySource>().Key!;
        await using (SqliteConnection connection = SqliteConnectionFactory.Create(host.DbPath))
        {
            await SqliteConnectionFactory.ApplyKeyAndPragmasAsync(connection, key);
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText =
                "INSERT INTO __EFMigrationsHistory (MigrationId, ProductVersion) VALUES ($migrationId, '10.0.0');";
            command.Parameters.AddWithValue("$migrationId", migrationId);
            await command.ExecuteNonQueryAsync();
        }

        List<string> before = await GetAppliedMigrationsAsync(host.DbPath, key);

        BusinessRuleException failure = await Assert.ThrowsAsync<BusinessRuleException>(
            () => startup.MigrateAsync());

        Assert.Equal("SCHEMA_UNKNOWN_MIGRATION", failure.Code);
        Assert.Equal(before, await GetAppliedMigrationsAsync(host.DbPath, key));
        Assert.False(Directory.Exists(Path.Combine(host.DataDir, "backups")));
    }

    private static async Task<List<string>> GetAppliedMigrationsAsync(string dbPath, byte[] key)
    {
        await using SqliteConnection connection = SqliteConnectionFactory.Create(dbPath);
        await SqliteConnectionFactory.ApplyKeyAndPragmasAsync(connection, key);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId;";
        await using SqliteDataReader reader = await command.ExecuteReaderAsync();
        List<string> migrations = [];
        while (await reader.ReadAsync())
        {
            migrations.Add(reader.GetString(0));
        }

        return migrations;
    }

    private sealed class ThrowingBackupService : IBackupService
    {
        public Task<BackupManifest> CreateBackupAsync(CancellationToken cancellationToken = default) =>
            CreateBackupAsync(BackupReason.Routine, cancellationToken);

        public Task<BackupManifest> CreateBackupAsync(
            BackupReason reason = BackupReason.Routine,
            CancellationToken cancellationToken = default) =>
            Task.FromException<BackupManifest>(new IOException("backup target unavailable"));

        public Task<BackupValidationResult> ValidateBackupAsync(string backupPath, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task RestoreBackupAsync(string backupPath, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IReadOnlyList<BackupManifest> ListBackups() => [];

        public void SweepStaleRestoreStaging() { }
    }
}
