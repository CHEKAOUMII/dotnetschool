using System.IO;
using Microsoft.EntityFrameworkCore;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.Grades;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class GradeAssessmentBackfillTests
{
    private const string Year = "2025/2026";
    private const string CycleCode = "C";

    [Fact]
    public async Task BackfillResolvesAliasesAndSuffixesAndStaysIdempotent()
    {
        string dbPath = TempDbPath();
        try
        {
            await using (Pencil2DbContext db = await OpenAsync(dbPath))
            {
                await SeedLookupsAsync(
                    db,
                    "MATHEMATIQUES (فرض 2)",
                    "MATHEMATIQUES",
                    "MATHEMATIQUES (فرض 1)",
                    "LANGUE ANGLAISE",
                    "ANGLAIS",
                    "الرياضيات (الأنشطة المندمجة)",
                    "علوم الحياة والأرض (فرض ٤)",
                    "مادة مجهولة",
                    "PHYSIQUE CHIMIE",
                    "PHYSIQUE CHIMIE (فرض 1)",
                    "الفيزياء والكيمياء (الفرض الشفهي)",
                    "MATH");

                db.Grades.AddRange(
                    Row("S1", "MATHEMATIQUES (فرض 2)"),
                    Row("S2", "MATHEMATIQUES"),
                    Row("S3", "LANGUE ANGLAISE"),
                    Row("S3", "ANGLAIS"),
                    Row("S4", "الرياضيات (الأنشطة المندمجة)"),
                    Row("S5", "علوم الحياة والأرض (فرض ٤)"),
                    Row("S6", "مادة مجهولة"),
                    Row("S7", "MATHEMATIQUES (فرض 1)"),
                    Row("S8", "PHYSIQUE CHIMIE"),
                    Row("S8", "PHYSIQUE CHIMIE (فرض 1)"),
                    Row("S9", "الفيزياء والكيمياء (الفرض الشفهي)"),
                    new GradeRecord
                    {
                        SchoolYear = Year,
                        CycleCode = CycleCode,
                        StudentCode = "S7",
                        Subject = "MATH",
                        SubjectCode = "MATH",
                        Assessment = "EXAM_1",
                        Grade = 15,
                        Semester = "1",
                    });
                await db.SaveChangesAsync();
            }

            await using (Pencil2DbContext db = await OpenAsync(dbPath))
            {
                GradeAssessmentBackfillResult result = await GradeAssessmentBackfill.RunAsync(db);
                Assert.Equal(new GradeAssessmentBackfillResult(9, 1, 1), result);
            }

            await using (Pencil2DbContext db = await OpenAsync(dbPath))
            {
                GradeRecord s1 = await SingleAsync(db, "S1");
                Assert.Equal("MATH", s1.SubjectCode);
                Assert.Equal("EXAM_2", s1.Assessment);

                GradeRecord s2 = await SingleAsync(db, "S2");
                Assert.Equal("MATH", s2.SubjectCode);
                Assert.Equal("EXAM_1", s2.Assessment);

                List<GradeRecord> s3 = await RowsAsync(db, "S3");
                Assert.Equal(2, s3.Count);
                Assert.All(s3, row =>
                {
                    Assert.Equal("ENGLISH", row.SubjectCode);
                    Assert.Null(row.Assessment);
                });

                GradeRecord s4 = await SingleAsync(db, "S4");
                Assert.Equal("MATH", s4.SubjectCode);
                Assert.Equal("ACTIVITIES", s4.Assessment);

                GradeRecord s5 = await SingleAsync(db, "S5");
                Assert.Equal("EARTH_SCIENCES", s5.SubjectCode);
                Assert.Equal("EXAM_4", s5.Assessment);

                GradeRecord s6 = await SingleAsync(db, "S6");
                Assert.Null(s6.SubjectCode);
                Assert.Null(s6.Assessment);

                List<GradeRecord> s7 = await RowsAsync(db, "S7");
                Assert.Equal(2, s7.Count);
                GradeRecord existing = Assert.Single(s7, row => row.Grade == 15);
                Assert.Equal("MATH", existing.SubjectCode);
                Assert.Equal("EXAM_1", existing.Assessment);
                GradeRecord collided = Assert.Single(s7, row => row.Grade is null);
                Assert.Null(collided.SubjectCode);
                Assert.Null(collided.Assessment);

                List<GradeRecord> s8 = await RowsAsync(db, "S8");
                GradeRecord unsuffixed = Assert.Single(s8, row => !row.Subject.Contains('('));
                Assert.Equal("PHYSICS_CHEMISTRY", unsuffixed.SubjectCode);
                Assert.Null(unsuffixed.Assessment);
                GradeRecord suffixed = Assert.Single(s8, row => row.Subject.Contains('('));
                Assert.Equal("PHYSICS_CHEMISTRY", suffixed.SubjectCode);
                Assert.Equal("EXAM_1", suffixed.Assessment);

                GradeRecord s9 = await SingleAsync(db, "S9");
                Assert.Equal("PHYSICS_CHEMISTRY", s9.SubjectCode);
                Assert.Equal("ORAL", s9.Assessment);
            }

            await using (Pencil2DbContext db = await OpenAsync(dbPath))
            {
                GradeAssessmentBackfillResult second = await GradeAssessmentBackfill.RunAsync(db);
                Assert.Equal(new GradeAssessmentBackfillResult(0, 1, 1), second);
            }
        }
        finally
        {
            DeleteDb(dbPath);
        }
    }

    [Fact]
    public async Task RowsThatResolveToTheSameNewKeyAreLeftUntouched()
    {
        string dbPath = TempDbPath();
        try
        {
            await using (Pencil2DbContext db = await OpenAsync(dbPath))
            {
                await SeedLookupsAsync(db, "الرياضيات (فرض 3)", "MATHEMATIQUES (فرض 3)");
                db.Grades.AddRange(
                    Row("S20", "الرياضيات (فرض 3)"),
                    Row("S20", "MATHEMATIQUES (فرض 3)"));
                await db.SaveChangesAsync();
            }

            await using (Pencil2DbContext db = await OpenAsync(dbPath))
            {
                GradeAssessmentBackfillResult result = await GradeAssessmentBackfill.RunAsync(db);
                Assert.Equal(new GradeAssessmentBackfillResult(0, 0, 2), result);
            }

            await using (Pencil2DbContext db = await OpenAsync(dbPath))
            {
                List<GradeRecord> rows = await RowsAsync(db, "S20");
                Assert.Equal(2, rows.Count);
                Assert.All(rows, row =>
                {
                    Assert.Null(row.SubjectCode);
                    Assert.Null(row.Assessment);
                });
            }
        }
        finally
        {
            DeleteDb(dbPath);
        }
    }

    private static GradeRecord Row(string studentCode, string subject) =>
        new()
        {
            SchoolYear = Year,
            CycleCode = CycleCode,
            StudentCode = studentCode,
            Subject = subject,
            Semester = "1",
        };

    private static async Task SeedLookupsAsync(Pencil2DbContext db, params string[] subjectCodes)
    {
        db.Cycles.Add(new Cycle { Code = CycleCode, LabelAr = Cycles, IsActive = true });
        foreach (string subjectCode in subjectCodes)
        {
            db.EducationSubjects.Add(new EducationSubject
            {
                SubjectCode = subjectCode,
                LabelAr = Subjects,
                IsActive = true,
            });
        }

        await db.SaveChangesAsync();
    }

    private static async Task<GradeRecord> SingleAsync(Pencil2DbContext db, string studentCode) =>
        Assert.Single(await RowsAsync(db, studentCode));

    private static Task<List<GradeRecord>> RowsAsync(Pencil2DbContext db, string studentCode) =>
        db.Grades.AsNoTracking()
            .Where(row => row.StudentCode == studentCode)
            .OrderBy(row => row.Id)
            .ToListAsync();

    private static async Task<Pencil2DbContext> OpenAsync(string dbPath)
    {
        var options = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite(SqliteConnectionFactory.BuildConnectionString(dbPath))
            .Options;
        var db = new Pencil2DbContext(options);
        await db.Database.EnsureCreatedAsync();
        return db;
    }

    private static string TempDbPath() =>
        Path.Combine(Path.GetTempPath(), $"pencil2-grade-backfill-{Guid.NewGuid():N}.db");

    private static void DeleteDb(string dbPath)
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

    private const string Cycles = "دورة";
    private const string Subjects = "مادة";
}
