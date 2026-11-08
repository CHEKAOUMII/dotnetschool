using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class TimetableDataCycleMigrationTests
{
    private const string PreviousMigration = "20261025230951_0010_GradeAssessments";
    private const string CycleMigration = "20261026235221_0011_TimetableDataCycle";
    private const string Year = "2025/2026";

    [Theory]
    [InlineData(0, CycleCodes.Qualifiant)]
    [InlineData(1, CycleCodes.Collegial)]
    [InlineData(2, CycleCodes.Qualifiant)]
    public async Task MigrationBackfillsRowsAndUniquelyScopesThemByCycle(
        int configuredCycleCount,
        string expectedCycleCode)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite(connection)
            .Options;
        await using var db = new Pencil2DbContext(options);
        await MigrateToPreviousVersionAsync(db);
        await SeedLegacyTimetableRowAsync(db, configuredCycleCount);
        await db.Database.MigrateAsync();

        Assert.Contains(CycleMigration, await db.Database.GetAppliedMigrationsAsync());
        await AssertBackfilledCycleAsync(db, expectedCycleCode);
        await AssertCycleColumnRequiredAsync(db);
        await AssertCompositeIndexAsync(db);
        await AssertCycleScopedRowsAsync(db, expectedCycleCode);
    }

    [Fact]
    public async Task DowngradeCollapsesCycleRowsBeforeRestoringTheYearKey()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite(connection)
            .Options;
        await using var db = new Pencil2DbContext(options);
        await MigrateToPreviousVersionAsync(db);
        await SeedLegacyTimetableRowAsync(db, configuredCycleCount: 2);
        await db.Database.MigrateAsync();
        await InsertTimetableCycleAsync(db, CycleCodes.Collegial);

        IMigrator migrator = db.Database.GetService<IMigrator>();
        await migrator.MigrateAsync(PreviousMigration);

        Assert.Equal(
            1L,
            Convert.ToInt64(
                await ScalarAsync(
                    db,
                    "SELECT COUNT(*) FROM timetable_data WHERE school_year = @p0;",
                    Year),
                CultureInfo.InvariantCulture));
        Assert.Equal(
            "IX_timetable_data_school_year",
            (string?)await ScalarAsync(
                db,
                "SELECT name FROM sqlite_master WHERE type = 'index' AND name = 'IX_timetable_data_school_year';"));
        await Assert.ThrowsAnyAsync<SqliteException>(
            () => db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO timetable_data (school_year, data_json, updated_at)
                VALUES ({0}, {1}, '2025-01-01T00:00:00Z');
                """,
                Year,
                "{}"));
    }

    private static async Task MigrateToPreviousVersionAsync(Pencil2DbContext db)
    {
        IMigrator migrator = db.Database.GetService<IMigrator>();
        await migrator.MigrateAsync(PreviousMigration);
    }

    private static async Task SeedLegacyTimetableRowAsync(
        Pencil2DbContext db,
        int configuredCycleCount)
    {
        AddConfiguredCycles(db, configuredCycleCount);
        db.Cycles.Add(InactiveCycle());
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO timetable_data (school_year, data_json, updated_at)
            VALUES ({0}, {1}, '2025-01-01T00:00:00Z');
            """,
            Year,
            "{\"legacy\":true}");
    }

    private static void AddConfiguredCycles(Pencil2DbContext db, int configuredCycleCount)
    {
        if (configuredCycleCount == 1)
        {
            db.Cycles.Add(ConfiguredCycle("collegial"));
        }
        else if (configuredCycleCount > 1)
        {
            db.Cycles.AddRange(
                ConfiguredCycle(CycleCodes.Qualifiant),
                ConfiguredCycle(CycleCodes.Collegial));
        }
    }

    private static async Task AssertBackfilledCycleAsync(
        Pencil2DbContext db,
        string expectedCycleCode)
    {
        Assert.Equal(
            expectedCycleCode,
            (string?)await ScalarAsync(
                db,
                "SELECT cycle_code FROM timetable_data WHERE school_year = @p0;",
                Year));
    }

    private static async Task AssertCycleColumnRequiredAsync(Pencil2DbContext db)
    {
        Assert.Equal(1L, Convert.ToInt64(
            await ScalarAsync(
                db,
                "SELECT \"notnull\" FROM pragma_table_info('timetable_data') WHERE name = 'cycle_code';"),
            CultureInfo.InvariantCulture));
    }

    private static async Task AssertCompositeIndexAsync(Pencil2DbContext db)
    {
        Assert.Null(await ScalarAsync(
            db,
            "SELECT name FROM sqlite_master WHERE type = 'index' AND name = 'IX_timetable_data_school_year';"));
        Assert.Equal(
            "IX_timetable_data_school_year_cycle_code",
            (string?)await ScalarAsync(
                db,
                """
                SELECT name FROM sqlite_master
                WHERE type = 'index'
                  AND name = 'IX_timetable_data_school_year_cycle_code';
                """));
    }

    private static async Task AssertCycleScopedRowsAsync(
        Pencil2DbContext db,
        string expectedCycleCode)
    {
        string otherCycleCode = expectedCycleCode == CycleCodes.Qualifiant
            ? CycleCodes.Collegial
            : CycleCodes.Qualifiant;
        await InsertTimetableCycleAsync(db, otherCycleCode);
        await Assert.ThrowsAnyAsync<SqliteException>(
            () => InsertTimetableCycleAsync(db, otherCycleCode));
    }

    private static Task<int> InsertTimetableCycleAsync(Pencil2DbContext db, string cycleCode) =>
        db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO timetable_data (school_year, cycle_code, data_json, updated_at)
            VALUES ({0}, {1}, {2}, '2025-01-01T00:00:00Z');
            """,
            Year,
            cycleCode,
            "{}");

    private static Cycle ConfiguredCycle(string code) =>
        new()
        {
            Code = code,
            LabelAr = code,
            IsActive = true,
        };

    private static Cycle InactiveCycle() =>
        new()
        {
            Code = CycleCodes.Primary,
            LabelAr = CycleCodes.Primary,
            IsActive = false,
        };

    private static async Task<object?> ScalarAsync(
        Pencil2DbContext db,
        string sql,
        params object?[] parameters)
    {
        await db.Database.OpenConnectionAsync();
        await using DbCommand command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = sql;
        for (int i = 0; i < parameters.Length; i++)
        {
            DbParameter parameter = command.CreateParameter();
            parameter.ParameterName = $"@p{i}";
            parameter.Value = parameters[i] ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }

        return await command.ExecuteScalarAsync();
    }
}
