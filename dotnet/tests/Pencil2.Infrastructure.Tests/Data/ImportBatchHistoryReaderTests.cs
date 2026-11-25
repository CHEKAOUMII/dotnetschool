// Import-boundary ticket 04 (metadata milestone): scoped history reads on a real
// encrypted database (SQLCipher), produced by the real migrations. Covers actor /
// year / cycle isolation of the WHERE-scoped list, exclusion of unknown-context
// refusal attempts from list output, deterministic newest-first ordering with an
// id tie-break, the row cap, and exact-id lookup returning the caller's own
// unknown-context attempt (or nothing when owned by someone else).

using System.IO;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Importing;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class ImportBatchHistoryReaderTests
{
    private const string Year = "2026/2027";
    private const string OtherYear = "2025/2026";
    private const string Cycle = "secondary_collegial";
    private const string OtherCycle = "primary";
    private const long OwnActor = 7;
    private const long OtherActor = 8;

    private static readonly DateTime StartedAt =
        new(2026, 11, 4, 9, 0, 0, 250, DateTimeKind.Utc);

    private static ImportBatch OwnAttempt(
        DateTime startedAtUtc,
        string? schoolYear = Year,
        string? cycleCode = Cycle,
        long actorUserId = OwnActor,
        ImportBatchStatus status = ImportBatchStatus.Succeeded) =>
        new()
        {
            ActorUserId = actorUserId,
            Kind = "students",
            SchoolYear = schoolYear,
            CycleCode = cycleCode,
            SourceFileName = "students.xlsx",
            SourceSha256 = "hash",
            ExecutorInstanceId = "test-executor",
            StartedAtUtc = startedAtUtc,
            FinishedAtUtc = status == ImportBatchStatus.Started ? null : startedAtUtc.AddMinutes(5),
            Status = status,
            CommittedCount = status == ImportBatchStatus.Started ? 0 : 10,
            SkippedCount = 0,
            RejectedCount = 0,
            CountUnit = "student",
            GradeBatchId = status == ImportBatchStatus.Succeeded ? 42 : null,
            RawCoverage = "not_captured",
        };

    [Fact]
    public async Task ListInScopeReturnsOnlyOwnAttemptsBoundToTheActiveYearAndCycle()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        ImportBatch inScope = OwnAttempt(StartedAt);
        ImportBatch inScopeStarted = OwnAttempt(StartedAt.AddMinutes(1), status: ImportBatchStatus.Started);
        ImportBatch otherActor = OwnAttempt(StartedAt.AddMinutes(2), actorUserId: OtherActor);
        ImportBatch otherYear = OwnAttempt(StartedAt.AddMinutes(3), schoolYear: OtherYear);
        ImportBatch otherCycle = OwnAttempt(StartedAt.AddMinutes(4), cycleCode: OtherCycle);
        ImportBatch unknownContext = OwnAttempt(StartedAt.AddMinutes(5), schoolYear: null, cycleCode: null);
        ImportBatch yearOnlyContext = OwnAttempt(StartedAt.AddMinutes(6), schoolYear: Year, cycleCode: null);
        ImportBatch whitespaceContext = OwnAttempt(StartedAt.AddMinutes(7), schoolYear: " ", cycleCode: Cycle);
        await db.SeedAsync(inScope, inScopeStarted, otherActor, otherYear, otherCycle, unknownContext, yearOnlyContext, whitespaceContext);

        IReadOnlyList<ImportBatchSummary> result =
            await db.Reader.ListInScopeAsync(OwnActor, Year, Cycle, maxCount: 20);

        Assert.Equal(new long[] { inScopeStarted.Id, inScope.Id }, result.Select(summary => summary.Id).ToArray());
        Assert.All(result, summary =>
        {
            Assert.Equal(Year, summary.SchoolYear);
            Assert.Equal(Cycle, summary.CycleCode);
            Assert.True(summary.HasKnownContext);
        });
    }

    [Fact]
    public async Task ListInScopeOrdersNewestFirstAndBreaksStartTimeTiesByIdDescending()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        ImportBatch older = OwnAttempt(StartedAt);
        ImportBatch sameInstantFirst = OwnAttempt(StartedAt.AddMinutes(10));
        ImportBatch sameInstantSecond = OwnAttempt(StartedAt.AddMinutes(10));
        await db.SeedAsync(older, sameInstantFirst, sameInstantSecond);

        IReadOnlyList<ImportBatchSummary> result =
            await db.Reader.ListInScopeAsync(OwnActor, Year, Cycle, maxCount: 20);

        Assert.Equal(
            new long[] { sameInstantSecond.Id, sameInstantFirst.Id, older.Id },
            result.Select(summary => summary.Id).ToArray());
    }

    [Fact]
    public async Task ListInScopeCapsTheResultCountAtTheRequestedLimit()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        ImportBatch oldest = OwnAttempt(StartedAt);
        ImportBatch middle = OwnAttempt(StartedAt.AddMinutes(1));
        ImportBatch newest = OwnAttempt(StartedAt.AddMinutes(2));
        await db.SeedAsync(oldest, middle, newest);

        IReadOnlyList<ImportBatchSummary> result =
            await db.Reader.ListInScopeAsync(OwnActor, Year, Cycle, maxCount: 2);

        Assert.Equal(new long[] { newest.Id, middle.Id }, result.Select(summary => summary.Id).ToArray());
    }

    [Fact]
    public async Task OversizedHistoryRequestStillRespectsTheStorageCeiling()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        ImportBatch[] attempts = Enumerable.Range(0, EfImportBatchHistoryReader.MaxHardLimit + 1)
            .Select(index => OwnAttempt(StartedAt.AddSeconds(index)))
            .ToArray();
        await db.SeedAsync(attempts);

        IReadOnlyList<ImportBatchSummary> result =
            await db.Reader.ListInScopeAsync(OwnActor, Year, Cycle, int.MaxValue);

        Assert.Equal(EfImportBatchHistoryReader.MaxHardLimit, result.Count);
        Assert.DoesNotContain(result, summary => summary.Id == attempts[0].Id);
        Assert.Equal(attempts[^1].Id, result[0].Id);
    }

    [Fact]
    public async Task FindOwnReturnsTheCallersAttemptWithFullMetadata()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        ImportBatch attempt = OwnAttempt(StartedAt);
        attempt.CommittedCount = 12;
        attempt.SkippedCount = 1;
        await db.SeedAsync(attempt);

        ImportBatchSummary? result = await db.Reader.FindOwnAsync(attempt.Id, OwnActor);

        Assert.NotNull(result);
        Assert.Equal(attempt.Id, result.Id);
        Assert.Equal("students", result.Kind);
        Assert.Equal(Year, result.SchoolYear);
        Assert.Equal(Cycle, result.CycleCode);
        Assert.Equal("students.xlsx", result.SourceFileName);
        Assert.Equal(ImportBatchStatus.Succeeded, result.Status);
        Assert.Equal(12, result.CommittedCount);
        Assert.Equal(1, result.SkippedCount);
        Assert.Equal("student", result.CountUnit);
        Assert.Equal(42, result.GradeBatchId);
        Assert.Equal("not_captured", result.RawCoverage);
        Assert.True(result.HasKnownContext);
    }

    [Fact]
    public async Task FindOwnReturnsTheCallersExactIdUnknownContextRefusalRecord()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        ImportBatch refusal = OwnAttempt(
            StartedAt,
            schoolYear: null,
            cycleCode: null,
            status: ImportBatchStatus.Rejected);
        refusal.Kind = null;
        refusal.SourceFileName = null;
        refusal.SourceSha256 = null;
        refusal.CommittedCount = 0;
        refusal.CountUnit = null;
        refusal.ErrorCode = "STAGE_EXPIRED";
        await db.SeedAsync(refusal);

        ImportBatchSummary? result = await db.Reader.FindOwnAsync(refusal.Id, OwnActor);

        Assert.NotNull(result);
        Assert.Equal(refusal.Id, result.Id);
        Assert.Equal("STAGE_EXPIRED", result.ErrorCode);
        Assert.False(result.HasKnownContext);
        // The reader returns the stored row; the service projects it minimally.
        Assert.Null(result.Kind);
        Assert.Null(result.SourceFileName);
    }

    [Fact]
    public async Task FindOwnReturnsOwnAttemptBoundToAnotherYearBecauseTheServiceAppliesTheScope()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        ImportBatch otherYear = OwnAttempt(StartedAt, schoolYear: OtherYear);
        await db.SeedAsync(otherYear);

        ImportBatchSummary? result = await db.Reader.FindOwnAsync(otherYear.Id, OwnActor);

        Assert.NotNull(result);
        Assert.Equal(OtherYear, result.SchoolYear);
    }

    [Fact]
    public async Task FindOwnNeverReturnsAnotherActorsAttempt()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        ImportBatch otherActorAttempt = OwnAttempt(StartedAt, actorUserId: OtherActor);
        await db.SeedAsync(otherActorAttempt);

        Assert.Null(await db.Reader.FindOwnAsync(otherActorAttempt.Id, OwnActor));
        Assert.NotNull(await db.Reader.FindOwnAsync(otherActorAttempt.Id, OtherActor));
    }

    [Fact]
    public async Task FindOwnReturnsNullForAMissingAttempt()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();

        Assert.Null(await db.Reader.FindOwnAsync(999_999, OwnActor));
    }

    [Fact]
    public async Task ListInScopeRejectsNonPositiveActorAndBlankScopeArguments()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => db.Reader.ListInScopeAsync(0, Year, Cycle, 20));
        await Assert.ThrowsAnyAsync<ArgumentException>(
            () => db.Reader.ListInScopeAsync(OwnActor, " ", Cycle, 20));
        await Assert.ThrowsAnyAsync<ArgumentException>(
            () => db.Reader.ListInScopeAsync(OwnActor, Year, " ", 20));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => db.Reader.ListInScopeAsync(OwnActor, Year, Cycle, 0));
    }

    [Fact]
    public async Task FindOwnRejectsNonPositiveArguments()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => db.Reader.FindOwnAsync(0, OwnActor));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => db.Reader.FindOwnAsync(1, 0));
    }

    private static string TempDbPath() =>
        Path.Combine(Path.GetTempPath(), $"pencil2-import-history-{Guid.NewGuid():N}.db");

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
        private TestDatabase(Pencil2DbContextFactory factory, string dbPath, byte[] key)
        {
            Factory = factory;
            DbPath = dbPath;
            Key = key;
            Reader = new EfImportBatchHistoryReader(factory);
        }

        public Pencil2DbContextFactory Factory { get; }

        public string DbPath { get; }

        public byte[] Key { get; }

        public EfImportBatchHistoryReader Reader { get; }

        public static async Task<TestDatabase> CreateAsync()
        {
            byte[] key = RandomNumberGenerator.GetBytes(32);
            string dbPath = TempDbPath();
            var factory = new Pencil2DbContextFactory(
                dbPath, () => (byte[])key.Clone(), encryptionEnabled: true);

            await using (Pencil2DbContext context = factory.CreateDbContext())
            {
                await context.Database.MigrateAsync();
                context.Cycles.AddRange(
                    new Pencil2.Domain.Lookups.Cycle { Code = Cycle, LabelAr = "إعدادي", IsActive = true },
                    new Pencil2.Domain.Lookups.Cycle { Code = OtherCycle, LabelAr = "ابتدائي", IsActive = true });
                context.EducationSubjects.Add(new Pencil2.Domain.Lookups.EducationSubject
                {
                    SubjectCode = "MATH", LabelAr = "الرياضيات", IsActive = true,
                });
                context.GradeImportBatches.Add(new Pencil2.Domain.Grading.GradeImportBatch
                {
                    Id = 42,
                    SchoolYear = Year,
                    CycleCode = Cycle,
                    Section = "1/1",
                    SubjectCode = "MATH",
                    Semester = "1",
                    FileName = "grades.xlsx",
                    SourceSha256 = "hash",
                });
                await context.SaveChangesAsync();
            }

            return new TestDatabase(factory, dbPath, key);
        }

        public async Task SeedAsync(params ImportBatch[] batches)
        {
            await using Pencil2DbContext context = Factory.CreateDbContext();
            context.ImportBatches.AddRange(batches);
            await context.SaveChangesAsync();
        }

        public ValueTask DisposeAsync()
        {
            DeleteDatabase(DbPath);
            return ValueTask.CompletedTask;
        }
    }
}
