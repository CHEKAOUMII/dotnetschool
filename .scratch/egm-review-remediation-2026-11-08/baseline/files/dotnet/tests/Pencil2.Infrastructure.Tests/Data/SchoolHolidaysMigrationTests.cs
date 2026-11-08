using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class SchoolHolidaysMigrationTests
{
    private const string Migration0017 = "20261101020000_0017_GradesAuditAndLegacyUniqueness";
    private const string Migration0018 = "20261101030000_0018_SchoolHolidays";

    [Fact]
    public async Task Migration0018CreatesSchoolHolidaysTableAndUniqueIndex()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(
            Path.GetTempPath(), $"pencil2-holidays-migration-{Guid.NewGuid():N}.db");
        var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true);

        try
        {
            // 1. Migrate up to 0017
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                IMigrator migrator = db.Database.GetService<IMigrator>();
                await migrator.MigrateAsync(Migration0017);

                IReadOnlyList<string> applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.Contains(Migration0017, applied);
                Assert.DoesNotContain(Migration0018, applied);
            }

            // 2. Migrate up to 0018
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                IMigrator migrator = db.Database.GetService<IMigrator>();
                await migrator.MigrateAsync(Migration0018);

                IReadOnlyList<string> applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.Contains(Migration0018, applied);

                // Insert a holiday
                await db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO school_holidays (school_year, holiday_date, label, created_at, updated_at, deleted_at) " +
                    "VALUES ('2025/2026', '2025-11-18', 'National Day', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z', NULL);");

                // Inserting duplicate active holiday for same school_year and holiday_date fails
                var ex = await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO school_holidays (school_year, holiday_date, label, created_at, updated_at, deleted_at) " +
                    "VALUES ('2025/2026', '2025-11-18', 'Duplicate National Day', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z', NULL);"));
                Assert.Contains("UNIQUE", ex.Message, StringComparison.OrdinalIgnoreCase);

                // Soft-delete the first holiday
                await db.Database.ExecuteSqlRawAsync(
                    "UPDATE school_holidays SET deleted_at = '2026-11-01T01:00:00.000Z' WHERE holiday_date = '2025-11-18';");

                // Re-inserting now succeeds because deleted_at IS NOT NULL on previous
                await db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO school_holidays (school_year, holiday_date, label, created_at, updated_at, deleted_at) " +
                    "VALUES ('2025/2026', '2025-11-18', 'Re-entered National Day', '2026-11-01T02:00:00.000Z', '2026-11-01T02:00:00.000Z', NULL);");
            }

            // 3. Rollback to 0017
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                IMigrator migrator = db.Database.GetService<IMigrator>();
                await migrator.MigrateAsync(Migration0017);

                IReadOnlyList<string> applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.DoesNotContain(Migration0018, applied);

                var exTableDropped = await Assert.ThrowsAsync<SqliteException>(() =>
                    db.Database.ExecuteSqlRawAsync("SELECT COUNT(*) FROM school_holidays;"));
                Assert.Contains("no such table", exTableDropped.Message, StringComparison.OrdinalIgnoreCase);
            }
        }
        finally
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
}
