// Step 2a plumbing tests: lookup entities queryable, seed upsert idempotent with
// version gating, '*' CHECKs enforced, SqliteImportTarget upsert + cycles rename.
// Uses EnsureCreated (the baseline migration regenerates in step 3; no migration
// edits here). Encrypted target via Pencil2DbContextFactory, like the repo tests.

using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using LookupCycleProfile = Pencil2.Domain.Lookups.CycleProfile;
using LookupCycleProfileAssignment = Pencil2.Domain.Lookups.CycleProfileAssignment;
using Pencil2.Infrastructure.Data.Lookups;
using Pencil2.Infrastructure.Importer;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Lookups;

public sealed class LookupPlumbingTests
{
    [Fact]
    public async Task LookupEntitiesAreQueryable()
    {
        (Pencil2DbContextFactory factory, string dbPath) = CreateFactory();
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.EnsureCreatedAsync();
                db.Cycles.Add(new Cycle { Code = "primary", LabelAr = "x" });
                db.EducationLevels.Add(new EducationLevel { LevelCode = "1AP", CycleCode = "primary", LabelAr = "x" });
                db.EducationLevels.Add(new EducationLevel
                {
                    LevelCode = "*", CycleCode = "primary", LabelAr = "*", IsWildcard = true,
                });
                db.EducationSubjects.Add(new EducationSubject { SubjectCode = "MATH", LabelAr = "x" });
                db.Sections.Add(new Section
                {
                    SectionCode = "1AP-1", RawName = "r", NormalizedName = "n",
                    CycleCode = "primary", LevelCode = "1AP", SchoolYear = "2025-2026",
                });
                db.StreamMasters.Add(new StreamMaster
                {
                    CycleCode = "primary", StreamCode = "*", LabelAr = "*", IsWildcard = true,
                });
                db.StreamMasters.Add(new StreamMaster { CycleCode = "primary", StreamCode = "S" });
                db.LevelAliases.Add(new LevelAlias
                {
                    CycleCode = "primary", RawAlias = "r", NormalizedAlias = "n", LevelCode = "1AP",
                });
                db.SubjectAliases.Add(new SubjectAlias
                {
                    CycleCode = "primary", RawAlias = "r", NormalizedAlias = "n", SubjectCode = "MATH",
                });
                db.Teachers.Add(new Teacher
                {
                    Id = 7, SchoolYear = "2025-2026", FullName = "Teacher 7",
                });
                db.TeacherAliases.Add(new TeacherAlias
                {
                    TeacherId = 7, AliasName = "a", AliasNormalized = "n", SchoolYear = "2025-2026",
                });
                db.SectionAliases.Add(new SectionAlias
                {
                    CycleCode = "primary", NormalizedAlias = "n", SectionCode = "1AP-1",
                });
                db.CycleProfiles.Add(new LookupCycleProfile { CycleCode = "primary", ProfileVersion = "v1" });
                db.CycleProfileAssignments.Add(new LookupCycleProfileAssignment
                {
                    SchoolYear = "2025-2026", CycleCode = "primary", ProfileVersion = "v1",
                });
                db.RuleSets.Add(new RuleSet { Id = 1, SchoolYear = "2025-2026", Revision = 1, Reason = "seed" });
                db.CoefficientRules.Add(new CoefficientRule
                {
                    RuleSetId = 1, CycleCode = "primary", LevelCode = "*", StreamCode = "*",
                    SubjectCode = "MATH", Coefficient = 2,
                });
                db.ExamCountRules.Add(new ExamCountRule
                {
                    RuleSetId = 1, CycleCode = "primary", LevelCode = "*",
                    SubjectCode = "MATH", ExamCount = 3,
                });
                db.SubjectWeightRules.Add(new SubjectWeightRule
                {
                    RuleSetId = 1, CycleCode = "primary", SubjectCode = "MATH",
                    ExamWeightBps = 6000, ActivityWeightBps = 4000,
                });
                await db.SaveChangesAsync();
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                Assert.Equal(1, await db.Cycles.CountAsync());
                Assert.Equal(2, await db.EducationLevels.CountAsync());
                Assert.Equal(1, await db.EducationSubjects.CountAsync());
                Assert.Equal(1, await db.Sections.CountAsync());
                Assert.Equal(2, await db.StreamMasters.CountAsync());
                Assert.Equal(1, await db.LevelAliases.CountAsync());
                Assert.Equal(1, await db.SubjectAliases.CountAsync());
                Assert.Equal(1, await db.TeacherAliases.CountAsync());
                Assert.Equal(1, await db.SectionAliases.CountAsync());
                Assert.Equal(1, await db.CycleProfiles.CountAsync());
                Assert.Equal(1, await db.CycleProfileAssignments.CountAsync());
                Assert.Equal(1, await db.RuleSets.CountAsync());
                Assert.Equal(1, await db.CoefficientRules.CountAsync());
                Assert.Equal(1, await db.ExamCountRules.CountAsync());
                Assert.Equal(1, await db.SubjectWeightRules.CountAsync());
                Assert.Equal("1AP-1", (await db.Sections.SingleAsync()).SectionCode);
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task SeedUpsertIsIdempotent()
    {
        Assert.Equal(3, LookupSeedData.Cycles.Count);
        Assert.Equal(15, LookupSeedData.Levels.Count); // 12 national levels + '*' sentinel per cycle
        Assert.Equal(12, LookupSeedData.Levels.Count(level => !level.IsWildcard));
        Assert.Equal(3, LookupSeedData.Levels.Count(level => level.IsWildcard));
        Assert.Equal(Pencil2.Domain.Grading.SubjectCatalog.CodeToLabel.Count, LookupSeedData.Subjects.Count);
        Assert.Equal(18, LookupSeedData.Streams.Count); // 3 '*' sentinels + 15 qualifiant streams
        Assert.Equal(3, LookupSeedData.Streams.Count(stream => stream.IsWildcard));
        Assert.Equal(15, LookupSeedData.Streams.Count(stream => !stream.IsWildcard));
        int expectedTotal = LookupSeedData.Cycles.Count + LookupSeedData.Levels.Count
            + LookupSeedData.Subjects.Count + LookupSeedData.Streams.Count;

        (Pencil2DbContextFactory factory, string dbPath) = CreateFactory();
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.EnsureCreatedAsync();
            }

            LookupSeedResult first;
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                first = await LookupSeeder.SeedAsync(db);
            }

