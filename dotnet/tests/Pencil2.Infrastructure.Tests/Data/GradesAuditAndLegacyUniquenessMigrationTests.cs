using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class GradesAuditAndLegacyUniquenessMigrationTests
{
    private const string AbsenceCycleBackfillMigration = "20261101010000_0016_AbsenceCycleBackfill";
    private const string GradesAuditAndLegacyUniquenessMigration = "20261101020000_0017_GradesAuditAndLegacyUniqueness";

    [Fact]
    public async Task Migration0017BackfillsTimestampsAndEnforcesUniqueness()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(
            Path.GetTempPath(), $"pencil2-grades-audit-migration-{Guid.NewGuid():N}.db");
        var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true);

        try
        {
            // 1. Migrate up to 0016
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                IMigrator migrator = db.Database.GetService<IMigrator>();
                await migrator.MigrateAsync(AbsenceCycleBackfillMigration);

                IReadOnlyList<string> applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.Contains(AbsenceCycleBackfillMigration, applied);
                Assert.DoesNotContain(GradesAuditAndLegacyUniquenessMigration, applied);

                // Insert cycle, subject, student
                await db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO cycles (code, label_ar, sort_order, is_active, created_at, updated_at) " +
                    "VALUES ('qualifiant', 'تأهيلي', 1, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');");

                await db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO education_subjects (subject_code, label_ar, sort_order, is_active, created_at, updated_at) " +
                    "VALUES ('MATH', 'الرياضيات', 1, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');");

                await db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO students (code, full_name, school_year, cycle_code, status, level, school_name, birth_place, registration_type, created_at, updated_at) " +
                    "VALUES ('S001', 'Test Student', '2025/2026', 'qualifiant', 'active', '1', 'School', 'Rabat', 'new', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');");

                // Insert a grade row before 0017 (no created_at / updated_at / deleted_at columns)
                await db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO grades (id, school_year, cycle_code, student_code, subject, grade, semester, subject_code, assessment) " +
                    "VALUES (1, '2025/2026', 'qualifiant', 'S001', 'MATH', 14.5, '1', 'MATH', 'EXAM_1');");

                // Insert a legacy grade row before 0017 (subject_code and assessment NULL)
                await db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO grades (id, school_year, cycle_code, student_code, subject, grade, semester, subject_code, assessment) " +
                    "VALUES (2, '2025/2026', 'qualifiant', 'S001', 'MATH', 12.0, '2', NULL, NULL);");
            }

            // 2. Migrate up to 0017
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                IMigrator migrator = db.Database.GetService<IMigrator>();
                await migrator.MigrateAsync(GradesAuditAndLegacyUniquenessMigration);

                IReadOnlyList<string> applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.Contains(GradesAuditAndLegacyUniquenessMigration, applied);

                // Verify created_at and updated_at were backfilled
                string? createdAt1 = (string?)await ScalarAsync(db, "SELECT created_at FROM grades WHERE id = 1;");
                string? updatedAt1 = (string?)await ScalarAsync(db, "SELECT updated_at FROM grades WHERE id = 1;");
                Assert.Equal("2026-10-31T00:00:00.000Z", createdAt1);
                Assert.Equal("2026-10-31T00:00:00.000Z", updatedAt1);

                string? createdAt2 = (string?)await ScalarAsync(db, "SELECT created_at FROM grades WHERE id = 2;");
                string? updatedAt2 = (string?)await ScalarAsync(db, "SELECT updated_at FROM grades WHERE id = 2;");
                Assert.Equal("2026-10-31T00:00:00.000Z", createdAt2);
                Assert.Equal("2026-10-31T00:00:00.000Z", updatedAt2);

                object? deletedAt1 = await ScalarAsync(db, "SELECT deleted_at FROM grades WHERE id = 1;");
                Assert.Null(deletedAt1);

                // 3. Verify legacy unique index: inserting duplicate active legacy row fails
                var exLegacy = await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO grades (id, school_year, cycle_code, student_code, subject, grade, semester, subject_code, assessment, created_at, updated_at, deleted_at) " +
                    "VALUES (3, '2025/2026', 'qualifiant', 'S001', 'MATH', 16.0, '2', NULL, NULL, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z', NULL);"));
                Assert.Contains("UNIQUE", exLegacy.Message, StringComparison.OrdinalIgnoreCase);

                // Soft-delete row 2
                await db.Database.ExecuteSqlRawAsync(
                    "UPDATE grades SET deleted_at = '2026-11-01T12:00:00.000Z' WHERE id = 2;");

                // Inserting same legacy key row now succeeds because row 2 is soft-deleted
                int insertedLegacy = await db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO grades (id, school_year, cycle_code, student_code, subject, grade, semester, subject_code, assessment, created_at, updated_at, deleted_at) " +
                    "VALUES (4, '2025/2026', 'qualifiant', 'S001', 'MATH', 16.0, '2', NULL, NULL, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z', NULL);");
                Assert.Equal(1, insertedLegacy);

                // 4. Verify identity unique index: inserting duplicate active identity row fails
                var exIdentity = await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO grades (id, school_year, cycle_code, student_code, subject, grade, semester, subject_code, assessment, created_at, updated_at, deleted_at) " +
                    "VALUES (5, '2025/2026', 'qualifiant', 'S001', 'MATH', 18.0, '1', 'MATH', 'EXAM_1', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z', NULL);"));
                Assert.Contains("UNIQUE", exIdentity.Message, StringComparison.OrdinalIgnoreCase);

                // Soft-delete row 1
                await db.Database.ExecuteSqlRawAsync(
                    "UPDATE grades SET deleted_at = '2026-11-01T12:00:00.000Z' WHERE id = 1;");

                // Inserting same identity key row now succeeds because row 1 is soft-deleted
                int insertedIdentity = await db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO grades (id, school_year, cycle_code, student_code, subject, grade, semester, subject_code, assessment, created_at, updated_at, deleted_at) " +
                    "VALUES (6, '2025/2026', 'qualifiant', 'S001', 'MATH', 18.0, '1', 'MATH', 'EXAM_1', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z', NULL);");
                Assert.Equal(1, insertedIdentity);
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
