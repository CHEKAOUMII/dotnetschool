using Microsoft.EntityFrameworkCore;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

/// <summary>Production section-level provider: year/cycle-scoped map for read-time derivation.</summary>
public sealed class SectionLevelProviderTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "pencil2-sectionlevels-" + Guid.NewGuid().ToString("N"));

    public SectionLevelProviderTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task GetLevelsAsyncReturnsMapScopedByYearAndCycle()
    {
        var factory = new Pencil2DbContextFactory(Path.Combine(_dir, "t.db"), () => null, false);
        await using (Pencil2DbContext db = factory.CreateDbContext())
        {
            await db.Database.EnsureCreatedAsync();
            db.Cycles.AddRange(
                new Cycle { Code = "C", LabelAr = "C" },
                new Cycle { Code = "Q", LabelAr = "Q" });
            db.EducationLevels.AddRange(
                new EducationLevel { LevelCode = "L1", CycleCode = "C", LabelAr = "L1" },
                new EducationLevel { LevelCode = "L2", CycleCode = "C", LabelAr = "L2" },
                new EducationLevel { LevelCode = "L1", CycleCode = "Q", LabelAr = "L1" });
            db.Sections.AddRange(
                new Section
                {
                    SectionCode = "S1", RawName = "S1", NormalizedName = "s1",
                    CycleCode = "C", LevelCode = "L1", SchoolYear = "2025-2026",
                },
                new Section
                {
                    SectionCode = "S2", RawName = "S2", NormalizedName = "s2",
                    CycleCode = "C", LevelCode = "L2", SchoolYear = "2025-2026",
                },
                new Section
                {
                    SectionCode = "S1", RawName = "S1", NormalizedName = "s1",
                    CycleCode = "Q", LevelCode = "L1", SchoolYear = "2025-2026",
                },
                new Section
                {
                    SectionCode = "S1", RawName = "S1", NormalizedName = "s1",
                    CycleCode = "C", LevelCode = "L1", SchoolYear = "2024-2025",
                });
            await db.SaveChangesAsync();
        }

        var provider = new SectionLevelProvider(factory);

        IReadOnlyDictionary<string, string> map =
            await provider.GetLevelsAsync("2025-2026", "C");
        Assert.Equal(2, map.Count);
        Assert.Equal("L1", map["S1"]);
        Assert.Equal("L2", map["S2"]);

        Assert.Empty(await provider.GetLevelsAsync("2025-2026", "ZZZ"));
    }
}
