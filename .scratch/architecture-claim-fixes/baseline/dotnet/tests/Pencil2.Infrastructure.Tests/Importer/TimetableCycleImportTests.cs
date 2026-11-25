using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Importer;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Importer;

public sealed class TimetableCycleImportTests
{
    [Theory]
    [InlineData("qualifiant", "secondary_qualifiant")]
    [InlineData("secondary_qualifiant", "secondary_qualifiant")]
    [InlineData("collegial", "secondary_collegial")]
    [InlineData("primaire", "primary")]
    [InlineData(" custom ", "custom")]
    [InlineData("", "secondary_qualifiant")]
    [InlineData(null, "secondary_qualifiant")]
    public async Task LegacyCycleCodeIsCanonicalizedWhenTimetableDataIsImported(
        string? legacyCycleCode,
        string expectedCycleCode)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var factory = new SharedConnectionContextFactory(connection);
        await MigrateAsync(factory);
        await ImportLegacyTimetableRowAsync(factory, legacyCycleCode);
        Assert.Equal(expectedCycleCode, await ReadCycleCodeAsync(factory));
    }

    private static async Task MigrateAsync(SharedConnectionContextFactory factory)
    {
        await using (Pencil2DbContext db = factory.CreateDbContext())
        {
            await db.Database.MigrateAsync();
        }
    }

    private static async Task ImportLegacyTimetableRowAsync(
        SharedConnectionContextFactory factory,
        string? legacyCycleCode)
    {
        await using (SqliteImportTarget target = new(factory, TimeProvider.System))
        {
            await target.BeginTableAsync(
                "timetable_data",
                ["id", "school_year", "cycle_code", "data_json", "updated_at"]);
            ImportBatchResult written = await target.WriteBatchAsync(
                "timetable_data",
                [CreateLegacyTimetableRow(legacyCycleCode)]);
            Assert.Equal(1, written.WrittenRows);
            await target.CompleteTableAsync("timetable_data");
            await target.CommitAsync();
        }
    }

    private static Dictionary<string, object?> CreateLegacyTimetableRow(string? cycleCode) =>
        new()
        {
            ["id"] = 1,
            ["school_year"] = "2025/2026",
            ["cycle_code"] = cycleCode,
            ["data_json"] = "{}",
            ["updated_at"] = "2025-01-01T00:00:00Z",
        };

    private static async Task<string?> ReadCycleCodeAsync(SharedConnectionContextFactory factory)
    {
        await using Pencil2DbContext readDb = factory.CreateDbContext();
        return await readDb.TimetableData
            .Where(timetable => timetable.SchoolYear == "2025/2026")
            .Select(timetable => timetable.CycleCode)
            .SingleAsync();
    }

    private sealed class SharedConnectionContextFactory(SqliteConnection connection)
        : IDbContextFactory<Pencil2DbContext>
    {
        public Pencil2DbContext CreateDbContext()
        {
            var options = new DbContextOptionsBuilder<Pencil2DbContext>()
                .UseSqlite(connection)
                .Options;
            return new Pencil2DbContext(options);
        }
    }
}
