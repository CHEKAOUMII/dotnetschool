using Microsoft.EntityFrameworkCore;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Pencil2.TestSupport;
using Xunit;

namespace Pencil2.Infrastructure.Tests.PostgreSql;

/// <summary>
/// DB-03 regression (see docs/reviews/2026-12-consolidated.md order 5 and
/// docs/reviews/2026-12-astra-integration-review.md): the grade-record
/// (سجل النقطة) revision opened in a sheet must be carried into the write
/// transaction. Two synthetic sessions open the same cell; the first save
/// commits and the second, still holding the opened revision, must receive a
/// recoverable <c>CONCURRENT_CHANGE</c> conflict and the first committed value
/// must remain. Runs only against the synthetic PostgreSQL fixture; returns
/// cleanly when no database is configured, exactly like
/// <see cref="TeacherYearCloseLateWriteDb01PostgresTests"/>.
/// </summary>
public sealed class GradeRecordConcurrencyDb03PostgresTests
{
    private const string Year = "2025/2026";
    private const string Cycle = "C";

    // Seed and edit within one clock tick to exercise the millisecond revision.
    private static readonly DateTime SeedStamp = new(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ParallelGradeSheetsCommitOnlyTheWinningBatch(bool existingCell)
    {
        await using PostgresTestEnvironment? env = await PostgresTestEnvironment.TryCreateMigratedAsync();
        if (env is null)
        {
            return;
        }

        await SeedAsync(env.Factory);
        if (existingCell)
        {
            await SeedGradeAsync(env.Factory, grade: 10);
        }

        await using Pencil2DbContext blocker = env.Factory.CreateDbContext();
        blocker.Students.AddRange(NewStudent("S2"), NewStudent("S3"));
        await blocker.SaveChangesAsync();

        async Task<bool> SaveSheetAsync(string otherStudent, int mark, string actor)
        {
            var store = new EfGradeStore(env.CreateFactory());
            GradeRecord ownCell = Cell(mark, expectAbsent: true);
            ownCell.StudentCode = otherStudent;
            GradeRecord sharedCell = Cell(mark, existingCell ? SeedStamp : null, expectAbsent: !existingCell);
            try
            {
                var writes = await store.SaveManyWithResultsAsync([ownCell, sharedCell], actor);
                Assert.Equal(2, writes.Count);
                return true;
            }
            catch (BusinessRuleException conflict) when (conflict.Code == "CONCURRENT_CHANGE")
            {
                return false;
            }
        }

        // Allow both stores to read the same baseline, then release both flushes.
        await using var transaction = await blocker.Database.BeginTransactionAsync();
        await blocker.Database.ExecuteSqlRawAsync("LOCK TABLE public.grades IN SHARE MODE");
        bool[] saved = await ConcurrentOfficeWrites.ReleaseTogetherAsync<bool>(blocker,
            [SaveSheetAsync("S2", 15, "7"), SaveSheetAsync("S3", 17, "8")]);
        Assert.Single(saved, success => success);

        await using Pencil2DbContext verify = env.Factory.CreateDbContext();
        var cells = await verify.Grades.AsNoTracking().ToDictionaryAsync(g => g.StudentCode);
        Assert.Equal(2, cells.Count);
        Assert.Equal(saved[0] ? 15 : 17, cells["S1"].Grade);
        Assert.Equal(cells["S1"].Grade, cells[saved[0] ? "S2" : "S3"].Grade);
    }

    [Fact]
    public async Task StaleSheetRevisionConflictsOnPostgreSqlAndKeepsTheFirstCommittedGrade()
    {
        await using PostgresTestEnvironment? env = await PostgresTestEnvironment.TryCreateAsync();
        if (env is null)
        {
            return;
        }

        await SeedAsync(env.Factory);
        await SeedGradeAsync(env.Factory, grade: 10);

        // Two independent sessions (factories/stores) open the same sheet cell.
        var clock = new FixedTimeProvider(new DateTimeOffset(SeedStamp));
        var sessionA = new EfGradeStore(env.CreateFactory(clock: clock));
        var sessionB = new EfGradeStore(env.CreateFactory(clock: clock));
        DateTime openedByA = await OpenedRevisionAsync(sessionA);
        DateTime openedByB = await OpenedRevisionAsync(sessionB);
        Assert.Equal(SeedStamp, openedByA);
        Assert.Equal(openedByA, openedByB);

        IReadOnlyList<Pencil2.Application.Grades.GradeWriteResult> accepted =
            await sessionA.SaveManyWithResultsAsync([Cell(grade: 15, expectedUpdatedAt: openedByA)], "7");
        Pencil2.Application.Grades.GradeWriteResult first = Assert.Single(accepted);
        Assert.NotNull(first.UpdatedAt);
        Assert.NotEqual(SeedStamp, first.UpdatedAt);

        BusinessRuleException conflict = await Assert.ThrowsAsync<BusinessRuleException>(
            () => sessionB.SaveManyWithResultsAsync(
                [Cell(grade: 17, expectedUpdatedAt: openedByB)], "8"));
        Assert.Equal("CONCURRENT_CHANGE", conflict.Code);
        Assert.Contains("جلسة أخرى", conflict.Message);

        await using Pencil2DbContext verify = env.Factory.CreateDbContext();
        GradeRecord row = Assert.Single(await verify.Grades.AsNoTracking().ToListAsync());
        Assert.Equal(15, row.Grade);
        Assert.Equal(first.UpdatedAt, row.UpdatedAt);
    }

    [Fact]
    public async Task ExpectedAbsentInsertConflictsOnPostgreSqlAfterAConcurrentInsert()
    {
        await using PostgresTestEnvironment? env = await PostgresTestEnvironment.TryCreateAsync();
        if (env is null)
        {
            return;
        }

        await SeedAsync(env.Factory);

        // Both sessions opened the sheet before any record existed for the cell.
        var sessionA = new EfGradeStore(env.CreateFactory());
        var sessionB = new EfGradeStore(env.CreateFactory());

        IReadOnlyList<Pencil2.Application.Grades.GradeWriteResult> accepted =
            await sessionA.SaveManyWithResultsAsync([Cell(grade: 14, expectAbsent: true)], "7");
        Assert.Equal(
            GradeImportChangeActions.Insert,
            Assert.Single(accepted).Action);

        BusinessRuleException conflict = await Assert.ThrowsAsync<BusinessRuleException>(
            () => sessionB.SaveManyWithResultsAsync([Cell(grade: 18, expectAbsent: true)], "8"));
        Assert.Equal("CONCURRENT_CHANGE", conflict.Code);
        Assert.Contains("تم إنشاء", conflict.Message);

        await using Pencil2DbContext verify = env.Factory.CreateDbContext();
        GradeRecord row = Assert.Single(await verify.Grades.AsNoTracking().ToListAsync());
        Assert.Equal(14, row.Grade);
    }

    private static async Task<DateTime> OpenedRevisionAsync(EfGradeStore store)
    {
        IReadOnlyList<GradeRecord> rows = await store.ListByYearAsync(Year, Cycle);
        return Assert.Single(rows).UpdatedAt;
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static GradeRecord Cell(double grade, DateTime? expectedUpdatedAt = null, bool expectAbsent = false) =>
        new()
        {
            SchoolYear = Year,
            CycleCode = Cycle,
            StudentCode = "S1",
            // PG enforces the subject FK the SQLite fixtures leave unchecked;
            // stay on the seeded catalog code.
            Subject = "MATH",
            SubjectCode = "MATH",
            Assessment = "EXAM_1",
            Grade = grade,
            Semester = "1",
            HasCellValue = true,
            ExpectedUpdatedAt = expectedUpdatedAt,
            ExpectAbsent = expectAbsent,
        };

    private static async Task SeedAsync(Pencil2DbContextFactory factory)
    {
        await using Pencil2DbContext db = factory.CreateDbContext();
        db.SchoolYears.Add(new SchoolYearRow
        {
            SchoolYear = Year,
            State = SchoolYearState.Active,
            StartDate = new DateOnly(2025, 8, 1),
            EndDate = new DateOnly(2026, 7, 31),
        });
        db.Cycles.Add(new Cycle { Code = Cycle, LabelAr = "الثانوي", IsActive = true });
        db.EducationSubjects.Add(new EducationSubject
        {
            SubjectCode = "MATH",
            LabelAr = "MATH",
            IsActive = true,
        });
        db.Students.Add(NewStudent("S1"));
        await db.SaveChangesAsync();
    }

    private static Student NewStudent(string code) => new()
    {
        Code = code,
        FullName = "تلميذ " + code,
        SchoolYear = Year,
        CycleCode = Cycle,
        Level = "1",
        SchoolName = "ثانوية اختبار",
    };

    private static async Task SeedGradeAsync(Pencil2DbContextFactory factory, double grade)
    {
        await using Pencil2DbContext db = factory.CreateDbContext();
        db.Grades.Add(new GradeRecord
        {
            SchoolYear = Year,
            CycleCode = Cycle,
            StudentCode = "S1",
            Subject = "MATH",
            SubjectCode = "MATH",
            Assessment = "EXAM_1",
            Grade = grade,
            Semester = "1",
            Section = "1AS",
            UpdatedAt = SeedStamp,
        });
        await db.SaveChangesAsync();
    }
}
