using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.Lookups;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.ImportCenter;

public sealed class StudentsCommitterTests
{
    private static async Task SeedLookupParentsAsync(Pencil2DbContext context)
    {
        // FK parents for the (section, cycle, year) rows this fixture commits.
        context.Cycles.AddRange(
            new Cycle { Code = "qualifiant", LabelAr = "qualifiant" },
            new Cycle { Code = "collegial", LabelAr = "collegial" });
        context.EducationLevels.AddRange(
            new EducationLevel { LevelCode = "1BAC", CycleCode = "qualifiant", LabelAr = "1BAC" },
            new EducationLevel { LevelCode = "1AC", CycleCode = "collegial", LabelAr = "1AC" });
        context.Sections.AddRange(
            new Section
            {
                SectionCode = "1BACSE-1", RawName = "1BACSE-1", NormalizedName = "1bacse-1",
                CycleCode = "qualifiant", LevelCode = "1BAC", SchoolYear = "2025-2026",
            },
            new Section
            {
                SectionCode = "1AC-1", RawName = "1AC-1", NormalizedName = "1ac-1",
                CycleCode = "collegial", LevelCode = "1AC", SchoolYear = "2025-2026",
            });
        await context.SaveChangesAsync();
    }

    private static void SafeDeleteDb(string dbPath)
    {
        TestDb.ClearPool(dbPath);
        string[] suffixes = ["", "-wal", "-shm", "-journal"];
        foreach (string suffix in suffixes)
        {
            string path = dbPath + suffix;
            if (File.Exists(path))
            {
                try
                {
                    File.Delete(path);
                }
                catch
                {
                    // Ignore transient lock during test teardown
                }
            }
        }
    }

    [Fact]
    public async Task StudentsCommitterInsertsStudentsAndReturnsFullySaved()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-import-{Guid.NewGuid():N}.db");
        Pencil2DbContextFactory factory = new(dbPath, () => (byte[])key.Clone(), true);

