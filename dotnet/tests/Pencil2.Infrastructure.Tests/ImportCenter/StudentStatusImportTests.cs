using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Importing;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.ImportCenter.Readers;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.ImportCenter;

public sealed class StudentStatusImportTests
{
    private const string Year = "2026/2027";
    private const string CycleCode = "collegial";

    [Fact]
    public async Task TwoColumnWorkbookImportsThroughPreviewAndCommit()
    {
        await using Harness harness = await Harness.CreateAsync();
        string path = harness.CreateWorkbook(["T000000001", "منقطع"]);
        var actor = new TestActor();
        var clock = new TestClock();
        var guard = new AcademicWriteGuard(actor, () => PermissiveSchoolYearCalendarSnapshot.Instance, clock);
        ImportPipeline pipeline = harness.CreatePipeline(actor, guard, clock);

        ImportPreview preview = await pipeline.PreviewAsync(ImportKind.StudentStatus, path, Harness.Context());
        Assert.True(preview.CanCommit, preview.Failure?.Code);
        Assert.NotNull(preview.Token);

        var (result, failure) = await pipeline.CommitAsync(preview.Token);
        Assert.Null(failure);
        Assert.Equal(1, result?.CommittedRows);
        Assert.Equal(StudentStatus.Dropout, await harness.StatusOfAsync("T000000001"));
    }

    [Fact]
    public async Task ForeignCycleStudentIsDistinguishedFromUnknownStudent()
    {
        await using Harness harness = await Harness.CreateAsync();
        IReadOnlyList<ImportRow> rows = await harness.ReadRowsAsync(
            ["T000000001", "منقطع"],
            ["T000000003", "منقطع"],
            ["T999999999", "منقطع"]);

        ImportReviewReport review = await harness.Validator.ValidateAsync(rows, "status.xlsx", Harness.Context());

        Assert.Equal(1, review.ValidRows);
        Assert.Equal(2, review.Rejects.Count);
        Assert.Equal(ImportErrorCodes.ForeignCycle, review.Rejects.Single(reject => reject.RowNumber == rows[1].RowNumber).Code);
        Assert.Equal(ImportErrorCodes.UnknownStudentCodes, review.Rejects.Single(reject => reject.RowNumber == rows[2].RowNumber).Code);
        Assert.Equal(["T999999999"], review.UnmappableCodes);
    }

    [Fact]
    public async Task EquivalentDuplicateStatusWarnsAndAppliesOnce()
    {
        await using Harness harness = await Harness.CreateAsync();
        IReadOnlyList<ImportRow> rows = await harness.ReadRowsAsync(
            ["T000000001", "منقطع"],
            ["T000000001", "dropout"]);

        ImportReviewReport review = await harness.Validator.ValidateAsync(rows, "status.xlsx", Harness.Context());

        Assert.Empty(review.Rejects);
        Assert.Equal("DUPLICATE_STUDENT_STATUS", Assert.Single(review.Warnings).Code);
        Assert.True(review.CanCommit);
        ImportCommitResult result = await harness.Committer.CommitAsync(rows, review, Harness.Context());
        Assert.Equal(1, result.CommittedRows);
        Assert.Equal(StudentStatus.Dropout, await harness.StatusOfAsync("T000000001"));
    }

    [Fact]
    public async Task ConflictingDuplicateStatusIsRejected()
    {
        await using Harness harness = await Harness.CreateAsync();
        IReadOnlyList<ImportRow> rows = await harness.ReadRowsAsync(
            ["T000000001", "منقطع"],
            ["T000000001", "مفصول"]);

        ImportReviewReport review = await harness.Validator.ValidateAsync(rows, "status.xlsx", Harness.Context());

        Assert.Equal(1, review.ValidRows);
        Assert.Equal("CONFLICTING_STUDENT_STATUS", Assert.Single(review.Rejects).Code);
        Assert.False(review.CanCommit);
    }

