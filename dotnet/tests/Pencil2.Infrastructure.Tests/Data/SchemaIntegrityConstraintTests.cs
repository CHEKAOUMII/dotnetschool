using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Pencil2.Application.Auth;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Auth;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Importer;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class SchemaIntegrityConstraintTests
{
    private const string Migration0024 = "20261115174147_0024_TeacherProfileDetails";
    private const string Migration0025 = "20261116223000_0025_SchemaDriftAndUniqueIndexesRevised";
    private const string Migration0026 = "20261116223500_0026_CompositeAnnualForeignKeysRevised";

    private static (string DbPath, Pencil2DbContextFactory Factory) CreateEncryptedFactory(string prefix)
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-{prefix}-{Guid.NewGuid():N}.db");
        var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), encryptionEnabled: true);
        return (dbPath, factory);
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

    private static async Task<object?> ScalarAsync(Pencil2DbContext db, string sql)
    {
        await db.Database.OpenConnectionAsync();
        await using DbCommand cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = sql;
        object? result = await cmd.ExecuteScalarAsync();
        return result is DBNull ? null : result;
    }

    private static async Task ExecuteRawAsync(Pencil2DbContext db, string sql)
    {
        await db.Database.OpenConnectionAsync();
        await using DbCommand cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<List<string>> GetForeignKeyViolationsAsync(Pencil2DbContext db)
    {
        await db.Database.OpenConnectionAsync();
        await using DbCommand cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = "PRAGMA foreign_key_check;";
        await using DbDataReader reader = await cmd.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
        {
            rows.Add($"{reader.GetString(0)}:{reader.GetInt64(1)}->{reader.GetString(2)}");
        }

        return rows;
    }

    private static async Task SeedBaselineLookupsAsync(Pencil2DbContext db)
    {
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT OR IGNORE INTO cycles (code, label_ar, sort_order, is_active, created_at, updated_at)
            VALUES
                ('primary', 'الابتدائي', 1, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                ('secondary_collegial', 'الثانوي الإعدادي', 2, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                ('secondary_qualifiant', 'الثانوي التأهيلي', 3, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

            INSERT OR IGNORE INTO education_subjects (subject_code, label_ar, sort_order, is_active, created_at, updated_at)
            VALUES ('MATH', 'الرياضيات', 1, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

            INSERT OR IGNORE INTO education_levels (level_code, cycle_code, label_ar, sort_order, is_active, is_wildcard, created_at, updated_at)
            VALUES ('1AC', 'secondary_collegial', 'الأولى إعدادي', 1, 1, 0, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

            INSERT OR IGNORE INTO sections (section_code, raw_name, normalized_name, normalizer_version, cycle_code, school_year, level_code, is_active, created_at, updated_at)
            VALUES
                ('1AC-1', '1AC-1', '1ac-1', 1, 'secondary_collegial', '2025/2026', '1AC', 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                ('1AC-1', '1AC-1', '1ac-1', 1, 'secondary_collegial', '2026/2027', '1AC', 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
            """);
    }

    [Fact]
    public async Task PopulatedUpgrade0024To0025To0026CleansDirtyLegacyDataAndWritesRedactedAuditLog() // (a) & (h)
    {
        var (dbPath, factory) = CreateEncryptedFactory("schema-upgrade");
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                IMigrator migrator = db.Database.GetService<IMigrator>();
                await migrator.MigrateAsync(Migration0024);
                await SeedBaselineLookupsAsync(db);

                // Additional ambiguous section for class_session_status test
                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO education_levels (level_code, cycle_code, label_ar, sort_order, is_active, is_wildcard, created_at, updated_at)
                    VALUES ('1AP', 'primary', 'الأولى ابتدائي', 1, 1, 0, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                    INSERT INTO sections (section_code, raw_name, normalized_name, normalizer_version, cycle_code, school_year, level_code, is_active, created_at, updated_at)
                    VALUES
                        ('AMB-1', 'AMB-1', 'amb-1', 1, 'secondary_collegial', '2026/2027', '1AC', 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        ('AMB-1', 'AMB-1', 'amb-1', 1, 'primary', '2026/2027', '1AP', 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                    """);

                // Users: case-variant duplicates + collision with '<name>_dup_2' + redacted password_hash
                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO users (id, name, email, role, password_hash, disabled, must_change_password, created_at)
                    VALUES
                        (1, 'Alice', 'alice1@school.test', 'principal', 'HASH_SECRET_1', 0, 0, '2026-11-01T00:00:00.000Z'),
                        (2, 'alice', 'alice2@school.test', 'teacher', 'HASH_SECRET_2', 0, 0, '2026-11-01T00:00:00.000Z'),
                        (3, 'alice_dup_2', 'alice3@school.test', 'teacher', 'HASH_SECRET_3', 0, 0, '2026-11-01T00:00:00.000Z');
                    INSERT INTO login_attempts (user_id, attempts, locked_until_ms, updated_at_ms)
                    VALUES
                        (1, 1, 0, 1000),
                        (9999, 5, 2000, 1000);
                    """);

                // School years with unnormalized / invalid states
                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO school_years (id, school_year, state, start_date, end_date, created_at, updated_at)
                    VALUES
                        (1, '2025/2026', ' Closed ', '2025-09-01', '2026-07-31', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        (2, '2026/2027', 'bogus_state', '2026-09-01', '2027-07-31', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                    """);

                // Teachers & Students
                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO teachers (id, school_year, full_name, ppr, is_surplus, is_assigned, active, created_at, updated_at)
                    VALUES
                        (10, '2025/2026', 'Teacher 10', 'PPR10', 0, 1, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        (11, '2026/2027', 'Teacher 11', 'PPR11', 0, 1, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                    INSERT INTO students (id, code, full_name, birth_place, registration_type, school_name, school_year, status, cycle_code, level, section, created_at, updated_at)
                    VALUES
                        (20, 'S20', 'Student 20', 'Rabat', 'new', 'School', '2025/2026', 'active', 'secondary_collegial', '', '1AC-1', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        (21, 'S21', 'Student 21', 'Rabat', 'new', 'School', '2026/2027', 'active', 'secondary_collegial', '', '1AC-1', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        (22, 'S20', 'Student 20', 'Rabat', 'new', 'School', '2026/2027', 'active', 'secondary_collegial', '', '1AC-1', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                    """);

                // Teacher child tables: alignable + conflicting cross-year + null-scope duplicate assignments
                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO teacher_profile_details (id, teacher_id, school_year, created_at, updated_at)
                    VALUES
                        (100, 10, '2026/2027', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        (101, 11, '2026/2027', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        (102, 11, '2025/2026', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                    INSERT INTO teacher_qualifications (id, teacher_profile_details_id, kind, title, sort_order)
                    VALUES
                        (200, 101, 'Academic', 'Licence', 0),
                        (201, 101, 'invalid_kind', 'CAP', 1),
                        (202, 102, 'academic', 'Evict With Parent', 0);

                    INSERT INTO teacher_service_history (id, teacher_profile_details_id, task, sort_order)
                    VALUES
                        (210, 102, 'Evict Service History', 0);

                    INSERT INTO teacher_aliases (id, teacher_id, school_year, alias_name, alias_normalized, normalizer_version, created_at, updated_at)
                    VALUES
                        (300, 10, '2026/2027', 'T10', 't10', 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        (301, 11, '2026/2027', 'T11', 't11', 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        (302, 11, '2025/2026', 'T11', 't11', 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                    INSERT INTO teacher_cycle_affiliations (id, teacher_id, school_year, cycle_code, source, is_active)
                    VALUES
                        (400, 10, '2026/2027', 'secondary_collegial', 'ministry', 1),
                        (401, 11, '2026/2027', 'secondary_collegial', 'ministry', 1),
                        (402, 11, '2025/2026', 'secondary_collegial', 'ministry', 1);

                    INSERT INTO teacher_teaching_assignments (id, teacher_id, school_year, cycle_code, level_code, section, subject_code, source, is_active, decided_at)
                    VALUES
                        (500, 10, '2025/2026', 'secondary_collegial', NULL, NULL, NULL, 'manual', 0, '2026-11-01T00:00:00.000Z'),
                        (501, 10, '2025/2026', 'secondary_collegial', NULL, NULL, NULL, 'manual', 1, '2026-11-02T00:00:00.000Z'),
                        (502, 10, '2026/2027', 'secondary_collegial', '1AC', NULL, 'MATH', 'manual', 1, NULL),
                        (503, 11, '2026/2027', 'secondary_collegial', '1AC', NULL, 'MATH', 'manual', 1, NULL),
                        (504, 11, '2025/2026', 'secondary_collegial', '1AC', NULL, 'MATH', 'manual', 1, NULL);
                    """);

                // Student child tables (including redacted student_profile_data.data_json)
                await ExecuteRawAsync(db,
                    """
                    INSERT INTO student_files (id, student_id, doc_key, is_present, school_year, cycle_code, created_at, updated_at)
                    VALUES
                        (600, 20, 'cin', 1, '2026/2027', 'secondary_collegial', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        (601, 21, 'cin', 1, '2026/2027', 'secondary_collegial', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        (602, 21, 'cin', 0, '2025/2026', 'secondary_collegial', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                    INSERT INTO student_movements (id, student_id, movement_type, movement_date, school_year, cycle_code, created_at, updated_at)
                    VALUES
                        (610, 20, 'arrival', '2025-09-05', '2026/2027', 'secondary_collegial', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                    INSERT INTO student_profile_data (id, student_id, student_code, tab_key, data_json, school_year, cycle_code, created_at, updated_at)
                    VALUES
                        (620, 20, 'S20', 'health', '{"secret":"SECRET_PROFILE_PAYLOAD_1"}', '2026/2027', 'secondary_collegial', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        (621, 21, 'S21', 'health', '{"secret":"SECRET_PROFILE_PAYLOAD_2"}', '2026/2027', 'secondary_collegial', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        (622, 21, 'S21', 'health', '{"secret":"SECRET_PROFILE_PAYLOAD_3"}', '2025/2026', 'secondary_collegial', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        (623, 22, 'S20', 'health', '{}', '2025/2026', 'secondary_collegial', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                    INSERT INTO student_risk_snapshot (id, student_id, student_code, risk_score, risk_level, school_year, created_at, updated_at)
                    VALUES
                        (630, 20, 'S20', 10, 'low', '2026/2027', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        (631, 21, 'S21', 20, 'medium', '2026/2027', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        (632, 21, 'S21', 30, 'high', '2025/2026', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        (633, 22, 'S20', 40, 'high', '2025/2026', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                    """);

                // Grade batches, grades (null timestamps, null semester duplicates, invalid-cycle batch), import batches, rule policies
                await ExecuteRawAsync(db,
                    """
                    INSERT INTO grade_import_batches (id, school_year, cycle_code, subject_code, file_name, created_at, inserted, updated)
                    VALUES
                        (700, '2026/2027', 'secondary_collegial', 'MATH', 'valid.xlsx', '2026-11-01T00:00:00.000Z', 1, 0),
                        (701, '2026/2027', 'bad_cycle', 'MATH', 'invalid-cycle.xlsx', '2026-11-01T00:00:00.000Z', 1, 0);

                    INSERT INTO grades (id, school_year, cycle_code, student_id, student_code, subject, subject_code, assessment, semester, grade, teacher_id, import_batch_id, created_at, updated_at)
                    VALUES
                        (800, '2026/2027', 'secondary_collegial', 20, 'S21', 'MATH', 'MATH', 'CC1', NULL, 12.0, 10, 701, NULL, NULL),
                        (801, '2026/2027', 'secondary_collegial', 21, 'S21', 'MATH', 'MATH', 'CC1', NULL, 15.0, 11, 700, '2026-11-05T00:00:00.000Z', '2026-11-05T00:00:00.000Z'),
                        (802, '2026/2027', 'secondary_collegial', 21, 'S21', 'MATH', NULL, NULL, NULL, 11.0, NULL, NULL, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        (803, '2026/2027', 'secondary_collegial', 21, 'S21', 'MATH', NULL, NULL, NULL, 14.0, NULL, NULL, '2026-11-02T00:00:00.000Z', '2026-11-02T00:00:00.000Z'),
                        (805, '2026/2027', 'secondary_collegial', 21, 'S21', 'MATH', 'MATH', 'CC2', 'S2', 17.0, 11, 700, NULL, NULL);

                    INSERT INTO grade_import_changes (id, batch_id, grade_id, action, new_grade)
                    VALUES
                        (850, 700, 800, 'insert', 12.0),
                        (851, 701, 801, 'insert', 15.0);

                    INSERT INTO import_batches (id, actor_user_id, cycle_code, executor_instance_id, started_at_utc, status, committed_count, skipped_count, rejected_count, grade_batch_id, raw_coverage)
                    VALUES
                        (900, 1, 'invalid_cycle', 'exec-1', '2026-11-01T00:00:00.000Z', 'Committed', 1, 0, 0, 701, 'none');

                    INSERT INTO stage_rule_sets (id, school_year, revision, status, reason, created_at, updated_at)
                    VALUES (1, '2026/2027', 1, 'draft', 'test', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                    INSERT INTO rule_cycle_policies (id, rule_set_id, cycle_code, algorithm, effective_from, effective_to, source_kind, memo_ref, grading_json, created_at, updated_at)
                    VALUES
                        (1, 1, 'bad_cycle', 'avg', '2026-09-01', '2027-07-31', 'official', 'M1', '{}', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        (2, 1, 'coll', 'avg', '2026-09-01', '2027-07-31', 'official', 'M1', '{}', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        (3, 1, 'secondary_collegial', 'avg', '2026-09-01', '2027-07-31', 'official', 'M2', '{}', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                    """);

                // Absences, absence_days, class_session_status, correspondence, staff_attendance, compensation_tracking
                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO absences (id, student_id, student_code, month, absence_type, hours, days, school_year, cycle_code, created_at)
                    VALUES
                        (1000, 20, 'S20', '2025-10', 'unjustified', 2, 0, '2025/2026', NULL, '2026-11-01T00:00:00.000Z'),
                        (1001, NULL, 'UNKNOWN', '2025-10', 'unjustified', 2, 0, '2025/2026', NULL, '2026-11-01T00:00:00.000Z');

                    INSERT INTO absence_days (id, student_id, student_code, absence_date, absence_type, hours, is_full_day, slots, source, school_year, cycle_code, created_at)
                    VALUES
                        (1010, NULL, 'S21', '2026-10-05', 'unjustified', 2, 0, 'S1', 'manual', '2026/2027', NULL, '2026-11-01T00:00:00.000Z'),
                        (1011, NULL, 'UNKNOWN', '2026-10-06', 'unjustified', 2, 0, 'S1', 'manual', '2026/2027', NULL, '2026-11-01T00:00:00.000Z');

                    INSERT INTO class_session_status (id, section, session_date, slot, status, school_year, cycle_code, created_at)
                    VALUES
                        (1020, '1AC-1', '2026-10-05', 'S1', 'done', '2026/2027', NULL, '2026-11-01T00:00:00.000Z'),
                        (1021, '1AC-1', '2026-10-05', 'S1', 'done', '2026/2027', 'secondary_collegial', '2026-11-01T00:00:00.000Z'),
                        (1022, 'AMB-1', '2026-10-05', 'S1', 'done', '2026/2027', NULL, '2026-11-01T00:00:00.000Z'),
                        (1023, 'MISSING', '2026-10-05', 'S1', 'done', '2026/2027', NULL, '2026-11-01T00:00:00.000Z'),
                        (1024, '1AC-1', '2026-10-05', 'S1', 'done', '2026/2027', 'coll', '2026-11-01T00:00:00.000Z');

                    INSERT INTO correspondence (id, student_id, student_code, letter_type, total_hours, school_year, cycle_code, printed, created_at)
                    VALUES
                        (1030, 21, 'S21', 'warn', 4, '2026/2027', 'coll', 0, '2026-11-01T00:00:00.000Z'),
                        (1031, 21, 'S21', 'warn', 4, '2026/2027', 'bogus_cycle', 0, '2026-11-01T00:00:00.000Z');

                    INSERT INTO staff_attendance (id, teacher_id, teacher_name, attendance_date, type, absence_period, school_year, created_at, updated_at)
                    VALUES
                        (1040, 10, 'Teacher 10', '2026-10-05', 'absence', 'full_day', '2026/2027', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                    INSERT INTO compensation_tracking (id, absence_date, teacher_id, teacher_name, section, period_slot, compensated, school_year, cycle_code, created_at, updated_at)
                    VALUES
                        (1050, '2026-10-05', 10, 'Teacher 10', '1AC-1', 'S1', 0, '2026/2027', 'coll', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                    """);
            }

            // Stage 1: Migrate 0024 -> 0025
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                IMigrator migrator = db.Database.GetService<IMigrator>();
                await migrator.MigrateAsync(Migration0025);

                Assert.Equal("2026-10-31T00:00:00.000Z", await ScalarAsync(db, "SELECT created_at FROM grades WHERE id = 805;"));
                Assert.Equal("2026-10-31T00:00:00.000Z", await ScalarAsync(db, "SELECT updated_at FROM grades WHERE id = 805;"));
                Assert.Equal("2026-10-31T00:00:00.000Z", await ScalarAsync(db, "SELECT created_at FROM grades WHERE id = 800;"));
                Assert.Equal(1L, await ScalarAsync(db, "SELECT disabled FROM users WHERE id = 2;"));
                Assert.Equal("alice_dup_2_1", await ScalarAsync(db, "SELECT name FROM users WHERE id = 2;"));
                Assert.Null(await ScalarAsync(db, "SELECT id FROM teacher_teaching_assignments WHERE id = 500;"));
                Assert.NotNull(await ScalarAsync(db, "SELECT id FROM teacher_teaching_assignments WHERE id = 501;"));
                Assert.NotNull(await ScalarAsync(db, "SELECT deleted_at FROM grades WHERE id = 800;"));
                Assert.Null(await ScalarAsync(db, "SELECT deleted_at FROM grades WHERE id = 801;"));
                Assert.Equal(800L, await ScalarAsync(db, "SELECT grade_id FROM grade_import_changes WHERE id = 850;"));
                Assert.NotNull(await ScalarAsync(db, "SELECT deleted_at FROM grades WHERE id = 802;"));
                Assert.Null(await ScalarAsync(db, "SELECT deleted_at FROM grades WHERE id = 803;"));
            }

            // Stage 2: Migrate 0025 -> 0026 explicitly
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.GetService<IMigrator>().MigrateAsync(Migration0026);

                Assert.Empty(await GetForeignKeyViolationsAsync(db));

                // Normalized states & qualification kinds
                Assert.Equal("closed", await ScalarAsync(db, "SELECT state FROM school_years WHERE id = 1;"));
                Assert.Equal("preparing", await ScalarAsync(db, "SELECT state FROM school_years WHERE id = 2;"));
                Assert.Equal("academic", await ScalarAsync(db, "SELECT kind FROM teacher_qualifications WHERE id = 200;"));
                Assert.Equal("academic", await ScalarAsync(db, "SELECT kind FROM teacher_qualifications WHERE id = 201;"));
                Assert.Null(await ScalarAsync(db, "SELECT id FROM teacher_qualifications WHERE id = 202;"));
                Assert.Null(await ScalarAsync(db, "SELECT id FROM teacher_service_history WHERE id = 210;"));

                // Cross-year alignments & conflict evictions
                Assert.Equal("2025/2026", await ScalarAsync(db, "SELECT school_year FROM teacher_profile_details WHERE id = 100;"));
                Assert.Null(await ScalarAsync(db, "SELECT id FROM teacher_profile_details WHERE id = 102;"));
                Assert.Equal("2025/2026", await ScalarAsync(db, "SELECT school_year FROM teacher_aliases WHERE id = 300;"));
                Assert.Null(await ScalarAsync(db, "SELECT id FROM teacher_aliases WHERE id = 302;"));
                Assert.Equal("2025/2026", await ScalarAsync(db, "SELECT school_year FROM teacher_cycle_affiliations WHERE id = 400;"));
                Assert.Null(await ScalarAsync(db, "SELECT id FROM teacher_cycle_affiliations WHERE id = 402;"));
                Assert.Equal("2025/2026", await ScalarAsync(db, "SELECT school_year FROM teacher_teaching_assignments WHERE id = 502;"));
                Assert.Null(await ScalarAsync(db, "SELECT id FROM teacher_teaching_assignments WHERE id = 504;"));

                Assert.Equal("2025/2026", await ScalarAsync(db, "SELECT school_year FROM student_files WHERE id = 600;"));
                Assert.Null(await ScalarAsync(db, "SELECT id FROM student_files WHERE id = 602;"));
                Assert.Equal("2025/2026", await ScalarAsync(db, "SELECT school_year FROM student_movements WHERE id = 610;"));
                Assert.Equal("2025/2026", await ScalarAsync(db, "SELECT school_year FROM student_profile_data WHERE id = 620;"));
                Assert.Null(await ScalarAsync(db, "SELECT id FROM student_profile_data WHERE id = 622;"));
                Assert.Equal("2026/2027", await ScalarAsync(db, "SELECT school_year FROM student_profile_data WHERE id = 623;"));
                Assert.Equal("2025/2026", await ScalarAsync(db, "SELECT school_year FROM student_risk_snapshot WHERE id = 630;"));
                Assert.Null(await ScalarAsync(db, "SELECT id FROM student_risk_snapshot WHERE id = 632;"));
                Assert.Equal("2026/2027", await ScalarAsync(db, "SELECT school_year FROM student_risk_snapshot WHERE id = 633;"));

                // Operational cycles, orphans, batches
                Assert.Equal("secondary_collegial", await ScalarAsync(db, "SELECT cycle_code FROM absences WHERE id = 1000;"));
                Assert.Null(await ScalarAsync(db, "SELECT id FROM absences WHERE id = 1001;"));
                Assert.Equal("secondary_collegial", await ScalarAsync(db, "SELECT cycle_code FROM absence_days WHERE id = 1010;"));
                Assert.Null(await ScalarAsync(db, "SELECT id FROM absence_days WHERE id = 1011;"));
                Assert.Null(await ScalarAsync(db, "SELECT deleted_at FROM class_session_status WHERE id = 1020;"));
                Assert.NotNull(await ScalarAsync(db, "SELECT deleted_at FROM class_session_status WHERE id = 1021;"));
                Assert.Null(await ScalarAsync(db, "SELECT id FROM class_session_status WHERE id = 1022;"));
                Assert.Null(await ScalarAsync(db, "SELECT id FROM class_session_status WHERE id = 1023;"));
                Assert.Equal("secondary_collegial", await ScalarAsync(db, "SELECT cycle_code FROM class_session_status WHERE id = 1020;"));
                Assert.NotNull(await ScalarAsync(db, "SELECT deleted_at FROM class_session_status WHERE id = 1024;"));
                Assert.NotNull(await ScalarAsync(db, "SELECT deleted_at FROM rule_cycle_policies WHERE id = 2;"));
                Assert.Equal(3L, await ScalarAsync(db, "SELECT id FROM rule_cycle_policies WHERE cycle_code = 'secondary_collegial' AND deleted_at IS NULL;"));
                Assert.Equal(800L, await ScalarAsync(db, "SELECT grade_id FROM grade_import_changes WHERE id = 850;"));
                Assert.Equal("secondary_collegial", await ScalarAsync(db, "SELECT cycle_code FROM correspondence WHERE id = 1030;"));
                Assert.Null(await ScalarAsync(db, "SELECT cycle_code FROM correspondence WHERE id = 1031;"));
                Assert.Null(await ScalarAsync(db, "SELECT teacher_id FROM staff_attendance WHERE id = 1040;"));
                Assert.Null(await ScalarAsync(db, "SELECT teacher_id FROM compensation_tracking WHERE id = 1050;"));
                Assert.Equal("secondary_collegial", await ScalarAsync(db, "SELECT cycle_code FROM compensation_tracking WHERE id = 1050;"));

                Assert.Null(await ScalarAsync(db, "SELECT student_id FROM grades WHERE id = 800;"));
                Assert.Null(await ScalarAsync(db, "SELECT teacher_id FROM grades WHERE id = 800;"));
                Assert.Null(await ScalarAsync(db, "SELECT import_batch_id FROM grades WHERE id = 800;"));
                Assert.False(await db.Grades.AnyAsync(grade => grade.Id == 800));
                Assert.True(await db.Grades.AnyAsync(grade => grade.Id == 801 && grade.SubjectCode == "MATH"));
                Assert.True(await db.Grades.AnyAsync(grade => grade.Id == 805 && grade.SubjectCode == "MATH"));
                Assert.Null(await ScalarAsync(db, "SELECT id FROM grade_import_batches WHERE id = 701;"));
                Assert.Null(await ScalarAsync(db, "SELECT id FROM grade_import_changes WHERE id = 851;"));
                Assert.Null(await ScalarAsync(db, "SELECT cycle_code FROM import_batches WHERE id = 900;"));
                Assert.Null(await ScalarAsync(db, "SELECT grade_batch_id FROM import_batches WHERE id = 900;"));
                Assert.Null(await ScalarAsync(db, "SELECT id FROM rule_cycle_policies WHERE id = 1;"));
                Assert.Null(await ScalarAsync(db, "SELECT user_id FROM login_attempts WHERE user_id = 9999;"));

                // (h) AuditLog enum parsing and absence of redacted fields
                List<AuditLogEntry> auditRows = await db.AuditLog.AsNoTracking().ToListAsync();
                Assert.NotEmpty(auditRows);
                foreach (AuditLogEntry entry in auditRows)
                {
                    Assert.True(Enum.IsDefined(entry.Action));
                    Assert.False(string.IsNullOrWhiteSpace(entry.EntityType));
                    Assert.False(string.IsNullOrWhiteSpace(entry.EntityId));
                    Assert.DoesNotContain("HASH_SECRET_", entry.BeforeJson ?? string.Empty, StringComparison.Ordinal);
                    Assert.DoesNotContain("HASH_SECRET_", entry.AfterJson ?? string.Empty, StringComparison.Ordinal);
                    Assert.DoesNotContain("password_hash", entry.BeforeJson ?? string.Empty, StringComparison.Ordinal);
                    Assert.DoesNotContain("SECRET_PROFILE_PAYLOAD_", entry.BeforeJson ?? string.Empty, StringComparison.Ordinal);
                    Assert.DoesNotContain("SECRET_PROFILE_PAYLOAD_", entry.AfterJson ?? string.Empty, StringComparison.Ordinal);
                    Assert.DoesNotContain("data_json", entry.BeforeJson ?? string.Empty, StringComparison.Ordinal);
                }
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task FailedRebuildRollsBackAndCanBeRetried()
    {
        var (dbPath, factory) = CreateEncryptedFactory("schema-retry");
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.GetService<IMigrator>().MigrateAsync(Migration0025);
                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO school_years (school_year, state, start_date, end_date, created_at, updated_at)
                    VALUES ('2025/2026', 'Closed', '2025-09-01', '2026-07-31', '2026-11-01', '2026-11-01');
                    CREATE INDEX "IX_grades_student_id_school_year" ON cycles (label_ar);
                    """);
                SqliteException failure = await Assert.ThrowsAsync<SqliteException>(() =>
                    db.GetService<IMigrator>().MigrateAsync(Migration0026));
                Assert.Contains("IX_grades_student_id_school_year", failure.Message, StringComparison.Ordinal);
            }

            await using (Pencil2DbContext retry = factory.CreateDbContext())
            {
                Assert.Equal("Closed", await ScalarAsync(retry, "SELECT state FROM school_years;"));
                Assert.Equal(0L, await ScalarAsync(retry, "SELECT COUNT(*) FROM audit_log;"));
                Assert.Equal(0L, await ScalarAsync(retry, "SELECT COUNT(*) FROM sqlite_schema WHERE name GLOB 'ef_temp_*';"));
                Assert.Equal("cycles", await ScalarAsync(retry, "SELECT tbl_name FROM sqlite_schema WHERE type = 'index' AND name = 'IX_grades_student_id_school_year';"));
                Assert.DoesNotContain(Migration0026, await retry.Database.GetAppliedMigrationsAsync());

                await retry.Database.ExecuteSqlRawAsync("""DROP INDEX "IX_grades_student_id_school_year";""");
                await retry.GetService<IMigrator>().MigrateAsync(Migration0026);

                Assert.Equal("closed", await ScalarAsync(retry, "SELECT state FROM school_years;"));
                Assert.Equal(1L, await ScalarAsync(retry, "SELECT COUNT(*) FROM audit_log;"));
                Assert.Empty(await GetForeignKeyViolationsAsync(retry));
            }

            // Reproduce the gap between committing the rebuild and recording the migration.
            await using Pencil2DbContext replay = factory.CreateDbContext();
            await replay.Database.ExecuteSqlInterpolatedAsync(
                $"""DELETE FROM "__EFMigrationsHistory" WHERE "MigrationId" = {Migration0026};""");
            await replay.GetService<IMigrator>().MigrateAsync(Migration0026);
            Assert.Contains(Migration0026, await replay.Database.GetAppliedMigrationsAsync());
            Assert.Equal(1L, await ScalarAsync(replay, "SELECT COUNT(*) FROM audit_log;"));
            Assert.Equal(1L, await ScalarAsync(replay, "PRAGMA foreign_keys;"));
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task RejectsCrossYearChildAndOperationalRowsAtDatabaseBoundary() // (b)
    {
        var (dbPath, factory) = CreateEncryptedFactory("schema-crossyear");
        try
        {
            await using Pencil2DbContext db = factory.CreateDbContext();
            await db.Database.MigrateAsync();
            await SeedBaselineLookupsAsync(db);

            await db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO teachers (id, school_year, full_name, is_surplus, is_assigned, active, created_at, updated_at)
                VALUES (1, '2025/2026', 'Teacher 1', 0, 1, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                INSERT INTO students (id, code, full_name, birth_place, registration_type, school_name, school_year, status, cycle_code, level, section, created_at, updated_at)
                VALUES (1, 'S1', 'Student 1', 'Rabat', 'new', 'School', '2025/2026', 'active', 'secondary_collegial', '', '1AC-1', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                """);

            string[] crossYearInserts =
            [
                "INSERT INTO teacher_profile_details (teacher_id, school_year, created_at, updated_at) VALUES (1, '2026/2027', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');",
                "INSERT INTO teacher_aliases (teacher_id, school_year, alias_name, alias_normalized, normalizer_version, created_at, updated_at) VALUES (1, '2026/2027', 'T1', 't1', 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');",
                "INSERT INTO teacher_cycle_affiliations (teacher_id, school_year, cycle_code, source, is_active) VALUES (1, '2026/2027', 'secondary_collegial', 'ministry', 1);",
                "INSERT INTO teacher_teaching_assignments (teacher_id, school_year, cycle_code, source, is_active) VALUES (1, '2026/2027', 'secondary_collegial', 'manual', 1);",
                "INSERT INTO student_files (student_id, doc_key, is_present, school_year, cycle_code, created_at, updated_at) VALUES (1, 'cin', 1, '2026/2027', 'secondary_collegial', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');",
                "INSERT INTO student_movements (student_id, movement_type, movement_date, school_year, cycle_code, created_at, updated_at) VALUES (1, 'arrival', '2026-09-01', '2026/2027', 'secondary_collegial', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');",
                "INSERT INTO student_profile_data (student_id, student_code, tab_key, data_json, school_year, cycle_code, created_at, updated_at) VALUES (1, 'S1', 'health', '{}', '2026/2027', 'secondary_collegial', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');",
                "INSERT INTO student_risk_snapshot (student_id, student_code, risk_score, school_year, created_at, updated_at) VALUES (1, 'S1', 10, '2026/2027', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');",
                "INSERT INTO grades (school_year, cycle_code, student_id, student_code, subject, created_at, updated_at) VALUES ('2026/2027', 'secondary_collegial', 1, 'S1', 'MATH', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');",
                "INSERT INTO grades (school_year, cycle_code, teacher_id, student_code, subject, created_at, updated_at) VALUES ('2026/2027', 'secondary_collegial', 1, 'S1', 'MATH', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');",
                "INSERT INTO staff_attendance (teacher_id, attendance_date, type, absence_period, school_year, created_at, updated_at) VALUES (1, '2026-10-01', 'absence', 'full_day', '2026/2027', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');",
                "INSERT INTO compensation_tracking (absence_date, teacher_id, teacher_name, section, period_slot, compensated, school_year, created_at, updated_at) VALUES ('2026-10-01', 1, 'Teacher 1', '1AC-1', 'S1', 0, '2026/2027', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');",
            ];

            foreach (string sql in crossYearInserts)
            {
                SqliteException ex = await Assert.ThrowsAsync<SqliteException>(() => ExecuteRawAsync(db, sql));
                Assert.Contains("FOREIGN KEY", ex.Message, StringComparison.OrdinalIgnoreCase);
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task RejectsDuplicateNullScopeRowsAndCaseVariantUserNames() // (c)
    {
        var (dbPath, factory) = CreateEncryptedFactory("schema-uniqueness");
        try
        {
            await using Pencil2DbContext db = factory.CreateDbContext();
            await db.Database.MigrateAsync();
            await SeedBaselineLookupsAsync(db);

            await db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO teachers (id, school_year, full_name, is_surplus, is_assigned, active, created_at, updated_at)
                VALUES (1, '2026/2027', 'Teacher 1', 0, 1, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                INSERT INTO users (name, full_name, role, revision, disabled, must_change_password, created_at)
                VALUES ('AdminUser', 'AdminUser', 'directeur', 0, 0, 0, '2026-11-01T00:00:00.000Z');

                INSERT INTO teacher_teaching_assignments (teacher_id, school_year, cycle_code, level_code, section, subject_code, source, is_active)
                VALUES (1, '2026/2027', 'secondary_collegial', NULL, NULL, NULL, 'manual', 1);

                INSERT INTO class_session_status (section, session_date, slot, status, school_year, cycle_code, created_at)
                VALUES ('1AC-1', '2026-10-05', 'S1', 'done', '2026/2027', 'secondary_collegial', '2026-11-01T00:00:00.000Z');

                INSERT INTO grades (school_year, cycle_code, student_code, subject, subject_code, assessment, semester, grade, created_at, updated_at)
                VALUES
                    ('2026/2027', 'secondary_collegial', 'S1', 'MATH', 'MATH', 'CC1', NULL, 15.0, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                    ('2026/2027', 'secondary_collegial', 'S1', 'MATH', NULL, NULL, NULL, 14.0, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                """);

            string[] uniqueViolations =
            [
                "INSERT INTO users (name, full_name, role, revision, disabled, must_change_password, created_at) VALUES ('adminuser', 'adminuser', 'specialiste', 0, 0, 0, '2026-11-01T00:00:00.000Z');",
                "INSERT INTO teacher_teaching_assignments (teacher_id, school_year, cycle_code, level_code, section, subject_code, source, is_active) VALUES (1, '2026/2027', 'secondary_collegial', NULL, NULL, NULL, 'manual', 0);",
                "INSERT INTO class_session_status (section, session_date, slot, status, school_year, cycle_code, created_at) VALUES ('1AC-1', '2026-10-05', 'S1', 'done', '2026/2027', 'secondary_collegial', '2026-11-01T00:00:00.000Z');",
                "INSERT INTO grades (school_year, cycle_code, student_code, subject, subject_code, assessment, semester, grade, created_at, updated_at) VALUES ('2026/2027', 'secondary_collegial', 'S1', 'MATH', 'MATH', 'CC1', NULL, 18.0, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');",
                "INSERT INTO grades (school_year, cycle_code, student_code, subject, subject_code, assessment, semester, grade, created_at, updated_at) VALUES ('2026/2027', 'secondary_collegial', 'S1', 'MATH', NULL, NULL, NULL, 19.0, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');",
            ];

            foreach (string sql in uniqueViolations)
            {
                SqliteException ex = await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync(sql));
                Assert.Contains("UNIQUE", ex.Message, StringComparison.OrdinalIgnoreCase);
            }

            // NULL cycle_code on class_session_status is rejected by NOT NULL constraint
            SqliteException notNullEx = await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync(
                "INSERT INTO class_session_status (section, session_date, slot, status, school_year, cycle_code, created_at) VALUES ('1AC-1', '2026-10-06', 'S1', 'done', '2026/2027', NULL, '2026-11-01T00:00:00.000Z');"));
            Assert.Contains("NOT NULL", notNullEx.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task EnforcesQualificationKindCheckAndSchoolYearStateConverter() // (d)
    {
        var (dbPath, factory) = CreateEncryptedFactory("schema-check-converter");
        try
        {
            await using Pencil2DbContext db = factory.CreateDbContext();
            await db.Database.MigrateAsync();

            await db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO teachers (id, school_year, full_name, is_surplus, is_assigned, active, created_at, updated_at)
                VALUES (1, '2026/2027', 'Teacher 1', 0, 1, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                INSERT INTO teacher_profile_details (id, teacher_id, school_year, created_at, updated_at)
                VALUES (1, 1, '2026/2027', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                INSERT INTO teacher_qualifications (teacher_profile_details_id, kind, title, sort_order)
                VALUES (1, 'academic', 'Licence', 0), (1, 'professional', 'CAP', 1);
                """);

            SqliteException ckEx = await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync(
                "INSERT INTO teacher_qualifications (teacher_profile_details_id, kind, title, sort_order) VALUES (1, 'other', 'Invalid', 2);"));
            Assert.Contains("CHECK", ckEx.Message, StringComparison.OrdinalIgnoreCase);

            var rows = new[]
            {
                new SchoolYearRow { SchoolYear = "2023/2024", State = SchoolYearState.Preparing, StartDate = new DateOnly(2023, 9, 1), EndDate = new DateOnly(2024, 7, 31) },
                new SchoolYearRow { SchoolYear = "2024/2025", State = SchoolYearState.Closed, StartDate = new DateOnly(2024, 9, 1), EndDate = new DateOnly(2025, 7, 31) },
                new SchoolYearRow { SchoolYear = "2025/2026", State = SchoolYearState.Reopened, StartDate = new DateOnly(2025, 9, 1), EndDate = new DateOnly(2026, 7, 31) },
                new SchoolYearRow { SchoolYear = "2026/2027", State = SchoolYearState.Active, StartDate = new DateOnly(2026, 9, 1), EndDate = new DateOnly(2027, 7, 31) },
            };
            db.SchoolYears.AddRange(rows);
            await db.SaveChangesAsync();

            Assert.Equal("preparing", await ScalarAsync(db, "SELECT state FROM school_years WHERE school_year = '2023/2024';"));
            Assert.Equal("closed", await ScalarAsync(db, "SELECT state FROM school_years WHERE school_year = '2024/2025';"));
            Assert.Equal("reopened", await ScalarAsync(db, "SELECT state FROM school_years WHERE school_year = '2025/2026';"));
            Assert.Equal("active", await ScalarAsync(db, "SELECT state FROM school_years WHERE school_year = '2026/2027';"));

            List<SchoolYearRow> loaded = await db.SchoolYears.AsNoTracking().OrderBy(y => y.SchoolYear).ToListAsync();
            Assert.Equal(
                [SchoolYearState.Preparing, SchoolYearState.Closed, SchoolYearState.Reopened, SchoolYearState.Active],
                loaded.Select(y => y.State).ToArray());
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task ImporterSanitizesOrphanedOptionalFksNormalizesShortCyclesAndPreservesNullCycle() // (e)
    {
        var (dbPath, factory) = CreateEncryptedFactory("schema-import-sanitization");
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.MigrateAsync();
                await SeedBaselineLookupsAsync(db);
                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO teachers (id, school_year, full_name, is_surplus, is_assigned, active, created_at, updated_at)
                    VALUES (10, '2025/2026', 'Teacher 10', 0, 1, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                    INSERT INTO students (id, code, full_name, birth_place, registration_type, school_name, school_year, status, cycle_code, level, section, created_at, updated_at)
                    VALUES (20, 'S20', 'Student 20', 'Rabat', 'new', 'School', '2026/2027', 'active', 'secondary_collegial', '', '1AC-1', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                    """);
            }

            await using var target = new SqliteImportTarget(factory, TimeProvider.System);

            // grades: orphaned student_id (missing), cross-year teacher_id (2025/2026 teacher on 2026/2027 grade), orphaned subject_code, blank subject_code (NullCoercions)
            await target.BeginTableAsync("grades", ["id", "school_year", "cycle_code", "student_id", "student_code", "subject", "subject_code", "semester", "teacher_id"]);
            ImportBatchResult gradesRes = await target.WriteBatchAsync("grades",
            [
                new Dictionary<string, object?>
                {
                    ["id"] = 1,
                    ["school_year"] = "2026/2027",
                    ["cycle_code"] = "secondary_collegial",
                    ["student_id"] = 9999L,
                    ["student_code"] = "S20",
                    ["subject"] = "MATH",
                    ["subject_code"] = "MISSING_SUBJ",
                    ["semester"] = null,
                    ["teacher_id"] = 10L,
                },
                new Dictionary<string, object?>
                {
                    ["id"] = 2,
                    ["school_year"] = "2026/2027",
                    ["cycle_code"] = "secondary_collegial",
                    ["student_id"] = 20L,
                    ["student_code"] = "S20",
                    ["subject"] = "MATH",
                    ["subject_code"] = "   ",
                    ["semester"] = "S1",
                    ["teacher_id"] = null,
                },
            ]);
            Assert.Empty(gradesRes.Rejects);
            await target.CompleteTableAsync("grades");

            // correspondence: short 'coll' normalized, NULL preserved, unknown cycle_code coerced as OrphanedFkCoercions
            await target.BeginTableAsync("correspondence", ["id", "student_code", "letter_type", "total_hours", "school_year", "cycle_code", "printed"]);
            ImportBatchResult corrRes = await target.WriteBatchAsync("correspondence",
            [
                new Dictionary<string, object?> { ["id"] = 1, ["student_code"] = "S20", ["letter_type"] = "warn", ["total_hours"] = 4.0, ["school_year"] = "2026/2027", ["cycle_code"] = "coll", ["printed"] = 0 },
                new Dictionary<string, object?> { ["id"] = 2, ["student_code"] = "S20", ["letter_type"] = "warn", ["total_hours"] = 6.0, ["school_year"] = "2026/2027", ["cycle_code"] = null, ["printed"] = 0 },
                new Dictionary<string, object?> { ["id"] = 3, ["student_code"] = "S20", ["letter_type"] = "warn", ["total_hours"] = 8.0, ["school_year"] = "2026/2027", ["cycle_code"] = "unknown_cycle", ["printed"] = 0 },
            ]);
            Assert.Empty(corrRes.Rejects);
            await target.CompleteTableAsync("correspondence");

            // compensation_tracking: NULL preserved, short 'qual' normalized, cross-year teacher_id orphaned
            await target.BeginTableAsync("compensation_tracking", ["id", "absence_date", "teacher_id", "teacher_name", "section", "period_slot", "compensated", "school_year", "cycle_code"]);
            ImportBatchResult compRes = await target.WriteBatchAsync("compensation_tracking",
            [
                new Dictionary<string, object?> { ["id"] = 1, ["absence_date"] = "2026-10-05", ["teacher_id"] = 10L, ["teacher_name"] = "Teacher 10", ["section"] = "1AC-1", ["period_slot"] = "S1", ["compensated"] = 0, ["school_year"] = "2026/2027", ["cycle_code"] = null },
                new Dictionary<string, object?> { ["id"] = 2, ["absence_date"] = "2026-10-06", ["teacher_id"] = null, ["teacher_name"] = "Teacher 10", ["section"] = "1AC-1", ["period_slot"] = "S2", ["compensated"] = 0, ["school_year"] = "2026/2027", ["cycle_code"] = "qual" },
            ]);
            Assert.Empty(compRes.Rejects);
            await target.CompleteTableAsync("compensation_tracking");

            await target.BeginTableAsync("absences", ["id", "student_code", "month", "absence_type", "school_year", "cycle_code"]);
            ImportBatchResult absencesRes = await target.WriteBatchAsync("absences",
            [
                new Dictionary<string, object?> { ["id"] = 1, ["student_code"] = "S20", ["month"] = "2026-10", ["absence_type"] = "unjustified", ["school_year"] = "2026/2027", ["cycle_code"] = "coll" },
            ]);
            Assert.Equal(1, absencesRes.WrittenRows);
            Assert.Empty(absencesRes.Rejects);
            await target.CompleteTableAsync("absences");

            await target.CommitAsync();

            Assert.Equal(3L, target.OrphanedFkCoercions["grades"]);
            Assert.Equal(1L, target.NullCoercions["grades"]);
            Assert.Equal(1L, target.OrphanedFkCoercions["correspondence"]);
            Assert.Equal(1L, target.OrphanedFkCoercions["compensation_tracking"]);

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                Assert.Null(await ScalarAsync(db, "SELECT student_id FROM grades WHERE id = 1;"));
                Assert.Null(await ScalarAsync(db, "SELECT teacher_id FROM grades WHERE id = 1;"));
                Assert.Null(await ScalarAsync(db, "SELECT subject_code FROM grades WHERE id = 1;"));
                Assert.Equal(20L, await ScalarAsync(db, "SELECT student_id FROM grades WHERE id = 2;"));
                Assert.Equal("secondary_collegial", await ScalarAsync(db, "SELECT cycle_code FROM correspondence WHERE id = 1;"));
                Assert.Null(await ScalarAsync(db, "SELECT cycle_code FROM correspondence WHERE id = 2;"));
                Assert.Null(await ScalarAsync(db, "SELECT cycle_code FROM correspondence WHERE id = 3;"));
                Assert.Null(await ScalarAsync(db, "SELECT teacher_id FROM compensation_tracking WHERE id = 1;"));
                Assert.Null(await ScalarAsync(db, "SELECT cycle_code FROM compensation_tracking WHERE id = 1;"));
                Assert.Equal("secondary_qualifiant", await ScalarAsync(db, "SELECT cycle_code FROM compensation_tracking WHERE id = 2;"));
                Assert.Equal("secondary_collegial", await ScalarAsync(db, "SELECT cycle_code FROM absences WHERE id = 1;"));
                Assert.Empty(await GetForeignKeyViolationsAsync(db));
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task StudentUpdatableFieldsAndRepositoryIgnoreSchoolYear() // (f)
    {
        Assert.False(Student.UpdatableFields.Contains("school_year"));

        var (dbPath, factory) = CreateEncryptedFactory("schema-student-immutable-year");
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.MigrateAsync();
                await SeedBaselineLookupsAsync(db);
            }

            var repo = new EfStudentRepository(factory);
            long studentId = await repo.InsertAsync(new Student
            {
                Code = "S100",
                FullName = "Original Name",
                SchoolYear = "2026/2027",
                CycleCode = CycleCodes.Collegial,
                Section = "1AC-1",
                Status = StudentStatus.Active,
            });

            await repo.UpdateFieldsAsync(
                studentId,
                CycleCodes.Collegial,
                new Dictionary<string, object?> { ["school_year"] = "2025/2026" });

            Student? afterYearOnly = await repo.GetByIdAsync(studentId, CycleCodes.Collegial);
            Assert.NotNull(afterYearOnly);
            Assert.Equal("2026/2027", afterYearOnly.SchoolYear);
            Assert.Equal("Original Name", afterYearOnly.FullName);

            int updatedMixed = await repo.UpdateFieldsAsync(
                studentId,
                CycleCodes.Collegial,
                new Dictionary<string, object?>
                {
                    ["school_year"] = "2025/2026",
                    ["full_name"] = "Updated Name",
                });
            Assert.Equal(1, updatedMixed);

            Student? loaded = await repo.GetByIdAsync(studentId, CycleCodes.Collegial);
            Assert.NotNull(loaded);
            Assert.Equal("2026/2027", loaded.SchoolYear);
            Assert.Equal("Updated Name", loaded.FullName);
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task CrossBucketImporterProbesAndValidateRequiredCycleCodesWorkCorrectly() // (g)
    {
        var (dbPath, factory) = CreateEncryptedFactory("schema-probes-and-cycle-guard");
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.MigrateAsync();
                await SeedBaselineLookupsAsync(db);
                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO teachers (id, school_year, full_name, is_surplus, is_assigned, active, created_at, updated_at)
                    VALUES (1, '2026/2027', 'Teacher 1', 0, 1, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                    INSERT INTO grades (id, school_year, cycle_code, student_code, subject, subject_code, assessment, semester, grade, created_at, updated_at)
                    VALUES (1, '2026/2027', 'secondary_collegial', 'S1', 'MATH', 'MATH', 'CC1', NULL, 15.0, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                    INSERT INTO teacher_teaching_assignments (id, teacher_id, school_year, cycle_code, level_code, section, subject_code, source, is_active)
                    VALUES (1, 1, '2026/2027', 'secondary_collegial', NULL, NULL, NULL, 'manual', 1);
                    """);
            }

            // Cross-bucket probes: semester='S1' alongside active semester IS NULL, and mixed null-scope assignments
            await using (var target = new SqliteImportTarget(factory, TimeProvider.System))
            {
                await target.BeginTableAsync("grades", ["id", "school_year", "cycle_code", "student_code", "subject", "subject_code", "assessment", "semester", "grade"]);
                ImportBatchResult gradesBatch = await target.WriteBatchAsync("grades",
                [
                    // Different bucket (semester='S1') should succeed
                    new Dictionary<string, object?> { ["id"] = 2, ["school_year"] = "2026/2027", ["cycle_code"] = "secondary_collegial", ["student_code"] = "S1", ["subject"] = "MATH", ["subject_code"] = "MATH", ["assessment"] = "CC1", ["semester"] = "S1", ["grade"] = 17.0 },
                    // Same null-semester bucket under different PK should reject cleanly
                    new Dictionary<string, object?> { ["id"] = 3, ["school_year"] = "2026/2027", ["cycle_code"] = "secondary_collegial", ["student_code"] = "S1", ["subject"] = "MATH", ["subject_code"] = "MATH", ["assessment"] = "CC1", ["semester"] = null, ["grade"] = 19.0 },
                ]);
                Assert.Equal(1, gradesBatch.WrittenRows);
                Assert.Single(gradesBatch.Rejects);
                await target.CompleteTableAsync("grades");

                await target.BeginTableAsync("teacher_teaching_assignments", ["id", "teacher_id", "school_year", "cycle_code", "level_code", "section", "subject_code", "source", "is_active"]);
                ImportBatchResult ttaBatch = await target.WriteBatchAsync("teacher_teaching_assignments",
                [
                    // Different non-null level_code should succeed
                    new Dictionary<string, object?> { ["id"] = 2, ["teacher_id"] = 1, ["school_year"] = "2026/2027", ["cycle_code"] = "secondary_collegial", ["level_code"] = "1AC", ["section"] = null, ["subject_code"] = null, ["source"] = "manual", ["is_active"] = 1 },
                    // Duplicate null-scope under different PK should reject cleanly
                    new Dictionary<string, object?> { ["id"] = 3, ["teacher_id"] = 1, ["school_year"] = "2026/2027", ["cycle_code"] = "secondary_collegial", ["level_code"] = null, ["section"] = null, ["subject_code"] = null, ["source"] = "manual", ["is_active"] = 1 },
                ]);
                Assert.Equal(1, ttaBatch.WrittenRows);
                Assert.Single(ttaBatch.Rejects);
                await target.CompleteTableAsync("teacher_teaching_assignments");

                await target.CommitAsync();
            }

            // ValidateRequiredCycleCodes fail-closed rejection on Absence, AbsenceDay, ClassSessionStatus
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                db.Absences.Add(new Absence
                {
                    StudentCode = "S1",
                    Month = "2026-10",
                    AbsenceType = AbsenceType.Unjustified,
                    SchoolYear = "2026/2027",
                    CycleCode = "   ",
                });
                BusinessRuleException absEx = await Assert.ThrowsAsync<BusinessRuleException>(() => db.SaveChangesAsync());
                Assert.Equal(AuthorizationErrorCodes.CycleRequired, absEx.Code);
                db.ChangeTracker.Clear();

                db.AbsenceDays.Add(new AbsenceDay
                {
                    StudentCode = "S1",
                    AbsenceDate = new DateOnly(2026, 10, 5),
                    AbsenceType = AbsenceType.Unjustified,
                    Source = "manual",
                    SchoolYear = "2026/2027",
                    CycleCode = null,
                });
                BusinessRuleException absDayEx = await Assert.ThrowsAsync<BusinessRuleException>(() => db.SaveChangesAsync());
                Assert.Equal(AuthorizationErrorCodes.CycleRequired, absDayEx.Code);
                db.ChangeTracker.Clear();

                db.ClassSessionStatuses.Add(new ClassSessionStatus
                {
                    Section = "1AC-1",
                    SessionDate = new DateOnly(2026, 10, 5),
                    Slot = "S1",
                    Status = "done",
                    SchoolYear = "2026/2027",
                    CycleCode = "",
                });
                BusinessRuleException cssEx = await Assert.ThrowsAsync<BusinessRuleException>(() => db.SaveChangesAsync());
                Assert.Equal(AuthorizationErrorCodes.CycleRequired, cssEx.Code);
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task Upgrade0025PreservesEnabledCredentialedAdminHandlesTiesAndNameCollisions()
    {
        var (dbPath, factory) = CreateEncryptedFactory("schema-users-1a");
        try
        {
            var hasher = new PasswordHasher();
            const string adminPassword = "AdminPassword!2026";
            const string bossPassword = "BossPassword!2026";
            string adminHash = hasher.Hash(adminPassword);
            string bossHash = hasher.Hash(bossPassword);
            string otherHash = hasher.Hash("OtherPassword!2026");

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.GetService<IMigrator>().MigrateAsync(Migration0024);
                await SeedBaselineLookupsAsync(db);

                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"""
                    INSERT INTO users (id, name, email, role, password_hash, disabled, must_change_password, created_at)
                    VALUES
                        (1, 'Admin', 'old.disabled@school.test', 'teacher', {otherHash}, 1, 0, '2026-11-01T00:00:00.000Z'),
                        (2, 'ADMIN', 'nohash.admin@school.test', 'admin', NULL, 0, 0, '2026-11-01T00:00:00.000Z'),
                        (3, 'admin', 'admin@school.test', 'admin', {adminHash}, 0, 0, '2026-11-01T00:00:00.000Z'),
                        (4, 'aDmIn', 'principal@school.test', 'principal', {otherHash}, 0, 0, '2026-11-01T00:00:00.000Z'),
                        (10, 'Boss', 'boss.principal@school.test', 'principal', {otherHash}, 0, 0, '2026-11-01T00:00:00.000Z'),
                        (11, 'boss', 'boss.admin@school.test', 'admin', {bossHash}, 0, 0, '2026-11-01T00:00:00.000Z'),
                        (20, 'TeacherA', 'tie1@school.test', 'teacher', {otherHash}, 0, 0, '2026-11-01T00:00:00.000Z'),
                        (21, 'teachera', 'tie2@school.test', 'teacher', {otherHash}, 0, 0, '2026-11-01T00:00:00.000Z'),
                        (30, 'NoHash', 'nohash1@school.test', 'admin', '', 1, 0, '2026-11-01T00:00:00.000Z'),
                        (31, 'nohash', 'nohash2@school.test', 'teacher', NULL, 0, 0, '2026-11-01T00:00:00.000Z'),
                        (32, 'NOHASH', 'nohash3@school.test', 'teacher', '   ', 0, 0, '2026-11-01T00:00:00.000Z'),
                        (40, 'ADMIN_DUP_1', 'collision@school.test', 'viewer', {otherHash}, 0, 0, '2026-11-01T00:00:00.000Z');
                    """);

                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO login_attempts (user_id, attempts, locked_until_ms, updated_at_ms)
                    VALUES
                        (1, 2, 0, 1000),
                        (3, 1, 0, 1000),
                        (10, 1, 0, 1000),
                        (11, 1, 0, 1000);

                    INSERT INTO user_cycle_access (user_id, cycle_code)
                    VALUES
                        (3, 'secondary_collegial'),
                        (11, 'secondary_qualifiant'),
                        (20, 'primary');
                    """);
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.GetService<IMigrator>().MigrateAsync(Migration0025);

                // Survivors keep their original IDs, names, roles, emails, credentials, and enabled state.
                Assert.Equal("admin", await ScalarAsync(db, "SELECT name FROM users WHERE id = 3;"));
                Assert.Equal(0L, await ScalarAsync(db, "SELECT disabled FROM users WHERE id = 3;"));
                Assert.Equal("admin", await ScalarAsync(db, "SELECT role FROM users WHERE id = 3;"));
                Assert.Equal("admin@school.test", await ScalarAsync(db, "SELECT email FROM users WHERE id = 3;"));
                Assert.Equal(adminHash, await ScalarAsync(db, "SELECT password_hash FROM users WHERE id = 3;"));

                Assert.Equal("boss", await ScalarAsync(db, "SELECT name FROM users WHERE id = 11;"));
                Assert.Equal(0L, await ScalarAsync(db, "SELECT disabled FROM users WHERE id = 11;"));
                Assert.Equal("admin", await ScalarAsync(db, "SELECT role FROM users WHERE id = 11;"));
                Assert.Equal("boss.admin@school.test", await ScalarAsync(db, "SELECT email FROM users WHERE id = 11;"));

                Assert.Equal("TeacherA", await ScalarAsync(db, "SELECT name FROM users WHERE id = 20;"));
                Assert.Equal(0L, await ScalarAsync(db, "SELECT disabled FROM users WHERE id = 20;"));

                Assert.Equal("nohash", await ScalarAsync(db, "SELECT name FROM users WHERE id = 31;"));
                Assert.Equal(0L, await ScalarAsync(db, "SELECT disabled FROM users WHERE id = 31;"));

                // Evicted accounts are disabled and renamed without colliding under NOCASE.
                Assert.Equal(1L, await ScalarAsync(db, "SELECT disabled FROM users WHERE id = 1;"));
                Assert.Equal("Admin_dup_1_1", await ScalarAsync(db, "SELECT name FROM users WHERE id = 1;"));
                Assert.Equal("ADMIN_DUP_1", await ScalarAsync(db, "SELECT name FROM users WHERE id = 40;"));
                Assert.Equal(0L, await ScalarAsync(db, "SELECT disabled FROM users WHERE id = 40;"));

                foreach (long evictedId in new[] { 2L, 4L, 10L, 21L, 30L, 32L })
                {
                    Assert.Equal(1L, await ScalarAsync(db, $"SELECT disabled FROM users WHERE id = {evictedId};"));
                    string? evictedName = (string?)await ScalarAsync(db, $"SELECT name FROM users WHERE id = {evictedId};");
                    Assert.Contains($"_dup_{evictedId}", evictedName ?? string.Empty, StringComparison.Ordinal);
                }

                // Login attempts and cycle access retain original user IDs.
                Assert.Equal(1L, await ScalarAsync(db, "SELECT attempts FROM login_attempts WHERE user_id = 3;"));
                Assert.Equal(2L, await ScalarAsync(db, "SELECT attempts FROM login_attempts WHERE user_id = 1;"));
                Assert.Equal("secondary_collegial", await ScalarAsync(db, "SELECT cycle_code FROM user_cycle_access WHERE user_id = 3;"));
                Assert.Equal("secondary_qualifiant", await ScalarAsync(db, "SELECT cycle_code FROM user_cycle_access WHERE user_id = 11;"));
                Assert.Equal("primary", await ScalarAsync(db, "SELECT cycle_code FROM user_cycle_access WHERE user_id = 20;"));

                // Audit log records survivor provenance and never leaks password hashes.
                List<AuditLogEntry> userAudits = await db.AuditLog.AsNoTracking()
                    .Where(a => a.EntityType == "UserAccount")
                    .ToListAsync();
                Assert.Equal(7, userAudits.Count);
                foreach (AuditLogEntry entry in userAudits)
                {
                    Assert.Contains("survivor_id", entry.AfterJson ?? string.Empty, StringComparison.Ordinal);
                    Assert.DoesNotContain("pbkdf2$", entry.BeforeJson ?? string.Empty, StringComparison.Ordinal);
                    Assert.DoesNotContain("pbkdf2$", entry.AfterJson ?? string.Empty, StringComparison.Ordinal);
                    Assert.DoesNotContain("password_hash", entry.BeforeJson ?? string.Empty, StringComparison.Ordinal);
                    Assert.DoesNotContain("password_hash", entry.AfterJson ?? string.Empty, StringComparison.Ordinal);
                }

                // Case-insensitive unique index rejects subsequent case variants.
                SqliteException uniqueEx = await Assert.ThrowsAsync<SqliteException>(() =>
                    db.Database.ExecuteSqlRawAsync(
                        "INSERT INTO users (name, role, disabled, must_change_password, created_at) VALUES ('ADMIN', 'viewer', 0, 0, '2026-11-01T00:00:00.000Z');"));
                Assert.Contains("UNIQUE", uniqueEx.Message, StringComparison.OrdinalIgnoreCase);

                // Continue through 0026 and confirm clean foreign keys.
                await db.Database.GetService<IMigrator>().MigrateAsync(Migration0026);
                Assert.Empty(await GetForeignKeyViolationsAsync(db));

                // Continue to the current schema: ADR 0004 maps the surviving
                // legacy administrators to directeur and backfills full_name.
                await db.Database.GetService<IMigrator>().MigrateAsync();
                Assert.Equal("directeur", await ScalarAsync(db, "SELECT role FROM users WHERE id = 3;"));
                Assert.Equal("directeur", await ScalarAsync(db, "SELECT role FROM users WHERE id = 11;"));
                Assert.Equal("admin", await ScalarAsync(db, "SELECT full_name FROM users WHERE id = 3;"));
            }

            // Verify LoginService + EfUserCredentialStore can sign in as the surviving administrators.
            var credentialStore = new EfUserCredentialStore(factory, TimeProvider.System);
            var session = new SessionContext();
            var loginService = new LoginService(hasher, credentialStore, session, TimeProvider.System);

            LoginResult adminLogin = await loginService.LoginAsync("ADMIN", adminPassword);
            Assert.True(adminLogin.Succeeded);
            Assert.NotNull(adminLogin.User);
            Assert.Equal(3L, adminLogin.User!.Id);
            Assert.Equal(Roles.Directeur, adminLogin.User.Role);

            LoginResult bossLogin = await loginService.LoginAsync("Boss", bossPassword);
            Assert.True(bossLogin.Succeeded);
            Assert.NotNull(bossLogin.User);
            Assert.Equal(11L, bossLogin.User!.Id);
            Assert.Equal(Roles.Directeur, bossLogin.User.Role);
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task Upgrade0025And0026SucceedWithNoUsersAndEmptySubjectCatalog()
    {
        var (dbPath, factory) = CreateEncryptedFactory("schema-empty-users-catalog");
        try
        {
            await using Pencil2DbContext db = factory.CreateDbContext();
            IMigrator migrator = db.Database.GetService<IMigrator>();
            await migrator.MigrateAsync(Migration0024);
            await migrator.MigrateAsync(Migration0025);
            await migrator.MigrateAsync(Migration0026);

            Assert.Equal(0L, await ScalarAsync(db, "SELECT COUNT(*) FROM users;"));
            Assert.Equal(0L, await ScalarAsync(db, "SELECT COUNT(*) FROM education_subjects;"));
            Assert.Empty(await GetForeignKeyViolationsAsync(db));
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task Upgrade0024To0025RefusesMissingSubjectsInEmptyCatalogAndSucceedsAfterRepair()
    {
        var (dbPath, factory) = CreateEncryptedFactory("schema-missing-subj-0024");
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.GetService<IMigrator>().MigrateAsync(Migration0024);
                await ExecuteRawAsync(db,
                    """
                    PRAGMA foreign_keys = OFF;

                    INSERT INTO cycles (code, label_ar, sort_order, is_active, created_at, updated_at)
                    VALUES ('secondary_collegial', 'الثانوي الإعدادي', 2, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                    INSERT INTO users (id, name, role, disabled, must_change_password, created_at)
                    VALUES (1, 'Admin', 'admin', 0, 0, '2026-11-01T00:00:00.000Z');

                    INSERT INTO grade_import_batches (id, school_year, cycle_code, subject_code, file_name, created_at, inserted, updated)
                    VALUES (700, '2026/2027', 'secondary_collegial', 'MATH', 'secret-math-roster.xlsx', '2026-11-01T00:00:00.000Z', 1, 0);

                    INSERT INTO grades (id, school_year, cycle_code, student_code, subject, subject_code, assessment, semester, grade, import_batch_id, created_at, updated_at)
                    VALUES (800, '2026/2027', 'secondary_collegial', 'PRIVATE_STU_01', 'MATH', 'MATH', 'CC1', 'S1', 15.5, 700, NULL, NULL);

                    INSERT INTO grade_import_changes (id, batch_id, grade_id, action, new_grade)
                    VALUES (850, 700, 800, 'insert', 15.5);

                    INSERT INTO import_batches (id, actor_user_id, cycle_code, executor_instance_id, started_at_utc, status, committed_count, skipped_count, rejected_count, grade_batch_id, raw_coverage)
                    VALUES (900, 1, 'secondary_collegial', 'exec-1', '2026-11-01T00:00:00.000Z', 'Committed', 1, 0, 0, 700, 'none');

                    PRAGMA foreign_keys = ON;
                    """);

                SqliteException failure = await Assert.ThrowsAsync<SqliteException>(() =>
                    db.Database.GetService<IMigrator>().MigrateAsync(Migration0025));
                Assert.DoesNotContain("secret-math-roster.xlsx", failure.Message, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("PRIVATE_STU_01", failure.Message, StringComparison.OrdinalIgnoreCase);
            }

            // Refusal must roll back before any 0025 hygiene or audit writes.
            await using (Pencil2DbContext verify = factory.CreateDbContext())
            {
                Assert.DoesNotContain(Migration0025, await verify.Database.GetAppliedMigrationsAsync());
                Assert.Null(await ScalarAsync(verify, "SELECT created_at FROM grades WHERE id = 800;"));
                Assert.Null(await ScalarAsync(verify, "SELECT deleted_at FROM grades WHERE id = 800;"));
                Assert.Equal("MATH", await ScalarAsync(verify, "SELECT subject_code FROM grades WHERE id = 800;"));
                Assert.Equal(700L, await ScalarAsync(verify, "SELECT import_batch_id FROM grades WHERE id = 800;"));
                Assert.Equal(700L, await ScalarAsync(verify, "SELECT id FROM grade_import_batches WHERE id = 700;"));
                Assert.Equal(800L, await ScalarAsync(verify, "SELECT grade_id FROM grade_import_changes WHERE id = 850;"));
                Assert.Equal(700L, await ScalarAsync(verify, "SELECT grade_batch_id FROM import_batches WHERE id = 900;"));
                Assert.Equal(0L, await ScalarAsync(verify, "SELECT COUNT(*) FROM audit_log;"));

                // Repair by seeding the authoritative subject, then retry 0025 -> 0026.
                await verify.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO education_subjects (subject_code, label_ar, sort_order, is_active, created_at, updated_at)
                    VALUES ('MATH', 'الرياضيات', 1, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                    """);

                IMigrator migrator = verify.Database.GetService<IMigrator>();
                await migrator.MigrateAsync(Migration0025);
                await migrator.MigrateAsync(Migration0026);

                Assert.Empty(await GetForeignKeyViolationsAsync(verify));
                Assert.Equal("MATH", await ScalarAsync(verify, "SELECT subject_code FROM grades WHERE id = 800;"));
                Assert.Null(await ScalarAsync(verify, "SELECT deleted_at FROM grades WHERE id = 800;"));
                Assert.Equal(700L, await ScalarAsync(verify, "SELECT import_batch_id FROM grades WHERE id = 800;"));
                Assert.Equal(700L, await ScalarAsync(verify, "SELECT id FROM grade_import_batches WHERE id = 700;"));
                Assert.Equal(800L, await ScalarAsync(verify, "SELECT grade_id FROM grade_import_changes WHERE id = 850;"));
                Assert.Equal(700L, await ScalarAsync(verify, "SELECT grade_batch_id FROM import_batches WHERE id = 900;"));
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task Upgrade0025To0026RefusesMissingSubjectsInPartialCatalogAndCollidingGradesThenSucceedsAfterRepair()
    {
        var (dbPath, factory) = CreateEncryptedFactory("schema-missing-subj-0025");
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                IMigrator migrator = db.Database.GetService<IMigrator>();
                await migrator.MigrateAsync(Migration0024);
                await SeedBaselineLookupsAsync(db);

                // Seed a soft-deleted subject to verify soft-deleted catalog rows satisfy parent checks.
                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO education_subjects (subject_code, label_ar, sort_order, is_active, created_at, updated_at, deleted_at)
                    VALUES ('HIST', 'التاريخ', 2, 0, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z', '2026-11-02T00:00:00.000Z');
                    """);

                await migrator.MigrateAsync(Migration0025);

                // Simulate a database already at 0025 with partial catalog missing referenced codes and colliding grades.
                await ExecuteRawAsync(db,
                    """
                    INSERT INTO users (id, name, role, disabled, must_change_password, created_at)
                    VALUES (1, 'Admin', 'admin', 0, 0, '2026-11-01T00:00:00.000Z');

                    INSERT INTO school_years (id, school_year, state, start_date, end_date, created_at, updated_at)
                    VALUES (1, '2026/2027', 'Closed', '2026-09-01', '2027-07-31', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                    INSERT INTO grade_import_batches (id, school_year, cycle_code, subject_code, file_name, created_at, inserted, updated)
                    VALUES (701, '2026/2027', 'secondary_collegial', 'BAD_SUBJ', 'confidential-grades.xlsx', '2026-11-01T00:00:00.000Z', 2, 0);

                    INSERT INTO grades (id, school_year, cycle_code, student_code, subject, subject_code, assessment, semester, grade, import_batch_id, created_at, updated_at)
                    VALUES
                        (804, '2026/2027', 'secondary_collegial', 'CONFIDENTIAL_STU_99', 'MATH', 'ORPHAN_SUBJ', 'CC2', 'S1', 16.0, 701, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        (806, '2026/2027', 'secondary_collegial', 'CONFIDENTIAL_STU_99', 'MATH', 'ORPHAN_2', 'CC2', 'S1', 17.0, 701, '2026-11-02T00:00:00.000Z', '2026-11-02T00:00:00.000Z'),
                        (807, '2026/2027', 'secondary_collegial', 'S21', 'HIST', 'HIST', 'CC1', 'S1', 14.0, NULL, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                    INSERT INTO grade_import_changes (id, batch_id, grade_id, action, new_grade)
                    VALUES
                        (851, 701, 804, 'insert', 16.0),
                        (852, 701, 806, 'insert', 17.0);

                    INSERT INTO import_batches (id, actor_user_id, cycle_code, executor_instance_id, started_at_utc, status, committed_count, skipped_count, rejected_count, grade_batch_id, raw_coverage)
                    VALUES (901, 1, 'secondary_collegial', 'exec-1', '2026-11-01T00:00:00.000Z', 'Committed', 2, 0, 0, 701, 'none');
                    """);

                SqliteException failure = await Assert.ThrowsAsync<SqliteException>(() =>
                    migrator.MigrateAsync(Migration0026));
                Assert.DoesNotContain("confidential-grades.xlsx", failure.Message, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("CONFIDENTIAL_STU_99", failure.Message, StringComparison.OrdinalIgnoreCase);
            }

            // Refusal must happen before 0026 hygiene and leave all grade/import/audit rows unchanged.
            await using (Pencil2DbContext verify = factory.CreateDbContext())
            {
                Assert.DoesNotContain(Migration0026, await verify.Database.GetAppliedMigrationsAsync());
                Assert.Equal("Closed", await ScalarAsync(verify, "SELECT state FROM school_years WHERE id = 1;"));
                Assert.Equal("ORPHAN_SUBJ", await ScalarAsync(verify, "SELECT subject_code FROM grades WHERE id = 804;"));
                Assert.Equal("ORPHAN_2", await ScalarAsync(verify, "SELECT subject_code FROM grades WHERE id = 806;"));
                Assert.Null(await ScalarAsync(verify, "SELECT deleted_at FROM grades WHERE id = 804;"));
                Assert.Null(await ScalarAsync(verify, "SELECT deleted_at FROM grades WHERE id = 806;"));
                Assert.Equal(701L, await ScalarAsync(verify, "SELECT id FROM grade_import_batches WHERE id = 701;"));
                Assert.Equal(2L, await ScalarAsync(verify, "SELECT COUNT(*) FROM grade_import_changes WHERE batch_id = 701;"));
                Assert.Equal(701L, await ScalarAsync(verify, "SELECT grade_batch_id FROM import_batches WHERE id = 901;"));
                Assert.Equal(0L, await ScalarAsync(verify, "SELECT COUNT(*) FROM audit_log;"));

                // Repair by adding the missing authoritative subject codes, then retry 0026.
                await verify.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO education_subjects (subject_code, label_ar, sort_order, is_active, created_at, updated_at)
                    VALUES
                        ('BAD_SUBJ', 'مادة 1', 3, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        ('ORPHAN_SUBJ', 'مادة 2', 4, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        ('ORPHAN_2', 'مادة 3', 5, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                    """);

                await verify.Database.GetService<IMigrator>().MigrateAsync(Migration0026);

                Assert.Empty(await GetForeignKeyViolationsAsync(verify));
                Assert.Equal("closed", await ScalarAsync(verify, "SELECT state FROM school_years WHERE id = 1;"));
                Assert.Equal("ORPHAN_SUBJ", await ScalarAsync(verify, "SELECT subject_code FROM grades WHERE id = 804;"));
                Assert.Equal("ORPHAN_2", await ScalarAsync(verify, "SELECT subject_code FROM grades WHERE id = 806;"));
                Assert.Equal("HIST", await ScalarAsync(verify, "SELECT subject_code FROM grades WHERE id = 807;"));
                Assert.Null(await ScalarAsync(verify, "SELECT deleted_at FROM grades WHERE id = 804;"));
                Assert.Null(await ScalarAsync(verify, "SELECT deleted_at FROM grades WHERE id = 806;"));
                Assert.Null(await ScalarAsync(verify, "SELECT deleted_at FROM grades WHERE id = 807;"));
                Assert.Equal(701L, await ScalarAsync(verify, "SELECT import_batch_id FROM grades WHERE id = 804;"));
                Assert.Equal(701L, await ScalarAsync(verify, "SELECT import_batch_id FROM grades WHERE id = 806;"));
                Assert.Equal(2L, await ScalarAsync(verify, "SELECT COUNT(*) FROM grade_import_changes WHERE batch_id = 701;"));
                Assert.Equal(701L, await ScalarAsync(verify, "SELECT grade_batch_id FROM import_batches WHERE id = 901;"));
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task Upgrade0026RecoversSameYearStudentOwnerAndCycleOnAbsencesAndAbsenceDays()
    {
        var (dbPath, factory) = CreateEncryptedFactory("schema-absence-owner-1c");
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.GetService<IMigrator>().MigrateAsync(Migration0025);
                await SeedBaselineLookupsAsync(db);

                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO education_levels (level_code, cycle_code, label_ar, sort_order, is_active, is_wildcard, created_at, updated_at)
                    VALUES
                        ('1AP', 'primary', 'الأولى ابتدائي', 1, 1, 0, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        ('TC', 'secondary_qualifiant', 'جذع مشترك', 1, 1, 0, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                    INSERT INTO sections (section_code, raw_name, normalized_name, normalizer_version, cycle_code, school_year, level_code, is_active, created_at, updated_at)
                    VALUES
                        ('1AP-1', '1AP-1', '1ap-1', 1, 'primary', '2025/2026', '1AP', 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        ('1AP-1', '1AP-1', '1ap-1', 1, 'primary', '2026/2027', '1AP', 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        ('TC-1', 'TC-1', 'tc-1', 1, 'secondary_qualifiant', '2026/2027', 'TC', 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                    INSERT INTO students (id, code, full_name, birth_place, registration_type, school_name, school_year, status, cycle_code, level, section, created_at, updated_at, deleted_at)
                    VALUES
                        (100, 'S_SHARED', 'Shared Student', 'Rabat', 'new', 'School', '2025/2026', 'active', 'secondary_collegial', '', '1AC-1', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z', NULL),
                        (101, 'S_SHARED', 'Shared Student', 'Rabat', 'new', 'School', '2026/2027', 'active', 'secondary_qualifiant', '', 'TC-1', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z', NULL),
                        (102, 'S_HIST', 'Historical Student', 'Rabat', 'new', 'School', '2025/2026', 'active', 'primary', '', '1AP-1', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z', '2026-06-01T00:00:00.000Z'),
                        (103, 'S_OTHER', 'Other Student', 'Rabat', 'new', 'School', '2026/2027', 'active', 'primary', '', '1AP-1', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z', NULL);

                    INSERT INTO absences (id, student_id, student_code, month, absence_type, hours, days, school_year, cycle_code, created_at)
                    VALUES
                        (1000, 100, 'S_SHARED', '2026-10', 'unjustified', 2, 0, '2026/2027', NULL, '2026-11-01T00:00:00.000Z'),
                        (1001, 103, 'S_SHARED', '2026-11', 'justified', 4, 0, '2026/2027', '', '2026-11-01T00:00:00.000Z'),
                        (1002, NULL, 'S_HIST', '2025-10', 'unjustified', 2, 0, '2025/2026', NULL, '2026-11-01T00:00:00.000Z');

                    INSERT INTO absence_days (id, student_id, student_code, absence_date, absence_type, hours, is_full_day, slots, source, school_year, cycle_code, created_at)
                    VALUES
                        (2000, 100, 'S_SHARED', '2026-10-05', 'unjustified', 2, 0, 'S1', 'manual', '2026/2027', NULL, '2026-11-01T00:00:00.000Z'),
                        (2001, 103, 'S_SHARED', '2026-10-06', 'justified', 2, 0, 'S2', 'manual', '2026/2027', '   ', '2026-11-01T00:00:00.000Z'),
                        (2002, NULL, 'S_HIST', '2025-10-05', 'unjustified', 2, 0, 'S1', 'manual', '2025/2026', NULL, '2026-11-01T00:00:00.000Z');
                    """);
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.GetService<IMigrator>().MigrateAsync(Migration0026);
                Assert.Empty(await GetForeignKeyViolationsAsync(db));

                // Stale cross-year ID and mismatched-code same-year ID both resolve to same-year owner 101 (secondary_qualifiant).
                Assert.Equal(101L, await ScalarAsync(db, "SELECT student_id FROM absences WHERE id = 1000;"));
                Assert.Equal("secondary_qualifiant", await ScalarAsync(db, "SELECT cycle_code FROM absences WHERE id = 1000;"));
                Assert.Equal(101L, await ScalarAsync(db, "SELECT student_id FROM absences WHERE id = 1001;"));
                Assert.Equal("secondary_qualifiant", await ScalarAsync(db, "SELECT cycle_code FROM absences WHERE id = 1001;"));
                Assert.Equal(102L, await ScalarAsync(db, "SELECT student_id FROM absences WHERE id = 1002;"));
                Assert.Equal("primary", await ScalarAsync(db, "SELECT cycle_code FROM absences WHERE id = 1002;"));

                Assert.Equal(101L, await ScalarAsync(db, "SELECT student_id FROM absence_days WHERE id = 2000;"));
                Assert.Equal("secondary_qualifiant", await ScalarAsync(db, "SELECT cycle_code FROM absence_days WHERE id = 2000;"));
                Assert.Equal(101L, await ScalarAsync(db, "SELECT student_id FROM absence_days WHERE id = 2001;"));
                Assert.Equal("secondary_qualifiant", await ScalarAsync(db, "SELECT cycle_code FROM absence_days WHERE id = 2001;"));
                Assert.Equal(102L, await ScalarAsync(db, "SELECT student_id FROM absence_days WHERE id = 2002;"));
                Assert.Equal("primary", await ScalarAsync(db, "SELECT cycle_code FROM absence_days WHERE id = 2002;"));

                // Single audit entry per recovered row capturing both old/new student_id and cycle_code.
                AuditLogEntry absAudit = Assert.Single(await db.AuditLog.AsNoTracking()
                    .Where(a => a.EntityType == "Absence" && a.EntityId == "1000")
                    .ToListAsync());
                Assert.Contains("100", absAudit.BeforeJson ?? string.Empty, StringComparison.Ordinal);
                Assert.Contains("101", absAudit.AfterJson ?? string.Empty, StringComparison.Ordinal);
                Assert.Contains("secondary_qualifiant", absAudit.AfterJson ?? string.Empty, StringComparison.Ordinal);

                AuditLogEntry absDayAudit = Assert.Single(await db.AuditLog.AsNoTracking()
                    .Where(a => a.EntityType == "AbsenceDay" && a.EntityId == "2000")
                    .ToListAsync());
                Assert.Contains("100", absDayAudit.BeforeJson ?? string.Empty, StringComparison.Ordinal);
                Assert.Contains("101", absDayAudit.AfterJson ?? string.Empty, StringComparison.Ordinal);
                Assert.Contains("secondary_qualifiant", absDayAudit.AfterJson ?? string.Empty, StringComparison.Ordinal);

                // Recovered 2026/2027 attendance is visible in secondary_qualifiant and not leaked into secondary_collegial.
                Assert.Equal(2, await db.Absences.AsNoTracking()
                    .CountAsync(a => a.SchoolYear == "2026/2027" && a.CycleCode == CycleCodes.Qualifiant && a.StudentCode == "S_SHARED"));
                Assert.Equal(0, await db.Absences.AsNoTracking()
                    .CountAsync(a => a.SchoolYear == "2026/2027" && a.CycleCode == CycleCodes.Collegial && a.StudentCode == "S_SHARED"));
                Assert.Equal(2, await db.AbsenceDays.AsNoTracking()
                    .CountAsync(a => a.SchoolYear == "2026/2027" && a.CycleCode == CycleCodes.Qualifiant && a.StudentCode == "S_SHARED"));
                Assert.Equal(0, await db.AbsenceDays.AsNoTracking()
                    .CountAsync(a => a.SchoolYear == "2026/2027" && a.CycleCode == CycleCodes.Collegial && a.StudentCode == "S_SHARED"));
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task Upgrade0026RecoversHistoricalClassSessionStatusAndHandlesAmbiguousOrInvalidRows()
    {
        var (dbPath, factory) = CreateEncryptedFactory("schema-historical-css-1c");
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.GetService<IMigrator>().MigrateAsync(Migration0025);
                await SeedBaselineLookupsAsync(db);

                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO education_levels (level_code, cycle_code, label_ar, sort_order, is_active, is_wildcard, created_at, updated_at)
                    VALUES
                        ('1AP', 'primary', 'الأولى ابتدائي', 1, 1, 0, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z'),
                        ('TC', 'secondary_qualifiant', 'جذع مشترك', 1, 1, 0, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                    INSERT INTO sections (section_code, raw_name, normalized_name, normalizer_version, cycle_code, school_year, level_code, is_active, created_at, updated_at, deleted_at)
                    VALUES
                        ('HIST-1', 'HIST-1', 'hist-1', 1, 'secondary_collegial', '2025/2026', '1AC', 0, '2025-09-01T00:00:00.000Z', '2026-07-01T00:00:00.000Z', '2026-07-01T00:00:00.000Z'),
                        ('HIST-AMB', 'HIST-AMB', 'hist-amb', 1, 'primary', '2025/2026', '1AP', 0, '2025-09-01T00:00:00.000Z', '2026-07-01T00:00:00.000Z', '2026-07-01T00:00:00.000Z'),
                        ('HIST-AMB', 'HIST-AMB', 'hist-amb', 1, 'secondary_collegial', '2025/2026', '1AC', 0, '2025-09-01T00:00:00.000Z', '2026-07-01T00:00:00.000Z', '2026-07-01T00:00:00.000Z'),
                        ('ACTIVE-1', 'ACTIVE-1', 'active-1', 1, 'secondary_qualifiant', '2026/2027', 'TC', 1, '2026-09-01T00:00:00.000Z', '2026-09-01T00:00:00.000Z', NULL),
                        ('ACTIVE-1', 'ACTIVE-1', 'active-1', 1, 'secondary_collegial', '2026/2027', '1AC', 0, '2026-09-01T00:00:00.000Z', '2026-09-02T00:00:00.000Z', '2026-09-02T00:00:00.000Z');

                    INSERT INTO class_session_status (id, section, session_date, slot, status, school_year, cycle_code, created_at)
                    VALUES
                        (3000, 'HIST-1', '2025-10-05', 'S1', 'done', '2025/2026', NULL, '2025-10-05T08:00:00.000Z'),
                        (3001, 'HIST-AMB', '2025-10-05', 'S1', 'done', '2025/2026', NULL, '2025-10-05T08:00:00.000Z'),
                        (3002, 'ACTIVE-1', '2026-10-05', 'S1', 'done', '2026/2027', NULL, '2026-10-05T08:00:00.000Z'),
                        (3003, 'ACTIVE-1', '2026-10-05', 'S1', 'done', '2026/2027', 'secondary_qualifiant', '2026-10-05T08:05:00.000Z'),
                        (3004, 'HIST-1', '2025-10-06', 'S1', 'done', '2025/2026', 'bogus_cycle', '2025-10-06T08:00:00.000Z');
                    """);
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.GetService<IMigrator>().MigrateAsync(Migration0026);
                Assert.Empty(await GetForeignKeyViolationsAsync(db));

                // Historical soft-deleted section uniquely resolves row 3000 and keeps it visible.
                Assert.Equal("secondary_collegial", await ScalarAsync(db, "SELECT cycle_code FROM class_session_status WHERE id = 3000;"));
                Assert.Null(await ScalarAsync(db, "SELECT deleted_at FROM class_session_status WHERE id = 3000;"));
                Assert.Single(await db.AuditLog.AsNoTracking()
                    .Where(a => a.EntityType == "ClassSessionStatus" && a.EntityId == "3000")
                    .ToListAsync());

                // Ambiguous historical match (3001) and invalid cycle (3004) are hard-deleted with a single audit entry each.
                Assert.Null(await ScalarAsync(db, "SELECT id FROM class_session_status WHERE id = 3001;"));
                Assert.Null(await ScalarAsync(db, "SELECT id FROM class_session_status WHERE id = 3004;"));
                Assert.Single(await db.AuditLog.AsNoTracking()
                    .Where(a => a.EntityType == "ClassSessionStatus" && a.EntityId == "3001")
                    .ToListAsync());
                Assert.Single(await db.AuditLog.AsNoTracking()
                    .Where(a => a.EntityType == "ClassSessionStatus" && a.EntityId == "3004")
                    .ToListAsync());

                // Active section takes precedence over soft-deleted section; duplicate pair keeps one active survivor.
                Assert.Equal("secondary_qualifiant", await ScalarAsync(db, "SELECT cycle_code FROM class_session_status WHERE id = 3002;"));
                Assert.Equal("secondary_qualifiant", await ScalarAsync(db, "SELECT cycle_code FROM class_session_status WHERE id = 3003;"));
                Assert.Equal(1L, await ScalarAsync(db, "SELECT COUNT(*) FROM class_session_status WHERE id IN (3002, 3003) AND deleted_at IS NULL;"));
                Assert.Equal(1L, await ScalarAsync(db, "SELECT COUNT(*) FROM class_session_status WHERE id IN (3002, 3003) AND deleted_at IS NOT NULL;"));

                long evictedDuplicateId = (long)(await ScalarAsync(db, "SELECT id FROM class_session_status WHERE id IN (3002, 3003) AND deleted_at IS NOT NULL;")
                    ?? throw new InvalidOperationException("Expected one soft-deleted duplicate."));
                AuditLogEntry dupAudit = Assert.Single(await db.AuditLog.AsNoTracking()
                    .Where(a => a.EntityType == "ClassSessionStatus" && a.EntityId == evictedDuplicateId.ToString(CultureInfo.InvariantCulture))
                    .ToListAsync());
                Assert.Contains("survivor_id", dupAudit.BeforeJson ?? string.Empty, StringComparison.Ordinal);

                // Recoverable historical class session remains visible in its resolved cycle.
                Assert.Equal(1, await db.ClassSessionStatuses.AsNoTracking()
                    .CountAsync(c => c.SchoolYear == "2025/2026" && c.CycleCode == CycleCodes.Collegial && c.Section == "HIST-1"));
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task Upgrade0026PreservesAutoincrementHighWaterMarksAndPopulatedReplay()
    {
        var (dbPath, factory) = CreateEncryptedFactory("schema-sequence-2a");
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.GetService<IMigrator>().MigrateAsync(Migration0025);
                await SeedBaselineLookupsAsync(db);

                await ExecuteRawAsync(db,
                    """
                    INSERT INTO students (id, code, full_name, birth_place, registration_type, school_name, school_year, status, cycle_code, level, section, created_at, updated_at)
                    VALUES (20, 'S20', 'Student 20', 'Rabat', 'new', 'School', '2025/2026', 'active', 'secondary_collegial', '', '1AC-1', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                    -- 1. Hygiene removes highest ID (50) while lower ID (10) survives.
                    INSERT INTO absences (id, student_id, student_code, month, absence_type, hours, days, school_year, cycle_code, created_at)
                    VALUES
                        (10, 20, 'S20', '2025-10', 'unjustified', 2, 0, '2025/2026', 'secondary_collegial', '2026-11-01T00:00:00.000Z'),
                        (50, NULL, 'UNKNOWN', '2025-11', 'unjustified', 2, 0, '2025/2026', NULL, '2026-11-01T00:00:00.000Z');

                    -- 2. Highest ID (80) was already deleted before migration with prior audit history.
                    INSERT INTO absence_days (id, student_id, student_code, absence_date, absence_type, hours, is_full_day, slots, source, school_year, cycle_code, created_at)
                    VALUES
                        (20, 20, 'S20', '2025-10-05', 'unjustified', 2, 0, 'S1', 'manual', '2025/2026', 'secondary_collegial', '2026-11-01T00:00:00.000Z'),
                        (80, 20, 'S20', '2025-10-06', 'unjustified', 2, 0, 'S2', 'manual', '2025/2026', 'secondary_collegial', '2026-11-01T00:00:00.000Z');
                    DELETE FROM absence_days WHERE id = 80;
                    INSERT INTO audit_log (utc_at, actor_user_id, action, entity_type, entity_id, cycle_code, before_json, after_json, reason)
                    VALUES ('2026-11-01T00:00:00.000Z', NULL, 'Deleted', 'AbsenceDay', '80', 'secondary_collegial', '{"id":80}', NULL, 'pre-migration delete');

                    -- 3. Table becomes completely empty during hygiene (highest ID 90 removed).
                    INSERT INTO class_session_status (id, section, session_date, slot, status, school_year, cycle_code, created_at)
                    VALUES (90, 'MISSING', '2025-10-05', 'S1', 'done', '2025/2026', NULL, '2026-11-01T00:00:00.000Z');
                    """);
            }

            long firstNewAbsenceId;
            long seqAbsBeforeReplay;
            long seqAbsDayBeforeReplay;
            long seqCssBeforeReplay;
            long auditCountBeforeReplay;

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.GetService<IMigrator>().MigrateAsync(Migration0026);
                Assert.Empty(await GetForeignKeyViolationsAsync(db));

                Assert.Null(await ScalarAsync(db, "SELECT id FROM absences WHERE id = 50;"));
                Assert.Equal(0L, await ScalarAsync(db, "SELECT COUNT(*) FROM class_session_status;"));

                Assert.True((long)(await ScalarAsync(db, "SELECT seq FROM sqlite_sequence WHERE name = 'absences';") ?? 0L) >= 50L);
                Assert.True((long)(await ScalarAsync(db, "SELECT seq FROM sqlite_sequence WHERE name = 'absence_days';") ?? 0L) >= 80L);
                Assert.True((long)(await ScalarAsync(db, "SELECT seq FROM sqlite_sequence WHERE name = 'class_session_status';") ?? 0L) >= 90L);

                // New inserts must allocate strictly above prior high-water marks and never collide with prior audit entity IDs.
                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO absences (student_id, student_code, month, absence_type, hours, days, school_year, cycle_code, created_at)
                    VALUES (20, 'S20', '2025-12', 'justified', 1, 0, '2025/2026', 'secondary_collegial', '2026-11-02T00:00:00.000Z');
                    INSERT INTO absence_days (student_id, student_code, absence_date, absence_type, hours, is_full_day, slots, source, school_year, cycle_code, created_at)
                    VALUES (20, 'S20', '2025-10-07', 'justified', 1, 0, 'S1', 'manual', '2025/2026', 'secondary_collegial', '2026-11-02T00:00:00.000Z');
                    INSERT INTO class_session_status (section, session_date, slot, status, school_year, cycle_code, created_at)
                    VALUES ('1AC-1', '2025-10-07', 'S1', 'done', '2025/2026', 'secondary_collegial', '2026-11-02T00:00:00.000Z');
                    """);

                firstNewAbsenceId = (long)(await ScalarAsync(db, "SELECT MAX(id) FROM absences;") ?? 0L);
                long newAbsDayId = (long)(await ScalarAsync(db, "SELECT MAX(id) FROM absence_days;") ?? 0L);
                long newCssId = (long)(await ScalarAsync(db, "SELECT MAX(id) FROM class_session_status;") ?? 0L);

                Assert.True(firstNewAbsenceId > 50L);
                Assert.True(newAbsDayId > 80L);
                Assert.True(newCssId > 90L);

                Assert.Equal(0L, await ScalarAsync(db, $"SELECT COUNT(*) FROM audit_log WHERE entity_type = 'Absence' AND entity_id = '{firstNewAbsenceId}';"));
                Assert.Equal(0L, await ScalarAsync(db, $"SELECT COUNT(*) FROM audit_log WHERE entity_type = 'AbsenceDay' AND entity_id = '{newAbsDayId}';"));
                Assert.Equal(0L, await ScalarAsync(db, $"SELECT COUNT(*) FROM audit_log WHERE entity_type = 'ClassSessionStatus' AND entity_id = '{newCssId}';"));

                seqAbsBeforeReplay = (long)(await ScalarAsync(db, "SELECT seq FROM sqlite_sequence WHERE name = 'absences';") ?? 0L);
                seqAbsDayBeforeReplay = (long)(await ScalarAsync(db, "SELECT seq FROM sqlite_sequence WHERE name = 'absence_days';") ?? 0L);
                seqCssBeforeReplay = (long)(await ScalarAsync(db, "SELECT seq FROM sqlite_sequence WHERE name = 'class_session_status';") ?? 0L);
                auditCountBeforeReplay = (long)(await ScalarAsync(db, "SELECT COUNT(*) FROM audit_log;") ?? 0L);
            }

            // Simulate interruption between rebuild commit and __EFMigrationsHistory insert, then replay 0026.
            await using (Pencil2DbContext replay = factory.CreateDbContext())
            {
                await replay.Database.ExecuteSqlInterpolatedAsync(
                    $"""DELETE FROM "__EFMigrationsHistory" WHERE "MigrationId" = {Migration0026};""");
                await replay.Database.GetService<IMigrator>().MigrateAsync(Migration0026);

                Assert.Contains(Migration0026, await replay.Database.GetAppliedMigrationsAsync());
                Assert.Equal(1L, await ScalarAsync(replay, "PRAGMA foreign_keys;"));
                Assert.Empty(await GetForeignKeyViolationsAsync(replay));
                Assert.Equal(auditCountBeforeReplay, await ScalarAsync(replay, "SELECT COUNT(*) FROM audit_log;"));

                Assert.True((long)(await ScalarAsync(replay, "SELECT seq FROM sqlite_sequence WHERE name = 'absences';") ?? 0L) >= seqAbsBeforeReplay);
                Assert.True((long)(await ScalarAsync(replay, "SELECT seq FROM sqlite_sequence WHERE name = 'absence_days';") ?? 0L) >= seqAbsDayBeforeReplay);
                Assert.True((long)(await ScalarAsync(replay, "SELECT seq FROM sqlite_sequence WHERE name = 'class_session_status';") ?? 0L) >= seqCssBeforeReplay);

                await replay.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO absences (student_id, student_code, month, absence_type, hours, days, school_year, cycle_code, created_at)
                    VALUES (20, 'S20', '2026-01', 'justified', 1, 0, '2025/2026', 'secondary_collegial', '2026-11-03T00:00:00.000Z');
                    """);
                long postReplayAbsenceId = (long)(await ScalarAsync(replay, "SELECT MAX(id) FROM absences;") ?? 0L);
                Assert.True(postReplayAbsenceId > firstNewAbsenceId);
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }
}
