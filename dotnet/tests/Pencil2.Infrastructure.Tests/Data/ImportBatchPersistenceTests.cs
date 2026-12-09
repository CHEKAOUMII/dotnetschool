// Import-boundary ticket 03: durable attempt metadata on a real SQLCipher file.
// Covers standalone persistence, ambient-unit joining/rollback, conditional
// completion, and the narrow closed-year metadata exemption.

using System.IO;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Common;
using Pencil2.Domain.Importing;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class ImportBatchPersistenceTests
{
    private const string Year = "2026/2027";
    private const string CycleCode = "C";
    private const string ClosedYear = "2025/2026";

    private static readonly DateTime StartedAt =
        new(2026, 11, 4, 9, 0, 0, 250, DateTimeKind.Utc);

    private static readonly DateTime FinishedAt =
        new(2026, 11, 4, 9, 5, 0, 500, DateTimeKind.Utc);

    private sealed class ClosedCalendarSnapshot : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) =>
            string.Equals(schoolYear, ClosedYear, StringComparison.OrdinalIgnoreCase);
    }

    private static ImportBatch NewBatch(string? schoolYear = Year) => new()
    {
        ActorUserId = 7,
        Kind = "students",
        SchoolYear = schoolYear,
        CycleCode = CycleCode,
        SourceFileName = "students.xlsx",
        SourceSha256 = "old-source-hash",
        ExecutorInstanceId = "test-executor",
        StartedAtUtc = StartedAt,
        Status = ImportBatchStatus.Started,
        CommittedCount = 0,
        SkippedCount = 0,
        RejectedCount = 0,
        CountUnit = "student",
        RawCoverage = "not_captured",
    };

    private static ImportBatchCompletion Completed(int gradeBatchId = 42) => new(
        ImportBatchStatus.Partial,
        FinishedAt,
        CommittedCount: 12,
        SkippedCount: 1,
        RejectedCount: 0,
        ErrorCode: null,
        GradeBatchId: gradeBatchId,
        CountUnit: "student");

    [Fact]
    public async Task StartedBatchSurvivesReopenWithItsMetadata()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();

        long id = await db.Store.CreateStartedAsync(NewBatch());

        Assert.True(id > 0);
        var reopenedFactory = new Pencil2DbContextFactory(
            db.DbPath, () => (byte[])db.Key.Clone(), encryptionEnabled: true);
        var reopened = new EfImportBatchStore(reopenedFactory);
        ImportBatch? batch = await reopened.FindAsync(id);

        Assert.NotNull(batch);
        Assert.Equal(7L, batch.ActorUserId);
        Assert.Equal("students", batch.Kind);
        Assert.Equal(Year, batch.SchoolYear);
        Assert.Equal(CycleCode, batch.CycleCode);
        Assert.Equal("students.xlsx", batch.SourceFileName);
        Assert.Equal("old-source-hash", batch.SourceSha256);
        Assert.Equal("test-executor", batch.ExecutorInstanceId);
        Assert.Equal(StartedAt, batch.StartedAtUtc);
        Assert.Null(batch.FinishedAtUtc);
        Assert.Equal(ImportBatchStatus.Started, batch.Status);
        Assert.Equal("student", batch.CountUnit);
        Assert.Equal("not_captured", batch.RawCoverage);
    }

    [Fact]
    public async Task TerminalCompletionPersistsOnceAndKeepsTheFirstOutcome()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        long id = await db.Store.CreateStartedAsync(NewBatch());

        Assert.True(await db.Store.CompleteAsync(id, Completed()));
        ImportBatch? completed = await db.Store.FindAsync(id);

        Assert.NotNull(completed);
        Assert.Equal(ImportBatchStatus.Partial, completed.Status);
        Assert.Equal(FinishedAt, completed.FinishedAtUtc);
        Assert.Equal(12, completed.CommittedCount);
        Assert.Equal(1, completed.SkippedCount);
        Assert.Equal(0, completed.RejectedCount);
        Assert.Equal(42, completed.GradeBatchId);
        Assert.Equal("student", completed.CountUnit);
        Assert.Null(completed.ErrorCode);

        var loser = new ImportBatchCompletion(
            ImportBatchStatus.Failed, FinishedAt, ErrorCode: "overwritten");
        Assert.False(await db.Store.CompleteAsync(id, loser));

        ImportBatch? unchanged = await db.Store.FindAsync(id);
        Assert.NotNull(unchanged);
        Assert.Equal(ImportBatchStatus.Partial, unchanged.Status);
        Assert.Equal(12, unchanged.CommittedCount);
        Assert.Null(unchanged.ErrorCode);
    }

    [Fact]
    public async Task CompletionOfMissingBatchReturnsFalse()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();

        Assert.False(await db.Store.CompleteAsync(999_999, Completed()));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    public async Task NonPositiveBatchIdIsRejected(long batchId)
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            db.Store.CompleteAsync(batchId, Completed()));
    }

    [Fact]
    public async Task CompletionBeforePersistedStartIsRejectedWithoutChangingTheRow()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        long id = await db.Store.CreateStartedAsync(NewBatch());

        var completion = new ImportBatchCompletion(
            ImportBatchStatus.Partial, StartedAt.AddMinutes(-1), CommittedCount: 12, SkippedCount: 1);
        await Assert.ThrowsAsync<ArgumentException>(() => db.Store.CompleteAsync(id, completion));

        ImportBatch? batch = await db.Store.FindAsync(id);
        Assert.NotNull(batch);
        Assert.Equal(ImportBatchStatus.Started, batch.Status);
        Assert.Null(batch.FinishedAtUtc);
    }

    [Fact]
    public async Task MalformedStartedBatchIsRejectedBeforePersisting()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();

        ImportBatch withIdentity = NewBatch();
        withIdentity.Id = 12;
        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            db.Store.CreateStartedAsync(withIdentity));

        ImportBatch terminal = NewBatch();
        terminal.Status = ImportBatchStatus.Succeeded;
        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            db.Store.CreateStartedAsync(terminal));

        ImportBatch finished = NewBatch();
        finished.FinishedAtUtc = FinishedAt;
        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            db.Store.CreateStartedAsync(finished));

        ImportBatch undated = NewBatch();
        undated.StartedAtUtc = default;
        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            db.Store.CreateStartedAsync(undated));

        ImportBatch negative = NewBatch();
        negative.SkippedCount = -2;
        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            db.Store.CreateStartedAsync(negative));

        ImportBatch alreadyCounted = NewBatch();
        alreadyCounted.CommittedCount = 1;
        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            db.Store.CreateStartedAsync(alreadyCounted));

        ImportBatch missingExecutor = NewBatch();
        missingExecutor.ExecutorInstanceId = " ";
        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            db.Store.CreateStartedAsync(missingExecutor));

        ImportBatch missingCoverage = NewBatch();
        missingCoverage.RawCoverage = " ";
        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            db.Store.CreateStartedAsync(missingCoverage));

        await using Pencil2DbContext verify = db.Factory.CreateDbContext();
        Assert.Equal(0, await verify.ImportBatches.CountAsync());
    }

    [Fact]
    public async Task CreateStartedRefusesAnActiveAmbientUnit()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();

        await db.Unit.ExecuteAsync(async ct =>
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                db.Store.CreateStartedAsync(NewBatch(), ct));
        });

        await using Pencil2DbContext verify = db.Factory.CreateDbContext();
        Assert.Equal(0, await verify.ImportBatches.CountAsync());
    }

    [Fact]
    public async Task CompletionJoinsTheAmbientUnitAndRollsBackWithIt()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        long id = await db.Store.CreateStartedAsync(NewBatch());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            db.Unit.ExecuteAsync(async ct =>
            {
                Assert.True(await db.Store.CompleteAsync(id, Completed(), ct));
                ImportBatch? inside = await db.Store.FindAsync(id, ct);
                Assert.NotNull(inside);
                Assert.Equal(ImportBatchStatus.Partial, inside.Status);
                throw new InvalidOperationException("forced rollback");
            }));

        ImportBatch? afterRollback = await db.Store.FindAsync(id);
        Assert.NotNull(afterRollback);
        Assert.Equal(ImportBatchStatus.Started, afterRollback.Status);
        Assert.Null(afterRollback.FinishedAtUtc);
        Assert.Equal(0, afterRollback.CommittedCount);
    }

    [Fact]
    public async Task StaleTerminalWriteIsRejectedByTheStatusConcurrencyToken()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        long id = await db.Store.CreateStartedAsync(NewBatch());

        await using Pencil2DbContext first = db.Factory.CreateDbContext();
        await using Pencil2DbContext second = db.Factory.CreateDbContext();
        ImportBatch firstRow = await first.ImportBatches.SingleAsync(row => row.Id == id);
        ImportBatch secondRow = await second.ImportBatches.SingleAsync(row => row.Id == id);

        firstRow.Status = ImportBatchStatus.Succeeded;
        firstRow.FinishedAtUtc = FinishedAt;
        await first.SaveChangesAsync();

        secondRow.Status = ImportBatchStatus.Failed;
        secondRow.FinishedAtUtc = FinishedAt.AddSeconds(1);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());

        ImportBatch? stored = await db.Store.FindAsync(id);
        Assert.NotNull(stored);
        Assert.Equal(ImportBatchStatus.Succeeded, stored.Status);
    }

    [Fact]
    public async Task ProvenInterruptionDoesNotOverwriteACommittedSuccess()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        long succeeded = await db.Store.CreateStartedAsync(NewBatch());
        ImportBatch openBatch = NewBatch();
        openBatch.ExecutorInstanceId = "other-executor";
        long open = await db.Store.CreateStartedAsync(openBatch);
        Assert.True(await db.Store.CompleteAsync(succeeded, Completed()));

        Assert.False(await db.Store.TryMarkInterruptedAsync(
            succeeded, FinishedAt.AddMinutes(1), ImportErrorCodes.ExecutorInterrupted));
        Assert.True(await db.Store.TryMarkInterruptedAsync(
            open, FinishedAt.AddMinutes(1), ImportErrorCodes.ExecutorInterrupted));
        Assert.False(await db.Store.TryMarkInterruptedAsync(
            open, FinishedAt.AddMinutes(2), ImportErrorCodes.ExecutorInterrupted));

        ImportBatch? saved = await db.Store.FindAsync(succeeded);
        ImportBatch? interrupted = await db.Store.FindAsync(open);
        Assert.NotNull(saved);
        Assert.Equal(ImportBatchStatus.Partial, saved.Status);
        Assert.Equal(12, saved.CommittedCount);
        Assert.NotNull(interrupted);
        Assert.Equal(ImportBatchStatus.Interrupted, interrupted.Status);
        Assert.Equal(0, interrupted.CommittedCount);
        Assert.Equal(ImportErrorCodes.ExecutorInterrupted, interrupted.ErrorCode);
        Assert.Null(interrupted.GradeBatchId);
    }

    [Fact]
    public async Task ConcurrentStoresCanFinalizeAnAttemptOnlyOnce()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        long id = await db.Store.CreateStartedAsync(NewBatch());
        var otherStore = new EfImportBatchStore(db.Factory);
        var failed = new ImportBatchCompletion(
            ImportBatchStatus.Failed, FinishedAt.AddSeconds(1), ErrorCode: "IMPORT_ROLLBACK");

        bool[] completed = await Task.WhenAll(
            Task.Run(() => db.Store.CompleteAsync(id, Completed())),
            Task.Run(() => otherStore.CompleteAsync(id, failed)));

        Assert.Single(completed, didComplete => didComplete);
        ImportBatch? stored = await db.Store.FindAsync(id);
        Assert.NotNull(stored);
        Assert.Equal(completed[0] ? ImportBatchStatus.Partial : ImportBatchStatus.Failed, stored.Status);
        Assert.Equal(completed[0] ? 12 : 0, stored.CommittedCount);
        Assert.Equal(completed[0] ? null : "IMPORT_ROLLBACK", stored.ErrorCode);
    }

    [Fact]
    public async Task ClosedYearMetadataIsAllowedWhileAcademicWritesStayRefused()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = TempDbPath();
        var factory = new Pencil2DbContextFactory(
            dbPath,
            () => (byte[])key.Clone(),
            encryptionEnabled: true,
            snapshotAccessor: () => new ClosedCalendarSnapshot());

        try
        {
            var setupFactory = new Pencil2DbContextFactory(
                dbPath, () => (byte[])key.Clone(), encryptionEnabled: true);
            await using (Pencil2DbContext migrate = setupFactory.CreateDbContext())
            {
                await migrate.Database.MigrateAsync();
                migrate.Set<Cycle>().Add(new Cycle { Code = CycleCode, LabelAr = "C" });
                migrate.EducationSubjects.Add(new EducationSubject
                {
                    SubjectCode = "MATH", LabelAr = "الرياضيات", IsActive = true,
                });
                migrate.GradeImportBatches.Add(new Pencil2.Domain.Grading.GradeImportBatch
                {
                    Id = 42,
                    SchoolYear = ClosedYear,
                    CycleCode = CycleCode,
                    Section = "1/1",
                    SubjectCode = "MATH",
                    Semester = "1",
                    FileName = "grades.xlsx",
                    SourceSha256 = "hash",
                });
                await migrate.SaveChangesAsync();
            }

            var store = new EfImportBatchStore(factory);
            long id = await store.CreateStartedAsync(NewBatch(ClosedYear));
            Assert.True(await store.CompleteAsync(id, Completed()));

            await using (Pencil2DbContext academic = factory.CreateDbContext())
            {
                academic.Set<Student>().Add(new Student
                {
                    Code = "CLOSED-YEAR",
                    FullName = "Closed year student",
                    SchoolYear = ClosedYear,
                    CycleCode = CycleCode,
                });

                BusinessRuleException exception = await Assert.ThrowsAsync<BusinessRuleException>(
                    () => academic.SaveChangesAsync());
                Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, exception.Code);
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    private static string TempDbPath() =>
        Path.Combine(Path.GetTempPath(), $"pencil2-import-batches-{Guid.NewGuid():N}.db");

    private static void DeleteDatabase(string dbPath)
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

    private sealed class TestDatabase : IAsyncDisposable
    {
        private TestDatabase(
            Pencil2DbContextFactory factory,
            EfUnitOfWork unit,
            EfImportBatchStore store,
            string dbPath,
            byte[] key)
        {
            Factory = factory;
            Unit = unit;
            Store = store;
            DbPath = dbPath;
            Key = key;
        }

        public Pencil2DbContextFactory Factory { get; }

        public EfUnitOfWork Unit { get; }

        public EfImportBatchStore Store { get; }

        public string DbPath { get; }

        public byte[] Key { get; }

        public static async Task<TestDatabase> CreateAsync()
        {
            byte[] key = RandomNumberGenerator.GetBytes(32);
            string dbPath = TempDbPath();
            var factory = new Pencil2DbContextFactory(
                dbPath, () => (byte[])key.Clone(), encryptionEnabled: true);

            await using (Pencil2DbContext context = factory.CreateDbContext())
            {
                await context.Database.MigrateAsync();
                context.Cycles.Add(new Cycle { Code = CycleCode, LabelAr = "إعدادي", IsActive = true });
                context.EducationSubjects.Add(new EducationSubject
                {
                    SubjectCode = "MATH", LabelAr = "الرياضيات", IsActive = true,
                });
                context.GradeImportBatches.Add(new Pencil2.Domain.Grading.GradeImportBatch
                {
                    Id = 42,
                    SchoolYear = Year,
                    CycleCode = CycleCode,
                    Section = "1/1",
                    SubjectCode = "MATH",
                    Semester = "1",
                    FileName = "grades.xlsx",
                    SourceSha256 = "hash",
                });
                await context.SaveChangesAsync();
            }

            var scope = new AmbientDbScope(factory);
            var unit = new EfUnitOfWork(scope);
            return new TestDatabase(
                factory, unit, new EfImportBatchStore(factory, scope, unit), dbPath, key);
        }

        public ValueTask DisposeAsync()
        {
            DeleteDatabase(DbPath);
            return ValueTask.CompletedTask;
        }
    }
}
