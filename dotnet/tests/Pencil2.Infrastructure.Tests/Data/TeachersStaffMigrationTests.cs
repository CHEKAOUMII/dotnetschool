using System.Data.Common;
using System.IO;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

/// <summary>
/// 0003 must land on a database created by the previous migration: it creates the
/// teachers table, rebuilds the three teacher-owned child tables with Restrict FKs
/// to it, and keeps the rows already present in those tables.
/// </summary>
public sealed class TeachersStaffMigrationTests
{
    private const string PreviousMigration = "20261021214653_SoftDeleteUniqueIndexes";
    private const string TeacherMigration = "20261025012000_0003_TeachersStaff";
    private const string Year = "2025/2026";

    [Fact]
    public async Task PreviousDatabaseMigratesToTeacherTableAndRestrictForeignKeys()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(
            Path.GetTempPath(), $"pencil2-teachers-migration-{Guid.NewGuid():N}.db");
        var factory = new Pencil2DbContextFactory(
            dbPath, () => (byte[])key.Clone(), true);
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                IMigrator migrator = db.Database.GetService<IMigrator>();
                await migrator.MigrateAsync(PreviousMigration);
                IReadOnlyList<string> applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.Contains(PreviousMigration, applied);
                Assert.DoesNotContain(TeacherMigration, applied);
                Assert.Null(await ScalarAsync(
                    db, "SELECT name FROM sqlite_master WHERE type = 'table' AND name = 'teachers';"));

                db.Cycles.Add(new Cycle { Code = "C", LabelAr = "C", IsActive = true });
                await db.SaveChangesAsync();
                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO teacher_cycle_affiliations
                        (teacher_id, school_year, cycle_code, source, is_active)
                    VALUES (42, {0}, 'C', 'manual', 1);
                    """,
                    Year);
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.MigrateAsync();
                IReadOnlyList<string> applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.Contains(TeacherMigration, applied);
                Assert.Equal(
                    "teachers",
                    (string?)await ScalarAsync(
                        db, "SELECT name FROM sqlite_master WHERE type = 'table' AND name = 'teachers';"));

                string? indexSql = (string?)await ScalarAsync(
                    db,
                    "SELECT sql FROM sqlite_master WHERE type = 'index' AND name = 'IX_teachers_ppr_school_year';");
                Assert.NotNull(indexSql);
                Assert.Contains("ppr IS NOT NULL", indexSql, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("deleted_at IS NULL", indexSql, StringComparison.OrdinalIgnoreCase);
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                // The orphan child row survives, and a placeholder parent makes
                // the new FK satisfiable until the next import fills it in.
                TeacherCycleAffiliation child = await db.TeacherCycleAffiliations
                    .AsNoTracking()
                    .SingleAsync(a => a.TeacherId == 42);
                Assert.Equal("C", child.CycleCode);

                Teacher placeholder = await db.Teachers.AsNoTracking().SingleAsync(t => t.Id == 42);
                Assert.Equal(Year, placeholder.SchoolYear);
                Assert.Contains("#42", placeholder.FullName, StringComparison.Ordinal);

                Assert.Equal(0, await ForeignKeyCheckCountAsync(db));
            }

            foreach (string table in new[]
                     {
                         "teacher_aliases", "teacher_cycle_affiliations", "teacher_teaching_assignments",
                     })
            {
                await using Pencil2DbContext db = factory.CreateDbContext();
                Assert.Contains(
                    await ForeignKeysAsync(db, table),
                    fk => fk.From == "teacher_id"
                        && fk.Table == "teachers"
                        && fk.OnDelete == "RESTRICT");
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

    private static async Task<object?> ScalarAsync(Pencil2DbContext db, string sql)
    {
        await db.Database.OpenConnectionAsync();
        await using DbCommand command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync();
    }

    private static async Task<long> ForeignKeyCheckCountAsync(Pencil2DbContext db)
    {
        await db.Database.OpenConnectionAsync();
        await using DbCommand command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = "PRAGMA foreign_key_check;";
        await using DbDataReader reader = await command.ExecuteReaderAsync();
        long count = 0;
        while (await reader.ReadAsync())
        {
            count++;
        }

        return count;
    }

    private static async Task<List<(string From, string Table, string OnDelete)>> ForeignKeysAsync(
        Pencil2DbContext db, string table)
    {
        await db.Database.OpenConnectionAsync();
        await using DbCommand command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = $"PRAGMA foreign_key_list('{table}');";
        await using DbDataReader reader = await command.ExecuteReaderAsync();
        List<(string, string, string)> keys = [];
        while (await reader.ReadAsync())
        {
            keys.Add((
                reader.GetString(reader.GetOrdinal("from")),
                reader.GetString(reader.GetOrdinal("table")),
                reader.GetString(reader.GetOrdinal("on_delete"))));
        }

        return keys;
    }

    [Fact]
    public async Task PprMigrationNormalizesUnambiguousIdentitiesAndPreservesConflicts()
    {
        string dbPath = Path.Combine(
            Path.GetTempPath(), $"pencil2-ppr-case-migration-{Guid.NewGuid():N}.db");
        var factory = new Pencil2DbContextFactory(
            dbPath, static () => null, encryptionEnabled: false);
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                IMigrator migrator = db.Database.GetService<IMigrator>();
                await migrator.MigrateAsync("20261129144529_0029_WorkCertificateGender");
                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO teachers (id, school_year, full_name, ppr, is_surplus, is_assigned, active, created_at, updated_at)
                    VALUES
                        (1, '2026/2027', 'Mixed Case', ' ab12345 ', 0, 0, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        (2, '2026/2027', 'Canonical', 'CD99999', 0, 0, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        (3, '2026/2027', 'Colliding Mixed', 'cd99999', 0, 0, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        (4, '2026/2027', 'Localized', char(160) || '٠۱۲۳۴' || char(9), 0, 0, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        (5, '2026/2027', 'Localized Conflict', '١٢٣٤٥', 0, 0, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        (6, '2026/2027', 'Latin Conflict', '12345', 0, 0, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        (7, '2025/2026', 'Previous School Year', '١٢٣٤٥', 0, 0, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                    """);
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.MigrateAsync();
                Assert.Contains("20261129173000_0030_NormalizeTeacherPprCase",
                    await db.Database.GetAppliedMigrationsAsync());
                string?[] pprs = await db.Teachers.OrderBy(teacher => teacher.Id)
                    .Select(teacher => teacher.Ppr).ToArrayAsync();
                string?[] expected = ["AB12345", "CD99999", "cd99999", "01234", "١٢٣٤٥", "12345", "12345"];
                Assert.Equal(expected.AsEnumerable(), pprs);
            }
        }
        finally
        {
            TestDb.ClearPool(dbPath);
            foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
            {
                string path = dbPath + suffix;
                if (File.Exists(path)) { File.Delete(path); }
            }
        }
    }
}
