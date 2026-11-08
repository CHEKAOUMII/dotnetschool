using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Importer;
using Pencil2.Infrastructure.Migrations;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class AbsenceDaysMigrationTests
{
    private const string PreviousMigration = "20261026235221_0011_TimetableDataCycle";
    private const string AbsenceDaysMigration = "20261027120000_0012_AbsenceDaysAndClassSessionStatus";
    private const string Year = "2025/2026";

    [Fact]
    public async Task Migration0012BackfillsAbsenceDaysWithDedupeAndIsIdempotentAndReversible()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(
            Path.GetTempPath(), $"pencil2-absence-migration-{Guid.NewGuid():N}.db");
        var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true);

        try
        {
            // 1. Migrate to 0011 (PreviousMigration)
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                IMigrator migrator = db.Database.GetService<IMigrator>();
                await migrator.MigrateAsync(PreviousMigration);

                IReadOnlyList<string> applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.Contains(PreviousMigration, applied);
                Assert.DoesNotContain(AbsenceDaysMigration, applied);

                // AbsenceDays table should not exist yet
                Assert.Null(await ScalarAsync(
                    db, "SELECT name FROM sqlite_master WHERE type = 'table' AND name = 'absence_days';"));

                db.Cycles.Add(new Cycle { Code = "C", LabelAr = "C", IsActive = true });
                await db.SaveChangesAsync();

                // Seed duplicate dated absences on same day:
                // One justified (6h), one unjustified (7h, is_full_day = 1)
                // Different month strings ("10" and "2025-10")
                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO absences (
                        id, student_id, student_code, absence_date, month, absence_type, hours, days, reason, school_year, cycle_code, created_at
                    )
                    VALUES
                        (10, 100, 'ST-MIG-1', '2025-10-05', '10', 'justified', 6.0, 0.0, 'Medical Note', {0}, 'C', '2025-10-05T08:00:00Z'),
                        (11, 100, 'ST-MIG-1', '2025-10-05', '2025-10', 'unjustified', 7.0, 1.0, 'Unjustified Absence', {0}, 'C', '2025-10-05T09:00:00Z'),
                        (12, 101, 'ST-MIG-2', '2025-10-06', '10', 'justified', 2.0, 0.0, 'Dentist', {0}, 'C', '2025-10-06T08:00:00Z');
                    """,
                    Year);
            }

            // 2. Migrate Up to 0012
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.MigrateAsync();
                IReadOnlyList<string> applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.Contains(AbsenceDaysMigration, applied);

                // Tables created
                Assert.Equal(
                    "absence_days",
                    (string?)await ScalarAsync(db, "SELECT name FROM sqlite_master WHERE type = 'table' AND name = 'absence_days';"));
                Assert.Equal(
                    "class_session_status",
                    (string?)await ScalarAsync(db, "SELECT name FROM sqlite_master WHERE type = 'table' AND name = 'class_session_status';"));

                // Verify deduped row for ST-MIG-1:
                // - Single row for ST-MIG-1
                // - student_id from lowest id (100)
                // - reason from lowest id ('Medical Note')
                // - hours capped at 11.0 (6 + 7 = 13 -> 11)
                // - is_full_day = true (1) because row 2 had days = 1.0
                // - absence_type = 'unjustified' because row 2 had unjustified
                await db.Database.OpenConnectionAsync();
                await using DbCommand cmd = db.Database.GetDbConnection().CreateCommand();
                cmd.CommandText = "SELECT student_id, student_code, is_full_day, hours, absence_type, reason FROM absence_days WHERE student_code = 'ST-MIG-1';";
                await using DbDataReader reader = await cmd.ExecuteReaderAsync();
                Assert.True(await reader.ReadAsync());
                Assert.Equal(100L, reader.GetInt64(0));
                Assert.Equal("ST-MIG-1", reader.GetString(1));
                Assert.Equal(1L, Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture)); // is_full_day = 1
                Assert.Equal(11.0, reader.GetDouble(3)); // hours = 11.0
                Assert.Equal("unjustified", reader.GetString(4));
                Assert.Equal("Medical Note", reader.GetString(5));
                Assert.False(await reader.ReadAsync()); // exactly one row!

                // ST-MIG-2 survived as single row
                Assert.Equal(
                    1L,
                    Convert.ToInt64(await ScalarAsync(db, "SELECT COUNT(*) FROM absence_days WHERE student_code = 'ST-MIG-2';"), CultureInfo.InvariantCulture));

                // 3. Test Idempotency: re-running BackfillAbsenceDaysSql does not duplicate or throw
                await db.Database.ExecuteSqlRawAsync(_0012_AbsenceDaysAndClassSessionStatus.BackfillAbsenceDaysSql);
                Assert.Equal(
                    2L,
                    Convert.ToInt64(await ScalarAsync(db, "SELECT COUNT(*) FROM absence_days;"), CultureInfo.InvariantCulture));

                // 4. Test Downgrade to 0011
                IMigrator migrator = db.Database.GetService<IMigrator>();
                await migrator.MigrateAsync(PreviousMigration);

                Assert.Null(await ScalarAsync(
                    db, "SELECT name FROM sqlite_master WHERE type = 'table' AND name = 'absence_days';"));
                Assert.Null(await ScalarAsync(
                    db, "SELECT name FROM sqlite_master WHERE type = 'table' AND name = 'class_session_status';"));

                // Original absences rows survive the downgrade
                Assert.Equal(
                    3L,
                    Convert.ToInt64(await ScalarAsync(db, "SELECT COUNT(*) FROM absences WHERE school_year = @p0;", Year), CultureInfo.InvariantCulture));
            }
        }
        finally
        {
            TestDb.ClearPool(dbPath);
            try
            {
                File.Delete(dbPath);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public async Task ElectronDbImporterBackfillsAbsenceDaysFromDatedRows()
    {
        string dir = Path.Combine(Path.GetTempPath(), "pencil2-imp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string sourceDb = Path.Combine(dir, "electron.db");
        string targetDb = Path.Combine(dir, "target.db");
        byte[] key = RandomNumberGenerator.GetBytes(32);

        try
        {
            using (SqliteConnection conn = new($"Data Source={sourceDb};Pooling=false"))
            {
                conn.Open();
                using SqliteCommand cmd = conn.CreateCommand();
                cmd.CommandText =
                    """
                    CREATE TABLE schema_migrations(version INTEGER PRIMARY KEY);
                    INSERT INTO schema_migrations VALUES (93);
                    CREATE TABLE students(id INTEGER PRIMARY KEY, code TEXT NOT NULL, full_name TEXT NOT NULL, school_year TEXT, level TEXT, school_name TEXT, cycle_code TEXT, status TEXT, created_at DATETIME);
                    INSERT INTO students VALUES (1,'A1','Student One','2025/2026','1','S','C','active','2025-09-01 08:30:00');
                    CREATE TABLE absences(id INTEGER PRIMARY KEY, student_id INTEGER, student_code TEXT, absence_date TEXT, month TEXT, absence_type TEXT, hours REAL, days REAL, reason TEXT, school_year TEXT, cycle_code TEXT, created_at DATETIME);
                    INSERT INTO absences VALUES (1,1,'A1','2025-10-12','10','unjustified',2.0,0.0,'Left early','2025/2026','C','2025-10-12 08:00:00');
                    """;
                cmd.ExecuteNonQuery();
            }

            var factory = new Pencil2DbContextFactory(targetDb, () => (byte[])key.Clone(), true);
            await using (Pencil2DbContext migrate = factory.CreateDbContext())
            {
                await migrate.Database.MigrateAsync();
                migrate.Cycles.Add(new Cycle { Code = "C", LabelAr = "C", IsActive = true });
                await migrate.SaveChangesAsync();
            }

            var services = new ServiceCollection();
            var scope = new AmbientDbScope(factory);
            services.AddSingleton(scope);
            using var sp = services.BuildServiceProvider();

            ImportOptions options = new() { SourceDbPath = sourceDb, ExpectedSchemaVersion = 1, ReportDirectory = dir };
            SqliteImportTarget target = new(factory, TimeProvider.System);
            await using (target)
            {
                ElectronDbImporter importer = new(TimeProvider.System, resolveStage: null, services: sp);
                await importer.ImportAsync(options, target);
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                var dayRow = await db.AbsenceDays.SingleOrDefaultAsync(d => d.StudentCode == "A1");
                Assert.NotNull(dayRow);
                Assert.Equal(new DateOnly(2025, 10, 12), dayRow.AbsenceDate);
                Assert.Equal(2.0, dayRow.Hours);
                Assert.Equal(AbsenceType.Unjustified, dayRow.AbsenceType);
                Assert.Equal("Left early", dayRow.Reason);
            }
        }
        finally
        {
            TestDb.ClearPool(targetDb);
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private static async Task<object?> ScalarAsync(Pencil2DbContext db, string sql, params object[] parameters)
    {
        await db.Database.OpenConnectionAsync();
        await using DbCommand command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = sql;
        for (int i = 0; i < parameters.Length; i++)
        {
            DbParameter p = command.CreateParameter();
            p.ParameterName = $"@p{i}";
            p.Value = parameters[i];
            command.Parameters.Add(p);
        }

        return await command.ExecuteScalarAsync();
    }
}
