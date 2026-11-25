using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class Migration0026ReviewRegressionTests
{
    private const string Migration0025 = "20261116223000_0025_SchemaDriftAndUniqueIndexesRevised";
    private const string Migration0026 = "20261116223500_0026_CompositeAnnualForeignKeysRevised";

    [Fact]
    public async Task Upgrade0026UsesCanonicalAliasScopeAndPreservesMainSequenceOnCallerConnection()
    {
        var (dbPath, factory) = CreateEncryptedFactory("0026-review-canonical-scope");
        try
        {
            await using Pencil2DbContext db = factory.CreateDbContext();
            await db.Database.OpenConnectionAsync();
            await db.Database.GetService<IMigrator>().MigrateAsync(Migration0025);
            await db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO cycles (code, label_ar, sort_order, is_active, created_at, updated_at)
                VALUES
                    ('primary', 'Primary', 1, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                    ('qual', 'Alias qualifiant', 2, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                    ('secondary_qualifiant', 'Qualifiant', 3, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                INSERT INTO education_levels (level_code, cycle_code, label_ar, sort_order, is_active, is_wildcard, created_at, updated_at)
                VALUES
                    ('ALIAS', 'qual', 'Alias level', 1, 1, 0, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                    ('CANON', 'secondary_qualifiant', 'Canonical level', 1, 1, 0, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                INSERT INTO sections (section_code, raw_name, normalized_name, normalizer_version, cycle_code, school_year, level_code, is_active, created_at, updated_at)
                VALUES
                    ('SHARED-1', 'Shared', 'shared', 1, 'qual', '2026/2027', 'ALIAS', 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                    ('SHARED-1', 'Shared', 'shared', 1, 'secondary_qualifiant', '2026/2027', 'CANON', 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                INSERT INTO students (id, code, full_name, birth_place, registration_type, school_name, school_year, status, cycle_code, level, section, created_at, updated_at)
                VALUES
                    (10, 'S_ALIAS', 'Alias Student', 'Rabat', 'new', 'School', '2026/2027', 'active', 'qual', 'ALIAS', 'SHARED-1', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                INSERT INTO students (id, code, full_name, birth_place, registration_type, school_name, school_year, status, cycle_code, level, section, created_at, updated_at, deleted_at)
                VALUES
                    (11, 'S_AMBIGUOUS', 'Historical Alias Student', 'Rabat', 'new', 'School', '2026/2027', 'active', 'qual', 'ALIAS', 'SHARED-1', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z', '2026-11-02T00:00:00.000Z'),
                    (12, 'S_AMBIGUOUS', 'Historical Canonical Student', 'Rabat', 'new', 'School', '2026/2027', 'active', 'secondary_qualifiant', 'CANON', 'SHARED-1', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z', '2026-11-02T00:00:00.000Z');

                INSERT INTO absences (id, student_id, student_code, month, absence_type, hours, days, school_year, cycle_code, created_at)
                VALUES
                    (20, 10, ' S_ALIAS ', '2026-10', 'unjustified', 1, 0, '2026/2027', NULL, '2026-11-01T00:00:00.000Z'),
                    (21, NULL, 'S_AMBIGUOUS', '2026-10', 'unjustified', 1, 0, '2026/2027', NULL, '2026-11-01T00:00:00.000Z');

                INSERT INTO class_session_status (id, section, session_date, slot, status, school_year, cycle_code, created_at)
                VALUES
                    (30, ' SHARED-1 ', '2026-10-05', 'S1', 'done', '2026/2027', NULL, '2026-10-05T08:00:00.000Z'),
                    (31, 'SHARED-1', '2026-10-05', 'S1', 'done', '2026/2027', 'secondary_qualifiant', '2026-10-05T08:01:00.000Z');

                INSERT INTO users (id, created_at, disabled, must_change_password, name, role)
                VALUES
                    (1, '2026-11-01T00:00:00.000Z', 0, 0, 'first', 'admin'),
                    (500, '2026-11-01T00:00:00.000Z', 0, 0, 'five-hundred', 'admin');
                DELETE FROM users;

                CREATE TEMP TABLE "caller_decoy" (
                    "id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                    "value" TEXT NULL
                );
                INSERT INTO "caller_decoy" ("value") VALUES ('allocated');
                """);

            await db.Database.GetService<IMigrator>().MigrateAsync(Migration0026);

            Assert.Equal(10L, await ScalarAsync(db, "SELECT student_id FROM absences WHERE id = 20;"));
            Assert.Equal("S_ALIAS", await ScalarAsync(db, "SELECT student_code FROM absences WHERE id = 20;"));
            Assert.Equal("secondary_qualifiant", await ScalarAsync(db, "SELECT cycle_code FROM absences WHERE id = 20;"));
            Assert.Null(await ScalarAsync(db, "SELECT id FROM absences WHERE id = 21;"));
            Assert.Equal(1L, await ScalarAsync(db, """
                SELECT COUNT(*)
                FROM class_session_status
                WHERE id IN (30, 31)
                  AND deleted_at IS NULL
                  AND section = 'SHARED-1'
                  AND cycle_code = 'secondary_qualifiant';
                """));
            Assert.Equal(1L, await ScalarAsync(db, "SELECT COUNT(*) FROM class_session_status WHERE id IN (30, 31) AND deleted_at IS NOT NULL;"));
            Assert.True(
                Convert.ToInt64(await ScalarAsync(db, "SELECT seq FROM main.sqlite_sequence WHERE name = 'users';"), CultureInfo.InvariantCulture) >= 500L);

            await db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO users (created_at, disabled, must_change_password, name, role)
                VALUES ('2026-11-02T00:00:00.000Z', 0, 0, 'after-rebuild', 'admin');
                """);
            Assert.True(
                Convert.ToInt64(await ScalarAsync(db, "SELECT id FROM users WHERE name = 'after-rebuild';"), CultureInfo.InvariantCulture) > 500L);
            Assert.Empty(await ForeignKeyViolationsAsync(db));
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task Up0026RejectsTempTriggersAndSameNameRedefinedIndexesBeforeMutation()
    {
        var (dbPath, factory) = CreateEncryptedFactory("0026-review-up-preflight");
        try
        {
            await using Pencil2DbContext db = factory.CreateDbContext();
            await db.Database.GetService<IMigrator>().MigrateAsync(Migration0025);
            await db.Database.OpenConnectionAsync();
            await db.Database.ExecuteSqlRawAsync(
                """
                CREATE TEMP TRIGGER "caller_absence_trigger"
                AFTER INSERT ON main."absences"
                BEGIN
                    SELECT 1;
                END;
                """);

            SqliteException tempTriggerFailure = await Assert.ThrowsAsync<SqliteException>(
                () => db.Database.GetService<IMigrator>().MigrateAsync(Migration0026));
            Assert.Contains("temp schema object", tempTriggerFailure.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Migration0026, await db.Database.GetAppliedMigrationsAsync());
            Assert.Equal(1L, await ScalarAsync(db, "SELECT COUNT(*) FROM temp.sqlite_schema WHERE name = 'caller_absence_trigger';"));

            await db.Database.ExecuteSqlRawAsync(
                """
                DROP TRIGGER temp."caller_absence_trigger";
                DROP INDEX main."IX_absences_school_year_cycle_code";
                CREATE INDEX main."IX_absences_school_year_cycle_code" ON "absences" ("month");
                """);

            SqliteException redefinedFailure = await Assert.ThrowsAsync<SqliteException>(
                () => db.Database.GetService<IMigrator>().MigrateAsync(Migration0026));
            Assert.Contains("custom index on rebuilt table \"absences\"", redefinedFailure.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Migration0026, await db.Database.GetAppliedMigrationsAsync());
            Assert.Contains(
                "absences\" (\"month\")",
                await ScalarAsync(db, "SELECT sql FROM main.sqlite_schema WHERE name = 'IX_absences_school_year_cycle_code';") as string,
                StringComparison.OrdinalIgnoreCase);
            Assert.Equal(0L, await ScalarAsync(db, "SELECT COUNT(*) FROM audit_log;"));
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task Down0026RejectsSameNameRedefinedIndexAndKeepsCanonicalSchema()
    {
        var (dbPath, factory) = CreateEncryptedFactory("0026-review-down-preflight");
        try
        {
            await using Pencil2DbContext db = factory.CreateDbContext();
            await db.Database.GetService<IMigrator>().MigrateAsync(Migration0026);
            await db.Database.OpenConnectionAsync();
            await db.Database.ExecuteSqlRawAsync(
                """
                DROP INDEX main."IX_absences_cycle_code";
                CREATE INDEX main."IX_absences_cycle_code" ON "absences" ("month");
                """);

            SqliteException failure = await Assert.ThrowsAsync<SqliteException>(
                () => db.Database.GetService<IMigrator>().MigrateAsync(Migration0025));

            Assert.Contains("custom index on rebuilt table \"absences\"", failure.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(Migration0026, await db.Database.GetAppliedMigrationsAsync());
            Assert.Contains(
                "absences\" (\"month\")",
                await ScalarAsync(db, "SELECT sql FROM main.sqlite_schema WHERE name = 'IX_absences_cycle_code';") as string,
                StringComparison.OrdinalIgnoreCase);
            Assert.Empty(await ForeignKeyViolationsAsync(db));
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task Upgrade0026PreservesRecoverableAttendanceCollidingWithInvalidOrUnresolvableCycleAndAuditsDuplicatesOnce()
    {
        var (dbPath, factory) = CreateEncryptedFactory("0026-review-attendance-invalid-collision");
        try
        {
            await using Pencil2DbContext db = factory.CreateDbContext();
            await db.Database.OpenConnectionAsync();
            await db.Database.GetService<IMigrator>().MigrateAsync(Migration0025);
            await db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO cycles (code, label_ar, sort_order, is_active, created_at, updated_at)
                VALUES
                    ('primary', 'Primary', 1, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                    ('secondary_qualifiant', 'Qualifiant', 2, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                INSERT INTO education_levels (level_code, cycle_code, label_ar, sort_order, is_active, is_wildcard, created_at, updated_at)
                VALUES
                    ('L1', 'primary', 'Level 1 Primary', 1, 1, 0, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                    ('L1', 'secondary_qualifiant', 'Level 1 Qualifiant', 1, 1, 0, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                INSERT INTO sections (section_code, raw_name, normalized_name, normalizer_version, cycle_code, school_year, level_code, is_active, created_at, updated_at)
                VALUES
                    ('1A', '1A', '1a', 1, 'secondary_qualifiant', '2026/2027', 'L1', 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                    ('1B', '1B', '1b', 1, 'primary', '2026/2027', 'L1', 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                INSERT INTO students (id, code, full_name, birth_place, registration_type, school_name, school_year, status, cycle_code, level, section, created_at, updated_at)
                VALUES
                    (10, 'S1', 'Student One', 'Rabat', 'new', 'School', '2026/2027', 'active', 'secondary_qualifiant', 'L1', '1A', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                    (20, 'S2', 'Student Two', 'Rabat', 'new', 'School', '2026/2027', 'active', 'secondary_qualifiant', 'L1', '1A', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                    (30, 'S3', 'Student Three A', 'Rabat', 'new', 'School', '2026/2027', 'active', 'secondary_qualifiant', 'L1', '1A', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                    (31, ' S3 ', 'Student Three B', 'Rabat', 'new', 'School', '2026/2027', 'active', 'primary', 'L1', '1B', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                INSERT INTO absences (id, student_id, student_code, month, absence_type, hours, days, school_year, cycle_code, created_at)
                VALUES
                    -- Invalid-cycle row collides with recoverable whitespace-code row on S1.
                    (101, 10, 'S1', '2026-10', 'unjustified', 2, 0, '2026/2027', 'invalid', '2026-11-01T00:00:00.000Z'),
                    (102, 10, ' S1 ', '2026-10', 'unjustified', 3, 0, '2026/2027', NULL, '2026-11-01T00:00:00.000Z'),
                    -- Valid-cycle row collides with recoverable whitespace-code row on S2 (must soft-delete duplicate with single audit entry).
                    (103, 20, 'S2', '2026-10', 'unjustified', 1, 0, '2026/2027', 'secondary_qualifiant', '2026-11-01T00:00:00.000Z'),
                    (104, 20, ' S2 ', '2026-10', 'unjustified', 4, 0, '2026/2027', NULL, '2026-11-01T00:00:00.000Z'),
                    -- Unresolvable NULL-cycle row (ambiguous across students 30 & 31) collides with directly-resolvable row on S3.
                    (105, NULL, 'S3', '2026-10', 'unjustified', 1, 0, '2026/2027', NULL, '2026-11-01T00:00:00.000Z'),
                    (106, 30, ' S3 ', '2026-10', 'unjustified', 5, 0, '2026/2027', NULL, '2026-11-01T00:00:00.000Z');

                INSERT INTO absence_days (id, student_id, student_code, absence_date, absence_type, is_full_day, hours, slots, source, school_year, cycle_code, created_at)
                VALUES
                    (201, 10, 'S1', '2026-10-05', 'unjustified', 1, 4, '[]', 'manual', '2026/2027', 'invalid', '2026-11-01T00:00:00.000Z'),
                    (202, 10, ' S1 ', '2026-10-05', 'unjustified', 1, 4, '[]', 'manual', '2026/2027', NULL, '2026-11-01T00:00:00.000Z'),
                    (203, 20, 'S2', '2026-10-05', 'unjustified', 1, 4, '[]', 'manual', '2026/2027', 'secondary_qualifiant', '2026-11-01T00:00:00.000Z'),
                    (204, 20, ' S2 ', '2026-10-05', 'unjustified', 1, 4, '[]', 'manual', '2026/2027', NULL, '2026-11-01T00:00:00.000Z'),
                    (205, NULL, 'S3', '2026-10-05', 'unjustified', 1, 4, '[]', 'manual', '2026/2027', NULL, '2026-11-01T00:00:00.000Z'),
                    (206, 30, ' S3 ', '2026-10-05', 'unjustified', 1, 4, '[]', 'manual', '2026/2027', NULL, '2026-11-01T00:00:00.000Z');
                """);

            await db.Database.GetService<IMigrator>().MigrateAsync(Migration0026);

            // S1: invalid-cycle rows 101/201 hard-deleted; recoverable rows 102/202 survive active with canonical code & cycle.
            Assert.Null(await ScalarAsync(db, "SELECT id FROM absences WHERE id = 101;"));
            Assert.Equal("S1", await ScalarAsync(db, "SELECT student_code FROM absences WHERE id = 102 AND deleted_at IS NULL;"));
            Assert.Equal("secondary_qualifiant", await ScalarAsync(db, "SELECT cycle_code FROM absences WHERE id = 102 AND deleted_at IS NULL;"));
            Assert.Equal(1L, await ScalarAsync(db, "SELECT COUNT(*) FROM audit_log WHERE entity_type = 'Absence' AND entity_id = '101' AND action = 'Deleted';"));
            Assert.Equal(1L, await ScalarAsync(db, "SELECT COUNT(*) FROM audit_log WHERE entity_type = 'Absence' AND entity_id = '102' AND action = 'Updated';"));

            Assert.Null(await ScalarAsync(db, "SELECT id FROM absence_days WHERE id = 201;"));
            Assert.Equal("S1", await ScalarAsync(db, "SELECT student_code FROM absence_days WHERE id = 202 AND deleted_at IS NULL;"));
            Assert.Equal("secondary_qualifiant", await ScalarAsync(db, "SELECT cycle_code FROM absence_days WHERE id = 202 AND deleted_at IS NULL;"));
            Assert.Equal(1L, await ScalarAsync(db, "SELECT COUNT(*) FROM audit_log WHERE entity_type = 'AbsenceDay' AND entity_id = '201' AND action = 'Deleted';"));
            Assert.Equal(1L, await ScalarAsync(db, "SELECT COUNT(*) FROM audit_log WHERE entity_type = 'AbsenceDay' AND entity_id = '202' AND action = 'Updated';"));

            // S2: valid-cycle rows 103/203 remain active; duplicate rows 104/204 soft-deleted with canonical cycle and logged once.
            Assert.Equal("S2", await ScalarAsync(db, "SELECT student_code FROM absences WHERE id = 103 AND deleted_at IS NULL;"));
            Assert.Equal("secondary_qualifiant", await ScalarAsync(db, "SELECT cycle_code FROM absences WHERE id = 104 AND deleted_at IS NOT NULL;"));
            Assert.Equal(1L, await ScalarAsync(db, "SELECT COUNT(*) FROM audit_log WHERE entity_type = 'Absence' AND entity_id = '104';"));
            Assert.Equal("Deleted", await ScalarAsync(db, "SELECT action FROM audit_log WHERE entity_type = 'Absence' AND entity_id = '104';"));

            Assert.Equal("S2", await ScalarAsync(db, "SELECT student_code FROM absence_days WHERE id = 203 AND deleted_at IS NULL;"));
            Assert.Equal("secondary_qualifiant", await ScalarAsync(db, "SELECT cycle_code FROM absence_days WHERE id = 204 AND deleted_at IS NOT NULL;"));
            Assert.Equal(1L, await ScalarAsync(db, "SELECT COUNT(*) FROM audit_log WHERE entity_type = 'AbsenceDay' AND entity_id = '204';"));
            Assert.Equal("Deleted", await ScalarAsync(db, "SELECT action FROM audit_log WHERE entity_type = 'AbsenceDay' AND entity_id = '204';"));

            // S3: unresolvable ambiguous rows 105/205 hard-deleted; directly-resolvable rows 106/206 survive active.
            Assert.Null(await ScalarAsync(db, "SELECT id FROM absences WHERE id = 105;"));
            Assert.Equal("S3", await ScalarAsync(db, "SELECT student_code FROM absences WHERE id = 106 AND deleted_at IS NULL;"));
            Assert.Equal("secondary_qualifiant", await ScalarAsync(db, "SELECT cycle_code FROM absences WHERE id = 106 AND deleted_at IS NULL;"));
            Assert.Null(await ScalarAsync(db, "SELECT id FROM absence_days WHERE id = 205;"));
            Assert.Equal("S3", await ScalarAsync(db, "SELECT student_code FROM absence_days WHERE id = 206 AND deleted_at IS NULL;"));
            Assert.Equal("secondary_qualifiant", await ScalarAsync(db, "SELECT cycle_code FROM absence_days WHERE id = 206 AND deleted_at IS NULL;"));

            Assert.Empty(await ForeignKeyViolationsAsync(db));
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    private static (string DbPath, Pencil2DbContextFactory Factory) CreateEncryptedFactory(string prefix)
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-{prefix}-{Guid.NewGuid():N}.db");
        return (dbPath, new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), encryptionEnabled: true));
    }

    private static async Task<object?> ScalarAsync(Pencil2DbContext db, string sql)
    {
        await using DbCommand command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = sql;
        object? result = await command.ExecuteScalarAsync();
        return result is DBNull ? null : result;
    }

    private static async Task<List<string>> ForeignKeyViolationsAsync(Pencil2DbContext db)
    {
        await using DbCommand command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = "PRAGMA foreign_key_check;";
        await using DbDataReader reader = await command.ExecuteReaderAsync();
        var violations = new List<string>();
        while (await reader.ReadAsync())
        {
            violations.Add($"{reader.GetString(0)}:{reader.GetInt64(1)}->{reader.GetString(2)}");
        }

        return violations;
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
