// Task 1 (reference-data core): national structure in the lookup seeds — six real
// levels plus the '*' sentinel per cycle, the fifteen real qualifiant streams, the
// CONDUCT subject, and retirement of the 41 QualifiantLevels codes. Uses
// EnsureCreated on a temp encrypted database via Pencil2DbContextFactory, like
// LookupPlumbingTests.

using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Levels;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.Lookups;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Lookups;

public sealed class NationalStructureSeedTests
{
    private static readonly string[] ExpectedLevelCodes =
        ["1AP", "1APIC", "1BAC", "2AP", "2APIC", "2BAC", "3AP", "3APIC", "4AP", "5AP", "6AP", "TC"];

    private static readonly string[] ExpectedQualifiantLevelCodes = ["1BAC", "2BAC", "TC"];

    private static readonly string[] ExpectedQualifiantStreamCodes =
    [
        "1BACSE", "1BACSEG", "1BACSH", "1BACSM",
        "2BACAO", "2BACLET", "2BACSEC", "2BACSGC", "2BACSH",
        "2BACSMA", "2BACSMB", "2BACSP", "2BACSVT",
        "TCLSH", "TCS",
    ];

    // Samples of the retired 41-code catalog: old level seeds must never come back.
    private static readonly string[] RetiredLevelCodeSamples = ["TCSF", "1BACSMF", "2BACSPF"];

    [Fact]
    public void SeedVersionIsBumpedForTheNationalStructure()
    {
        Assert.Equal(3, LookupSeedData.SeedVersion);
    }

    [Fact]
    public async Task SecondSeedRunIsANoOp()
    {
        (Pencil2DbContextFactory factory, string dbPath) = CreateFactory();
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.EnsureCreatedAsync();
            }

            int totalSeeds = LookupSeedData.Cycles.Count + LookupSeedData.Levels.Count
                + LookupSeedData.Subjects.Count + LookupSeedData.Streams.Count;

