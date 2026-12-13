// Task 7 end-to-end tests over SQLite: the grade committer writes grades, the
// import batch and the per-cell ledger in one transaction; the pipeline adds the
// Grade audit row to that transaction; and undo deletes inserts/restores updates
// while keeping the ledger.
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.NotesCc;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.ImportCenter;

public sealed class GradeImportCommitTests
{
    private const string Year = "2025/2026";
    private const string SchoolCode = "S001";
    private const string SubjectLabel = "الرياضيات";
    private const string Exam1 = "الفرض الأول";
    private const string Exam2 = "الفرض الثاني";
    private const string FileName = "grades.xlsx";

    private static readonly ActorContext Admin =
        new(1, CycleCodes.Collegial, new HashSet<string> { Roles.Directeur });

    private sealed class TestClock : TimeProvider
    {
        public static readonly TestClock Instance = new();
        public override DateTimeOffset GetUtcNow() => new(2025, 10, 15, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class StubActorProvider(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    private sealed class FixedGradesValidator(GradeDiff diff) : IImportValidator
    {
        public ImportKind Kind => ImportKind.Grades;

        public Task<ImportReviewReport> ValidateAsync(
            IReadOnlyList<ImportRow> rows,
            string fileName,
            ImportContext context,
            CancellationToken ct = default) =>
            Task.FromResult(new ImportReviewReport(
                ImportKind.Grades,
                fileName,
                rows.Count,
                rows.Count,
                Array.Empty<RowReject>(),
                Array.Empty<string>(),
                CanCommit: diff.New + diff.Changed > 0)
            {
                Diff = diff,
            });
    }

    private sealed class ThrowingAuditSink : IImportAuditSink
    {
        public Task RecordCommittedAsync(
            ImportCommitResult result, ImportContext context, CancellationToken ct = default) =>
            throw new InvalidOperationException("audit insert failed");
    }

    private sealed class Harness : IAsyncDisposable
    {
        private readonly string _dbPath;
        private readonly TestFactory _factory;
        private readonly AmbientDbScope _scope;

        private Harness(string dbPath)
        {
            _dbPath = dbPath;
            _factory = new TestFactory(Options(dbPath));
            _scope = new AmbientDbScope(_factory);
            Unit = new EfUnitOfWork(_scope);
            Grades = new EfGradeStore(_factory, _scope);
            ImportStore = new EfGradeImportStore(_factory, _scope);
            Audit = new EfImportAuditSink(_factory, TestClock.Instance, _scope);
            Committer = new GradesCommitter(
                new GradeService(Grades, new StubActorProvider(Admin), clock: TestClock.Instance),
                ImportStore,
                Unit,
                TestClock.Instance);
            Undo = new GradeImportUndoService(
                ImportStore, new StubActorProvider(Admin), Unit, TestClock.Instance);
        }

        public EfUnitOfWork Unit { get; }
        public EfGradeStore Grades { get; }
        public EfGradeImportStore ImportStore { get; }
        public EfImportAuditSink Audit { get; }
        public GradesCommitter Committer { get; }
        public GradeImportUndoService Undo { get; }

        public static async Task<Harness> CreateAsync(bool withStoredMark = false)
        {
            string dbPath = TempDbPath();
            var harness = new Harness(dbPath);
            try
            {
                await harness.SeedAsync(withStoredMark);
                return harness;
            }
            catch
            {
                await harness.DisposeAsync();
                throw;
            }
        }

        public ImportPipeline Pipeline(IImportAuditSink auditSink, GradeDiff diff) =>
            new(
                Array.Empty<IImportReader>(),
                [new FixedGradesValidator(diff)],
                [Committer],
                new StubActorProvider(Admin),
                auditSink: auditSink,
                unitOfWork: Unit,
                clock: TestClock.Instance);

        public static ImportStageToken Stage(ImportPipeline pipeline, GradeDiff diff, params ImportRow[] rows) =>
            pipeline.RegisterStageForTesting(
                ImportKind.Grades,
                FileName,
                rows,
                new ImportReviewReport(
                    ImportKind.Grades,
                    FileName,
                    rows.Length,
                    rows.Length,
                    Array.Empty<RowReject>(),
                    Array.Empty<string>(),
                    CanCommit: diff.New + diff.Changed > 0)
                {
                    Diff = diff,
                },
                new ImportContext(Year, SchoolCode, CycleCodes.Collegial, 1),
                Metadata());

        public async Task<Pencil2DbContext> OpenAsync() => await Harness.OpenAsync(_dbPath);

        public async ValueTask DisposeAsync()
        {
            TestDb.ClearPool(_dbPath);
            await Task.Yield();
            foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
            {
                string path = _dbPath + suffix;
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
        }

        private async Task SeedAsync(bool withStoredMark)
        {
            await using Pencil2DbContext db = await OpenAsync();
            db.Cycles.Add(new Cycle
            {
                Code = CycleCodes.Collegial,
                LabelAr = "الثانوي الإعدادي",
                IsActive = true,
            });
            db.EducationSubjects.Add(new EducationSubject
            {
                SubjectCode = "MATH",
                LabelAr = SubjectLabel,
                IsActive = true,
            });
            AddStudent(db, "S1");
            AddStudent(db, "S2");

            if (withStoredMark)
            {
                db.EducationSubjects.Add(new EducationSubject
                {
                    SubjectCode = $"{SubjectLabel} (فرض 1)",
                    LabelAr = $"{SubjectLabel} (فرض 1)",
                    IsActive = true,
                });
                db.Grades.Add(new GradeRecord
                {
                    SchoolYear = Year,
                    CycleCode = CycleCodes.Collegial,
                    StudentCode = "S1",
                    Section = "1/1",
                    Subject = $"{SubjectLabel} (فرض 1)",
                    SubjectCode = "MATH",
                    Assessment = "EXAM_1",
                    Grade = 12,
                    Semester = "1",
                });
            }

            await db.SaveChangesAsync();
        }

        private static void AddStudent(Pencil2DbContext db, string code) =>
            db.Students.Add(new Student
            {
                Code = code,
                FullName = $"تلميذ {code}",
                SchoolYear = Year,
                CycleCode = CycleCodes.Collegial,
                Level = "1",
                SchoolName = "ثانوية اختبار",
            });

        private static async Task<Pencil2DbContext> OpenAsync(string dbPath)
        {
            var db = new Pencil2DbContext(Options(dbPath));
            await db.Database.EnsureCreatedAsync();
            return db;
        }

        private static DbContextOptions<Pencil2DbContext> Options(string dbPath) =>
            new DbContextOptionsBuilder<Pencil2DbContext>()
                .UseSqlite(SqliteConnectionFactory.BuildConnectionString(dbPath))
                .Options;
    }

    private sealed class TestFactory(DbContextOptions<Pencil2DbContext> options)
        : IDbContextFactory<Pencil2DbContext>
    {
        public Pencil2DbContext CreateDbContext() => new(options);
    }

    private static Dictionary<string, string?> Metadata() =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            [NotesCcMetadataKeys.SubjectCode] = "#0019#",
            [NotesCcMetadataKeys.SubjectLabel] = SubjectLabel,
            [NotesCcMetadataKeys.Session] = "الدورة الأولى",
            [NotesCcMetadataKeys.Section] = "1/1",
        };

    private static ImportRow Row(int rowNumber, string code, string massarId) =>
        new(rowNumber, new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["code"] = code,
            ["massar_id"] = massarId,
        });

    private static GradeChange Change(
        int rowNumber,
        string code,
        string assessment,
        double? newGrade,
        double? oldGrade = null) =>
        new(
            rowNumber,
            code,
            $"تلميذ {code}",
            assessment,
            oldGrade,
            null,
            newGrade,
            null);

    private static GradeDiff InsertDiff(string code = "S1", string assessment = Exam1, double mark = 14) =>
        new(
            "1/1 · الرياضيات · الدورة الأولى · 2025/2026 · الثانوي الإعدادي",
            [assessment],
            New: 1,
            Changed: 0,
            Unchanged: 0,
            Kept: 0,
            RejectedCells: 0,
            [Change(18, code, assessment, mark)]);

    private static GradeDiff UpdateDiff(double oldMark = 12, double newMark = 16) =>
        new(
            "1/1 · الرياضيات · الدورة الأولى · 2025/2026 · الثانوي الإعدادي",
            [Exam1],
            New: 0,
            Changed: 1,
            Unchanged: 0,
            Kept: 0,
            RejectedCells: 0,
            [Change(18, "S1", Exam1, newMark, oldMark)]);

    [Fact]
    public async Task CommitPersistsGradesBatchLedgerAndGradeAudit()
    {
        await using Harness harness = await Harness.CreateAsync();
        ImportPipeline pipeline = harness.Pipeline(harness.Audit, InsertDiff());
        GradeDiff diff = InsertDiff();
        ImportStageToken token = Harness.Stage(pipeline, diff, Row(18, "S1", "123456789"));

        var (result, failure) = await pipeline.CommitAsync(token);

        Assert.Null(failure);
        Assert.NotNull(result);
        Assert.Equal(ImportSaveState.FullySaved, result.SaveState);
        Assert.NotNull(result.BatchId);
        int batchId = result.BatchId.Value;

        await using Pencil2DbContext db = await harness.OpenAsync();
        GradeRecord grade = Assert.Single(await db.Grades.AsNoTracking().ToListAsync());
        Assert.Equal("S1", grade.StudentCode);
        Assert.Equal("1/1", grade.Section);
        Assert.Equal($"{SubjectLabel} (فرض 1)", grade.Subject);
        Assert.Equal("MATH", grade.SubjectCode);
        Assert.Equal("EXAM_1", grade.Assessment);
        Assert.Equal(14, grade.Grade);
        Assert.Equal("1", grade.Semester);
        Assert.Equal(123456789, grade.MassarStudentId);
        Assert.Equal(FileName, grade.SourceFileName);
        Assert.Equal(batchId, grade.ImportBatchId);

        GradeImportBatch batch = Assert.Single(await db.GradeImportBatches.AsNoTracking().ToListAsync());
        Assert.Equal(batchId, batch.Id);
        Assert.Equal(Year, batch.SchoolYear);
        Assert.Equal(CycleCodes.Collegial, batch.CycleCode);
        Assert.Equal("1/1", batch.Section);
        Assert.Equal("MATH", batch.SubjectCode);
        Assert.Equal("1", batch.Semester);
        Assert.Equal(FileName, batch.FileName);
        Assert.Equal(1, batch.Inserted);
        Assert.Equal(0, batch.Updated);
        Assert.Null(batch.UndoneAt);

        GradeImportChange change = Assert.Single(await db.GradeImportChanges.AsNoTracking().ToListAsync());
        Assert.Equal(batchId, change.BatchId);
        Assert.Equal(grade.Id, change.GradeId);
        Assert.Equal(GradeImportChangeActions.Insert, change.Action);
        Assert.Null(change.OldGrade);
        Assert.Equal(14, change.NewGrade);

        AuditLogEntry audit = Assert.Single(await db.AuditLog.AsNoTracking().ToListAsync());
        Assert.Equal("Grade", audit.EntityType);
        Assert.Equal(batchId.ToString(System.Globalization.CultureInfo.InvariantCulture), audit.EntityId);
        Assert.Equal(AuditAction.Imported, audit.Action);
        Assert.Equal(CycleCodes.Collegial, audit.CycleCode);
        Assert.Contains($"\"batchId\":{batchId}", audit.AfterJson, StringComparison.Ordinal);

        EducationSubject subject = Assert.Single(await db.EducationSubjects
            .AsNoTracking()
            .Where(row => row.SubjectCode == $"{SubjectLabel} (فرض 1)")
            .ToListAsync());
        Assert.Equal(RuleSource.Custom, subject.Source);
    }

    [Fact]
    public async Task AnUpdateWritesTheOldValueToTheLedger()
    {
        await using Harness harness = await Harness.CreateAsync(withStoredMark: true);
        ImportPipeline pipeline = harness.Pipeline(harness.Audit, UpdateDiff());
        GradeDiff diff = UpdateDiff();
        ImportStageToken token = Harness.Stage(pipeline, diff, Row(18, "S1", "123456789"));

        var (result, failure) = await pipeline.CommitAsync(token, changesConfirmed: true);

        Assert.Null(failure);
        Assert.NotNull(result);

        await using Pencil2DbContext db = await harness.OpenAsync();
        GradeRecord grade = Assert.Single(await db.Grades.AsNoTracking().ToListAsync());
        Assert.Equal(16, grade.Grade);
        Assert.Equal(result.BatchId, grade.ImportBatchId);
        GradeImportBatch batch = Assert.Single(await db.GradeImportBatches.AsNoTracking().ToListAsync());
        Assert.Equal(0, batch.Inserted);
        Assert.Equal(1, batch.Updated);
        GradeImportChange change = Assert.Single(await db.GradeImportChanges.AsNoTracking().ToListAsync());
        Assert.Equal(GradeImportChangeActions.Update, change.Action);
        Assert.Equal(12, change.OldGrade);
        Assert.Equal(16, change.NewGrade);
    }

    [Fact]
    public async Task UnconfirmedChangeWritesNothing()
    {
        await using Harness harness = await Harness.CreateAsync(withStoredMark: true);
        ImportPipeline pipeline = harness.Pipeline(harness.Audit, UpdateDiff());
        GradeDiff diff = UpdateDiff();
        ImportStageToken token = Harness.Stage(pipeline, diff, Row(18, "S1", "123456789"));

        var (result, failure) = await pipeline.CommitAsync(token);

        Assert.Null(result);
        Assert.Equal(ImportErrorCodes.GradeChangesUnconfirmed, failure!.Code);
        await using Pencil2DbContext db = await harness.OpenAsync();
        Assert.Equal(12, Assert.Single(await db.Grades.AsNoTracking().ToListAsync()).Grade);
        Assert.Empty(await db.GradeImportBatches.AsNoTracking().ToListAsync());
        Assert.Empty(await db.GradeImportChanges.AsNoTracking().ToListAsync());
        Assert.Empty(await db.AuditLog.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task AuditFailureRollsBackGradesBatchAndLedger()
    {
        await using Harness harness = await Harness.CreateAsync();
        ImportPipeline pipeline = harness.Pipeline(new ThrowingAuditSink(), InsertDiff());
        GradeDiff diff = InsertDiff();
        ImportStageToken token = Harness.Stage(pipeline, diff, Row(18, "S1", "123456789"));

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => pipeline.CommitAsync(token));

        Assert.Contains("audit insert failed", error.Message, StringComparison.Ordinal);
        await using Pencil2DbContext db = await harness.OpenAsync();
        Assert.Empty(await db.Grades.AsNoTracking().ToListAsync());
        Assert.Empty(await db.GradeImportBatches.AsNoTracking().ToListAsync());
        Assert.Empty(await db.GradeImportChanges.AsNoTracking().ToListAsync());
        Assert.Empty(await db.AuditLog.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task UndoDeletesInsertedCellsAndKeepsTheLedger()
    {
        await using Harness harness = await Harness.CreateAsync();
        ImportPipeline pipeline = harness.Pipeline(harness.Audit, InsertDiff());
        GradeDiff diff = InsertDiff();
        ImportStageToken token = Harness.Stage(pipeline, diff, Row(18, "S1", "123456789"));
        var (committed, failure) = await pipeline.CommitAsync(token);
        Assert.Null(failure);
        int batchId = committed!.BatchId!.Value;

        GradeUndoResult result = await harness.Undo.UndoLatestAsync(Year, batchId);

        Assert.True(result.Undone);
        Assert.Equal(1, result.InsertedDeleted);
        Assert.Equal(0, result.UpdatedRestored);

        await using Pencil2DbContext db = await harness.OpenAsync();
        Assert.Empty(await db.Grades.AsNoTracking().ToListAsync());
        GradeImportBatch batch = Assert.Single(await db.GradeImportBatches.AsNoTracking().ToListAsync());
        Assert.NotNull(batch.UndoneAt);
        Assert.Single(await db.GradeImportChanges.AsNoTracking().ToListAsync());
        Assert.Single(await db.AuditLog.AsNoTracking().ToListAsync());

        GradeUndoResult second = await harness.Undo.UndoLatestAsync(Year, batchId);
        Assert.False(second.Undone);
        Assert.Equal(ImportErrorCodes.GradeUndoAlreadyDone, second.ErrorCode);
    }

    [Fact]
    public async Task UndoRestoresUpdatedCells()
    {
        await using Harness harness = await Harness.CreateAsync(withStoredMark: true);
        ImportPipeline pipeline = harness.Pipeline(harness.Audit, UpdateDiff());
        GradeDiff diff = UpdateDiff();
        ImportStageToken token = Harness.Stage(pipeline, diff, Row(18, "S1", "123456789"));
        var (committed, failure) = await pipeline.CommitAsync(token, changesConfirmed: true);
        Assert.Null(failure);
        int batchId = committed!.BatchId!.Value;

        GradeUndoResult result = await harness.Undo.UndoLatestAsync(Year, batchId);

        Assert.True(result.Undone);
        Assert.Equal(0, result.InsertedDeleted);
        Assert.Equal(1, result.UpdatedRestored);
        await using Pencil2DbContext db = await harness.OpenAsync();
        GradeRecord grade = Assert.Single(await db.Grades.AsNoTracking().ToListAsync());
        Assert.Equal(12, grade.Grade);
        Assert.Null(grade.Absence);
        Assert.NotNull(Assert.Single(await db.GradeImportBatches.AsNoTracking().ToListAsync()).UndoneAt);
    }

    [Fact]
    public async Task DriftRefusesTheUndo()
    {
        await using Harness harness = await Harness.CreateAsync();
        ImportPipeline pipeline = harness.Pipeline(harness.Audit, InsertDiff());
        GradeDiff diff = InsertDiff();
        ImportStageToken token = Harness.Stage(pipeline, diff, Row(18, "S1", "123456789"));
        var (committed, failure) = await pipeline.CommitAsync(token);
        Assert.Null(failure);
        int batchId = committed!.BatchId!.Value;

        await using (Pencil2DbContext edit = await harness.OpenAsync())
        {
            GradeRecord grade = Assert.Single(await edit.Grades.ToListAsync());
            grade.Grade = 19;
            await edit.SaveChangesAsync();
        }

        GradeUndoResult result = await harness.Undo.UndoLatestAsync(Year, batchId);

        Assert.False(result.Undone);
        Assert.Equal(ImportErrorCodes.GradeUndoConflict, result.ErrorCode);
        Assert.Single(result.Conflicts);
        await using Pencil2DbContext db = await harness.OpenAsync();
        Assert.Equal(19, Assert.Single(await db.Grades.AsNoTracking().ToListAsync()).Grade);
        Assert.Null(Assert.Single(await db.GradeImportBatches.AsNoTracking().ToListAsync()).UndoneAt);
    }

    [Fact]
    public async Task UndoRefusesAnOlderBatchForTheSameDestination()
    {
        await using Harness harness = await Harness.CreateAsync();
        GradeDiff firstDiff = InsertDiff("S1", Exam1, 14);
        ImportPipeline firstPipeline = harness.Pipeline(harness.Audit, firstDiff);
        ImportStageToken firstToken = Harness.Stage(
            firstPipeline, firstDiff, Row(18, "S1", "123456789"));
        var (first, firstFailure) = await firstPipeline.CommitAsync(firstToken);
        Assert.Null(firstFailure);

        GradeDiff secondDiff = InsertDiff("S2", Exam2, 15);
        ImportPipeline secondPipeline = harness.Pipeline(harness.Audit, secondDiff);
        ImportStageToken secondToken = Harness.Stage(
            secondPipeline, secondDiff, Row(18, "S2", "987654321"));
        var (second, secondFailure) = await secondPipeline.CommitAsync(secondToken);
        Assert.Null(secondFailure);

        GradeUndoResult refused = await harness.Undo.UndoLatestAsync(Year, first!.BatchId!.Value);
        Assert.False(refused.Undone);
        Assert.Equal(ImportErrorCodes.GradeUndoNotLatest, refused.ErrorCode);

        GradeUndoResult undone = await harness.Undo.UndoLatestAsync(Year, second!.BatchId!.Value);
        Assert.True(undone.Undone);

        await using Pencil2DbContext db = await harness.OpenAsync();
        GradeRecord remaining = Assert.Single(await db.Grades.AsNoTracking().ToListAsync());
        Assert.Equal("S1", remaining.StudentCode);
    }

    [Fact]
    public async Task ReusingTheSameSubjectDoesNotInsertADuplicateLookup()
    {
        await using Harness harness = await Harness.CreateAsync();
        for (int round = 0; round < 2; round++)
        {
            GradeDiff diff = InsertDiff($"S{round + 1}", Exam1, 10 + round);
            ImportPipeline pipeline = harness.Pipeline(harness.Audit, diff);
            ImportStageToken token = Harness.Stage(
                pipeline, diff, Row(18, $"S{round + 1}", "1"));
            var (_, failure) = await pipeline.CommitAsync(token);
            Assert.Null(failure);
        }

        await using Pencil2DbContext db = await harness.OpenAsync();
        Assert.Single(await db.EducationSubjects
            .AsNoTracking()
            .Where(row => row.SubjectCode == $"{SubjectLabel} (فرض 1)")
            .ToListAsync());
    }

    private static string TempDbPath() =>
        Path.Combine(Path.GetTempPath(), $"pencil2-grade-import-{Guid.NewGuid():N}.db");
}
