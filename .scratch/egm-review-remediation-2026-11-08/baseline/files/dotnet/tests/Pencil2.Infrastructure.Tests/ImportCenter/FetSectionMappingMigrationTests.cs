using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Infrastructure.Tests.ImportCenter;

public sealed class FetSectionMappingMigrationTests
{
    [Fact]
    public async Task UpgradeFromImportBatchesPreservesExistingTimetableAndAcceptsAnnualMapping()
    {
        string path = Path.Combine(Path.GetTempPath(), $"pencil2-fet-upgrade-{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<Pencil2DbContext>()
                .UseSqlite($"Data Source={path};Foreign Keys=True;Pooling=False")
                .Options;
            await using var db = new Pencil2DbContext(options);
            IMigrator migrator = db.Database.GetService<IMigrator>();
            await migrator.MigrateAsync("20261104090000_0020_ImportBatches");
            const string year = "2026/2027";
            const string cycle = CycleCodes.Collegial;
            const string original = """{"version":3,"timetables":{},"source":"retained"}""";
            db.Cycles.Add(new Cycle { Code = cycle, LabelAr = "Cycle" });
            db.EducationLevels.Add(new EducationLevel { LevelCode = "L1", CycleCode = cycle, LabelAr = "L1" });
            await db.SaveChangesAsync();
            db.Sections.Add(new Section
            {
                SectionCode = "C1", RawName = "Class", NormalizedName = "class",
                SchoolYear = year, CycleCode = cycle, LevelCode = "L1", IsActive = true,
            });
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO timetable_data (school_year, cycle_code, data_json, updated_at, revision, generation_id)
                VALUES ({0}, {1}, {2}, '2026-01-01T00:00:00.000Z', 3, 'existing-generation')
                """, year, cycle, original);

            await migrator.MigrateAsync("20261104120000_0021_FetSectionMappings");

            var row = await db.TimetableData.AsNoTracking().SingleAsync();
            Assert.Equal(original, row.DataJson);
            Assert.Equal(3, row.Revision);
            Assert.Equal("existing-generation", row.GenerationId);
            db.FetSectionMappings.Add(new FetSectionMapping
            {
                SchoolYear = year, CycleCode = cycle, SourceName = "source", SectionCode = "C1",
            });
            await db.SaveChangesAsync();
            Assert.Equal("C1", (await db.FetSectionMappings.AsNoTracking().SingleAsync()).SectionCode);
            Assert.Contains("20261104120000_0021_FetSectionMappings", await db.Database.GetAppliedMigrationsAsync());
        }
        finally
        {
            foreach (string file in new[] { path, path + "-wal", path + "-shm" })
            {
                File.Delete(file);
            }
        }
    }
}
