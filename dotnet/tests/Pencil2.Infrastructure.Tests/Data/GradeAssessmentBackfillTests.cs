using System.IO;
using System.Threading;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Domain.Common;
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
                    "MATH",
                    "ENGLISH",
                    "EARTH_SCIENCES",
                    "PHYSICS_CHEMISTRY");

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

    [Fact]
    public async Task BackfillSucceedsOnGuardedHistoricalAndMixedYearsWhileOrdinaryHistoricalEditsStayBlocked()
    {
        string dbPath = TempDbPath();
        const string currentYear = "2026/2027";
        const string historicalYear = "2024/2025";
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.Zero));
        var snapshot = new TestCalendarSnapshot(year => year == historicalYear);

        try
        {
            await using (Pencil2DbContext setupDb = await OpenAsync(dbPath))
            {
                await SeedLookupsAsync(setupDb, "MATHEMATIQUES (فرض 1)", "ANGLAIS", "MATH", "ENGLISH");
                setupDb.Teachers.AddRange(
                    new Pencil2.Domain.Teachers.Teacher { Id = 101, SchoolYear = historicalYear, FullName = "Teacher History" },
                    new Pencil2.Domain.Teachers.Teacher { Id = 102, SchoolYear = currentYear, FullName = "Teacher Current" });
                setupDb.Grades.AddRange(
                    new GradeRecord
                    {
                        SchoolYear = historicalYear,
                        CycleCode = CycleCode,
                        StudentCode = "HIST-1",
                        Subject = "MATHEMATIQUES (فرض 1)",
                        Semester = "1",
                        Grade = 14.5,
                        TeacherId = 101,
                        TeacherName = "Teacher History",
                    },
                    new GradeRecord
                    {
                        SchoolYear = currentYear,
                        CycleCode = CycleCode,
                        StudentCode = "CURR-1",
                        Subject = "ANGLAIS",
                        Semester = "1",
                        Grade = 16.0,
                        TeacherId = 102,
                        TeacherName = "Teacher Current",
                    });
                await setupDb.SaveChangesAsync();
            }

            await using (Pencil2DbContext guardedDb = await OpenGuardedAsync(dbPath, clock, snapshot))
            {
                GradeAssessmentBackfillResult result = await GradeAssessmentBackfill.RunAsync(guardedDb);
                Assert.Equal(2, result.Resolved);
                Assert.Equal(0, result.Unresolved);
                Assert.Equal(0, result.Collisions);
            }

            await using (Pencil2DbContext verifyDb = await OpenAsync(dbPath))
            {
                GradeRecord hist = await SingleAsync(verifyDb, "HIST-1");
                Assert.Equal("MATH", hist.SubjectCode);
                Assert.Equal("EXAM_1", hist.Assessment);
                Assert.Equal(14.5, hist.Grade);
                Assert.Equal(historicalYear, hist.SchoolYear);
                Assert.Equal(101, hist.TeacherId);
                Assert.Equal("Teacher History", hist.TeacherName);

                GradeRecord curr = await SingleAsync(verifyDb, "CURR-1");
                Assert.Equal("ENGLISH", curr.SubjectCode);
                Assert.Equal("EXAM_1", curr.Assessment);
                Assert.Equal(16.0, curr.Grade);
                Assert.Equal(currentYear, curr.SchoolYear);
                Assert.Equal(102, curr.TeacherId);
                Assert.Equal("Teacher Current", curr.TeacherName);
            }

            await using (Pencil2DbContext guardedDb = await OpenGuardedAsync(dbPath, clock, snapshot))
            {
                GradeRecord hist = await guardedDb.Grades.SingleAsync(g => g.StudentCode == "HIST-1");
                hist.Grade = 18.0;

                BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(
                    () => guardedDb.SaveChangesAsync());
                Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
            }
        }
        finally
        {
            DeleteDb(dbPath);
        }
    }

    [Fact]
    public async Task BackfillLeavesChangeTrackerUntouchedAndDoesNotFlushUnrelatedTrackedWork()
    {
        string dbPath = TempDbPath();
        try
        {
            await using (Pencil2DbContext setupDb = await OpenAsync(dbPath))
            {
                await SeedLookupsAsync(setupDb, "MATHEMATIQUES (فرض 1)", "MATH");
                setupDb.Grades.Add(Row("S-PENDING", "MATHEMATIQUES (فرض 1)"));
                await setupDb.SaveChangesAsync();
            }

            await using (Pencil2DbContext db = await OpenAsync(dbPath))
            {
                var pendingSubject = new EducationSubject
                {
                    SubjectCode = "UNSAVED_PENDING",
                    LabelAr = "مادة معلقة",
                    IsActive = true,
                };
                db.EducationSubjects.Add(pendingSubject);

                GradeAssessmentBackfillResult result = await GradeAssessmentBackfill.RunAsync(db);
                Assert.Equal(1, result.Resolved);

                Assert.Equal(EntityState.Added, db.Entry(pendingSubject).State);
                Assert.Empty(db.ChangeTracker.Entries<GradeRecord>());
            }

            await using (Pencil2DbContext freshDb = await OpenAsync(dbPath))
            {
                EducationSubject? saved = await freshDb.EducationSubjects
                    .FirstOrDefaultAsync(s => s.SubjectCode == "UNSAVED_PENDING");
                Assert.Null(saved);
            }
        }
        finally
        {
            DeleteDb(dbPath);
        }
    }

    [Fact]
    public async Task PreCancelledBackfillDoesNotWrite()
    {
        string dbPath = TempDbPath();
        try
        {
            await using (Pencil2DbContext setupDb = await OpenAsync(dbPath))
            {
                await SeedLookupsAsync(setupDb, "MATHEMATIQUES (فرض 1)");
                setupDb.Grades.Add(Row("S-CANCEL", "MATHEMATIQUES (فرض 1)"));
                await setupDb.SaveChangesAsync();
            }

            await using (Pencil2DbContext db = await OpenAsync(dbPath))
            {
                using var cts = new CancellationTokenSource();
                cts.Cancel();

                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    GradeAssessmentBackfill.RunAsync(db, cts.Token));
            }

            await using (Pencil2DbContext freshDb = await OpenAsync(dbPath))
            {
                GradeRecord row = await SingleAsync(freshDb, "S-CANCEL");
                Assert.Null(row.SubjectCode);
                Assert.Null(row.Assessment);
            }
        }
        finally
        {
            DeleteDb(dbPath);
        }
    }

    [Fact]
    public async Task BackfillJoinsOuterTransactionAndRollsBackWhenOuterTransactionRollsBack()
    {
        string dbPath = TempDbPath();
        try
        {
            await using (Pencil2DbContext setupDb = await OpenAsync(dbPath))
            {
                await SeedLookupsAsync(setupDb, "MATHEMATIQUES (فرض 1)", "MATH");
                setupDb.Grades.Add(Row("S-OUTER-TX", "MATHEMATIQUES (فرض 1)"));
                await setupDb.SaveChangesAsync();
            }

            await using (Pencil2DbContext db = await OpenAsync(dbPath))
            {
                await using var tx = await db.Database.BeginTransactionAsync();
                GradeAssessmentBackfillResult result = await GradeAssessmentBackfill.RunAsync(db);
                Assert.Equal(1, result.Resolved);

                await tx.RollbackAsync();
            }

            await using (Pencil2DbContext freshDb = await OpenAsync(dbPath))
            {
                GradeRecord row = await SingleAsync(freshDb, "S-OUTER-TX");
                Assert.Null(row.SubjectCode);
                Assert.Null(row.Assessment);
            }
        }
        finally
        {
            DeleteDb(dbPath);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedBackfillRollsBackEarlierUpdatesWithoutAbortingCallerTransaction(bool callerOwnsTransaction)
    {
        string dbPath = TempDbPath();
        try
        {
            await using (Pencil2DbContext setupDb = await OpenAsync(dbPath))
            {
                await SeedLookupsAsync(setupDb, "ANGLAIS");
                setupDb.Grades.AddRange(Row("S-FIRST", "ANGLAIS"), Row("S-SECOND", "ANGLAIS"));
                await setupDb.SaveChangesAsync();
                await setupDb.Database.ExecuteSqlRawAsync("""
                    CREATE TRIGGER fail_second_backfill_update BEFORE UPDATE OF subject_code ON grades
                    WHEN EXISTS (SELECT 1 FROM grades WHERE subject_code IS NOT NULL)
                    BEGIN SELECT RAISE(ABORT, 'backfill regression failure'); END;
                    """);
            }

            await using (Pencil2DbContext db = await OpenAsync(dbPath))
            {
                await using var outer = callerOwnsTransaction ? await db.Database.BeginTransactionAsync() : null;
                DbUpdateException failure = await Assert.ThrowsAsync<DbUpdateException>(
                    () => GradeAssessmentBackfill.RunAsync(db));
                Assert.IsType<SqliteException>(failure.InnerException);
                if (outer is not null)
                {
                    db.EducationSubjects.Add(new EducationSubject
                    {
                        SubjectCode = "CALLER-WORK", LabelAr = Subjects, IsActive = true,
                    });
                    await db.SaveChangesAsync();
                    await outer.CommitAsync();
                }
            }

            await using Pencil2DbContext verifyDb = await OpenAsync(dbPath);
            List<GradeRecord> grades = await verifyDb.Grades.AsNoTracking().ToListAsync();
            Assert.Equal(2, grades.Count);
            Assert.All(grades, grade =>
            {
                Assert.Null(grade.SubjectCode);
                Assert.Null(grade.Assessment);
            });
            Assert.Equal(callerOwnsTransaction,
                await verifyDb.EducationSubjects.AnyAsync(subject => subject.SubjectCode == "CALLER-WORK"));
        }
        finally
        {
            DeleteDb(dbPath);
        }
    }

    [Fact]
    public async Task BackfillIgnoresSoftDeletedCandidatesAndPreservesSoftDeletedState()
    {
        string dbPath = TempDbPath();
        try
        {
            await using (Pencil2DbContext setupDb = await OpenAsync(dbPath))
            {
                await SeedLookupsAsync(setupDb, "MATHEMATIQUES (فرض 1)", "MATH");
                setupDb.Grades.AddRange(
                    new GradeRecord
                    {
                        SchoolYear = Year,
                        CycleCode = CycleCode,
                        StudentCode = "S-ACTIVE",
                        Subject = "MATHEMATIQUES (فرض 1)",
                        Semester = "1",
                    },
                    new GradeRecord
                    {
                        SchoolYear = Year,
                        CycleCode = CycleCode,
                        StudentCode = "S-DELETED",
                        Subject = "MATHEMATIQUES (فرض 1)",
                        Semester = "1",
                        DeletedAt = DateTime.UtcNow,
                    });
                await setupDb.SaveChangesAsync();
            }

            await using (Pencil2DbContext db = await OpenAsync(dbPath))
            {
                GradeAssessmentBackfillResult result = await GradeAssessmentBackfill.RunAsync(db);
                Assert.Equal(1, result.Resolved);
            }

            await using (Pencil2DbContext freshDb = await OpenAsync(dbPath))
            {
                GradeRecord active = await SingleAsync(freshDb, "S-ACTIVE");
                Assert.Equal("MATH", active.SubjectCode);
                Assert.Equal("EXAM_1", active.Assessment);

                GradeRecord deleted = await freshDb.Grades.IgnoreQueryFilters()
                    .SingleAsync(g => g.StudentCode == "S-DELETED");
                Assert.Null(deleted.SubjectCode);
                Assert.Null(deleted.Assessment);
                Assert.NotNull(deleted.DeletedAt);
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

    private static async Task<Pencil2DbContext> OpenGuardedAsync(
        string dbPath, TimeProvider clock, ISchoolYearCalendarSnapshot snapshot)
    {
        var options = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite(SqliteConnectionFactory.BuildConnectionString(dbPath))
            .Options;
        var db = new Pencil2DbContext(options, clock, snapshotAccessor: () => snapshot);
        await db.Database.EnsureCreatedAsync();
        return db;
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class TestCalendarSnapshot(Func<string, bool> isClosed) : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) => isClosed(schoolYear);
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
