using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class AbsenceCycleBackfillMigrationTests
{
    private const string ConcurrencyTokensMigration = "20261101000000_0015_ConcurrencyTokens";
    private const string AbsenceCycleBackfillMigration = "20261101010000_0016_AbsenceCycleBackfill";

    [Fact]
    public async Task Migration0016BackfillsCycleCodeFromStudentsAndPreservesUnresolvableRows()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(
            Path.GetTempPath(), $"pencil2-absence-cycle-migration-{Guid.NewGuid():N}.db");
        var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true);

        try
        {
            // 1. Migrate up to 0015
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                IMigrator migrator = db.Database.GetService<IMigrator>();
                await migrator.MigrateAsync(ConcurrencyTokensMigration);

                IReadOnlyList<string> applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.Contains(ConcurrencyTokensMigration, applied);
                Assert.DoesNotContain(AbsenceCycleBackfillMigration, applied);

                // Insert cycle and student
                await db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO cycles (code, label_ar, sort_order, is_active, created_at, updated_at) " +
                    "VALUES ('qualifiant', 'تأهيلي', 1, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');");

                await db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO students (code, full_name, school_year, cycle_code, status, level, school_name, birth_place, registration_type, created_at, updated_at) " +
                    "VALUES ('M001', 'Test Student', '2025/2026', 'qualifiant', 'active', '1', 'School', 'Rabat', 'new', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');");

                // Insert resolvable absence (cycle_code NULL)
                await db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO absences (id, student_code, school_year, month, absence_type, hours, days, cycle_code, created_at) " +
                    "VALUES (101, 'M001', '2025/2026', '2025-10', 'unjustified', 2.0, 0.0, NULL, '2026-11-01T00:00:00.000Z');");

                // Insert resolvable absence_day (cycle_code NULL)
                await db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO absence_days (id, student_code, school_year, absence_date, is_full_day, slots, hours, absence_type, source, cycle_code, created_at) " +
                    "VALUES (201, 'M001', '2025/2026', '2025-10-15', 0, 's1', 2.0, 'unjustified', 'daily', NULL, '2026-11-01T00:00:00.000Z');");

                // Insert unresolvable absence (no matching student, cycle_code NULL)
                await db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO absences (id, student_code, school_year, month, absence_type, hours, days, cycle_code, created_at) " +
                    "VALUES (102, 'UNKNOWN', '2025/2026', '2025-10', 'unjustified', 1.0, 0.0, NULL, '2026-11-01T00:00:00.000Z');");

                // Insert unresolvable absence_day (cycle_code NULL)
                await db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO absence_days (id, student_code, school_year, absence_date, is_full_day, slots, hours, absence_type, source, cycle_code, created_at) " +
                    "VALUES (202, 'UNKNOWN', '2025/2026', '2025-10-16', 0, 's1', 1.0, 'unjustified', 'daily', NULL, '2026-11-01T00:00:00.000Z');");
            }

            // 2. Migrate up to 0016
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                IMigrator migrator = db.Database.GetService<IMigrator>();
                await migrator.MigrateAsync(AbsenceCycleBackfillMigration);

                IReadOnlyList<string> applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.Contains(AbsenceCycleBackfillMigration, applied);

                // Check resolvable rows were filled
                string? cycle101 = (string?)await ScalarAsync(db, "SELECT cycle_code FROM absences WHERE id = 101;");
                Assert.Equal("qualifiant", cycle101);

                string? cycle201 = (string?)await ScalarAsync(db, "SELECT cycle_code FROM absence_days WHERE id = 201;");
                Assert.Equal("qualifiant", cycle201);

                // Check unresolvable rows remain NULL
                object? cycle102 = await ScalarAsync(db, "SELECT cycle_code FROM absences WHERE id = 102;");
                Assert.Null(cycle102);

                object? cycle202 = await ScalarAsync(db, "SELECT cycle_code FROM absence_days WHERE id = 202;");
                Assert.Null(cycle202);
            }
        }
        finally
        {
            TestDb.ClearPool(dbPath);
            string[] suffixes = ["", "-wal", "-shm", "-journal"];
            foreach (string suffix in suffixes)
            {
                string path = dbPath + suffix;
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
        }
    }

    private static async Task<object?> ScalarAsync(Pencil2DbContext db, string sql)
    {
        await db.Database.OpenConnectionAsync();
        await using System.Data.Common.DbCommand cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = sql;
        object? val = await cmd.ExecuteScalarAsync();
        if (val is DBNull)
        {
            return null;
        }

        return val;
    }
}
