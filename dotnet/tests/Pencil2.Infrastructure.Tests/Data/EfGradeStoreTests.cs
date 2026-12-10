// Task 2.5: EfGradeStore new-key upserts, legacy-row adoption, cell-scoped
// writes, resolved-teacher preservation, cycle-drift failure and per-cell results.
using System.Data.Common;
using System.IO;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Pencil2.Application.Grades;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class EfGradeStoreTests
{
    private const string Year = "2025/2026";
    private const string CycleC = "C";
    private const string CycleB = "B";

    [Fact]
    public async Task GradePageNameLookupUsesOneScopedReadWithCaseInsensitiveCodes()
    {
        string dbPath = TempDbPath();
        try
        {
            await SeedAsync(dbPath);
            await using (Pencil2DbContext db = await OpenAsync(dbPath))
            {
                Student archived = await db.Students.SingleAsync(student => student.Code == "S2");
                Student deleted = await db.Students.SingleAsync(student => student.Code == "S3");
                archived.ArchivedAt = DateTime.UtcNow;
                deleted.DeletedAt = DateTime.UtcNow;
                await db.SaveChangesAsync();
            }

            var counter = new StudentSelectCounter();
            var repository = new EfStudentRepository(Factory(dbPath, counter));

            var names = await repository.ListDisplayNamesAsync(["s1", "S2", "S3", "missing"], Year, CycleC);

            Assert.Equal(("S1", "تلميذ 1"), Assert.Single(names));
            Assert.Equal(1, counter.StudentSelects);
        }
        finally
        {
            DeleteDb(dbPath);
        }
    }

    [Fact]
    public async Task InsertStampsTheOwnerAndReturnsTheInsertedCell()
    {
        string dbPath = TempDbPath();
        try
        {
            await SeedAsync(dbPath);
            var store = new EfGradeStore(Factory(dbPath));
            var record = new GradeRecord
            {
                SchoolYear = Year,
                CycleCode = CycleC,
                StudentCode = " S1 ",
                Section = "1AS",
                Subject = "MATH",
                SubjectCode = "MATH",
                Assessment = "EXAM_1",
                Grade = 15.5,
                Semester = "1",
                HasCellValue = true,
                MassarStudentId = 123456789,
                SourceFileName = "notescc.xlsx",
                SourceSha256 = "abc123",
            };

            IReadOnlyList<GradeWriteResult> results =
                await store.SaveManyWithResultsAsync([record], "7");

            GradeWriteResult result = Assert.Single(results);
            Assert.True(result.GradeId > 0);
            Assert.Equal(GradeImportChangeActions.Insert, result.Action);
            Assert.Null(result.OldGrade);
            Assert.Null(result.OldAbsence);
            Assert.Equal(15.5, result.NewGrade);
            Assert.Null(result.NewAbsence);

            await using Pencil2DbContext db = await OpenAsync(dbPath);
            GradeRecord row = Assert.Single(await db.Grades.AsNoTracking().ToListAsync());
            Assert.Equal(result.GradeId, row.Id);
            Assert.Equal("S1", row.StudentCode);
            Assert.Equal(CycleC, row.CycleCode);
            Assert.NotNull(row.StudentId);
            Assert.Equal("MATH", row.SubjectCode);
            Assert.Equal("EXAM_1", row.Assessment);
            Assert.Equal(15.5, row.Grade);
            Assert.Equal(123456789, row.MassarStudentId);
            Assert.Equal("notescc.xlsx", row.SourceFileName);
            Assert.Equal("abc123", row.SourceSha256);
            Assert.False(row.HasCellValue);
        }
        finally
        {
            DeleteDb(dbPath);
        }
    }

    [Fact]
    public async Task CellWritesClearTheOtherColumnAndKeepAResolvedTeacher()
    {
        string dbPath = TempDbPath();
        try
        {
            await SeedAsync(dbPath, db =>
            {
                db.Teachers.Add(new Pencil2.Domain.Teachers.Teacher
                {
                    Id = 42,
                    FullName = "أحمد العلمي",
                    SchoolYear = Year,
                    Subject = "MATH",
                });
                db.Grades.Add(new GradeRecord
                {
                    SchoolYear = Year,
                    CycleCode = CycleC,
                    StudentCode = "S1",
                    Subject = "MATH",
                    SubjectCode = "MATH",
                    Assessment = "EXAM_1",
                    Grade = null,
                    Absence = GradeValues.JustifiedAbsence,
                    Semester = "1",
                    Section = "1AS",
                    TeacherId = 42,
                    TeacherName = "أحمد العلمي",
                    TeacherResolution = "resolved",
                });
            });
            var store = new EfGradeStore(Factory(dbPath));

            // Mark cell: writes the mark and clears the stored justified absence.
            IReadOnlyList<GradeWriteResult> markResults = await store.SaveManyWithResultsAsync(
                [Cell("S1", grade: 14, absence: null, teacherName: "احمد العلمي")], "7");
            GradeWriteResult mark = Assert.Single(markResults);
            Assert.Equal(GradeImportChangeActions.Update, mark.Action);
            Assert.Null(mark.OldGrade);
            Assert.Equal(GradeValues.JustifiedAbsence, mark.OldAbsence);
            Assert.Equal(14, mark.NewGrade);
            Assert.Null(mark.NewAbsence);

            await using (Pencil2DbContext check = await OpenAsync(dbPath))
            {
                GradeRecord row = Assert.Single(await check.Grades.AsNoTracking().ToListAsync());
                Assert.Equal(14, row.Grade);
                Assert.Null(row.Absence);
                Assert.Equal(42, row.TeacherId);
                Assert.Equal("أحمد العلمي", row.TeacherName);
                Assert.Equal("resolved", row.TeacherResolution);
            }

            // Absence cell: clears the mark and stores the justified absence.
            IReadOnlyList<GradeWriteResult> absenceResults = await store.SaveManyWithResultsAsync(
                [Cell("S1", grade: null, absence: GradeValues.JustifiedAbsence, teacherName: null)], "7");
            GradeWriteResult absence = Assert.Single(absenceResults);
            Assert.Equal(14, absence.OldGrade);
            Assert.Null(absence.OldAbsence);
            Assert.Null(absence.NewGrade);
            Assert.Equal(GradeValues.JustifiedAbsence, absence.NewAbsence);

            await using Pencil2DbContext final = await OpenAsync(dbPath);
            GradeRecord finalRow = Assert.Single(await final.Grades.AsNoTracking().ToListAsync());
            Assert.Null(finalRow.Grade);
            Assert.Equal(GradeValues.JustifiedAbsence, finalRow.Absence);
            Assert.Equal(42, finalRow.TeacherId);
        }
        finally
        {
            DeleteDb(dbPath);
        }
    }

    [Fact]
    public async Task EnteringAManualMarkClearsTheStoredAbsence()
    {
        string dbPath = TempDbPath();
        try
        {
            await SeedAsync(dbPath, db => db.Grades.Add(new GradeRecord
            {
                SchoolYear = Year,
                CycleCode = CycleC,
                StudentCode = "S1",
                Subject = "MATH",
                SubjectCode = "MATH",
                Assessment = "EXAM_1",
                Grade = null,
                Absence = GradeValues.JustifiedAbsence,
                Semester = "1",
            }));
            var store = new EfGradeStore(Factory(dbPath));

            IReadOnlyList<GradeWriteResult> results = await store.SaveManyWithResultsAsync(
                [
                    new GradeRecord
                    {
                        SchoolYear = Year,
                        CycleCode = CycleC,
                        StudentCode = "S1",
                        Subject = "MATH",
                        SubjectCode = "MATH",
                        Assessment = "EXAM_1",
                        Grade = 12,
                        Semester = "1",
                    },
                ],
                "7");

            GradeWriteResult result = Assert.Single(results);
            Assert.Null(result.OldGrade);
            Assert.Equal(12, result.NewGrade);
            Assert.Null(result.NewAbsence);

            await using Pencil2DbContext db = await OpenAsync(dbPath);
            GradeRecord row = Assert.Single(await db.Grades.AsNoTracking().ToListAsync());
            Assert.Equal(12, row.Grade);
            Assert.Null(row.Absence);
        }
        finally
        {
            DeleteDb(dbPath);
        }
    }

    [Fact]
    public async Task AdoptsALegacySuffixRowInsteadOfInsertingADuplicate()
    {
        string dbPath = TempDbPath();
        try
        {
            await SeedAsync(dbPath, db => db.Grades.Add(new GradeRecord
            {
                SchoolYear = Year,
                CycleCode = CycleC,
                StudentCode = "S1",
                Subject = "MATHEMATIQUES (فرض 2)",
                Grade = 8,
                Semester = "1",
            }));
            var store = new EfGradeStore(Factory(dbPath));

            IReadOnlyList<GradeWriteResult> results = await store.SaveManyWithResultsAsync(
                [
                    new GradeRecord
                    {
                        SchoolYear = Year,
                        CycleCode = CycleC,
                        StudentCode = "S1",
                        Subject = "الرياضيات (فرض 2)",
                        SubjectCode = "MATH",
                        Assessment = "EXAM_2",
                        Grade = 13,
                        Semester = "1",
                        HasCellValue = true,
                    },
                ],
                "7");

            GradeWriteResult result = Assert.Single(results);
            Assert.Equal(GradeImportChangeActions.Update, result.Action);
            Assert.Equal(8, result.OldGrade);
            Assert.Equal(13, result.NewGrade);

            await using Pencil2DbContext db = await OpenAsync(dbPath);
            GradeRecord row = Assert.Single(await db.Grades.AsNoTracking().ToListAsync());
            Assert.True(row.Id > 0);
            Assert.Equal("الرياضيات (فرض 2)", row.Subject);
            Assert.Equal("MATH", row.SubjectCode);
            Assert.Equal("EXAM_2", row.Assessment);
            Assert.Equal(13, row.Grade);
        }
        finally
        {
            DeleteDb(dbPath);
        }
    }

    [Fact]
    public async Task AdoptsASoleUnsuffixedLegacyRowAsExamOne()
    {
        string dbPath = TempDbPath();
        try
        {
            await SeedAsync(dbPath, db => db.Grades.Add(new GradeRecord
            {
                SchoolYear = Year,
                CycleCode = CycleC,
                StudentCode = "S1",
                Subject = "MATHEMATIQUES",
                Grade = 9,
                Semester = "1",
            }));
            var store = new EfGradeStore(Factory(dbPath));

            IReadOnlyList<GradeWriteResult> results = await store.SaveManyWithResultsAsync(
                [Cell("S1", grade: 16, absence: null, teacherName: null, assessment: "EXAM_1")], "7");

            GradeWriteResult result = Assert.Single(results);
            Assert.Equal(GradeImportChangeActions.Update, result.Action);
            Assert.Equal(9, result.OldGrade);
            Assert.Equal(16, result.NewGrade);

            await using Pencil2DbContext db = await OpenAsync(dbPath);
            GradeRecord row = Assert.Single(await db.Grades.AsNoTracking().ToListAsync());
            Assert.Equal("MATH", row.SubjectCode);
            Assert.Equal("EXAM_1", row.Assessment);
            Assert.Equal(16, row.Grade);
        }
        finally
        {
            DeleteDb(dbPath);
        }
    }

    [Fact]
    public async Task CycleDriftFailsTheWholeWrite()
    {
        string dbPath = TempDbPath();
        try
        {
            await SeedAsync(dbPath, db => db.Grades.Add(new GradeRecord
            {
                SchoolYear = Year,
                CycleCode = CycleB,
                StudentCode = "S1",
                Subject = "MATH",
                SubjectCode = "MATH",
                Assessment = "EXAM_1",
                Grade = 10,
                Semester = "1",
            }));
            var store = new EfGradeStore(Factory(dbPath));

            InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => store.SaveManyWithResultsAsync(
                    [Cell("S1", grade: 18, absence: null, teacherName: null)], "7"));

            Assert.Contains("cycle", error.Message, StringComparison.OrdinalIgnoreCase);

            await using Pencil2DbContext db = await OpenAsync(dbPath);
            GradeRecord row = Assert.Single(await db.Grades.AsNoTracking().ToListAsync());
            Assert.Equal(10, row.Grade);
            Assert.Equal(CycleB, row.CycleCode);
        }
        finally
        {
            DeleteDb(dbPath);
        }
    }

    [Fact]
    public async Task OwnersAreResolvedByOneStudentSelect()
    {
        string dbPath = TempDbPath();
        try
        {
            await SeedAsync(dbPath);
            var counter = new StudentSelectCounter();
            var store = new EfGradeStore(Factory(dbPath, counter));

            IReadOnlyList<GradeWriteResult> results = await store.SaveManyWithResultsAsync(
                [
                    new GradeRecord
                    {
                        SchoolYear = Year,
                        CycleCode = CycleC,
                        StudentCode = "S1",
                        Subject = "MATH",
                        Grade = 11,
                        Semester = "1",
                    },
                    new GradeRecord
                    {
                        SchoolYear = Year,
                        CycleCode = CycleC,
                        StudentCode = "S2",
                        Subject = "MATH",
                        Grade = 12,
                        Semester = "1",
                    },
                    new GradeRecord
                    {
                        SchoolYear = Year,
                        CycleCode = CycleC,
                        StudentCode = "S3",
                        Subject = "MATH",
                        Grade = 13,
                        Semester = "1",
                    },
                ],
                "7");

            Assert.Equal(3, results.Count);
            Assert.Equal(1, counter.StudentSelects);
        }
        finally
        {
            DeleteDb(dbPath);
        }
    }

    [Fact]
    public async Task SaveManyReturnsOneResultPerInsertedOrUpdatedCell()
    {
        string dbPath = TempDbPath();
        try
        {
            await SeedAsync(dbPath, db => db.Grades.Add(new GradeRecord
            {
                SchoolYear = Year,
                CycleCode = CycleC,
                StudentCode = "S1",
                Subject = "MATH",
                SubjectCode = "MATH",
                Assessment = "EXAM_1",
                Grade = 10,
                Semester = "1",
            }));
            var store = new EfGradeStore(Factory(dbPath));

            IReadOnlyList<GradeWriteResult> results = await store.SaveManyWithResultsAsync(
                [
                    Cell("S1", grade: 17, absence: null, teacherName: null),
                    Cell("S2", grade: 18, absence: null, teacherName: null),
                ],
                "7");

            Assert.Equal(2, results.Count);
            GradeWriteResult updated = Assert.Single(
                results, result => result.Action == GradeImportChangeActions.Update);
            GradeWriteResult inserted = Assert.Single(
                results, result => result.Action == GradeImportChangeActions.Insert);
            Assert.Equal(10, updated.OldGrade);
            Assert.Equal(17, updated.NewGrade);
            Assert.Null(inserted.OldGrade);
            Assert.Equal(18, inserted.NewGrade);
            Assert.NotEqual(updated.GradeId, inserted.GradeId);
        }
        finally
        {
            DeleteDb(dbPath);
        }
    }

    // DB-03: a grade record (سجل النقطة) revision is the updated_at stamp seen when
    // the sheet was opened. A fixed seed stamp keeps the two-session interleaving
    // deterministic regardless of how fast the machine saves.
    private static readonly DateTime SeedStamp = new(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task StaleSheetRevisionConflictsAndKeepsTheFirstCommittedGrade()
    {
        string dbPath = TempDbPath();
        try
        {
            await SeedAsync(dbPath, db => db.Grades.Add(new GradeRecord
            {
                SchoolYear = Year,
                CycleCode = CycleC,
                StudentCode = "S1",
                Subject = "MATH",
                SubjectCode = "MATH",
                Assessment = "EXAM_1",
                Grade = 10,
                Semester = "1",
                UpdatedAt = SeedStamp,
            }));
            var store = new EfGradeStore(Factory(dbPath));

            // Session A saves first with the revision both sessions opened.
            IReadOnlyList<GradeWriteResult> accepted = await store.SaveManyWithResultsAsync(
                [Cell("S1", grade: 15, absence: null, teacherName: null, expectedUpdatedAt: SeedStamp)], "7");
            GradeWriteResult first = Assert.Single(accepted);
            Assert.NotNull(first.UpdatedAt);
            Assert.NotEqual(SeedStamp, first.UpdatedAt);

            // Session B still holds the opened-sheet revision: it must conflict,
            // not silently overwrite A's committed mark.
            BusinessRuleException conflict = await Assert.ThrowsAsync<BusinessRuleException>(
                () => store.SaveManyWithResultsAsync(
                    [Cell("S1", grade: 17, absence: null, teacherName: null, expectedUpdatedAt: SeedStamp)], "8"));
            Assert.Equal("CONCURRENT_CHANGE", conflict.Code);
            Assert.Contains("جلسة أخرى", conflict.Message);

            await using Pencil2DbContext db = await OpenAsync(dbPath);
            GradeRecord row = Assert.Single(await db.Grades.AsNoTracking().ToListAsync());
            Assert.Equal(15, row.Grade);
            Assert.Equal(first.UpdatedAt, row.UpdatedAt);
        }
        finally
        {
            DeleteDb(dbPath);
        }
    }

    [Fact]
    public async Task ExpectedAbsentInsertConflictsAfterAConcurrentInsert()
    {
        string dbPath = TempDbPath();
        try
        {
            await SeedAsync(dbPath);
            var store = new EfGradeStore(Factory(dbPath));

            // Both sessions opened the sheet before any record existed for the cell.
            IReadOnlyList<GradeWriteResult> accepted = await store.SaveManyWithResultsAsync(
                [Cell("S1", grade: 14, absence: null, teacherName: null, expectAbsent: true)], "7");
            Assert.Equal(GradeImportChangeActions.Insert, Assert.Single(accepted).Action);

            BusinessRuleException conflict = await Assert.ThrowsAsync<BusinessRuleException>(
                () => store.SaveManyWithResultsAsync(
                    [Cell("S1", grade: 18, absence: null, teacherName: null, expectAbsent: true)], "8"));
            Assert.Equal("CONCURRENT_CHANGE", conflict.Code);
            Assert.Contains("تم إنشاء", conflict.Message);

            await using Pencil2DbContext db = await OpenAsync(dbPath);
            GradeRecord row = Assert.Single(await db.Grades.AsNoTracking().ToListAsync());
            Assert.Equal(14, row.Grade);
        }
        finally
        {
            DeleteDb(dbPath);
        }
    }

    [Fact]
    public async Task ExpectedRevisionForARecordDeletedInAnotherSessionConflicts()
    {
        string dbPath = TempDbPath();
        try
        {
            await SeedAsync(dbPath, db => db.Grades.Add(new GradeRecord
            {
                SchoolYear = Year,
                CycleCode = CycleC,
                StudentCode = "S1",
                Subject = "MATH",
                SubjectCode = "MATH",
                Assessment = "EXAM_1",
                Grade = 10,
                Semester = "1",
                UpdatedAt = SeedStamp,
            }));
            await using (Pencil2DbContext db = await OpenAsync(dbPath))
            {
                db.Grades.Remove(Assert.Single(await db.Grades.ToListAsync()));
                await db.SaveChangesAsync();
            }

            var store = new EfGradeStore(Factory(dbPath));
            BusinessRuleException conflict = await Assert.ThrowsAsync<BusinessRuleException>(
                () => store.SaveManyWithResultsAsync(
                    [Cell("S1", grade: 12, absence: null, teacherName: null, expectedUpdatedAt: SeedStamp)], "7"));
            Assert.Equal("CONCURRENT_CHANGE", conflict.Code);
            Assert.Contains("تم حذف", conflict.Message);

            await using Pencil2DbContext verify = await OpenAsync(dbPath);
            Assert.Empty(await verify.Grades.AsNoTracking().ToListAsync());
        }
        finally
        {
            DeleteDb(dbPath);
        }
    }

    [Fact]
    public async Task LegacySaveWithoutExpectationRemainsAnUpsert()
    {
        string dbPath = TempDbPath();
        try
        {
            await SeedAsync(dbPath, db => db.Grades.Add(new GradeRecord
            {
                SchoolYear = Year,
                CycleCode = CycleC,
                StudentCode = "S1",
                Subject = "MATH",
                SubjectCode = "MATH",
                Assessment = "EXAM_1",
                Grade = 10,
                Semester = "1",
                UpdatedAt = SeedStamp,
            }));
            var store = new EfGradeStore(Factory(dbPath));

            // Import-style callers supply no expectation and keep upserting.
            IReadOnlyList<GradeWriteResult> results = await store.SaveManyWithResultsAsync(
                [Cell("S1", grade: 12, absence: null, teacherName: null)], "7");

            GradeWriteResult result = Assert.Single(results);
            Assert.Equal(GradeImportChangeActions.Update, result.Action);
            Assert.Equal(10, result.OldGrade);
            Assert.Equal(12, result.NewGrade);
            Assert.NotNull(result.UpdatedAt);
            Assert.NotEqual(SeedStamp, result.UpdatedAt);
        }
        finally
        {
            DeleteDb(dbPath);
        }
    }

    private static GradeRecord Cell(
        string studentCode,
        double? grade,
        string? absence,
        string? teacherName,
        string assessment = "EXAM_1",
        DateTime? expectedUpdatedAt = null,
        bool expectAbsent = false) =>
        new()
        {
            SchoolYear = Year,
            CycleCode = CycleC,
            StudentCode = studentCode,
            Subject = "الرياضيات (فرض 1)",
            SubjectCode = "MATH",
            Assessment = assessment,
            Grade = grade,
            Absence = absence,
            Semester = "1",
            TeacherName = teacherName,
            HasCellValue = true,
            ExpectedUpdatedAt = expectedUpdatedAt,
            ExpectAbsent = expectAbsent,
        };

    private static async Task SeedAsync(string dbPath, Action<Pencil2DbContext>? seed = null)
    {
        await using Pencil2DbContext db = await OpenAsync(dbPath);
        db.Cycles.AddRange(
            new Cycle { Code = CycleC, LabelAr = "الثانوي التأهيلي", IsActive = true },
            new Cycle { Code = CycleB, LabelAr = "الثانوي الإعدادي", IsActive = true });
        foreach (string subject in new[]
                 {
                     "MATH",
                     "MATHEMATIQUES",
                     "MATHEMATIQUES (فرض 2)",
                     "الرياضيات (فرض 1)",
                     "الرياضيات (فرض 2)",
                 })
        {
            db.EducationSubjects.Add(new EducationSubject
            {
                SubjectCode = subject,
                LabelAr = subject,
                IsActive = true,
            });
        }

        for (int i = 1; i <= 3; i++)
        {
            db.Students.Add(new Student
            {
                Code = $"S{i}",
                FullName = $"تلميذ {i}",
                SchoolYear = Year,
                CycleCode = CycleC,
                Level = "1",
                SchoolName = "ثانوية اختبار",
            });
        }

        seed?.Invoke(db);
        await db.SaveChangesAsync();
    }

    private static async Task<Pencil2DbContext> OpenAsync(string dbPath)
    {
        var db = new Pencil2DbContext(Options(dbPath));
        await db.Database.EnsureCreatedAsync();
        return db;
    }

    private static DbContextOptions<Pencil2DbContext> Options(
        string dbPath, DbCommandInterceptor? interceptor = null)
    {
        DbContextOptionsBuilder<Pencil2DbContext> builder = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite(SqliteConnectionFactory.BuildConnectionString(dbPath));
        if (interceptor is not null)
        {
            builder.AddInterceptors(interceptor);
        }

        return builder.Options;
    }

    private static TestFactory Factory(
        string dbPath, DbCommandInterceptor? interceptor = null)
    {
        DbContextOptions<Pencil2DbContext> options = Options(dbPath, interceptor);
        return new TestFactory(options);
    }

    private static string TempDbPath() =>
        Path.Combine(Path.GetTempPath(), $"pencil2-grade-store-{Guid.NewGuid():N}.db");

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

    private sealed class TestFactory(DbContextOptions<Pencil2DbContext> options)
        : IDbContextFactory<Pencil2DbContext>
    {
        public Pencil2DbContext CreateDbContext() => new(options);
    }

    private sealed class StudentSelectCounter : DbCommandInterceptor
    {
        public int StudentSelects { get; private set; }

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Count(command);
            return base.ReaderExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Count(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        private void Count(DbCommand command)
        {
            if (command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)
                && command.CommandText.Contains("\"students\"", StringComparison.OrdinalIgnoreCase))
            {
                StudentSelects++;
            }
        }
    }
}
