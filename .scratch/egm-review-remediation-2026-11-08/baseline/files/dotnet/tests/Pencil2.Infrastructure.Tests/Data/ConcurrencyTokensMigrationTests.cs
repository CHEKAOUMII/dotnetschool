using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class ConcurrencyTokensMigrationTests
{
    private const string PreviousMigration = "20261030224635_0014_StudentProfile";
    private const string ConcurrencyTokensMigration = "20261101000000_0015_ConcurrencyTokens";

    [Fact]
    public async Task Migration0015UpgradesFrom0014AndPreservesData()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(
            Path.GetTempPath(), $"pencil2-concurrency-tokens-migration-{Guid.NewGuid():N}.db");
        var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true);

        try
        {
            // 1. Migrate up to 0014
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                IMigrator migrator = db.Database.GetService<IMigrator>();
                await migrator.MigrateAsync(PreviousMigration);

                IReadOnlyList<string> applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.Contains(PreviousMigration, applied);
                Assert.DoesNotContain(ConcurrencyTokensMigration, applied);

                // Insert cycle, student and teacher rows in 0014 schema
                await db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO cycles (code, label_ar, sort_order, is_active, created_at, updated_at) " +
                    "VALUES ('qualifiant', 'تأهيلي', 1, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');");

                await db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO students (code, full_name, school_year, cycle_code, status, level, school_name, birth_place, registration_type, created_at, updated_at) " +
                    "VALUES ('M001', 'Test Student', '2025/2026', 'qualifiant', 'active', '1', 'School', 'Rabat', 'new', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');");

                await db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO teachers (full_name, school_year, created_at, updated_at) " +
                    "VALUES ('Test Teacher', '2025/2026', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');");
            }

            // 2. Migrate up to 0015
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                IMigrator migrator = db.Database.GetService<IMigrator>();
                await migrator.MigrateAsync(ConcurrencyTokensMigration);

                IReadOnlyList<string> applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.Contains(ConcurrencyTokensMigration, applied);

                // Verify data preserved
                string? studentName = (string?)await ScalarAsync(db, "SELECT full_name FROM students WHERE code = 'M001';");
                Assert.Equal("Test Student", studentName);

                string? teacherName = (string?)await ScalarAsync(db, "SELECT full_name FROM teachers WHERE school_year = '2025/2026';");
                Assert.Equal("Test Teacher", teacherName);
            }

            // 3. Roll back to 0014
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                IMigrator migrator = db.Database.GetService<IMigrator>();
                await migrator.MigrateAsync(PreviousMigration);

                IReadOnlyList<string> applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.Contains(PreviousMigration, applied);
                Assert.DoesNotContain(ConcurrencyTokensMigration, applied);

                string? studentName = (string?)await ScalarAsync(db, "SELECT full_name FROM students WHERE code = 'M001';");
                Assert.Equal("Test Student", studentName);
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
        if (db.Database.CurrentTransaction is not null)
        {
            cmd.Transaction = db.Database.CurrentTransaction.GetDbTransaction();
        }

        return await cmd.ExecuteScalarAsync();
    }
}
