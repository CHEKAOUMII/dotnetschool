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

public sealed class TimetableRevisionAndConcurrencyMigrationTests
{
    private const string PreviousMigration = "20261101030000_0018_SchoolHolidays";
    private const string TargetMigration = "20261102000000_0019_TimetableRevisionAndConcurrency";
    private const string Year = "2025/2026";
    private const string CycleCode = CycleCodes.Qualifiant;

    [Fact]
    public async Task MigrationBackfillsRevisionAndGenerationIdWithoutDataLoss()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite(connection)
            .Options;
        await using var db = new Pencil2DbContext(options);

        // 1. Migrate to the migration just before our new one
        IMigrator migrator = db.Database.GetService<IMigrator>();
        await migrator.MigrateAsync(PreviousMigration);

        // 2. Seed existing timetable row without revision/generation_id/policy_json
        const string initialJson = "{\"teachers\":[{\"key\":\"T1\"}]}";
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO timetable_data (school_year, cycle_code, data_json, updated_at)
            VALUES ({0}, {1}, {2}, '2025-01-01T00:00:00Z');
            """,
            Year,
            CycleCode,
            initialJson);

        // 3. Migrate forward to latest
        await db.Database.MigrateAsync();

        Assert.Contains(TargetMigration, await db.Database.GetAppliedMigrationsAsync());

        // 4. Verify dataJson is preserved without loss
        string? dataJson = (string?)await ScalarAsync(
            db,
            "SELECT data_json FROM timetable_data WHERE school_year = @p0 AND cycle_code = @p1;",
            Year,
            CycleCode);
        Assert.Equal(initialJson, dataJson);

        // 5. Verify revision backfilled to 1
        long revision = Convert.ToInt64(
            await ScalarAsync(
                db,
                "SELECT revision FROM timetable_data WHERE school_year = @p0 AND cycle_code = @p1;",
                Year,
                CycleCode),
            CultureInfo.InvariantCulture);
        Assert.Equal(1L, revision);

        // 6. Verify generation_id backfilled to a valid non-empty Guid
        string? generationId = (string?)await ScalarAsync(
            db,
            "SELECT generation_id FROM timetable_data WHERE school_year = @p0 AND cycle_code = @p1;",
            Year,
            CycleCode);
        Assert.NotNull(generationId);
        Assert.True(Guid.TryParse(generationId, out Guid parsedGuid));
        Assert.NotEqual(Guid.Empty, parsedGuid);

        // 7. Verify policy_json is null for existing row
        object? policyJson = await ScalarAsync(
            db,
            "SELECT policy_json FROM timetable_data WHERE school_year = @p0 AND cycle_code = @p1;",
            Year,
            CycleCode);
        Assert.True(policyJson is null or DBNull);

        // 8. Verify cycle scoping is preserved (unique constraint on school_year, cycle_code)
        await Assert.ThrowsAnyAsync<SqliteException>(() =>
            db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO timetable_data (school_year, cycle_code, data_json, updated_at, revision, generation_id)
                VALUES ({0}, {1}, {2}, '2025-01-01T00:00:00Z', 1, 'gen-2');
                """,
                Year,
                CycleCode,
                "{}"));
    }

    [Fact]
    public async Task DowngradeDropsAddedColumnsWithoutDataLossInVerbatimDataJson()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite(connection)
            .Options;
        await using var db = new Pencil2DbContext(options);

        // Migrate to latest
        await db.Database.MigrateAsync();

        const string initialJson = "{\"version\":3}";
        const string initialPolicy = "{\"MaxDailyPeriodsPerClass\":7}";
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO timetable_data (school_year, cycle_code, data_json, updated_at, revision, generation_id, policy_json)
            VALUES ({0}, {1}, {2}, '2025-01-01T00:00:00Z', 2, 'gen-123', {3});
            """,
            Year,
            CycleCode,
            initialJson,
            initialPolicy);

        // Downgrade back to PreviousMigration
        IMigrator migrator = db.Database.GetService<IMigrator>();
        await migrator.MigrateAsync(PreviousMigration);

        // Verify data_json is still there
        string? dataJson = (string?)await ScalarAsync(
            db,
            "SELECT data_json FROM timetable_data WHERE school_year = @p0 AND cycle_code = @p1;",
            Year,
            CycleCode);
        Assert.Equal(initialJson, dataJson);

        // Verify columns no longer exist in pragma_table_info
        long revisionColCount = Convert.ToInt64(
            await ScalarAsync(
                db,
                "SELECT COUNT(*) FROM pragma_table_info('timetable_data') WHERE name = 'revision';"),
            CultureInfo.InvariantCulture);
        Assert.Equal(0L, revisionColCount);

        long genIdColCount = Convert.ToInt64(
            await ScalarAsync(
                db,
                "SELECT COUNT(*) FROM pragma_table_info('timetable_data') WHERE name = 'generation_id';"),
            CultureInfo.InvariantCulture);
        Assert.Equal(0L, genIdColCount);
    }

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