            LookupSeedResult first;
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                first = await LookupSeeder.SeedAsync(db);
            }

            Assert.Equal(totalSeeds, first.Inserted);
            Assert.Equal(0, first.Updated);

            string before;
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                before = await DumpStructureRowsAsync(db);
            }

            LookupSeedResult second;
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                second = await LookupSeeder.SeedAsync(db);
            }

            Assert.Equal(0, second.Inserted);
            Assert.Equal(0, second.Updated);
            Assert.Equal(totalSeeds, second.Skipped);

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                Assert.Equal(before, await DumpStructureRowsAsync(db));
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task SeedProducesSixLevelsAndFifteenStreamsPlusWildcards()
    {
        (Pencil2DbContextFactory factory, string dbPath) = CreateFactory();
        try
        {
            await SeedAsync(factory);
            await using Pencil2DbContext db = factory.CreateDbContext();

            Assert.Equal(15, await db.EducationLevels.CountAsync());
            Assert.Equal(12, await db.EducationLevels.CountAsync(level => !level.IsWildcard));
            Assert.Equal(3, await db.EducationLevels.CountAsync(level => level.IsWildcard));

            string[] levelCodes = (await db.EducationLevels
                    .Where(level => !level.IsWildcard)
                    .Select(level => level.LevelCode)
                    .ToArrayAsync())
                .OrderBy(code => code, StringComparer.Ordinal)
                .ToArray();
            Assert.Equal(ExpectedLevelCodes, levelCodes);

            string[] wildcardLevelCycles = (await db.EducationLevels
                    .Where(level => level.IsWildcard)
                    .Select(level => level.CycleCode)
                    .ToArrayAsync())
                .OrderBy(code => code, StringComparer.Ordinal)
                .ToArray();
            Assert.Equal(ExpectedCycleCodes(), wildcardLevelCycles);

            Assert.Equal(18, await db.StreamMasters.CountAsync());
            Assert.Equal(3, await db.StreamMasters.CountAsync(stream => stream.IsWildcard));
            Assert.Equal(15, await db.StreamMasters.CountAsync(stream => !stream.IsWildcard));
            Assert.Equal(15, await db.StreamMasters.CountAsync(
                stream => !stream.IsWildcard && stream.CycleCode == CycleCodes.Qualifiant));

            string[] streamCodes = (await db.StreamMasters
                    .Where(stream => !stream.IsWildcard)
                    .Select(stream => stream.StreamCode)
                    .ToArrayAsync())
                .OrderBy(code => code, StringComparer.Ordinal)
                .ToArray();
            Assert.Equal(ExpectedQualifiantStreamCodes, streamCodes);

            StreamMaster tcs = await db.StreamMasters.SingleAsync(
                stream => stream.CycleCode == CycleCodes.Qualifiant && stream.StreamCode == "TCS");
            Assert.Equal("الجذع المشترك العلمي", tcs.LabelAr);
            Assert.False(tcs.IsWildcard);
            Assert.Equal(RuleSource.Official, tcs.Source);
            Assert.Equal(LookupSeedData.SeedVersion, tcs.SeedVersion);
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task EveryQualifiantStreamStartsWithAnExistingLevelPrefix()
    {
        (Pencil2DbContextFactory factory, string dbPath) = CreateFactory();
        try
        {
            await SeedAsync(factory);
            await using Pencil2DbContext db = factory.CreateDbContext();

            string[] qualifiantLevels = (await db.EducationLevels
                    .Where(level => level.CycleCode == CycleCodes.Qualifiant && !level.IsWildcard)
                    .Select(level => level.LevelCode)
                    .ToArrayAsync())
                .OrderBy(code => code, StringComparer.Ordinal)
                .ToArray();
            Assert.Equal(ExpectedQualifiantLevelCodes, qualifiantLevels);

            StreamMaster[] qualifiantStreams = await db.StreamMasters
                .Where(stream => stream.CycleCode == CycleCodes.Qualifiant && !stream.IsWildcard)
                .ToArrayAsync();
            Assert.Equal(15, qualifiantStreams.Length);

            foreach (StreamMaster stream in qualifiantStreams)
            {
                Assert.Contains(
                    qualifiantLevels,
                    prefix => stream.StreamCode.StartsWith(prefix, StringComparison.Ordinal));
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task CustomLevelAndSubjectRowsSurviveAVersionBump()
    {
        (Pencil2DbContextFactory factory, string dbPath) = CreateFactory();
        try
        {
            await SeedAsync(factory);

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                EducationLevel level = await db.EducationLevels.SingleAsync(
                    row => row.CycleCode == CycleCodes.Qualifiant && row.LevelCode == "2BAC");
                level.Source = RuleSource.Custom;
                level.LabelAr = "اسم محلي للمستوى";
                level.SeedVersion = 0; // older than the incoming seed: a bump is pending

                EducationSubject subject = await db.EducationSubjects.SingleAsync(
                    row => row.SubjectCode == "CONDUCT");
                subject.Source = RuleSource.Custom;
                subject.LabelAr = "اسم محلي للمادة";
                subject.SeedVersion = 0;

                await db.SaveChangesAsync();
            }

            LookupSeedResult result;
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                result = await LookupSeeder.SeedAsync(db);
            }

            Assert.Equal(0, result.Inserted);
            Assert.Equal(0, result.Updated);

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                EducationLevel level = await db.EducationLevels.SingleAsync(
                    row => row.CycleCode == CycleCodes.Qualifiant && row.LevelCode == "2BAC");
                Assert.Equal(RuleSource.Custom, level.Source);
                Assert.Equal("اسم محلي للمستوى", level.LabelAr);
                Assert.Equal(0, level.SeedVersion);

                EducationSubject subject = await db.EducationSubjects.SingleAsync(
                    row => row.SubjectCode == "CONDUCT");
                Assert.Equal(RuleSource.Custom, subject.Source);
                Assert.Equal("اسم محلي للمادة", subject.LabelAr);
                Assert.Equal(0, subject.SeedVersion);
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task ConductSubjectIsCataloguedAndSeeded()
    {
        Assert.Equal("CONDUCT", SubjectCatalog.ResolveCode("المواظبة والسلوك"));
        Assert.Equal("المواظبة والسلوك", SubjectCatalog.GetLabel("CONDUCT"));
        LookupSeedData.SubjectSeed conduct = Assert.Single(
            LookupSeedData.Subjects, seed => seed.SubjectCode == "CONDUCT");
        Assert.Equal("المواظبة والسلوك", conduct.LabelAr);

        (Pencil2DbContextFactory factory, string dbPath) = CreateFactory();
        try
        {
            await SeedAsync(factory);
            await using Pencil2DbContext db = factory.CreateDbContext();

            EducationSubject row = await db.EducationSubjects.SingleAsync(
                subject => subject.SubjectCode == "CONDUCT");
            Assert.Equal("المواظبة والسلوك", row.LabelAr);
            Assert.True(row.IsActive);
            Assert.Equal(RuleSource.Official, row.Source);
            Assert.Equal(LookupSeedData.SeedVersion, row.SeedVersion);
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task RetiredQualifiantLevelCodesAreNotSeeded()
    {
        Assert.Equal(41, QualifiantLevels.Levels.Count);
        HashSet<string> retired = QualifiantLevels.Levels
            .Select(level => level.Code)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.DoesNotContain(LookupSeedData.Levels, seed => retired.Contains(seed.LevelCode));
        Assert.DoesNotContain(LookupSeedData.Levels, seed => RetiredLevelCodeSamples.Contains(seed.LevelCode));

        (Pencil2DbContextFactory factory, string dbPath) = CreateFactory();
        try
        {
            await SeedAsync(factory);
            await using Pencil2DbContext db = factory.CreateDbContext();

            Assert.Equal(0, await db.EducationLevels.CountAsync(
                row => row.LevelCode == "TCSF" || row.LevelCode == "1BACSMF" || row.LevelCode == "2BACSPF"));

            string[] levelCodes = await db.EducationLevels
                .Select(row => row.LevelCode)
                .ToArrayAsync();
            Assert.Equal(15, levelCodes.Length);
            Assert.DoesNotContain(levelCodes, code => retired.Contains(code));
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    private static string[] ExpectedCycleCodes() => LookupSeedData.Cycles
        .Select(cycle => cycle.Code)
        .OrderBy(code => code, StringComparer.Ordinal)
        .ToArray();

    private static async Task SeedAsync(Pencil2DbContextFactory factory)
    {
        await using Pencil2DbContext db = factory.CreateDbContext();
        await db.Database.EnsureCreatedAsync();
        await LookupSeeder.SeedAsync(db);
    }

    private static async Task<string> DumpStructureRowsAsync(Pencil2DbContext db)
    {
        var parts = new List<string>();

        foreach (EducationLevel e in await db.EducationLevels.IgnoreQueryFilters()
                     .OrderBy(e => e.CycleCode).ThenBy(e => e.LevelCode).ToListAsync())
        {
            parts.Add($"l|{e.LevelCode}|{e.CycleCode}|{e.LabelAr}|{e.SortOrder}|{e.IsActive}|{e.IsWildcard}|{e.Source}|{e.SeedVersion}|{e.CreatedAt:O}|{e.UpdatedAt:O}|{e.DeletedAt:O}");
        }

        foreach (StreamMaster e in await db.StreamMasters.IgnoreQueryFilters()
                     .OrderBy(e => e.CycleCode).ThenBy(e => e.StreamCode).ToListAsync())
        {
            parts.Add($"t|{e.CycleCode}|{e.StreamCode}|{e.LabelAr}|{e.IsActive}|{e.IsWildcard}|{e.Source}|{e.SeedVersion}|{e.CreatedAt:O}|{e.UpdatedAt:O}|{e.DeletedAt:O}");
        }

        foreach (EducationSubject e in await db.EducationSubjects.IgnoreQueryFilters()
                     .OrderBy(e => e.SubjectCode).ToListAsync())
        {
            parts.Add($"s|{e.SubjectCode}|{e.LabelAr}|{e.SortOrder}|{e.IsActive}|{e.Source}|{e.SeedVersion}|{e.CreatedAt:O}|{e.UpdatedAt:O}|{e.DeletedAt:O}");
        }

        return string.Join("\n", parts);
    }

    private static (Pencil2DbContextFactory Factory, string DbPath) CreateFactory()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), "pencil2-national-structure-" + Guid.NewGuid().ToString("N") + ".db");
        return (new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true), dbPath);
    }

    private static void DeleteDatabase(string dbPath)
    {
        TestDb.ClearPool(dbPath);
        foreach (string suffix in new[] { "", "-wal", "-shm", "-journal" })
        {
            string path = dbPath + suffix;
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }
}