    [Fact]
    public async Task CommitIsNoOpOnlyWhenStoredStatusesAlreadyMatch()
    {
        await using Harness harness = await Harness.CreateAsync();

        // T000000002 is already a dropout: rewriting it must not be reported
        // as committed work, and the attempt classifies as NoOp.
        IReadOnlyList<ImportRow> alreadyApplied = await harness.ReadRowsAsync(["T000000002", "منقطع"]);
        var (_, noOp) = await harness.ValidateAndCommitAsync(alreadyApplied);
        Assert.True(noOp.IsNoOp);
        Assert.Equal(0, noOp.CommittedRows);
        Assert.Equal(ImportSaveState.NoneSaved, noOp.SaveState);
        Assert.Equal(ImportBatchStatus.NoOp,
            ImportBatchOutcomes.FromResult(noOp, DateTime.UtcNow).Status);

        // A real change commits once; repeating the same file is then a NoOp.
        IReadOnlyList<ImportRow> change = await harness.ReadRowsAsync(["T000000001", "منقطع"]);
        var (_, applied) = await harness.ValidateAndCommitAsync(change);
        Assert.Equal(1, applied.CommittedRows);
        Assert.False(applied.IsNoOp);
        Assert.Equal(StudentStatus.Dropout, await harness.StatusOfAsync("T000000001"));

        var (_, repeat) = await harness.ValidateAndCommitAsync(change);
        Assert.True(repeat.IsNoOp);
    }

    private sealed class Harness : IAsyncDisposable
    {
        private Harness(ImportBatchTestDatabase database, EfStudentRepository students)
        {
            Database = database;
            Validator = new StudentStatusValidator(students);
            Committer = new StudentStatusCommitter(students);
        }

        private ImportBatchTestDatabase Database { get; }
        public StudentStatusValidator Validator { get; }
        public StudentStatusCommitter Committer { get; }

        public static async Task<Harness> CreateAsync()
        {
            ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
            await using (var setup = database.Open())
            {
                setup.Cycles.Add(new Cycle { Code = CycleCode, LabelAr = "الثانوي الإعدادي" });
                setup.Students.Add(Student("T000000001", CycleCode, StudentStatus.Active));
                setup.Students.Add(Student("T000000002", CycleCode, StudentStatus.Dropout));
                setup.Students.Add(Student("T000000003", "qualifiant", StudentStatus.Active));
                await setup.SaveChangesAsync();
            }

            return new Harness(database, new EfStudentRepository(database.Factory, ambient: database.Scope));
        }

        private static Student Student(string code, string cycle, StudentStatus status) => new()
        {
            Code = code, FullName = "تلميذ تجريبي", CycleCode = cycle, SchoolYear = Year, Status = status,
        };

        public static ImportContext Context() => new(Year, "", CycleCode, 7);

        public ImportPipeline CreatePipeline(IActorProvider actor, IAcademicWriteGuard guard, TimeProvider clock) =>
            new([new XlsxReader()], [Validator], [Committer], actor, null, Database.AuditSink,
                Database.Unit, guard: guard, batchStore: Database.BatchStore, clock: clock);

        public Task<IReadOnlyList<ImportRow>> ReadRowsAsync(params string[][] dataRows) =>
            new XlsxReader().ReadAsync(CreateWorkbook(dataRows), ImportKind.StudentStatus);

        public string CreateWorkbook(params string[][] dataRows)
        {
            string path = Path.Combine(Database.DirectoryPath, $"{Guid.NewGuid():N}.xlsx");
            using (var workbook = new XLWorkbook())
            {
                IXLWorksheet sheet = workbook.AddWorksheet("Sheet1");
                sheet.Cell(1, 1).Value = "رمز";
                sheet.Cell(1, 2).Value = "الحالة";
                int row = 2;
                foreach (string[] data in dataRows)
                {
                    sheet.Cell(row, 1).InsertData(new[] { data });
                    row++;
                }
                workbook.SaveAs(path);
            }

            return path;
        }

        public async Task<(ImportReviewReport Review, ImportCommitResult Result)> ValidateAndCommitAsync(
            IReadOnlyList<ImportRow> rows)
        {
            ImportReviewReport review = await Validator.ValidateAsync(rows, "status.xlsx", Context());
            var invalid = review.Rejects
                .Where(reject => reject.RowNumber > 0 && reject.Field is null)
                .Select(reject => reject.RowNumber)
                .ToHashSet();
            IReadOnlyList<ImportRow> valid = rows.Where(row => !invalid.Contains(row.RowNumber)).ToList();
            ImportCommitResult result = await Committer.CommitAsync(valid, review, Context());
            return (review, result);
        }

        public async Task<StudentStatus> StatusOfAsync(string code)
        {
            await using var setup = Database.Open();
            return (await setup.Students.SingleAsync(student => student.Code == code)).Status;
        }

        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }

    private sealed class TestActor : IActorProvider
    {
        public ActorContext Current { get; } = new(7, CycleCode, new HashSet<string> { Roles.Directeur });
    }

    private sealed class TestClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
    }
}