            Assert.Equal(expectedTotal, first.Inserted);
            Assert.Equal(0, first.Updated);
            Assert.Equal(0, first.Skipped);

            string before;
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                before = await DumpSeedTablesAsync(db);
            }

            LookupSeedResult second;
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                second = await LookupSeeder.SeedAsync(db);
            }

            Assert.Equal(0, second.Inserted);
            Assert.Equal(0, second.Updated);
            Assert.Equal(expectedTotal, second.Skipped);

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                Assert.Equal(before, await DumpSeedTablesAsync(db));
                // Sentinel rows exist and are flagged.
                Assert.Equal(3, await db.EducationLevels.CountAsync(e => e.IsWildcard));
                Assert.Equal(3, await db.StreamMasters.CountAsync(e => e.IsWildcard));
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task SeedVersionGateAndPolicies()
    {
        (Pencil2DbContextFactory factory, string dbPath) = CreateFactory();
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.EnsureCreatedAsync();
                await LookupSeeder.SeedAsync(db);

                // Custom row with a seed key: never touched.
                EducationSubject custom = await db.EducationSubjects.SingleAsync(e => e.SubjectCode == "MATH");
                custom.Source = RuleSource.Custom;
                custom.LabelAr = "custom-label";
                // Soft-deleted row: never auto-resurrected.
                EducationSubject deleted = await db.EducationSubjects.SingleAsync(e => e.SubjectCode == "FRENCH");
                deleted.DeletedAt = DateTime.UtcNow;
                // Inactive official row: version-gated updates skip it.
                EducationSubject inactive = await db.EducationSubjects.SingleAsync(e => e.SubjectCode == "ARABIC");
                inactive.IsActive = false;
                inactive.SeedVersion = 0;
                inactive.LabelAr = "stale";
                // Outdated active official row: version increase applies.
                EducationSubject outdated = await db.EducationSubjects.SingleAsync(e => e.SubjectCode == "ENGLISH");
                outdated.SeedVersion = 0;
                outdated.LabelAr = "stale";
                outdated.LabelFr = "Anglais (custom)";
                // Newer stored version: incoming seed is older, ignored.
                EducationSubject newer = await db.EducationSubjects.SingleAsync(e => e.SubjectCode == "GERMAN");
                newer.SeedVersion = 99;
                newer.LabelAr = "future";
                // Legacy-imported row (null source): adopted as official, active flag kept.
                EducationSubject legacy = await db.EducationSubjects.SingleAsync(e => e.SubjectCode == "ITALIAN");
                legacy.Source = null;
                legacy.SeedVersion = null;
                legacy.IsActive = false;
                legacy.LabelAr = "legacy";
                legacy.LabelFr = "Italien (custom)";
                await db.SaveChangesAsync();
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                LookupSeedResult result = await LookupSeeder.SeedAsync(db);
                Assert.Equal(0, result.Inserted);
                Assert.Equal(2, result.Updated); // outdated + legacy adoption
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                EducationSubject custom = await db.EducationSubjects
                    .IgnoreQueryFilters().SingleAsync(e => e.SubjectCode == "MATH");
                Assert.Equal(RuleSource.Custom, custom.Source);
                Assert.Equal("custom-label", custom.LabelAr);

                EducationSubject deleted = await db.EducationSubjects
                    .IgnoreQueryFilters().SingleAsync(e => e.SubjectCode == "FRENCH");
                Assert.NotNull(deleted.DeletedAt);

                EducationSubject inactive = await db.EducationSubjects
                    .IgnoreQueryFilters().SingleAsync(e => e.SubjectCode == "ARABIC");
                Assert.False(inactive.IsActive);
                Assert.Equal("stale", inactive.LabelAr);

                EducationSubject outdated = await db.EducationSubjects.SingleAsync(e => e.SubjectCode == "ENGLISH");
                Assert.Equal(LookupSeedData.SeedVersion, outdated.SeedVersion);
                Assert.Equal("اللغة الإنجليزية", outdated.LabelAr);
                Assert.Equal("Anglais (custom)", outdated.LabelFr);

                EducationSubject newer = await db.EducationSubjects.SingleAsync(e => e.SubjectCode == "GERMAN");
                Assert.Equal(99, newer.SeedVersion);
                Assert.Equal("future", newer.LabelAr);

                EducationSubject legacy = await db.EducationSubjects
                    .IgnoreQueryFilters().SingleAsync(e => e.SubjectCode == "ITALIAN");
                Assert.Equal(RuleSource.Official, legacy.Source);
                Assert.Equal(LookupSeedData.SeedVersion, legacy.SeedVersion);
                Assert.False(legacy.IsActive); // deactivate-only: adoption never reactivates
                Assert.Equal("Italien (custom)", legacy.LabelFr);
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task WildcardChecksRejectStarReferrers()
    {
        (Pencil2DbContextFactory factory, string dbPath) = CreateFactory();
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.EnsureCreatedAsync();
                // FK parents incl. '*' sentinels: with FKs satisfied, only the
                // '*' CHECKs can reject the probes below (and rule rows persist).
                db.Cycles.Add(new Cycle { Code = "primary", LabelAr = "x" });
                db.EducationLevels.Add(new EducationLevel
                {
                    LevelCode = "L1", CycleCode = "primary", LabelAr = "x",
                });
                db.EducationLevels.Add(new EducationLevel
                {
                    LevelCode = "*", CycleCode = "primary", LabelAr = "*", IsWildcard = true,
                });
                db.EducationSubjects.Add(new EducationSubject { SubjectCode = "MATH", LabelAr = "x" });
                db.StreamMasters.Add(new StreamMaster
                {
                    CycleCode = "primary", StreamCode = "*", LabelAr = "*", IsWildcard = true,
                });
                // Draft revision: published (active/closed) rows are immutable, but
                // this probe only needs a valid rule-table referrer for the
                // wildcard CHECK exemption below.
                db.RuleSets.Add(new RuleSet { Id = 1, SchoolYear = "2025-2026", Revision = 1, Reason = "seed", Status = "draft" });
                await db.SaveChangesAsync();
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                db.Sections.Add(new Section
                {
                    SectionCode = "S1", RawName = "r", NormalizedName = "n",
                    CycleCode = "primary", LevelCode = "*", SchoolYear = "2025-2026",
                });
                await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                db.Sections.Add(new Section
                {
                    SectionCode = "S2", RawName = "r", NormalizedName = "n",
                    CycleCode = "primary", LevelCode = "L1", StreamCode = "*", SchoolYear = "2025-2026",
                });
                await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                db.LevelAliases.Add(new LevelAlias
                {
                    CycleCode = "primary", RawAlias = "r", NormalizedAlias = "n", LevelCode = "*",
                });
                await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            }

            // Rule tables stay exempt: '*' rows persist fine.
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                db.CoefficientRules.Add(new CoefficientRule
                {
                    RuleSetId = 1, CycleCode = "primary", LevelCode = "*",
                    StreamCode = "*", SubjectCode = "MATH", Coefficient = 2,
                });
                await db.SaveChangesAsync();
                Assert.Equal(1, await db.CoefficientRules.CountAsync());
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task ImportTargetUpsertIsIdempotentAndPreservesCreatedAt()
    {
        (Pencil2DbContextFactory factory, string dbPath) = CreateFactory();
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.EnsureCreatedAsync();
                db.Teachers.Add(new Teacher
                {
                    Id = 9, SchoolYear = "2025-2026", FullName = "Teacher 9",
                });
                await db.SaveChangesAsync();
            }

            string[] columns = ["id", "teacher_id", "alias_name", "alias_normalized", "source", "school_year", "created_at"];
            Dictionary<string, object?> Run1Row() => new(StringComparer.Ordinal)
            {
                ["id"] = 1L,
                ["teacher_id"] = 9L,
                ["alias_name"] = "First",
                ["alias_normalized"] = "first",
                ["source"] = "import",
                ["school_year"] = "2025-2026",
                ["created_at"] = "2025-01-01T00:00:00.000Z",
            };
            Dictionary<string, object?> Run2Row() => new(StringComparer.Ordinal)
            {
                ["id"] = 1L,
                ["teacher_id"] = 9L,
                ["alias_name"] = "Second",
                ["alias_normalized"] = "second",
                ["source"] = "import",
                ["school_year"] = "2025-2026",
                ["created_at"] = "2026-06-06T00:00:00.000Z",
            };

            await using (SqliteImportTarget target = new(factory, TimeProvider.System))
            {
                await target.BeginTableAsync("teacher_aliases", columns);
                await target.WriteBatchAsync("teacher_aliases", [Run1Row()]);
                await target.CommitAsync();
            }

            await using (SqliteImportTarget target = new(factory, TimeProvider.System))
            {
                await target.BeginTableAsync("teacher_aliases", columns);
                await target.WriteBatchAsync("teacher_aliases", [Run2Row()]);
                await target.CommitAsync();
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                TeacherAlias row = await db.TeacherAliases.SingleAsync();
                Assert.Equal("Second", row.AliasName); // re-run updates the same row
                Assert.Equal("second", row.AliasNormalized);
                Assert.Equal(new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc), row.CreatedAt);
                Assert.Equal(new DateTime(2026, 6, 6, 0, 0, 0, DateTimeKind.Utc), row.UpdatedAt);
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task LegacyCyclesMigrateIntoCyclesMaster()
    {
        (Pencil2DbContextFactory factory, string dbPath) = CreateFactory();
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.EnsureCreatedAsync();
            }

            string[] columns =
                ["id", "cycle_code", "is_active", "seed_profile_version_hint", "sort_order", "created_at", "updated_at"];
            Dictionary<string, object?> Row(long id, string code, long active) => new(StringComparer.Ordinal)
            {
                ["id"] = id,
                ["cycle_code"] = code,
                ["is_active"] = active,
                ["seed_profile_version_hint"] = "v1",
                ["sort_order"] = 5L,
                ["created_at"] = "2025-01-01T00:00:00.000Z",
                ["updated_at"] = "2025-01-02T00:00:00.000Z",
            };

            await using (SqliteImportTarget target = new(factory, TimeProvider.System))
            {
                await target.BeginTableAsync("institution_cycles", columns);
                await target.WriteBatchAsync("institution_cycles", new[]
                {
                    Row(1, "secondary_qualifiant", 1),
                    Row(2, "custom_cycle", 0),
                });
                await target.CommitAsync();
                Assert.Contains("id", target.DroppedColumns["institution_cycles"]);
                Assert.Contains("seed_profile_version_hint", target.DroppedColumns["institution_cycles"]);
                Assert.True(target.NullCoercions["institution_cycles"] > 0); // label_ar backfilled
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                Assert.Equal(2, await db.Cycles.CountAsync());
                Cycle qualifiant = await db.Cycles.SingleAsync(e => e.Code == "secondary_qualifiant");
                Assert.True(qualifiant.IsActive);
                Assert.Null(qualifiant.Source); // legacy-imported, not yet adopted
                Cycle custom = await db.Cycles.SingleAsync(e => e.Code == "custom_cycle");
                Assert.False(custom.IsActive);

                LookupSeedResult result = await LookupSeeder.SeedAsync(db);
                // primary + collegial + all level/subject/stream seeds; qualifiant adopted.
                Assert.Equal(
                    LookupSeedData.Cycles.Count - 1 + LookupSeedData.Levels.Count
                        + LookupSeedData.Subjects.Count + LookupSeedData.Streams.Count,
                    result.Inserted);
                Assert.Equal(1, result.Updated);

                Assert.Equal(4, await db.Cycles.CountAsync());
                Cycle adopted = await db.Cycles.SingleAsync(e => e.Code == "secondary_qualifiant");
                Assert.Equal(RuleSource.Official, adopted.Source);
                Assert.True(adopted.IsActive);
                Cycle stillCustom = await db.Cycles.SingleAsync(e => e.Code == "custom_cycle");
                Assert.Null(stillCustom.Source); // unknown codes are preserved, never seeded over
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    private static async Task<string> DumpSeedTablesAsync(Pencil2DbContext db)
    {
        var parts = new List<string>();
        foreach (Cycle e in await db.Cycles.IgnoreQueryFilters().OrderBy(e => e.Code).ToListAsync())
        {
            parts.Add($"c|{e.Code}|{e.LabelAr}|{e.SortOrder}|{e.IsActive}|{e.Source}|{e.SeedVersion}|{e.CreatedAt:O}|{e.UpdatedAt:O}|{e.DeletedAt:O}");
        }

        foreach (EducationLevel e in await db.EducationLevels.IgnoreQueryFilters()
                     .OrderBy(e => e.CycleCode).ThenBy(e => e.LevelCode).ToListAsync())
        {
            parts.Add($"l|{e.LevelCode}|{e.CycleCode}|{e.LabelAr}|{e.SortOrder}|{e.IsActive}|{e.IsWildcard}|{e.Source}|{e.SeedVersion}|{e.CreatedAt:O}|{e.UpdatedAt:O}|{e.DeletedAt:O}");
        }

        foreach (EducationSubject e in await db.EducationSubjects.IgnoreQueryFilters().OrderBy(e => e.SubjectCode).ToListAsync())
        {
            parts.Add($"s|{e.SubjectCode}|{e.LabelAr}|{e.SortOrder}|{e.IsActive}|{e.Source}|{e.SeedVersion}|{e.CreatedAt:O}|{e.UpdatedAt:O}|{e.DeletedAt:O}");
        }

        foreach (StreamMaster e in await db.StreamMasters.IgnoreQueryFilters()
                     .OrderBy(e => e.CycleCode).ThenBy(e => e.StreamCode).ToListAsync())
        {
            parts.Add($"t|{e.CycleCode}|{e.StreamCode}|{e.LabelAr}|{e.IsActive}|{e.IsWildcard}|{e.Source}|{e.SeedVersion}|{e.CreatedAt:O}|{e.UpdatedAt:O}|{e.DeletedAt:O}");
        }

        return string.Join("\n", parts);
    }

    private static (Pencil2DbContextFactory Factory, string DbPath) CreateFactory()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), "pencil2-lookups-" + Guid.NewGuid().ToString("N") + ".db");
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
