// 03 P1-01: runtime model/migration parity gate. Pencil2DbContextFactory no longer
// suppresses RelationalEventId.PendingModelChangesWarning, so a model change without a
// matching migration fails at migrate/startup. This test surfaces the same drift in CI
// using the production factory's context and the latest migration snapshot.

using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class ModelMigrationParityTests
{
    [Fact]
    public async Task RuntimeFactoryModelMatchesLatestMigrationSnapshot()
    {
        string dbPath = Path.Combine(
            Path.GetTempPath(), $"pencil2-model-parity-{Guid.NewGuid():N}.db");
        var factory = new Pencil2DbContextFactory(
            dbPath, static () => null, encryptionEnabled: false);

        try
        {
            await using Pencil2DbContext db = factory.CreateDbContext();

            IReadOnlyList<string> migrations = db.Database.GetMigrations().ToList();
            Assert.NotEmpty(migrations);
            Assert.NotNull(db.GetService<IMigrationsAssembly>().ModelSnapshot);

            Assert.False(
                db.Database.HasPendingModelChanges(),
                "The runtime model differs from the latest migration snapshot. Add a migration "
                + "for the model change instead of suppressing PendingModelChangesWarning.");

            await db.Database.MigrateAsync();

            IReadOnlyList<string> applied =
                (await db.Database.GetAppliedMigrationsAsync()).ToList();
            Assert.Equal(migrations, applied);

            await db.Database.OpenConnectionAsync();
            await using DbCommand cmd = db.Database.GetDbConnection().CreateCommand();
            cmd.CommandText = "PRAGMA foreign_key_check;";
            await using DbDataReader reader = await cmd.ExecuteReaderAsync();
            Assert.False(
                await reader.ReadAsync(),
                "PRAGMA foreign_key_check returned violations after MigrateAsync().");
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

    [Fact]
    public async Task MigratedSchemaEnforcesRawExpressionTeachingAssignmentUniqueIndex()
    {
        string dbPath = Path.Combine(
            Path.GetTempPath(), $"pencil2-model-parity-expr-{Guid.NewGuid():N}.db");
        var factory = new Pencil2DbContextFactory(
            dbPath, static () => null, encryptionEnabled: false);

        try
        {
            await using Pencil2DbContext db = factory.CreateDbContext();
            await SqliteMigrationRunner.MigrateAsync(db);

            await db.Database.OpenConnectionAsync();
            await using (DbCommand cmd = db.Database.GetDbConnection().CreateCommand())
            {
                cmd.CommandText =
                    "SELECT sql FROM sqlite_schema WHERE type = 'index' AND tbl_name = 'teacher_teaching_assignments' AND name = 'ix_teacher_teaching_assignments_unique_scope';";
                string? indexSql = (string?)await cmd.ExecuteScalarAsync();
                Assert.NotNull(indexSql);
                Assert.Contains("UNIQUE", indexSql, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("IFNULL(\"level_code\", char(0))", indexSql, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("IFNULL(\"section\", char(0))", indexSql, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("IFNULL(\"subject_code\", char(0))", indexSql, StringComparison.OrdinalIgnoreCase);
            }

            await db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO cycles (code, label_ar, sort_order, is_active, created_at, updated_at)
                VALUES ('secondary_collegial', 'الثانوي الإعدادي', 2, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                INSERT INTO education_levels (level_code, cycle_code, label_ar, sort_order, is_active, is_wildcard, created_at, updated_at)
                VALUES ('1AC', 'secondary_collegial', 'الأولى إعدادي', 1, 1, 0, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                INSERT INTO teachers (id, school_year, full_name, is_surplus, is_assigned, active, created_at, updated_at)
                VALUES (1, '2026/2027', 'Teacher 1', 0, 1, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                INSERT INTO teacher_teaching_assignments (teacher_id, school_year, cycle_code, level_code, section, subject_code, source, is_active)
                VALUES (1, '2026/2027', 'secondary_collegial', NULL, NULL, NULL, 'manual', 1);
                """);

            // Duplicate NULL-scope teaching assignment must be rejected by the raw expression index.
            SqliteException duplicateEx = await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO teacher_teaching_assignments (teacher_id, school_year, cycle_code, level_code, section, subject_code, source, is_active)
                VALUES (1, '2026/2027', 'secondary_collegial', NULL, NULL, NULL, 'manual', 0);
                """));
            Assert.Contains("UNIQUE", duplicateEx.Message, StringComparison.OrdinalIgnoreCase);

            // Distinct non-null level_code scope succeeds.
            await db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO teacher_teaching_assignments (teacher_id, school_year, cycle_code, level_code, section, subject_code, source, is_active)
                VALUES (1, '2026/2027', 'secondary_collegial', '1AC', NULL, NULL, 'manual', 1);
                """);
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