        try
        {
            using (Pencil2DbContext context = factory.CreateDbContext())
            {
                await context.Database.MigrateAsync();
                await SeedLookupParentsAsync(context);
            }

            EfStudentRepository repo = new(factory);
            StudentsCommitter committer = new(repo);

            var importContext = new ImportContext(
                SchoolYear: "2025-2026",
                InstitutionCode: "LYCEE_IBN_SINA",
                CycleCode: "qualifiant",
                ActorUserId: 1,
                InstitutionName: "ثانوية ابن سينا");

            var validRows = new List<ImportRow>
            {
                new(1, new Dictionary<string, string?>
                {
                    ["code"] = "S0001001",
                    ["first_name"] = "يوسف",
                    ["family_name"] = "بنعلي",
                    ["section"] = "1BACSE-1",
                    ["level"] = "1BAC",
                    ["gender"] = "ذكر"
                }),
                new(2, new Dictionary<string, string?>
                {
                    ["code"] = "S0001002",
                    ["first_name"] = "مريم",
                    ["family_name"] = "الفاسي",
                    ["section"] = "1BACSE-1",
                    ["level"] = "1BAC",
                    ["gender"] = "أنثى"
                })
            };

            var review = new ImportReviewReport(
                Kind: ImportKind.MassarStudents,
                FileName: "students.xlsx",
                TotalRows: 2,
                ValidRows: 2,
                Rejects: Array.Empty<RowReject>(),
                UnmappableCodes: Array.Empty<string>(),
                CanCommit: true);

            var result = await committer.CommitAsync(validRows, review, importContext);

            Assert.Equal(2, result.CommittedRows);
            Assert.Equal(0, result.SkippedRows);
            Assert.Equal(ImportSaveState.FullySaved, result.SaveState);

            var fetched = await repo.GetByCodeAsync("S0001001", "2025-2026", "qualifiant");
            Assert.NotNull(fetched);
            Assert.Equal("يوسف بنعلي", fetched.FullName);
            Assert.Equal("1BACSE-1", fetched.Section);
            // M5: the blank school_name falls back to the school's name, not its code.
            Assert.Equal("ثانوية ابن سينا", fetched.SchoolName);
        }
        finally
        {
            SafeDeleteDb(dbPath);
        }
    }

    [Fact]
    public async Task StudentsCommitterReportsPartiallySavedWhenSomeRowsAreRejected()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-partial-{Guid.NewGuid():N}.db");
        Pencil2DbContextFactory factory = new(dbPath, () => (byte[])key.Clone(), true);

        try
        {
            using (Pencil2DbContext context = factory.CreateDbContext())
            {
                await context.Database.MigrateAsync();
                await SeedLookupParentsAsync(context);
            }

            EfStudentRepository repo = new(factory);
            StudentsCommitter committer = new(repo);
            var importContext = new ImportContext("2025-2026", "LYCEE", "qualifiant", 1);

            var rows = new List<ImportRow>
            {
                new(1, new Dictionary<string, string?>
                {
                    ["code"] = "S0003001", ["first_name"] = "أمين", ["family_name"] = "العلوي",
                    ["section"] = "1BACSE-1", ["level"] = "1BAC",
                }),
            };
            var review = new ImportReviewReport(
                Kind: ImportKind.MassarStudents,
                FileName: "students.xlsx",
                TotalRows: 2,
                ValidRows: 1,
                Rejects: [new RowReject(2, "INVALID_ROW", "bad row")],
                UnmappableCodes: Array.Empty<string>(),
                CanCommit: true);

            var result = await committer.CommitAsync(rows, review, importContext);

            Assert.Equal(1, result.CommittedRows);
            Assert.Equal(ImportSaveState.PartiallySaved, result.SaveState);
        }
        finally
        {
            SafeDeleteDb(dbPath);
        }
    }

    [Fact]
    public async Task StudentsCommitterRejectsRowsWhoseCodeNormalizesToEmpty()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-emptycode-{Guid.NewGuid():N}.db");
        Pencil2DbContextFactory factory = new(dbPath, () => (byte[])key.Clone(), true);

        try
        {
            using (Pencil2DbContext context = factory.CreateDbContext())
            {
                await context.Database.MigrateAsync();
                await SeedLookupParentsAsync(context);
            }

            EfStudentRepository repo = new(factory);
            StudentsCommitter committer = new(repo);
            var importContext = new ImportContext("2025-2026", "LYCEE", "qualifiant", 1);

            var rows = new List<ImportRow>
            {
                new(1, new Dictionary<string, string?>
                {
                    ["code"] = "S0004001", ["first_name"] = "أمين", ["family_name"] = "العلوي",
                    ["section"] = "1BACSE-1", ["level"] = "1BAC",
                }),
                new(2, new Dictionary<string, string?>
                {
                    ["code"] = "''", ["first_name"] = "بلا", ["family_name"] = "رمز",
                    ["section"] = "1BACSE-1", ["level"] = "1BAC",
                }),
            };
            var review = new ImportReviewReport(
                ImportKind.MassarStudents, "students.xlsx", 2, 2,
                Array.Empty<RowReject>(), Array.Empty<string>(), true);

            ImportCommitResult result = await committer.CommitAsync(rows, review, importContext);

            Assert.Equal(1, result.CommittedRows);
            Assert.Equal(ImportSaveState.PartiallySaved, result.SaveState);
            RowReject reject = Assert.Single(result.Rejects, r => r.Code == "CODE_REQUIRED");
            Assert.Equal(2, reject.RowNumber);
            Assert.Equal(1, await repo.CountTotalAsync("2025-2026", "qualifiant"));
        }
        finally
        {
            SafeDeleteDb(dbPath);
        }
    }

    [Fact]
    public async Task StudentsCommitterCreatesMissingSections()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-nosections-{Guid.NewGuid():N}.db");
        Pencil2DbContextFactory factory = new(dbPath, () => (byte[])key.Clone(), true);

        try
        {
            using (Pencil2DbContext context = factory.CreateDbContext())
            {
                await context.Database.MigrateAsync();
                context.Cycles.Add(new Cycle { Code = "qualifiant", LabelAr = "qualifiant" });
                context.EducationLevels.Add(
                    new EducationLevel { LevelCode = "TCS", CycleCode = "qualifiant", LabelAr = "TCS" });
                await context.SaveChangesAsync();
            }

            EfStudentRepository repo = new(factory);
            StudentsCommitter committer = new(repo);
            var importContext = new ImportContext("2026/2027", "LYCEE", "qualifiant", 1);

            var rows = new List<ImportRow>
            {
                new(1, new Dictionary<string, string?>
                {
                    ["code"] = "S0002001", ["first_name"] = "أمين", ["family_name"] = "العلوي",
                    ["section"] = "TCSF-1", ["level"] = "TC",
                }),
                new(2, new Dictionary<string, string?>
                {
                    ["code"] = "S0002002", ["first_name"] = "سلمى", ["family_name"] = "الإدريسي",
                    ["section"] = "TCSF-1", ["level"] = "غير معروف",
                }),
            };
            var review = new ImportReviewReport(
                ImportKind.MassarStudents, "students.xlsx", 2, 2,
                Array.Empty<RowReject>(), Array.Empty<string>(), true);

            var result = await committer.CommitAsync(rows, review, importContext);

            Assert.Equal(2, result.CommittedRows);
            using Pencil2DbContext verify = factory.CreateDbContext();
            Section section = await verify.Sections.SingleAsync(s => s.SectionCode == "TCSF-1");
            Assert.Equal("qualifiant", section.CycleCode);
            Assert.Equal("2026/2027", section.SchoolYear);
            Assert.Equal("TCSF", section.LevelCode);
            Assert.Equal(2, await repo.CountTotalAsync("2026/2027", "qualifiant"));

            // Re-importing must not duplicate the section.
            await committer.CommitAsync(rows, review, importContext);
            Assert.Equal(1, await verify.Sections.CountAsync(s => s.SectionCode == "TCSF-1"));
        }
        finally
        {
            SafeDeleteDb(dbPath);
        }
    }

    [Fact]
    public async Task StudentsCommitterReportsCrossCycleSkipped()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-crosscycle-{Guid.NewGuid():N}.db");
        Pencil2DbContextFactory factory = new(dbPath, () => (byte[])key.Clone(), true);

        try
        {
            using (Pencil2DbContext context = factory.CreateDbContext())
            {
                await context.Database.MigrateAsync();
                await SeedLookupParentsAsync(context);
            }

            EfStudentRepository repo = new(factory);

            // Pre-insert student in cycle "qualifiant"
            await repo.InsertAsync(new Student
            {
                Code = "CROSS001",
                FullName = "طالب في التأهيلي",
                SchoolYear = "2025-2026",
                CycleCode = "qualifiant",
                Level = "1BAC"
            });

            StudentsCommitter committer = new(repo);

            // Try to import same student code under cycle "collegial"
            var importContext = new ImportContext(
                SchoolYear: "2025-2026",
                InstitutionCode: "COLLEGE_AL_MANSAR",
                CycleCode: "collegial",
                ActorUserId: 1);

            var validRows = new List<ImportRow>
            {
                new(1, new Dictionary<string, string?>
                {
                    ["code"] = "CROSS001",
                    ["first_name"] = "طالب",
                    ["family_name"] = "التأهيلي",
                    ["section"] = "1AC-1",
                    ["level"] = "1AC"
                })
            };

            var review = new ImportReviewReport(
                Kind: ImportKind.MassarStudents,
                FileName: "students.xlsx",
                TotalRows: 1,
                ValidRows: 1,
                Rejects: Array.Empty<RowReject>(),
                UnmappableCodes: Array.Empty<string>(),
                CanCommit: true);

            var result = await committer.CommitAsync(validRows, review, importContext);

            // Should skip the cross-cycle student to preserve cycle isolation
            Assert.Equal(0, result.CommittedRows);
            Assert.Equal(1, result.SkippedRows);
            RowReject mismatch = Assert.Single(result.Rejects, r => r.Code == "CYCLE_MISMATCH");
            Assert.Equal(1, mismatch.RowNumber);
        }
        finally
        {
            SafeDeleteDb(dbPath);
        }
    }

    [Fact]
    public async Task StudentsCommitterResolvesArtsAndHumanitiesAndUpgradesCoarseSections()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-bacsh-{Guid.NewGuid():N}.db");
        Pencil2DbContextFactory factory = new(dbPath, () => (byte[])key.Clone(), true);

        try
        {
            using (Pencil2DbContext context = factory.CreateDbContext())
            {
                await context.Database.MigrateAsync();
                context.Cycles.Add(new Cycle { Code = CycleCodes.Qualifiant, LabelAr = "الثانوي التأهيلي" });
                context.EducationLevels.AddRange(
                    new EducationLevel { LevelCode = "1BAC", CycleCode = CycleCodes.Qualifiant, LabelAr = "الأولى باكالوريا", Source = RuleSource.Official },
                    new EducationLevel { LevelCode = "2BAC", CycleCode = CycleCodes.Qualifiant, LabelAr = "الثانية باكالوريا", Source = RuleSource.Official });
                // Simulate a section imported before the fix with coarse 1BAC level_code.
                context.Sections.Add(new Section
                {
                    SectionCode = "1BACSH-1",
                    RawName = "1BACSH-1",
                    NormalizedName = "1bacsh-1",
                    CycleCode = CycleCodes.Qualifiant,
                    LevelCode = "1BAC",
                    SchoolYear = "2026/2027",
                });
                await context.SaveChangesAsync();
            }

            EfStudentRepository repo = new(factory);
            StudentsCommitter committer = new(repo);
            var importContext = new ImportContext("2026/2027", "LYCEE", CycleCodes.Qualifiant, 1);

            var rows = new List<ImportRow>
            {
                new(1, new Dictionary<string, string?>
                {
                    ["code"] = "G139518292", ["first_name"] = "اسماعيل", ["family_name"] = "بوحجرى",
                    ["section"] = "1BACSH-1", ["level"] = "1BACSH-1",
                }),
                new(2, new Dictionary<string, string?>
                {
                    ["code"] = "G139518293", ["first_name"] = "سلمى", ["family_name"] = "المريني",
                    ["section"] = "2BACSH-2", ["level"] = "2BACSH-2",
                }),
            };
            var review = new ImportReviewReport(
                ImportKind.MassarStudents, "students.xlsx", 2, 2,
                Array.Empty<RowReject>(), Array.Empty<string>(), true);

            ImportCommitResult result = await committer.CommitAsync(rows, review, importContext);

            Assert.Equal(2, result.CommittedRows);
            using Pencil2DbContext verify = factory.CreateDbContext();
            Section sec1 = await verify.Sections.SingleAsync(s => s.SectionCode == "1BACSH-1");
            Section sec2 = await verify.Sections.SingleAsync(s => s.SectionCode == "2BACSH-2");
            Assert.Equal("1BACSH", sec1.LevelCode);
            Assert.Equal("2BACSH", sec2.LevelCode);

            Student? s1 = await repo.GetByCodeAsync("G139518292", "2026/2027", CycleCodes.Qualifiant);
            Student? s2 = await repo.GetByCodeAsync("G139518293", "2026/2027", CycleCodes.Qualifiant);
            Assert.Equal("الأولى باكالوريا آداب وعلوم إنسانية", s1?.Level);
            Assert.Equal("الثانية باكالوريا آداب وعلوم إنسانية", s2?.Level);
        }
        finally
        {
            SafeDeleteDb(dbPath);
        }
    }

    [Fact]
    public async Task QualifiantSectionLevelBackfillUpgradesCurrentYearCoarseSectionsOnly()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-backfill-{Guid.NewGuid():N}.db");
        Pencil2DbContextFactory factory = new(dbPath, () => (byte[])key.Clone(), true);

        try
        {
            using (Pencil2DbContext context = factory.CreateDbContext())
            {
                await context.Database.MigrateAsync();
                context.Cycles.Add(new Cycle { Code = CycleCodes.Qualifiant, LabelAr = "الثانوي التأهيلي" });
                context.EducationLevels.AddRange(
                    new EducationLevel { LevelCode = "1BAC", CycleCode = CycleCodes.Qualifiant, LabelAr = "الأولى باكالوريا", Source = RuleSource.Official },
                    new EducationLevel { LevelCode = "2BAC", CycleCode = CycleCodes.Qualifiant, LabelAr = "الثانية باكالوريا", Source = RuleSource.Official });
                context.Sections.AddRange(
                    new Section
                    {
                        SectionCode = "1BACSH-1", RawName = "1BACSH-1", NormalizedName = "1bacsh-1",
                        CycleCode = CycleCodes.Qualifiant, LevelCode = "1BAC", SchoolYear = "2026/2027",
                    },
                    new Section
                    {
                        SectionCode = "2BACSH-1", RawName = "2BACSH-1", NormalizedName = "2bacsh-1",
                        CycleCode = CycleCodes.Qualifiant, LevelCode = "2BAC", SchoolYear = "2026/2027",
                    },
                    new Section
                    {
                        SectionCode = "1BACSH-1", RawName = "1BACSH-1", NormalizedName = "1bacsh-1",
                        CycleCode = CycleCodes.Qualifiant, LevelCode = "1BAC", SchoolYear = "2024/2025",
                    });
                context.Students.AddRange(
                    new Student
                    {
                        Code = "S1", FullName = "تلميذ 1", SchoolYear = "2026/2027",
                        CycleCode = CycleCodes.Qualifiant, Section = "1BACSH-1", Level = "الأولى باكالوريا",
                    },
                    new Student
                    {
                        Code = "S2", FullName = "تلميذ 2", SchoolYear = "2026/2027",
                        CycleCode = CycleCodes.Qualifiant, Section = "2BACSH-1", Level = "الثانية باكالوريا",
                    },
                    new Student
                    {
                        Code = "S3", FullName = "تلميذ 3", SchoolYear = "2024/2025",
                        CycleCode = CycleCodes.Qualifiant, Section = "1BACSH-1", Level = "الأولى باكالوريا",
                    });
                await context.SaveChangesAsync();
            }

            using (Pencil2DbContext db = factory.CreateDbContext())
            {
                int updated = await QualifiantSectionLevelBackfill.RunAsync(db, "2026/2027");
                Assert.Equal(2, updated);
            }

            using Pencil2DbContext verify = factory.CreateDbContext();
            Section current1 = await verify.Sections.SingleAsync(s => s.SectionCode == "1BACSH-1" && s.SchoolYear == "2026/2027");
            Section current2 = await verify.Sections.SingleAsync(s => s.SectionCode == "2BACSH-1" && s.SchoolYear == "2026/2027");
            Section historical = await verify.Sections.SingleAsync(s => s.SectionCode == "1BACSH-1" && s.SchoolYear == "2024/2025");
            Assert.Equal("1BACSH", current1.LevelCode);
            Assert.Equal("2BACSH", current2.LevelCode);
            Assert.Equal("1BAC", historical.LevelCode);

            Student st1 = await verify.Students.SingleAsync(s => s.Code == "S1");
            Student st2 = await verify.Students.SingleAsync(s => s.Code == "S2");
            Student st3 = await verify.Students.SingleAsync(s => s.Code == "S3");
            Assert.Equal("الأولى باكالوريا آداب وعلوم إنسانية", st1.Level);
            Assert.Equal("الثانية باكالوريا آداب وعلوم إنسانية", st2.Level);
            Assert.Equal("الأولى باكالوريا", st3.Level);
        }
        finally
        {
            SafeDeleteDb(dbPath);
        }
    }
}
