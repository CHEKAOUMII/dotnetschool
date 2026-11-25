using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Services;
using Pencil2.App.Settings;
using Pencil2.App.Startup;
using Pencil2.Application.Auth;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Backup;
using Pencil2.Infrastructure.Data;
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
    public async Task SchemaHardeningBackupRestoresTheEncryptedDatabaseBeforeCleanup()
    {
        const string legacyMigration = "20261115174147_0024_TeacherProfileDetails";
        const string latestMigration = "20261120193854_0027_ResultsManagementPages";
        using TestHost host = new();
        DatabaseKeyManager keys = host.Services.GetRequiredService<DatabaseKeyManager>();
        DatabaseKeySource source = host.Services.GetRequiredService<DatabaseKeySource>();
        keys.Initialize(AdminPassword);
        source.ProvisionFrom(keys.UnlockWithDpapi);
        IDbContextFactory<Pencil2DbContext> factory =
            host.Services.GetRequiredService<IDbContextFactory<Pencil2DbContext>>();
        string passwordHash = host.Services.GetRequiredService<IPasswordHasher>().Hash(AdminPassword);

        await using (Pencil2DbContext legacy = factory.CreateDbContext())
        {
            await legacy.GetService<IMigrator>().MigrateAsync(legacyMigration);
            await legacy.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cycles (code, label_ar, sort_order, is_active, created_at, updated_at)
                VALUES
                    ('secondary_collegial', 'الثانوي الإعدادي', 1, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                    ('secondary_qualifiant', 'الثانوي التأهيلي', 2, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                INSERT INTO education_subjects (subject_code, label_ar, sort_order, is_active, created_at, updated_at)
                VALUES ('MATH', 'الرياضيات', 1, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                INSERT INTO users (id, name, role, password_hash, disabled, must_change_password, created_at)
                VALUES
                    (1, 'Admin', 'admin', {passwordHash}, 1, 0, '2026-11-01T00:00:00.000Z'),
                    (2, 'admin', 'admin', {passwordHash}, 0, 0, '2026-11-01T00:00:00.000Z');

                INSERT INTO students (id, code, full_name, birth_place, registration_type, school_name, school_year, status, cycle_code, level, created_at, updated_at)
                VALUES
                    (10, 'S-100', 'Student S100', 'Rabat', 'new', 'School', '2025/2026', 'active', 'secondary_collegial', '', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                    (20, 'S-100', 'Student S100', 'Rabat', 'new', 'School', '2026/2027', 'active', 'secondary_qualifiant', '', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                INSERT INTO absences (id, student_id, student_code, month, absence_type, hours, days, school_year, cycle_code, created_at)
                VALUES (50, 10, 'S-100', '2026-10', 'unjustified', 2.0, 0.0, '2026/2027', NULL, '2026-11-01T00:00:00.000Z');

                INSERT INTO grade_import_batches (id, school_year, cycle_code, subject_code, file_name, created_at, inserted, updated)
                VALUES (70, '2026/2027', 'secondary_qualifiant', 'MATH', 'grades-math.xlsx', '2026-11-01T00:00:00.000Z', 1, 0);

                INSERT INTO grades (id, school_year, cycle_code, student_id, student_code, subject, subject_code, assessment, semester, grade, import_batch_id, created_at, updated_at)
                VALUES (80, '2026/2027', 'secondary_qualifiant', 20, 'S-100', 'MATH', 'MATH', 'CC1', 'S1', 15.5, 70, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                INSERT INTO grade_import_changes (id, batch_id, grade_id, action, new_grade)
                VALUES (90, 70, 80, 'insert', 15.5);
                """);
        }
        keys.SetInitialPasswordOwner(2, AdminPassword);

        await host.Services.GetRequiredService<StartupCoordinator>().MigrateAsync();

        List<string> upgradedMigrations = await GetAppliedMigrationsAsync(host.DbPath, source.Key!);
        Assert.Equal(latestMigration, upgradedMigrations[^1]);

        LoginResult login = await host.Services.GetRequiredService<LoginService>().LoginAsync("admin", AdminPassword);
        Assert.True(login.Succeeded, login.Message);
        Assert.Equal(2L, login.User?.Id);

        await using (SqliteConnection upgradedConn = SqliteConnectionFactory.Create(host.DbPath))
        {
            await SqliteConnectionFactory.ApplyKeyAndPragmasAsync(upgradedConn, source.Key!);
            await using SqliteCommand cmd = upgradedConn.CreateCommand();

            cmd.CommandText = "PRAGMA foreign_keys;";
            Assert.Equal(1L, await cmd.ExecuteScalarAsync());

            cmd.CommandText = "SELECT COUNT(*) FROM pragma_foreign_key_check;";
            Assert.Equal(0L, await cmd.ExecuteScalarAsync());

            cmd.CommandText = "SELECT student_id FROM absences WHERE id = 50;";
            Assert.Equal(20L, await cmd.ExecuteScalarAsync());

            cmd.CommandText = "SELECT cycle_code FROM absences WHERE id = 50;";
            Assert.Equal("secondary_qualifiant", await cmd.ExecuteScalarAsync());

            cmd.CommandText = "SELECT COUNT(*) FROM grade_import_batches WHERE id = 70 AND subject_code = 'MATH';";
            Assert.Equal(1L, await cmd.ExecuteScalarAsync());

            cmd.CommandText = "SELECT COUNT(*) FROM grades WHERE id = 80 AND import_batch_id = 70 AND deleted_at IS NULL;";
            Assert.Equal(1L, await cmd.ExecuteScalarAsync());

            cmd.CommandText = "SELECT COUNT(*) FROM grade_import_changes WHERE id = 90 AND batch_id = 70 AND grade_id = 80;";
            Assert.Equal(1L, await cmd.ExecuteScalarAsync());
        }

        IBackupService backup = host.Services.GetRequiredService<IBackupService>();
        BackupManifest manifest = Assert.Single(backup.ListBackups());
        Assert.Equal(BackupReason.PreMigration, manifest.Reason);
        Assert.True(manifest.Encrypted);
        Assert.Equal(legacyMigration, manifest.SchemaVersion);

        string backupPath = Path.Combine(host.DataDir, "backups", manifest.FileName);
        Assert.True((await backup.ValidateBackupAsync(backupPath)).IsValid);
        await backup.RestoreBackupAsync(backupPath);
        Assert.Equal(1, host.Restart.Calls);

        Assert.Equal(legacyMigration, (await GetAppliedMigrationsAsync(host.DbPath, source.Key!))[^1]);
        await using Pencil2DbContext restored = factory.CreateDbContext();
        string[] names = await restored.Database.SqlQueryRaw<string>("SELECT name AS Value FROM users ORDER BY id").ToArrayAsync();
        Assert.Equal(["Admin", "admin"], names);
        long restoredAbsenceStudentId = await restored.Database
            .SqlQueryRaw<long>("SELECT student_id AS Value FROM absences WHERE id = 50")
            .SingleAsync();
        Assert.Equal(10L, restoredAbsenceStudentId);
        long nullCycleCount = await restored.Database
            .SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM absences WHERE id = 50 AND cycle_code IS NULL")
            .SingleAsync();
        Assert.Equal(1L, nullCycleCount);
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
    [InlineData("20990101000000_Fake_Future", "SCHEMA_UNKNOWN_MIGRATION")]
    [InlineData("20000101000000_Fake_Older", "SCHEMA_UNKNOWN_MIGRATION")]
    [InlineData("20261116223000_0025_SchemaDriftAndUniqueIndexes", "SCHEMA_SUPERSEDED_INTEGRITY_MIGRATION")]
    [InlineData("20261116223500_0026_CompositeAnnualForeignKeys", "SCHEMA_SUPERSEDED_INTEGRITY_MIGRATION")]
    public async Task UnsupportedAppliedMigrationIsRefusedBeforeBackupOrMigration(string migrationId, string errorCode)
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

        Assert.Equal(errorCode, failure.Code);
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

        public Task<BackupManifest> ExportBackupAsync(string destinationDirectory, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<BackupValidationResult> ValidateBackupAsync(string backupPath, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task RestoreBackupAsync(string backupPath, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IReadOnlyList<BackupManifest> ListBackups() => [];

        public void SweepStaleRestoreStaging() { }
    }
}
