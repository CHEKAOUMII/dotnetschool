using System.Data.Common;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Pencil2.Application.Auth;
using Pencil2.Infrastructure.Auth;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class Migration0025ReviewRegressionTests
{
    private const string Migration0024 = "20261115174147_0024_TeacherProfileDetails";
    private const string Migration0025 = "20261116223000_0025_SchemaDriftAndUniqueIndexesRevised";

    [Fact]
    public async Task UpgradePrefersEnabledAdminWithSupportedHashAndPreservesLogin()
    {
        const string password = "Adm1n-passw0rd!";
        string supportedHash = new PasswordHasher().Hash(password);
        (string dbPath, Pencil2DbContextFactory factory) = CreateFactory("supported-survivor");

        try
        {
            await using (Pencil2DbContext setup = factory.CreateDbContext())
            {
                await setup.GetService<IMigrator>().MigrateAsync(Migration0024);
                await setup.Database.ExecuteSqlInterpolatedAsync(
                    $"""
                    INSERT INTO users (id, name, email, role, password_hash, disabled, must_change_password, created_at)
                    VALUES
                        (1, 'Admin', 'broken@school.test', 'admin', 'not-a-supported-password-hash', 0, 0, '2026-11-01T00:00:00.000Z'),
                        (2, 'admin', 'admin@school.test', 'admin', {supportedHash}, 0, 0, '2026-11-01T00:00:00.000Z');
                    """);
            }

            await using (Pencil2DbContext upgraded = factory.CreateDbContext())
            {
                await upgraded.GetService<IMigrator>().MigrateAsync(Migration0025);

                Assert.Equal("Admin_dup_1", await ScalarAsync(upgraded, "SELECT name FROM users WHERE id = 1;"));
                Assert.Equal(1L, await ScalarAsync(upgraded, "SELECT disabled FROM users WHERE id = 1;"));
                Assert.Equal("admin", await ScalarAsync(upgraded, "SELECT name FROM users WHERE id = 2;"));
                Assert.Equal(0L, await ScalarAsync(upgraded, "SELECT disabled FROM users WHERE id = 2;"));
                Assert.Equal(supportedHash, await ScalarAsync(upgraded, "SELECT password_hash FROM users WHERE id = 2;"));
                Assert.Equal(0L, await ScalarAsync(
                    upgraded,
                    "SELECT COUNT(*) FROM audit_log WHERE entity_type = 'UserAccount' AND (before_json LIKE '%not-a-supported-password-hash%' OR after_json LIKE '%not-a-supported-password-hash%');"));
            }

            // Continue to the current schema: the ADR 0004 migration maps the
            // legacy admin accounts to directeur and backfills full_name.
            await using (Pencil2DbContext latest = factory.CreateDbContext())
            {
                await latest.GetService<IMigrator>().MigrateAsync();
                Assert.Equal("directeur", await ScalarAsync(latest, "SELECT role FROM users WHERE id = 2;"));
                Assert.Equal("admin", await ScalarAsync(latest, "SELECT full_name FROM users WHERE id = 2;"));
            }

            var store = new EfUserCredentialStore(factory, TimeProvider.System);
            var login = new LoginService(new PasswordHasher(), store, new SessionContext(), TimeProvider.System);
            LoginResult result = await login.LoginAsync("ADMIN", password);

            Assert.True(result.Succeeded);
            Assert.NotNull(result.User);
            Assert.Equal(2L, result.User!.Id);
            Assert.Equal("directeur", result.User.Role);
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task UpgradeRefusesSameNamedRedefinedIndexBeforeMutation()
    {
        (string dbPath, Pencil2DbContextFactory factory) = CreateFactory("same-name-index");

        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.GetService<IMigrator>().MigrateAsync(Migration0024);
                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO users (id, name, email, role, password_hash, disabled, must_change_password, created_at)
                    VALUES
                        (1, 'Admin', 'one@school.test', 'admin', 'broken', 0, 0, '2026-11-01T00:00:00.000Z'),
                        (2, 'admin', 'two@school.test', 'teacher', 'broken', 0, 0, '2026-11-01T00:00:00.000Z');
                    DROP INDEX "IX_users_name";
                    ALTER TABLE "users" ADD COLUMN "na me" TEXT;
                    CREATE INDEX "IX_users_name" ON "users" ("na me");
                    """);

                await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(
                    () => db.GetService<IMigrator>().MigrateAsync(Migration0025));

                Assert.Equal("admin", await ScalarAsync(db, "SELECT name FROM users WHERE id = 2;"));
                Assert.Equal(0L, await ScalarAsync(db, "SELECT disabled FROM users WHERE id = 2;"));
                Assert.Equal(0L, await ScalarAsync(db, "SELECT COUNT(*) FROM audit_log;"));
                Assert.Equal("CREATE INDEX \"IX_users_name\" ON \"users\" (\"na me\")",
                    await ScalarAsync(db, "SELECT sql FROM sqlite_schema WHERE name = 'IX_users_name';"));
                Assert.DoesNotContain(Migration0025, await db.Database.GetAppliedMigrationsAsync());
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task DownRefusesSameNamedRedefinedIndexAndTempTrigger()
    {
        (string dbPath, Pencil2DbContextFactory factory) = CreateFactory("down-same-name-index");

        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.GetService<IMigrator>().MigrateAsync(Migration0025);
                await db.Database.OpenConnectionAsync();
                await db.Database.ExecuteSqlRawAsync(
                    """
                    DROP INDEX "ix_grades_identity_active";
                    CREATE INDEX "ix_grades_identity_active" ON "grades" ("subject");
                    CREATE TEMP TRIGGER "custom_temp_users_guard"
                    BEFORE UPDATE ON main."users"
                    BEGIN
                        SELECT 1;
                    END;
                    """);

                await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(
                    () => db.GetService<IMigrator>().MigrateAsync(Migration0024));

                Assert.Contains(Migration0025, await db.Database.GetAppliedMigrationsAsync());
                Assert.Equal("CREATE INDEX \"ix_grades_identity_active\" ON \"grades\" (\"subject\")",
                    await ScalarAsync(db, "SELECT sql FROM main.sqlite_schema WHERE name = 'ix_grades_identity_active';"));
                Assert.Equal(1L, await ScalarAsync(
                    db,
                    "SELECT COUNT(*) FROM temp.sqlite_temp_schema WHERE type = 'trigger' AND name = 'custom_temp_users_guard';"));

                await db.Database.ExecuteSqlRawAsync(
                    """
                    DROP INDEX "ix_grades_identity_active";
                    CREATE UNIQUE INDEX "ix_grades_identity_active"
                    ON "grades" ("school_year", "student_code", "subject_code", "assessment", "semester")
                    WHERE subject_code IS NOT NULL AND assessment IS NOT NULL AND semester IS NOT NULL AND deleted_at IS NULL;
                    """);

                await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(
                    () => db.GetService<IMigrator>().MigrateAsync(Migration0024));

                Assert.Contains(Migration0025, await db.Database.GetAppliedMigrationsAsync());
                Assert.Equal(1L, await ScalarAsync(
                    db,
                    "SELECT COUNT(*) FROM temp.sqlite_temp_schema WHERE type = 'trigger' AND name = 'custom_temp_users_guard';"));
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task UpAndDownAcceptCanonical0025IndexDefinitions()
    {
        (string dbPath, Pencil2DbContextFactory factory) = CreateFactory("canonical-indexes");

        try
        {
            await using Pencil2DbContext db = factory.CreateDbContext();
            IMigrator migrator = db.GetService<IMigrator>();

            await migrator.MigrateAsync(Migration0024);
            await migrator.MigrateAsync(Migration0025);
            await migrator.MigrateAsync(Migration0024);

            Assert.DoesNotContain(Migration0025, await db.Database.GetAppliedMigrationsAsync());
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    private static (string DbPath, Pencil2DbContextFactory Factory) CreateFactory(string prefix)
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(
            Path.GetTempPath(),
            $"pencil2-migration0025-review-{prefix}-{Guid.NewGuid():N}.db");
        return (dbPath, new Pencil2DbContextFactory(
            dbPath,
            () => (byte[])key.Clone(),
            encryptionEnabled: true));
    }

    private static async Task<object?> ScalarAsync(Pencil2DbContext db, string sql)
    {
        await db.Database.OpenConnectionAsync();
        await using DbCommand command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = sql;
        object? value = await command.ExecuteScalarAsync();
        return value is DBNull ? null : value;
    }

    private static void DeleteDatabase(string dbPath)
    {
        TestDb.ClearPool(dbPath);
        foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
        {
            string path = dbPath + suffix;
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }
}
