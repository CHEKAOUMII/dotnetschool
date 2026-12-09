using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class SchemaMigrationRecoveryTests
{
    private const string Migration0024 = "20261115174147_0024_TeacherProfileDetails";
    private const string Migration0025 = "20261116223000_0025_SchemaDriftAndUniqueIndexesRevised";
    private const string Migration0026 = "20261116223500_0026_CompositeAnnualForeignKeysRevised";
    private const string Migration0027 = "20261120193854_0027_ResultsManagementPages";

    [Theory]
    [InlineData("20261116223000_0025_SchemaDriftAndUniqueIndexes")]
    [InlineData("20261116223500_0026_CompositeAnnualForeignKeys")]
    public async Task EfUpgradeRefusesSupersededMigrationHistoryBeforeHygiene(string supersededMigration)
    {
        var (dbPath, _, factory) = CreateEncryptedFixture("superseded-history");

        try
        {
            await using Pencil2DbContext db = factory.CreateDbContext();
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync(Migration0024);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
                VALUES ({supersededMigration}, '10.0.12');
                """);
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO users (name, role, disabled, must_change_password, created_at) VALUES
                    ('Admin', 'viewer', 0, 0, '2026-11-01T00:00:00.000Z'),
                    ('admin', 'viewer', 0, 0, '2026-11-01T00:00:00.000Z');
                """);
            string[] historyBefore = (await db.Database.GetAppliedMigrationsAsync()).ToArray();

            SqliteException failure = await Assert.ThrowsAsync<SqliteException>(() => migrator.MigrateAsync());

            Assert.Contains("PENCIL2_SUPERSEDED_SCHEMA_INTEGRITY", failure.Message, StringComparison.Ordinal);
            Assert.Equal(historyBefore, await db.Database.GetAppliedMigrationsAsync());
            Assert.Equal(2L, await ScalarAsync(db, "SELECT COUNT(*) FROM users WHERE disabled = 0;"));
            Assert.Equal(0L, await ScalarAsync(db, "SELECT COUNT(*) FROM audit_log;"));
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task EfDowngradeRefusesSupersededHistoryBeforeDroppingResultsTables()
    {
        var (dbPath, _, factory) = CreateEncryptedFixture("superseded-downgrade");

        try
        {
            await using Pencil2DbContext db = factory.CreateDbContext();
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync(Migration0027);
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
                VALUES ('20261116223500_0026_CompositeAnnualForeignKeys', '10.0.12');
                """);

            SqliteException failure = await Assert.ThrowsAsync<SqliteException>(
                () => migrator.MigrateAsync(Migration0026));

            Assert.Contains("PENCIL2_SUPERSEDED_SCHEMA_INTEGRITY", failure.Message, StringComparison.Ordinal);
            Assert.Contains(Migration0027, await db.Database.GetAppliedMigrationsAsync());
            Assert.Equal(4L, await ScalarAsync(db, """
                SELECT COUNT(*) FROM sqlite_schema WHERE type = 'table'
                AND name IN ('class_council_decisions', 'exam_paper_receipts',
                             'exam_paper_receipt_events', 'student_orientation');
                """));
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    private static (string DbPath, byte[] Key, Pencil2DbContextFactory Factory) CreateEncryptedFixture(string prefix)
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-recovery-{prefix}-{Guid.NewGuid():N}.db");
        var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), encryptionEnabled: true);
        return (dbPath, key, factory);
    }

    private static Pencil2DbContext CreateInterceptedEncryptedContext(
        string dbPath,
        byte[] key,
        params IInterceptor[] interceptors)
    {
        SqliteConnectionFactory.AssertCipherProvider();
        var allInterceptors = new List<IInterceptor>
        {
            new SqlitePragmaInterceptor(() => (byte[])key.Clone(), encryptionEnabled: true),
        };
        allInterceptors.AddRange(interceptors);

        DbContextOptions<Pencil2DbContext> options = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite(SqliteConnectionFactory.BuildConnectionString(dbPath))
            .AddInterceptors(allInterceptors)
            .Options;

        return new Pencil2DbContext(options);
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

    private static async Task<object?> ScalarAsync(DbConnection connection, string sql)
    {
        await using DbCommand cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        object? result = await cmd.ExecuteScalarAsync();
        return result is DBNull ? null : result;
    }

    private static async Task<object?> ScalarAsync(Pencil2DbContext db, string sql)
    {
        await db.Database.OpenConnectionAsync();
        return await ScalarAsync(db.Database.GetDbConnection(), sql);
    }

    private static async Task ExecuteRawAsync(DbConnection connection, string sql)
    {
        await using DbCommand cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task ExecuteRawAsync(Pencil2DbContext db, string sql)
    {
        await db.Database.OpenConnectionAsync();
        await ExecuteRawAsync(db.Database.GetDbConnection(), sql);
    }

    private static async Task<List<string>> GetForeignKeyViolationsAsync(Pencil2DbContext db)
    {
        await db.Database.OpenConnectionAsync();
        await using DbCommand cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = "PRAGMA foreign_key_check;";
        await using DbDataReader reader = await cmd.ExecuteReaderAsync();
        var violations = new List<string>();
        while (await reader.ReadAsync())
        {
            violations.Add($"{reader.GetString(0)}:{reader.GetInt64(1)}->{reader.GetString(2)}");
        }

        return violations;
    }

    private static async Task<Dictionary<string, bool>> GetColumnNotNullMapAsync(Pencil2DbContext db, string tableName)
    {
        await db.Database.OpenConnectionAsync();
        await using DbCommand cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = $"PRAGMA table_info(\"{tableName}\");";
        await using DbDataReader reader = await cmd.ExecuteReaderAsync();
        var map = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        while (await reader.ReadAsync())
        {
            string name = reader.GetString(1);
            bool notNull = reader.GetInt64(3) == 1L;
            map[name] = notNull;
        }

        return map;
    }

    private static async Task<List<(string Table, string From, string To)>> GetForeignKeysAsync(
        Pencil2DbContext db,
        string tableName)
    {
        await db.Database.OpenConnectionAsync();
        await using DbCommand cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = $"PRAGMA foreign_key_list(\"{tableName}\");";
        await using DbDataReader reader = await cmd.ExecuteReaderAsync();
        var fks = new List<(string Table, string From, string To)>();
        while (await reader.ReadAsync())
        {
            fks.Add((reader.GetString(2), reader.GetString(3), reader.GetString(4)));
        }

        return fks;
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

    private static async Task SeedPopulated0025DataAsync(Pencil2DbContext db)
    {
        await SeedBaselineLookupsAsync(db);
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO school_years (id, school_year, state, start_date, end_date, created_at, updated_at)
            VALUES (1, '2026/2027', ' Closed ', '2026-09-01', '2027-07-31', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

            INSERT INTO users (id, name, email, role, password_hash, disabled, must_change_password, created_at)
            VALUES (1, 'Director', 'director@school.test', 'admin', 'HASH_OK', 0, 0, '2026-11-01T00:00:00.000Z');

            INSERT INTO teachers (id, school_year, full_name, ppr, is_surplus, is_assigned, active, created_at, updated_at)
            VALUES (10, '2026/2027', 'Teacher 10', 'PPR10', 0, 1, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

            INSERT INTO students (id, code, full_name, birth_place, registration_type, school_name, school_year, status, cycle_code, level, section, created_at, updated_at)
            VALUES (20, 'S20', 'Student 20', 'Rabat', 'new', 'School', '2026/2027', 'active', 'secondary_collegial', '1AC', '1AC-1', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

            INSERT INTO teacher_teaching_assignments (id, teacher_id, school_year, cycle_code, level_code, section, subject_code, source, is_active)
            VALUES (30, 10, '2026/2027', 'secondary_collegial', NULL, NULL, 'MATH', 'manual', 1);

            INSERT INTO grades (id, school_year, cycle_code, student_id, student_code, subject, subject_code, assessment, semester, grade, teacher_id, created_at, updated_at)
            VALUES (40, '2026/2027', 'secondary_collegial', 20, 'S20', 'MATH', 'MATH', 'CC1', 'S1', 16.5, 10, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

            INSERT INTO absences (id, student_id, student_code, month, absence_type, hours, days, school_year, cycle_code, created_at)
            VALUES (50, 20, 'S20', '2026-10', 'unjustified', 2, 0, '2026/2027', 'secondary_collegial', '2026-11-01T00:00:00.000Z');
            """);
    }

    [Fact]
    public async Task Migration0025RefusesCustomIndexAndTriggerBeforeMutatingRowsAndSucceedsAfterRemoval()
    {
        var (dbPath, _, factory) = CreateEncryptedFixture("custom-0025");
        try
        {
            await using (Pencil2DbContext setup = factory.CreateDbContext())
            {
                await setup.GetService<IMigrator>().MigrateAsync(Migration0024);
                await SeedBaselineLookupsAsync(setup);
                await setup.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO users (id, name, email, role, password_hash, disabled, must_change_password, created_at)
                    VALUES
                        (1, 'Admin', 'admin1@school.test', 'admin', 'HASH_1', 0, 0, '2026-11-01T00:00:00.000Z'),
                        (2, 'admin', 'admin2@school.test', 'teacher', 'HASH_2', 0, 0, '2026-11-01T00:00:00.000Z');

                    INSERT INTO grades (id, school_year, cycle_code, student_code, subject, subject_code, assessment, semester, grade, created_at, updated_at)
                    VALUES (100, '2026/2027', 'secondary_collegial', 'S100', 'MATH', 'MATH', 'CC1', 'S1', 15.0, NULL, NULL);

                    CREATE INDEX "ix_custom_users_role_guard" ON "users" ("role");
                    CREATE TRIGGER "trg_custom_grades_guard" AFTER INSERT ON "grades" BEGIN SELECT 1; END;
                    """);
            }

            // Attempt 1: both custom index and custom trigger present -> refuse before any row mutation.
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                SqliteException ex = await Assert.ThrowsAsync<SqliteException>(
                    () => db.GetService<IMigrator>().MigrateAsync(Migration0025));
                Assert.False(string.IsNullOrWhiteSpace(ex.Message));

                Assert.Null(await ScalarAsync(db, "SELECT created_at FROM grades WHERE id = 100;"));
                Assert.Null(await ScalarAsync(db, "SELECT updated_at FROM grades WHERE id = 100;"));
                Assert.Equal("admin", await ScalarAsync(db, "SELECT name FROM users WHERE id = 2;"));
                Assert.Equal(0L, await ScalarAsync(db, "SELECT disabled FROM users WHERE id = 2;"));
                Assert.Equal(0L, await ScalarAsync(db, "SELECT COUNT(*) FROM audit_log;"));
                Assert.Equal(1L, await ScalarAsync(db, "SELECT COUNT(*) FROM sqlite_schema WHERE type = 'index' AND name = 'ix_custom_users_role_guard';"));
                Assert.Equal(1L, await ScalarAsync(db, "SELECT COUNT(*) FROM sqlite_schema WHERE type = 'trigger' AND name = 'trg_custom_grades_guard';"));
                Assert.DoesNotContain(Migration0025, await db.Database.GetAppliedMigrationsAsync());
            }

            // Attempt 2: remove only the custom index; custom trigger must still refuse before mutation.
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.ExecuteSqlRawAsync("""DROP INDEX "ix_custom_users_role_guard";""");
                SqliteException ex = await Assert.ThrowsAsync<SqliteException>(
                    () => db.GetService<IMigrator>().MigrateAsync(Migration0025));
                Assert.False(string.IsNullOrWhiteSpace(ex.Message));

                Assert.Null(await ScalarAsync(db, "SELECT created_at FROM grades WHERE id = 100;"));
                Assert.Equal(0L, await ScalarAsync(db, "SELECT COUNT(*) FROM audit_log;"));
                Assert.Equal(1L, await ScalarAsync(db, "SELECT COUNT(*) FROM sqlite_schema WHERE type = 'trigger' AND name = 'trg_custom_grades_guard';"));
                Assert.DoesNotContain(Migration0025, await db.Database.GetAppliedMigrationsAsync());
            }

            // Attempt 3: remove the custom trigger -> upgrade succeeds cleanly through latest.
            await using (Pencil2DbContext retry = factory.CreateDbContext())
            {
                await retry.Database.ExecuteSqlRawAsync("""DROP TRIGGER "trg_custom_grades_guard";""");
                await SqliteMigrationRunner.MigrateAsync(retry);

                IReadOnlyList<string> applied = (await retry.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.Contains(Migration0025, applied);
                Assert.Contains(Migration0026, applied);
                Assert.Contains(Migration0027, applied);
                Assert.Equal("2026-10-31T00:00:00.000Z", await ScalarAsync(retry, "SELECT created_at FROM grades WHERE id = 100;"));
                Assert.Equal(1L, await ScalarAsync(retry, "SELECT disabled FROM users WHERE id = 2;"));
                Assert.Empty(await GetForeignKeyViolationsAsync(retry));
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task Migration0026RefusesCustomIndexAndTriggerOnRebuiltTableBeforeHygieneAndSucceedsAfterRemoval()
    {
        var (dbPath, _, factory) = CreateEncryptedFixture("custom-0026");
        try
        {
            await using (Pencil2DbContext setup = factory.CreateDbContext())
            {
                await setup.GetService<IMigrator>().MigrateAsync(Migration0025);
                await SeedPopulated0025DataAsync(setup);
                await setup.Database.ExecuteSqlRawAsync(
                    """
                    CREATE INDEX "ix_custom_students_gender_guard" ON "students" ("gender");
                    CREATE TRIGGER "trg_custom_absences_guard" AFTER INSERT ON "absences" BEGIN SELECT 1; END;
                    """);
            }

            // Attempt 1: custom index + custom trigger on rebuilt tables -> refuse before hygiene.
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.OpenConnectionAsync();
                DbConnection connection = db.Database.GetDbConnection();

                SqliteException ex = await Assert.ThrowsAsync<SqliteException>(
                    () => SqliteMigrationRunner.MigrateAsync(db));
                Assert.False(string.IsNullOrWhiteSpace(ex.Message));

                Assert.Equal(ConnectionState.Open, connection.State);
                Assert.Equal(1L, await ScalarAsync(connection, "PRAGMA foreign_keys;"));
                Assert.Equal(" Closed ", await ScalarAsync(connection, "SELECT state FROM school_years WHERE id = 1;"));
                Assert.Equal(0L, await ScalarAsync(connection, "SELECT COUNT(*) FROM audit_log;"));
                Assert.Equal(0L, await ScalarAsync(connection, "SELECT COUNT(*) FROM sqlite_schema WHERE name GLOB 'ef_temp_*';"));
                Assert.Equal(1L, await ScalarAsync(connection, "SELECT COUNT(*) FROM sqlite_schema WHERE type = 'index' AND name = 'ix_custom_students_gender_guard';"));
                Assert.Equal(1L, await ScalarAsync(connection, "SELECT COUNT(*) FROM sqlite_schema WHERE type = 'trigger' AND name = 'trg_custom_absences_guard';"));
                Assert.DoesNotContain(Migration0026, await db.Database.GetAppliedMigrationsAsync());
            }

            // Attempt 2: drop custom index only -> custom trigger still blocks before hygiene.
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.ExecuteSqlRawAsync("""DROP INDEX "ix_custom_students_gender_guard";""");
                SqliteException ex = await Assert.ThrowsAsync<SqliteException>(
                    () => SqliteMigrationRunner.MigrateAsync(db));
                Assert.False(string.IsNullOrWhiteSpace(ex.Message));

                Assert.Equal(" Closed ", await ScalarAsync(db, "SELECT state FROM school_years WHERE id = 1;"));
                Assert.Equal(0L, await ScalarAsync(db, "SELECT COUNT(*) FROM audit_log;"));
                Assert.Equal(1L, await ScalarAsync(db, "SELECT COUNT(*) FROM sqlite_schema WHERE type = 'trigger' AND name = 'trg_custom_absences_guard';"));
                Assert.DoesNotContain(Migration0026, await db.Database.GetAppliedMigrationsAsync());
            }

            // Attempt 3: drop custom trigger -> retry succeeds cleanly.
            await using (Pencil2DbContext retry = factory.CreateDbContext())
            {
                await retry.Database.ExecuteSqlRawAsync("""DROP TRIGGER "trg_custom_absences_guard";""");
                await SqliteMigrationRunner.MigrateAsync(retry);

                Assert.Equal("closed", await ScalarAsync(retry, "SELECT state FROM school_years WHERE id = 1;"));
                Assert.True(Convert.ToInt64(await ScalarAsync(retry, "SELECT COUNT(*) FROM audit_log;"), CultureInfo.InvariantCulture) >= 1L);
                Assert.Equal(1L, await ScalarAsync(retry, "PRAGMA foreign_keys;"));
                Assert.Empty(await GetForeignKeyViolationsAsync(retry));
                Assert.Empty(await retry.Database.GetPendingMigrationsAsync());
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task SqliteMigrationRunnerRestoresForeignKeyEnforcementOnCallerOpenedConnectionWhenRebuildFailsBeforeFkCheck()
    {
        var (dbPath, key, factory) = CreateEncryptedFixture("runner-fail-fk");
        try
        {
            await using (Pencil2DbContext setup = factory.CreateDbContext())
            {
                await setup.GetService<IMigrator>().MigrateAsync(Migration0025);
                await SeedPopulated0025DataAsync(setup);
            }

            var faultInterceptor = new FailOnSqlMatchInterceptor(
                "pragma_foreign_key_check",
                static () => new InvalidOperationException("Injected failure before final foreign_key_check"));

            await using (Pencil2DbContext db = CreateInterceptedEncryptedContext(dbPath, key, faultInterceptor))
            {
                await db.Database.OpenConnectionAsync();
                DbConnection connection = db.Database.GetDbConnection();

                InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
                    () => SqliteMigrationRunner.MigrateAsync(db));
                Assert.Contains("Injected failure before final foreign_key_check", ex.Message, StringComparison.Ordinal);
                Assert.True(faultInterceptor.Triggered, "Expected the test interceptor to fire just before pragma_foreign_key_check.");

                // Same caller-opened physical connection must remain open with FK enforcement restored.
                Assert.Same(connection, db.Database.GetDbConnection());
                Assert.Equal(ConnectionState.Open, connection.State);
                Assert.Equal(1L, await ScalarAsync(connection, "PRAGMA foreign_keys;"));

                // Prove enforcement is genuinely active on this same connection.
                SqliteException fkEx = await Assert.ThrowsAsync<SqliteException>(() => ExecuteRawAsync(
                    connection,
                    """
                    INSERT INTO student_files (student_id, doc_key, is_present, school_year, cycle_code, created_at, updated_at)
                    VALUES (999999, 'cin', 1, '2026/2027', 'secondary_collegial', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                    """));
                Assert.Contains("FOREIGN KEY", fkEx.Message, StringComparison.OrdinalIgnoreCase);

                // Rebuild transaction rolled back cleanly: data, audit_log, temp tables, and migration history.
                Assert.Equal(" Closed ", await ScalarAsync(connection, "SELECT state FROM school_years WHERE id = 1;"));
                Assert.Equal(0L, await ScalarAsync(connection, "SELECT COUNT(*) FROM audit_log;"));
                Assert.Equal(0L, await ScalarAsync(connection, "SELECT COUNT(*) FROM sqlite_schema WHERE name GLOB 'ef_temp_*';"));
                Assert.DoesNotContain(Migration0026, await db.Database.GetAppliedMigrationsAsync());
            }

            // Retry on the populated database succeeds cleanly.
            await using (Pencil2DbContext retry = factory.CreateDbContext())
            {
                await SqliteMigrationRunner.MigrateAsync(retry);

                Assert.Equal("closed", await ScalarAsync(retry, "SELECT state FROM school_years WHERE id = 1;"));
                Assert.Equal(1L, await ScalarAsync(retry, "SELECT COUNT(*) FROM audit_log;"));
                Assert.Equal(1L, await ScalarAsync(retry, "PRAGMA foreign_keys;"));
                Assert.Empty(await GetForeignKeyViolationsAsync(retry));
                Assert.Empty(await retry.Database.GetPendingMigrationsAsync());
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task SqliteMigrationRunnerRestoresForeignKeyEnforcementOnCancellationAndSupportsPopulatedRetry()
    {
        var (dbPath, key, factory) = CreateEncryptedFixture("runner-cancel-fk");
        try
        {
            await using (Pencil2DbContext setup = factory.CreateDbContext())
            {
                await setup.GetService<IMigrator>().MigrateAsync(Migration0025);
                await SeedPopulated0025DataAsync(setup);
            }

            using var cts = new CancellationTokenSource();
            var cancelInterceptor = new CancelOnSqlMatchInterceptor("pragma_foreign_key_check", cts);

            await using (Pencil2DbContext db = CreateInterceptedEncryptedContext(dbPath, key, cancelInterceptor))
            {
                await db.Database.OpenConnectionAsync();
                DbConnection connection = db.Database.GetDbConnection();

                await Assert.ThrowsAnyAsync<OperationCanceledException>(
                    () => SqliteMigrationRunner.MigrateAsync(db, cts.Token));
                Assert.True(cancelInterceptor.Triggered, "Expected cancellation to trigger just before pragma_foreign_key_check.");

                // Cleanup ignores caller cancellation and restores PRAGMA foreign_keys = 1 on the same connection.
                Assert.Same(connection, db.Database.GetDbConnection());
                Assert.Equal(ConnectionState.Open, connection.State);
                Assert.Equal(1L, await ScalarAsync(connection, "PRAGMA foreign_keys;"));

                Assert.Equal(" Closed ", await ScalarAsync(connection, "SELECT state FROM school_years WHERE id = 1;"));
                Assert.Equal(0L, await ScalarAsync(connection, "SELECT COUNT(*) FROM audit_log;"));
                Assert.Equal(0L, await ScalarAsync(connection, "SELECT COUNT(*) FROM sqlite_schema WHERE name GLOB 'ef_temp_*';"));
                Assert.DoesNotContain(Migration0026, await db.Database.GetAppliedMigrationsAsync());
            }

            // Retry with a fresh non-cancelled token completes cleanly.
            await using (Pencil2DbContext retry = factory.CreateDbContext())
            {
                await SqliteMigrationRunner.MigrateAsync(retry);

                Assert.Equal("closed", await ScalarAsync(retry, "SELECT state FROM school_years WHERE id = 1;"));
                Assert.Equal(1L, await ScalarAsync(retry, "SELECT COUNT(*) FROM audit_log;"));
                Assert.Equal(1L, await ScalarAsync(retry, "PRAGMA foreign_keys;"));
                Assert.Empty(await GetForeignKeyViolationsAsync(retry));
                Assert.Empty(await retry.Database.GetPendingMigrationsAsync());
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task SqliteMigrationRunnerClosesConnectionAndPreservesOriginalErrorWhenForeignKeyRestoreFails()
    {
        var (dbPath, key, factory) = CreateEncryptedFixture("runner-restore-fail");
        try
        {
            await using (Pencil2DbContext setup = factory.CreateDbContext())
            {
                await setup.GetService<IMigrator>().MigrateAsync(Migration0025);
                await SeedPopulated0025DataAsync(setup);
            }

            var faultInterceptor = new FailOnSqlMatchInterceptor(
                "pragma_foreign_key_check",
                static () => new InvalidOperationException("Primary migration failure before fk check"),
                static command => command.Connection?.Close());
            var blockRestoreInterceptor = new DisableForeignKeysOnReopenInterceptor(faultInterceptor);

            await using (Pencil2DbContext db = CreateInterceptedEncryptedContext(
                dbPath,
                key,
                faultInterceptor,
                blockRestoreInterceptor))
            {
                await db.Database.OpenConnectionAsync();
                DbConnection connection = db.Database.GetDbConnection();

                InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
                    () => SqliteMigrationRunner.MigrateAsync(db));

                Assert.True(faultInterceptor.Triggered);
                Assert.True(blockRestoreInterceptor.Triggered, "Expected reopen interceptor to leave foreign_keys disabled inside an active transaction.");
                Assert.Contains("Primary migration failure before fk check", ex.Message, StringComparison.Ordinal);
                Assert.True(
                    ex.Data.Contains(SqliteMigrationRunner.ForeignKeyCleanupFailureDataKey),
                    "Expected cleanup failure to be attached to the original migration exception.");
                Exception cleanupEx = Assert.IsAssignableFrom<Exception>(ex.Data[SqliteMigrationRunner.ForeignKeyCleanupFailureDataKey]);
                Assert.Contains("could not be restored", cleanupEx.Message, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(ConnectionState.Closed, connection.State);
            }

            // Fresh connection can still retry cleanly (after clearing the stale lock row rolled back with the discarded connection) and sees FK enforcement enabled.
            await using (Pencil2DbContext retry = factory.CreateDbContext())
            {
                await retry.Database.ExecuteSqlRawAsync("""DELETE FROM "__EFMigrationsLock";""");
                await SqliteMigrationRunner.MigrateAsync(retry);
                Assert.Equal(1L, await ScalarAsync(retry, "PRAGMA foreign_keys;"));
                Assert.Empty(await GetForeignKeyViolationsAsync(retry));
                Assert.Empty(await retry.Database.GetPendingMigrationsAsync());
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task SqliteMigrationRunnerReplayingUnrecorded0026PerformsNoDuplicateAuditOrCleanup()
    {
        var (dbPath, _, factory) = CreateEncryptedFixture("runner-replay");
        try
        {
            await using (Pencil2DbContext setup = factory.CreateDbContext())
            {
                await setup.GetService<IMigrator>().MigrateAsync(Migration0025);
                await SeedPopulated0025DataAsync(setup);
                await SqliteMigrationRunner.MigrateToAsync(setup, Migration0026);
            }

            long auditCountBeforeReplay;
            long absencesSeqBeforeReplay;
            await using (Pencil2DbContext inspect = factory.CreateDbContext())
            {
                auditCountBeforeReplay = Convert.ToInt64(
                    await ScalarAsync(inspect, "SELECT COUNT(*) FROM audit_log;"),
                    CultureInfo.InvariantCulture);
                absencesSeqBeforeReplay = Convert.ToInt64(
                    await ScalarAsync(inspect, "SELECT seq FROM sqlite_sequence WHERE name = 'absences';"),
                    CultureInfo.InvariantCulture);
            }

            await using (Pencil2DbContext replay = factory.CreateDbContext())
            {
                await replay.Database.ExecuteSqlInterpolatedAsync(
                    $"""DELETE FROM "__EFMigrationsHistory" WHERE "MigrationId" = {Migration0026};""");
                await SqliteMigrationRunner.MigrateAsync(replay);

                Assert.Empty(await replay.Database.GetPendingMigrationsAsync());
                Assert.Equal(1L, await ScalarAsync(replay, "PRAGMA foreign_keys;"));
                Assert.Empty(await GetForeignKeyViolationsAsync(replay));
                Assert.Equal(
                    auditCountBeforeReplay,
                    Convert.ToInt64(await ScalarAsync(replay, "SELECT COUNT(*) FROM audit_log;"), CultureInfo.InvariantCulture));
                long absencesSeqAfterReplay = Convert.ToInt64(
                    await ScalarAsync(replay, "SELECT seq FROM sqlite_sequence WHERE name = 'absences';"),
                    CultureInfo.InvariantCulture);
                Assert.True(
                    absencesSeqAfterReplay >= absencesSeqBeforeReplay,
                    $"Expected absences sqlite_sequence ({absencesSeqAfterReplay}) >= {absencesSeqBeforeReplay}.");
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task Downgrade0026To0025PreservesPopulatedDataMatchesIntermediateDdlAndReupgradesCleanly()
    {
        var (dbPath, _, factory) = CreateEncryptedFixture("downgrade-0026-0025");
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.GetService<IMigrator>().MigrateAsync(Migration0026);
                await SeedBaselineLookupsAsync(db);

                await ExecuteRawAsync(db,
                    """
                    INSERT INTO users (id, name, email, role, password_hash, disabled, must_change_password, created_at)
                    VALUES (1, 'Principal', 'principal@school.test', 'admin', 'HASH_1', 0, 0, '2026-11-01T00:00:00.000Z');
                    INSERT INTO login_attempts (user_id, attempts, locked_until_ms, updated_at_ms)
                    VALUES (1, 2, 0, 1000);

                    INSERT INTO teachers (id, school_year, full_name, ppr, is_surplus, is_assigned, active, created_at, updated_at)
                    VALUES (10, '2026/2027', 'Teacher 10', 'PPR10', 0, 1, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                    INSERT INTO teacher_profile_details (id, teacher_id, school_year, created_at, updated_at)
                    VALUES (100, 10, '2026/2027', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                    INSERT INTO teacher_qualifications (id, teacher_profile_details_id, kind, title, sort_order)
                    VALUES (110, 100, 'academic', 'Licence', 0);
                    INSERT INTO teacher_aliases (id, teacher_id, school_year, alias_name, alias_normalized, normalizer_version, created_at, updated_at)
                    VALUES (120, 10, '2026/2027', 'T10', 't10', 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                    INSERT INTO teacher_cycle_affiliations (id, teacher_id, school_year, cycle_code, source, is_active)
                    VALUES (130, 10, '2026/2027', 'secondary_collegial', 'ministry', 1);
                    INSERT INTO teacher_teaching_assignments (id, teacher_id, school_year, cycle_code, level_code, section, subject_code, source, is_active)
                    VALUES (140, 10, '2026/2027', 'secondary_collegial', NULL, NULL, 'MATH', 'manual', 1);

                    INSERT INTO students (id, code, full_name, birth_place, registration_type, school_name, school_year, status, cycle_code, level, section, created_at, updated_at)
                    VALUES (20, 'S20', 'Student 20', 'Rabat', 'new', 'School', '2026/2027', 'active', 'secondary_collegial', '1AC', '1AC-1', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                    INSERT INTO student_files (id, student_id, doc_key, is_present, school_year, cycle_code, created_at, updated_at)
                    VALUES (200, 20, 'cin', 1, '2026/2027', 'secondary_collegial', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                    INSERT INTO student_movements (id, student_id, movement_type, movement_date, school_year, cycle_code, created_at, updated_at)
                    VALUES (210, 20, 'arrival', '2026-09-05', '2026/2027', 'secondary_collegial', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                    INSERT INTO student_profile_data (id, student_id, student_code, tab_key, data_json, school_year, cycle_code, created_at, updated_at)
                    VALUES (220, 20, 'S20', 'health', '{}', '2026/2027', 'secondary_collegial', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                    INSERT INTO student_risk_snapshot (id, student_id, student_code, risk_score, risk_level, school_year, created_at, updated_at)
                    VALUES (230, 20, 'S20', 12, 'low', '2026/2027', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                    INSERT INTO grade_import_batches (id, school_year, cycle_code, subject_code, file_name, created_at, inserted, updated)
                    VALUES (300, '2026/2027', 'secondary_collegial', 'MATH', 'math.xlsx', '2026-11-01T00:00:00.000Z', 1, 0);
                    INSERT INTO grades (id, school_year, cycle_code, student_id, student_code, subject, subject_code, assessment, semester, grade, teacher_id, import_batch_id, created_at, updated_at)
                    VALUES (310, '2026/2027', 'secondary_collegial', 20, 'S20', 'MATH', 'MATH', 'CC1', NULL, 17.5, 10, 300, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                    INSERT INTO grade_import_changes (id, batch_id, grade_id, action, new_grade)
                    VALUES (320, 300, 310, 'insert', 17.5);
                    INSERT INTO import_batches (id, actor_user_id, school_year, cycle_code, executor_instance_id, started_at_utc, status, committed_count, skipped_count, rejected_count, grade_batch_id, raw_coverage)
                    VALUES (330, 1, '2026/2027', 'secondary_collegial', 'exec-1', '2026-11-01T00:00:00.000Z', 'Committed', 1, 0, 0, 300, 'none');

                    INSERT INTO absences (id, student_id, student_code, month, absence_type, hours, days, school_year, cycle_code, created_at)
                    VALUES
                        (400, 20, 'S20', '2026-10', 'unjustified', 2, 0, '2026/2027', 'secondary_collegial', '2026-11-01T00:00:00.000Z'),
                        (450, 20, 'S20', '2026-11', 'justified', 1, 0, '2026/2027', 'secondary_collegial', '2026-11-02T00:00:00.000Z');
                    DELETE FROM absences WHERE id = 450;

                    INSERT INTO absence_days (id, student_id, student_code, absence_date, absence_type, hours, is_full_day, slots, source, school_year, cycle_code, created_at)
                    VALUES (410, 20, 'S20', '2026-10-05', 'unjustified', 2, 0, 'S1', 'manual', '2026/2027', 'secondary_collegial', '2026-11-01T00:00:00.000Z');
                    INSERT INTO class_session_status (id, section, session_date, slot, status, school_year, cycle_code, created_at)
                    VALUES (420, '1AC-1', '2026-10-05', 'S1', 'done', '2026/2027', 'secondary_collegial', '2026-11-01T00:00:00.000Z');
                    INSERT INTO correspondence (id, student_id, student_code, letter_type, total_hours, school_year, cycle_code, printed, created_at)
                    VALUES (430, 20, 'S20', 'warn', 2, '2026/2027', 'secondary_collegial', 0, '2026-11-01T00:00:00.000Z');
                    INSERT INTO staff_attendance (id, teacher_id, teacher_name, attendance_date, type, absence_period, school_year, created_at, updated_at)
                    VALUES (440, 10, 'Teacher 10', '2026-10-05', 'absence', 'full_day', '2026/2027', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                    INSERT INTO compensation_tracking (id, absence_date, teacher_id, teacher_name, section, period_slot, compensated, school_year, cycle_code, created_at, updated_at)
                    VALUES (460, '2026-10-05', 10, 'Teacher 10', '1AC-1', 'S1', 0, '2026/2027', 'secondary_collegial', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');

                    INSERT INTO stage_rule_sets (id, school_year, revision, status, reason, created_at, updated_at)
                    VALUES (1, '2026/2027', 1, 'draft', 'test', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                    INSERT INTO rule_cycle_policies (id, rule_set_id, cycle_code, algorithm, effective_from, effective_to, source_kind, memo_ref, grading_json, created_at, updated_at)
                    VALUES (1, 1, 'secondary_collegial', 'avg', '2026-09-01', '2027-07-31', 'official', 'M1', '{}', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                    """);

                // Downgrade 0026 -> 0025
                await db.GetService<IMigrator>().MigrateAsync(Migration0025);

                IReadOnlyList<string> appliedAfterDown = (await db.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.Contains(Migration0025, appliedAfterDown);
                Assert.DoesNotContain(Migration0026, appliedAfterDown);
                Assert.Equal(1L, await ScalarAsync(db, "PRAGMA foreign_keys;"));
                Assert.Empty(await GetForeignKeyViolationsAsync(db));

                // Populated data preserved across downgrade
                Assert.Equal("Principal", await ScalarAsync(db, "SELECT name FROM users WHERE id = 1;"));
                Assert.Equal("Teacher 10", await ScalarAsync(db, "SELECT full_name FROM teachers WHERE id = 10;"));
                Assert.Equal("Student 20", await ScalarAsync(db, "SELECT full_name FROM students WHERE id = 20;"));
                Assert.Equal(17.5d, Convert.ToDouble(await ScalarAsync(db, "SELECT grade FROM grades WHERE id = 310;"), CultureInfo.InvariantCulture));
                Assert.Equal(1L, await ScalarAsync(db, "SELECT COUNT(*) FROM absences WHERE id = 400;"));
                Assert.Equal(1L, await ScalarAsync(db, "SELECT COUNT(*) FROM teacher_teaching_assignments WHERE id = 140;"));

                // AUTOINCREMENT high-water mark preserved across 0026.Down
                long absencesSeqAfterDown = Convert.ToInt64(
                    await ScalarAsync(db, "SELECT seq FROM sqlite_sequence WHERE name = 'absences';"),
                    CultureInfo.InvariantCulture);
                Assert.True(
                    absencesSeqAfterDown >= 450L,
                    $"Expected absences sqlite_sequence ({absencesSeqAfterDown}) >= 450 after 0026.Down.");

                // Intermediate 0025 DDL checks: nullable grade timestamps and index-level username collation
                Dictionary<string, bool> gradesNotNull = await GetColumnNotNullMapAsync(db, "grades");
                Assert.False(gradesNotNull["created_at"], "grades.created_at should be nullable in 0025.");
                Assert.False(gradesNotNull["updated_at"], "grades.updated_at should be nullable in 0025.");

                Dictionary<string, bool> absencesNotNull = await GetColumnNotNullMapAsync(db, "absences");
                Assert.False(absencesNotNull["cycle_code"], "absences.cycle_code should be nullable in 0025.");

                string? usersNameIndexSql = (string?)await ScalarAsync(
                    db,
                    "SELECT sql FROM sqlite_schema WHERE type = 'index' AND tbl_name = 'users' AND name = 'IX_users_name';");
                Assert.NotNull(usersNameIndexSql);
                Assert.Contains("UNIQUE", usersNameIndexSql, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("COLLATE NOCASE", usersNameIndexSql, StringComparison.OrdinalIgnoreCase);

                string? ttaExprIndexSql = (string?)await ScalarAsync(
                    db,
                    "SELECT sql FROM sqlite_schema WHERE type = 'index' AND tbl_name = 'teacher_teaching_assignments' AND name = 'ix_teacher_teaching_assignments_unique_scope';");
                Assert.NotNull(ttaExprIndexSql);
                Assert.Contains("IFNULL", ttaExprIndexSql, StringComparison.OrdinalIgnoreCase);

                List<(string Table, string From, string To)> studentFileFks = await GetForeignKeysAsync(db, "student_files");
                Assert.Contains(studentFileFks, fk => fk.Table == "students" && fk.From == "student_id" && fk.To == "id");
                Assert.DoesNotContain(studentFileFks, fk => fk.Table == "students" && fk.From == "school_year");
            }

            // Re-upgrade 0025 -> latest via SqliteMigrationRunner
            await using (Pencil2DbContext reupgrade = factory.CreateDbContext())
            {
                await SqliteMigrationRunner.MigrateAsync(reupgrade);

                Assert.Empty(await reupgrade.Database.GetPendingMigrationsAsync());
                Assert.Equal(1L, await ScalarAsync(reupgrade, "PRAGMA foreign_keys;"));
                Assert.Empty(await GetForeignKeyViolationsAsync(reupgrade));

                Dictionary<string, bool> gradesNotNull = await GetColumnNotNullMapAsync(reupgrade, "grades");
                Assert.True(gradesNotNull["created_at"], "grades.created_at should be NOT NULL after re-upgrade to 0026+.");
                Assert.True(gradesNotNull["updated_at"], "grades.updated_at should be NOT NULL after re-upgrade to 0026+.");

                Assert.Equal(17.5d, Convert.ToDouble(await ScalarAsync(reupgrade, "SELECT grade FROM grades WHERE id = 310;"), CultureInfo.InvariantCulture));
                List<(string Table, string From, string To)> studentFileFks = await GetForeignKeysAsync(reupgrade, "student_files");
                Assert.Contains(studentFileFks, fk => fk.Table == "students" && fk.From == "school_year" && fk.To == "school_year");
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task Downgrade0026To0025InjectedFailureBeforeCommitRollsBackAtomicallyAndLeavesSchemaUsable()
    {
        var (dbPath, key, factory) = CreateEncryptedFixture("downgrade-rollback");
        try
        {
            await using (Pencil2DbContext setup = factory.CreateDbContext())
            {
                await setup.GetService<IMigrator>().MigrateAsync(Migration0026);
                await SeedBaselineLookupsAsync(setup);
                await setup.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO users (id, name, email, role, password_hash, disabled, must_change_password, created_at)
                    VALUES (1, 'Director', 'director@school.test', 'admin', 'HASH_1', 0, 0, '2026-11-01T00:00:00.000Z');
                    INSERT INTO teachers (id, school_year, full_name, ppr, is_surplus, is_assigned, active, created_at, updated_at)
                    VALUES (10, '2026/2027', 'Teacher 10', 'PPR10', 0, 1, 1, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                    INSERT INTO students (id, code, full_name, birth_place, registration_type, school_name, school_year, status, cycle_code, level, section, created_at, updated_at)
                    VALUES (20, 'S20', 'Student 20', 'Rabat', 'new', 'School', '2026/2027', 'active', 'secondary_collegial', '1AC', '1AC-1', '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                    INSERT INTO grades (id, school_year, cycle_code, student_id, student_code, subject, subject_code, assessment, semester, grade, teacher_id, created_at, updated_at)
                    VALUES (30, '2026/2027', 'secondary_collegial', 20, 'S20', 'MATH', 'MATH', 'CC1', 'S1', 18.0, 10, '2026-11-01T00:00:00.000Z', '2026-11-01T00:00:00.000Z');
                    """);
            }

            var faultInterceptor = new FailOnSqlMatchInterceptor(
                "pragma_foreign_key_check",
                static () => new InvalidOperationException("Injected failure before 0026.Down commit"));

            await using (Pencil2DbContext failing = CreateInterceptedEncryptedContext(dbPath, key, faultInterceptor))
            {
                InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
                    () => failing.GetService<IMigrator>().MigrateAsync(Migration0025));
                Assert.Contains("Injected failure before 0026.Down commit", ex.Message, StringComparison.Ordinal);
                Assert.True(faultInterceptor.Triggered, "Expected 0026.Down to run pragma_foreign_key_check inside its single transaction.");
            }

            // Schema, migration history, and populated data must remain intact at 0026.
            await using (Pencil2DbContext verify = factory.CreateDbContext())
            {
                IReadOnlyList<string> applied = (await verify.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.Contains(Migration0026, applied);
                Assert.Equal(0L, await ScalarAsync(verify, "SELECT COUNT(*) FROM sqlite_schema WHERE name GLOB 'ef_temp_*';"));
                Assert.Equal(18.0d, Convert.ToDouble(await ScalarAsync(verify, "SELECT grade FROM grades WHERE id = 30;"), CultureInfo.InvariantCulture));
                Assert.Empty(await GetForeignKeyViolationsAsync(verify));

                Dictionary<string, bool> gradesNotNull = await GetColumnNotNullMapAsync(verify, "grades");
                Assert.True(gradesNotNull["created_at"], "Failed 0026.Down must leave 0026 NOT NULL schema intact.");
                Assert.True(gradesNotNull["updated_at"], "Failed 0026.Down must leave 0026 NOT NULL schema intact.");

                List<(string Table, string From, string To)> gradeFks = await GetForeignKeysAsync(verify, "grades");
                Assert.Contains(gradeFks, fk => fk.Table == "students" && fk.From == "school_year" && fk.To == "school_year");

                // Subsequent uninjected downgrade succeeds cleanly.
                await verify.GetService<IMigrator>().MigrateAsync(Migration0025);
                Assert.DoesNotContain(Migration0026, await verify.Database.GetAppliedMigrationsAsync());
                Assert.Empty(await GetForeignKeyViolationsAsync(verify));
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task CleanCanonicalUpgradeInstallsExpectedDdlConstraintsExpressionIndexesAndCompositeFks()
    {
        var (dbPath, _, factory) = CreateEncryptedFixture("canonical-ddl");
        try
        {
            await using Pencil2DbContext db = factory.CreateDbContext();
            await SqliteMigrationRunner.MigrateAsync(db);

            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            Assert.Equal(1L, await ScalarAsync(db, "PRAGMA foreign_keys;"));
            Assert.Empty(await GetForeignKeyViolationsAsync(db));

            // Raw expression unique index on teacher_teaching_assignments
            string? ttaExprSql = (string?)await ScalarAsync(
                db,
                "SELECT sql FROM sqlite_schema WHERE type = 'index' AND tbl_name = 'teacher_teaching_assignments' AND name = 'ix_teacher_teaching_assignments_unique_scope';");
            Assert.NotNull(ttaExprSql);
            Assert.Contains("UNIQUE", ttaExprSql, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("IFNULL(\"level_code\", char(0))", ttaExprSql, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("IFNULL(\"section\", char(0))", ttaExprSql, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("IFNULL(\"subject_code\", char(0))", ttaExprSql, StringComparison.OrdinalIgnoreCase);

            // Partial unique indexes on grades
            foreach (string indexName in new[]
            {
                "ix_grades_identity_active",
                "ix_grades_identity_null_semester_active",
                "ix_grades_legacy_active",
                "ix_grades_legacy_null_semester_active",
            })
            {
                string? sql = (string?)await ScalarAsync(
                    db,
                    $"SELECT sql FROM sqlite_schema WHERE type = 'index' AND tbl_name = 'grades' AND name = '{indexName}';");
                Assert.NotNull(sql);
                Assert.Contains("UNIQUE", sql, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("WHERE", sql, StringComparison.OrdinalIgnoreCase);
            }

            // Users NOCASE collation and unique index
            string? usersTableSql = (string?)await ScalarAsync(
                db,
                "SELECT sql FROM sqlite_schema WHERE type = 'table' AND name = 'users';");
            Assert.NotNull(usersTableSql);
            Assert.Contains("COLLATE NOCASE", usersTableSql, StringComparison.OrdinalIgnoreCase);

            string? usersNameIdxSql = (string?)await ScalarAsync(
                db,
                "SELECT sql FROM sqlite_schema WHERE type = 'index' AND tbl_name = 'users' AND name = 'IX_users_name';");
            Assert.NotNull(usersNameIdxSql);
            Assert.Contains("UNIQUE", usersNameIdxSql, StringComparison.OrdinalIgnoreCase);

            // NOT NULL columns on grades and attendance tables
            Dictionary<string, bool> gradesCols = await GetColumnNotNullMapAsync(db, "grades");
            Assert.True(gradesCols["created_at"]);
            Assert.True(gradesCols["updated_at"]);
            Assert.True((await GetColumnNotNullMapAsync(db, "absences"))["cycle_code"]);
            Assert.True((await GetColumnNotNullMapAsync(db, "absence_days"))["cycle_code"]);
            Assert.True((await GetColumnNotNullMapAsync(db, "class_session_status"))["cycle_code"]);

            // CHECK constraints
            string? qualTableSql = (string?)await ScalarAsync(
                db,
                "SELECT sql FROM sqlite_schema WHERE type = 'table' AND name = 'teacher_qualifications';");
            Assert.NotNull(qualTableSql);
            Assert.Contains("CK_teacher_qualifications_kind", qualTableSql, StringComparison.Ordinal);

            // Composite (id, school_year) foreign keys on representative child tables
            Assert.Contains(
                await GetForeignKeysAsync(db, "teacher_teaching_assignments"),
                fk => fk.Table == "teachers" && fk.From == "school_year" && fk.To == "school_year");
            Assert.Contains(
                await GetForeignKeysAsync(db, "student_files"),
                fk => fk.Table == "students" && fk.From == "school_year" && fk.To == "school_year");
            Assert.Contains(
                await GetForeignKeysAsync(db, "grades"),
                fk => fk.Table == "students" && fk.From == "school_year" && fk.To == "school_year");
            Assert.Contains(
                await GetForeignKeysAsync(db, "grades"),
                fk => fk.Table == "teachers" && fk.From == "school_year" && fk.To == "school_year");
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task PreflightRefusesMisownedDroppedIndexesDowngradeCustomObjectsAndOuterTransactions()
    {
        var (dbPath, _, factory) = CreateEncryptedFixture("owner-down-outer-tx");
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.GetService<IMigrator>().MigrateAsync(Migration0024);

                // 1. SqliteMigrationRunner refuses an active outer transaction.
                await using (var tx = await db.Database.BeginTransactionAsync())
                {
                    InvalidOperationException outerTxEx = await Assert.ThrowsAsync<InvalidOperationException>(
                        () => SqliteMigrationRunner.MigrateAsync(db));
                    Assert.Contains("active transaction", outerTxEx.Message, StringComparison.OrdinalIgnoreCase);
                    await tx.RollbackAsync();
                }

                // 2. 0025 refuses when IX_users_name is attached to another table instead of users.
                await db.Database.ExecuteSqlRawAsync(
                    """
                    DROP INDEX "IX_users_name";
                    CREATE INDEX "IX_users_name" ON "cycles" ("label_ar");
                    """);

                SqliteException owner0025Ex = await Assert.ThrowsAsync<SqliteException>(
                    () => db.GetService<IMigrator>().MigrateAsync(Migration0025));
                Assert.Contains("IX_users_name", owner0025Ex.Message, StringComparison.Ordinal);
                Assert.DoesNotContain(Migration0025, await db.Database.GetAppliedMigrationsAsync());

                // Restore canonical 0024 IX_users_name on users and advance to 0025.
                await db.Database.ExecuteSqlRawAsync(
                    """
                    DROP INDEX "IX_users_name";
                    CREATE INDEX "IX_users_name" ON "users" ("name");
                    """);
                await db.GetService<IMigrator>().MigrateAsync(Migration0025);

                // 3. 0026 refuses when a hygiene-dropped index name is owned by a non-rebuilt table.
                await db.Database.ExecuteSqlRawAsync(
                    """
                    DROP INDEX "IX_student_profile_data_student_code_tab_key_school_year";
                    CREATE INDEX "IX_student_profile_data_student_code_tab_key_school_year" ON "audit_log" ("entity_type");
                    """);

                SqliteException owner0026Ex = await Assert.ThrowsAsync<SqliteException>(
                    () => db.GetService<IMigrator>().MigrateAsync(Migration0026));
                Assert.Contains("IX_student_profile_data_student_code_tab_key_school_year", owner0026Ex.Message, StringComparison.Ordinal);
                Assert.DoesNotContain(Migration0026, await db.Database.GetAppliedMigrationsAsync());

                // Restore canonical index on student_profile_data and advance to 0026.
                await db.Database.ExecuteSqlRawAsync(
                    """
                    DROP INDEX "IX_student_profile_data_student_code_tab_key_school_year";
                    CREATE UNIQUE INDEX "IX_student_profile_data_student_code_tab_key_school_year" ON "student_profile_data" ("student_code", "tab_key", "school_year") WHERE deleted_at IS NULL;
                    """);
                await db.GetService<IMigrator>().MigrateAsync(Migration0026);

                // 4. 0026.Down refuses custom indexes/triggers on rebuilt tables without dropping them.
                await db.Database.ExecuteSqlRawAsync(
                    """CREATE INDEX "ix_custom_absences_down_guard" ON "absences" ("month");""");

                SqliteException downCustomEx = await Assert.ThrowsAsync<SqliteException>(
                    () => db.GetService<IMigrator>().MigrateAsync(Migration0025));
                Assert.Contains("absences", downCustomEx.Message, StringComparison.Ordinal);
                Assert.Contains(Migration0026, await db.Database.GetAppliedMigrationsAsync());
                Assert.Equal(
                    1L,
                    await ScalarAsync(db, "SELECT COUNT(*) FROM sqlite_schema WHERE type = 'index' AND name = 'ix_custom_absences_down_guard';"));

                await db.Database.ExecuteSqlRawAsync("""DROP INDEX "ix_custom_absences_down_guard";""");
                await db.GetService<IMigrator>().MigrateAsync(Migration0025);
                Assert.DoesNotContain(Migration0026, await db.Database.GetAppliedMigrationsAsync());
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    private sealed class FailOnSqlMatchInterceptor : DbCommandInterceptor
    {
        private readonly string _sqlSubstring;
        private readonly Func<Exception> _exceptionFactory;
        private readonly Action<DbCommand>? _beforeThrow;

        public FailOnSqlMatchInterceptor(
            string sqlSubstring,
            Func<Exception> exceptionFactory,
            Action<DbCommand>? beforeThrow = null)
        {
            _sqlSubstring = sqlSubstring;
            _exceptionFactory = exceptionFactory;
            _beforeThrow = beforeThrow;
        }

        public bool Triggered { get; private set; }

        private void MaybeThrow(DbCommand command)
        {
            if (!Triggered && command.CommandText.Contains(_sqlSubstring, StringComparison.OrdinalIgnoreCase))
            {
                Triggered = true;
                _beforeThrow?.Invoke(command);
                throw _exceptionFactory();
            }
        }

        public override InterceptionResult<int> NonQueryExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result)
        {
            MaybeThrow(command);
            return base.NonQueryExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            MaybeThrow(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            MaybeThrow(command);
            return base.ReaderExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            MaybeThrow(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class CancelOnSqlMatchInterceptor : DbCommandInterceptor
    {
        private readonly string _sqlSubstring;
        private readonly CancellationTokenSource _cts;

        public CancelOnSqlMatchInterceptor(string sqlSubstring, CancellationTokenSource cts)
        {
            _sqlSubstring = sqlSubstring;
            _cts = cts;
        }

        public bool Triggered { get; private set; }

        private void MaybeCancel(DbCommand command)
        {
            if (!Triggered && command.CommandText.Contains(_sqlSubstring, StringComparison.OrdinalIgnoreCase))
            {
                Triggered = true;
                _cts.Cancel();
                _cts.Token.ThrowIfCancellationRequested();
            }
        }

        public override InterceptionResult<int> NonQueryExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result)
        {
            MaybeCancel(command);
            return base.NonQueryExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            MaybeCancel(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    /// <summary>
    /// When EF Core reopens the closed migration connection while releasing its migration lock,
    /// disables foreign keys and starts an unmanaged SQLite transaction so
    /// <see cref="SqliteMigrationRunner"/>'s <c>PRAGMA foreign_keys = 1;</c> is ignored by SQLite
    /// and verification fails, forcing connection disposal.
    /// </summary>
    private sealed class DisableForeignKeysOnReopenInterceptor : DbConnectionInterceptor
    {
        private readonly FailOnSqlMatchInterceptor _armingInterceptor;

        public DisableForeignKeysOnReopenInterceptor(FailOnSqlMatchInterceptor armingInterceptor)
        {
            _armingInterceptor = armingInterceptor;
        }

        public bool Triggered { get; private set; }

        public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
        {
            if (_armingInterceptor.Triggered && !Triggered)
            {
                Triggered = true;
                using DbCommand cmd = connection.CreateCommand();
                cmd.CommandText = "PRAGMA foreign_keys = 0; BEGIN;";
                cmd.ExecuteNonQuery();
            }

            base.ConnectionOpened(connection, eventData);
        }

        public override async Task ConnectionOpenedAsync(
            DbConnection connection,
            ConnectionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (_armingInterceptor.Triggered && !Triggered)
            {
                Triggered = true;
                await using DbCommand cmd = connection.CreateCommand();
                cmd.CommandText = "PRAGMA foreign_keys = 0; BEGIN;";
                await cmd.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
            }

            await base.ConnectionOpenedAsync(connection, eventData, cancellationToken).ConfigureAwait(false);
        }
    }
}
