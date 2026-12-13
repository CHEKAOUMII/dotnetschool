using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Options;
using Pencil2.Contracts;
using Pencil2.Server.ImportCenter;
using Pencil2.Server.Monitoring;
using Pencil2.Server.Persistence;
using Xunit;

namespace Pencil2.Server.Tests;

/// <summary>
/// Isolated tests for the staged-upload purge worker/store (background-jobs track 1).
/// Each test gets its own temporary SQLite operational database, staged-upload root,
/// and a controllable clock; production PostgreSQL is never contacted.
/// </summary>
public sealed class StagedUploadPurgeTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

    private readonly string _testDir = Path.Combine(
        Path.GetTempPath(), $"pencil2-staged-purge-{Guid.NewGuid():N}");

    private readonly string _rootDir;
    private readonly string _dbPath;
    private readonly MutableTimeProvider _clock = new(Now);
    private readonly IDbContextFactory<ServerOperationalDbContext> _factory;

    public StagedUploadPurgeTests()
    {
        _rootDir = Path.Combine(_testDir, "staged");
        _dbPath = Path.Combine(_testDir, "operational.db");
        Directory.CreateDirectory(_rootDir);

        _factory = CreateFactory();
        using ServerOperationalDbContext db = _factory.CreateDbContext();
        db.EnsureOperationalSchemaAsync().GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_testDir))
            {
                Directory.Delete(_testDir, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup of the isolated temp directory.
        }
    }

    [Fact]
    public async Task PurgeExpiredRowsAndFilesRemovesBothAndPreservesValidUpload()
    {
        SeededUpload expiredA = await SeedAsync(expiresAt: Now.AddMinutes(-1), payload: "aaaa");
        SeededUpload expiredB = await SeedAsync(expiresAt: Now.AddMinutes(-2), payload: "bbbbbb");
        SeededUpload boundary = await SeedAsync(expiresAt: Now, payload: "c");
        SeededUpload consumedExpired = await SeedAsync(
            expiresAt: Now.AddMinutes(-3), payload: "dddd", createFile: false, consumed: true);
        SeededUpload valid = await SeedAsync(expiresAt: Now.AddMinutes(60), payload: "valid");

        StagedUploadPurgeResult result = await CreateStore().PurgeWithSummaryAsync();

        Assert.Equal(4, result.ScannedCount);
        Assert.Equal(4, result.PurgedCount);
        Assert.Equal(3, result.DeletedFileCount);
        Assert.Equal(1, result.MissingFileCount);
        Assert.Equal(11, result.BytesReclaimed);
        Assert.Equal(1, result.BatchCount);
        Assert.Equal(0, result.FileDeleteFailureCount);
        Assert.Equal(0, result.RowDeleteFailureCount);

        Assert.False(await RowExistsAsync(expiredA.UploadId));
        Assert.False(await RowExistsAsync(expiredB.UploadId));
        Assert.False(await RowExistsAsync(boundary.UploadId));
        Assert.False(await RowExistsAsync(consumedExpired.UploadId));
        Assert.False(File.Exists(expiredA.FullPath));
        Assert.False(File.Exists(expiredB.FullPath));
        Assert.False(File.Exists(boundary.FullPath));

        // The not-yet-expired upload and its payload must be untouched.
        Assert.True(await RowExistsAsync(valid.UploadId));
        Assert.Equal("valid", await File.ReadAllTextAsync(valid.FullPath));
    }

    [Fact]
    public async Task PurgeBoundedBatchesProcessesEveryDueRowOnceAndRerunIsNoOp()
    {
        List<SeededUpload> seeded = [];
        for (int i = 0; i < 5; i++)
        {
            seeded.Add(await SeedAsync(expiresAt: Now.AddMinutes(-1 - i), payload: "payload"));
        }

        FileSystemStagedUploadStore store = CreateStore(purgeBatchSize: 2);
        StagedUploadPurgeResult result = await store.PurgeWithSummaryAsync();

        Assert.Equal(5, result.ScannedCount);
        Assert.Equal(5, result.PurgedCount);
        Assert.Equal(3, result.BatchCount);
        foreach (SeededUpload upload in seeded)
        {
            Assert.False(await RowExistsAsync(upload.UploadId));
            Assert.False(File.Exists(upload.FullPath));
        }

        StagedUploadPurgeResult rerun = await store.PurgeWithSummaryAsync();
        Assert.Equal(0, rerun.ScannedCount);
        Assert.Equal(0, rerun.PurgedCount);
        Assert.Equal(0, rerun.BatchCount);
    }

    [Fact]
    public async Task PurgeMissingFileStillRemovesRow()
    {
        SeededUpload missing = await SeedAsync(expiresAt: Now.AddMinutes(-5), payload: "gone", createFile: false);

        StagedUploadPurgeResult result = await CreateStore().PurgeWithSummaryAsync();

        Assert.Equal(1, result.PurgedCount);
        Assert.Equal(1, result.MissingFileCount);
        Assert.Equal(0, result.DeletedFileCount);
        Assert.False(await RowExistsAsync(missing.UploadId));
    }

    [Fact]
    public async Task PurgeInterruptedAfterFileDeleteRerunCompletesRowRemoval()
    {
        SeededUpload seeded = await SeedAsync(expiresAt: Now.AddMinutes(-5), payload: "payload");

        // Simulate a process stop between file deletion and row-deletion commit:
        // the file is already gone but the durable row remains.
        File.Delete(seeded.FullPath);

        StagedUploadPurgeResult result = await CreateStore().PurgeWithSummaryAsync();

        Assert.Equal(1, result.PurgedCount);
        Assert.Equal(1, result.MissingFileCount);
        Assert.False(await RowExistsAsync(seeded.UploadId));
    }

    [Fact]
    public async Task PurgeFileDeleteFailurePreservesRowOtherRowsStillPurgedThenRetrySucceeds()
    {
        SeededUpload blocked = await SeedAsync(
            expiresAt: Now.AddMinutes(-10), payload: "blocked", asDirectory: true);
        SeededUpload goodA = await SeedAsync(expiresAt: Now.AddMinutes(-9), payload: "good-a");
        SeededUpload goodB = await SeedAsync(expiresAt: Now.AddMinutes(-8), payload: "good-b");

        FileSystemStagedUploadStore store = CreateStore();
        StagedUploadPurgeResult result = await store.PurgeWithSummaryAsync();

        Assert.Equal(1, result.FileDeleteFailureCount);
        Assert.Equal(2, result.PurgedCount);
        Assert.True(await RowExistsAsync(blocked.UploadId));
        Assert.True(Directory.Exists(blocked.FullPath));
        Assert.False(await RowExistsAsync(goodA.UploadId));
        Assert.False(await RowExistsAsync(goodB.UploadId));

        // Safe retry on a later run once the obstruction is cleared.
        Directory.Delete(blocked.FullPath);
        await File.WriteAllTextAsync(blocked.FullPath, "blocked");

        StagedUploadPurgeResult retry = await store.PurgeWithSummaryAsync();
        Assert.Equal(0, retry.FileDeleteFailureCount);
        Assert.Equal(1, retry.PurgedCount);
        Assert.False(await RowExistsAsync(blocked.UploadId));
        Assert.False(File.Exists(blocked.FullPath));
    }

    [Fact]
    public async Task MissingStorageRootDoesNotDiscardTheOnlyRecordOfAFile()
    {
        SeededUpload upload = await SeedAsync(Now.AddMinutes(-5), "retry-me");
        string offline = Path.Combine(_testDir, "offline");
        Directory.Move(_rootDir, offline);
        var store = CreateStore();
        StagedUploadPurgeResult result = await store.PurgeWithSummaryAsync();
        Assert.Equal(1, result.FileDeleteFailureCount);
        Assert.Equal(0, result.PurgedCount);
        Assert.True(await RowExistsAsync(upload.UploadId));
        Directory.Move(offline, _rootDir);
        Assert.Equal(1, await store.PurgeExpiredAsync());
        Assert.False(File.Exists(upload.FullPath));
        Assert.False(await RowExistsAsync(upload.UploadId));
    }

    [Fact]
    public async Task PurgeMalformedExpiryIsPreservedAndDoesNotBlockLaterRows()
    {
        SeededUpload malformed = await SeedAsync(
            expiresAt: Now.AddMinutes(-5), payload: "keep-me", rawExpiresAtUtc: "0000-not-a-date");
        SeededUpload good = await SeedAsync(expiresAt: Now.AddMinutes(-4), payload: "good");

        StagedUploadPurgeResult result = await CreateStore().PurgeWithSummaryAsync();

        Assert.Equal(1, result.InvalidExpiryCount);
        Assert.Equal(1, result.PurgedCount);
        Assert.True(await RowExistsAsync(malformed.UploadId));
        Assert.Equal("keep-me", await File.ReadAllTextAsync(malformed.FullPath));
        Assert.False(await RowExistsAsync(good.UploadId));
        Assert.False(File.Exists(good.FullPath));
    }

    [Fact]
    public async Task PurgeNonCanonicalOffsetNotYetDueIsPreservedByParsedGuard()
    {
        // Lexicographically due ("2026-12-13T11:30...") but chronologically 16:30Z (not due at 12:00Z).
        SeededUpload notDue = await SeedAsync(
            expiresAt: Now.AddHours(4), payload: "keep-me", rawExpiresAtUtc: "2026-12-13T11:30:00.0000000-05:00");

        StagedUploadPurgeResult result = await CreateStore().PurgeWithSummaryAsync();

        Assert.Equal(1, result.ScannedCount);
        Assert.Equal(1, result.NotYetDueCount);
        Assert.Equal(0, result.PurgedCount);
        Assert.True(await RowExistsAsync(notDue.UploadId));
        Assert.Equal("keep-me", await File.ReadAllTextAsync(notDue.FullPath));
    }

    [Fact]
    public async Task PurgeInvalidStoragePathRemovesOnlyMetadataAndNeverTouchesOutsideRoot()
    {
        string sentinelPath = Path.Combine(_testDir, "escape.stage");
        await File.WriteAllTextAsync(sentinelPath, "outside-root");
        SeededUpload invalid = await SeedAsync(
            expiresAt: Now.AddMinutes(-5), payload: "unused", createFile: false, storageRelativePath: "../escape.stage");
        SeededUpload good = await SeedAsync(expiresAt: Now.AddMinutes(-4), payload: "good");

        StagedUploadPurgeResult result = await CreateStore().PurgeWithSummaryAsync();

        Assert.Equal(1, result.InvalidPathCount);
        Assert.Equal(2, result.PurgedCount);
        Assert.False(await RowExistsAsync(invalid.UploadId));
        Assert.False(await RowExistsAsync(good.UploadId));
        Assert.Equal("outside-root", await File.ReadAllTextAsync(sentinelPath));
    }

    [Fact]
    public async Task PurgePreCancelledTokenDeletesNothing()
    {
        SeededUpload seeded = await SeedAsync(expiresAt: Now.AddMinutes(-5), payload: "payload");
        using CancellationTokenSource cts = new();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => CreateStore().PurgeWithSummaryAsync(cts.Token));

        Assert.True(await RowExistsAsync(seeded.UploadId));
        Assert.True(File.Exists(seeded.FullPath));
    }

    [Fact]
    public async Task PurgeCancelledBetweenBatchesStopsCleanlyAndNextRunResumes()
    {
        List<SeededUpload> seeded = [];
        for (int i = 0; i < 4; i++)
        {
            seeded.Add(await SeedAsync(expiresAt: Now.AddMinutes(-1 - i), payload: "payload"));
        }

        using CancellationTokenSource cts = new();
        CancelAfterFirstDeleteInterceptor interceptor = new(cts);
        IDbContextFactory<ServerOperationalDbContext> cancellingFactory = CreateFactory(interceptor);
        interceptor.Armed = true;

        FileSystemStagedUploadStore cancellingStore = CreateStore(factory: cancellingFactory, purgeBatchSize: 1);
        await Assert.ThrowsAsync<OperationCanceledException>(
            () => cancellingStore.PurgeWithSummaryAsync(cts.Token));

        // Exactly the first (earliest-expiry) row was deleted before cancellation took effect.
        int remainingBeforeResume = 0;
        foreach (SeededUpload upload in seeded)
        {
            if (await RowExistsAsync(upload.UploadId))
            {
                remainingBeforeResume++;
            }
        }

        Assert.Equal(3, remainingBeforeResume);

        StagedUploadPurgeResult resumed = await CreateStore(purgeBatchSize: 2).PurgeWithSummaryAsync();
        Assert.Equal(3, resumed.PurgedCount);
        foreach (SeededUpload upload in seeded)
        {
            Assert.False(await RowExistsAsync(upload.UploadId));
            Assert.False(File.Exists(upload.FullPath));
        }
    }

    [Fact]
    public async Task PurgeConcurrentWorkersPurgeEveryRowExactlyOnceWithoutErrors()
    {
        List<SeededUpload> expired = [];
        for (int i = 0; i < 20; i++)
        {
            expired.Add(await SeedAsync(expiresAt: Now.AddMinutes(-1 - i), payload: "payload"));
        }

        List<SeededUpload> valid = [];
        for (int i = 0; i < 3; i++)
        {
            valid.Add(await SeedAsync(expiresAt: Now.AddMinutes(30 + i), payload: "valid"));
        }

        FileSystemStagedUploadStore workerA = CreateStore(purgeBatchSize: 3);
        FileSystemStagedUploadStore workerB = CreateStore(purgeBatchSize: 4);

        StagedUploadPurgeResult[] results = await Task.WhenAll(
            workerA.PurgeWithSummaryAsync(),
            workerB.PurgeWithSummaryAsync());

        Assert.Equal(20, results.Sum(r => r.PurgedCount));
        foreach (SeededUpload upload in expired)
        {
            Assert.False(await RowExistsAsync(upload.UploadId));
            Assert.False(File.Exists(upload.FullPath));
        }

        foreach (SeededUpload upload in valid)
        {
            Assert.True(await RowExistsAsync(upload.UploadId));
            Assert.True(File.Exists(upload.FullPath));
        }
    }

    [Fact]
    public async Task PurgeBatchSizeOutsideSupportedRangeIsRejected()
    {
        FileSystemStagedUploadStore store = CreateStore(purgeBatchSize: 0);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.PurgeWithSummaryAsync());
    }

    [Fact]
    public void PurgeQueryTranslatesForPostgreSqlWithoutConnecting()
    {
        DbContextOptions<ServerOperationalDbContext> options = new DbContextOptionsBuilder<ServerOperationalDbContext>()
            .UseNpgsql("Host=localhost;Database=unused;Username=unused;Password=unused")
            .Options;
        using ServerOperationalDbContext db = new(options);

        string cutoff = FormatUtc(Now);
        string cursorExpires = FormatUtc(Now.AddMinutes(-2));
        string cursorId = "cursor";
        string sql = db.StagedUploads
            .FromSqlInterpolated($"""
                SELECT * FROM server_staged_uploads
                WHERE expires_at_utc <= {cutoff}
                  AND (expires_at_utc > {cursorExpires}
                       OR (expires_at_utc = {cursorExpires} AND upload_id > {cursorId}))
                """)
            .AsNoTracking()
            .OrderBy(u => u.ExpiresAtUtc)
            .ThenBy(u => u.UploadId)
            .Take(100)
            .Select(u => new { u.UploadId, u.ExpiresAtUtc, u.StorageRelativePath, u.SizeBytes })
            .ToQueryString();

        Assert.Contains("server_staged_uploads", sql);
    }

    [Fact]
    public async Task WorkerRunsPurgeAtStartupAndStopsPromptlyOnShutdown()
    {
        FakeStagedUploadStore store = new();
        StagedUploadPurgeService service = new(store);

        await service.StartAsync(CancellationToken.None);
        try
        {
            await WaitUntilAsync(() => store.PurgeCalls >= 1, TimeSpan.FromSeconds(10));
        }
        finally
        {
            await StopPromptlyAsync(service);
        }

        Assert.True(service.ExecuteTask?.IsCompletedSuccessfully == true);
    }

    [Fact]
    public async Task WorkerNonTransientFailureDoesNotRetryWithinSameRunAndServiceSurvives()
    {
        FakeStagedUploadStore store = new(failuresBeforeSuccess: int.MaxValue, failure: new InvalidOperationException("boom"));
        StagedUploadPurgeService service = new(store);

        await service.StartAsync(CancellationToken.None);
        try
        {
            await WaitUntilAsync(() => store.PurgeCalls >= 1, TimeSpan.FromSeconds(10));
            await Task.Delay(300);
            Assert.Equal(1, store.PurgeCalls);
        }
        finally
        {
            await StopPromptlyAsync(service);
        }
    }

    [Fact]
    public async Task WorkerCancellationDuringRetryIsReportedWithoutSchedulingAnotherCycle()
    {
        FakeStagedUploadStore store = new(failuresBeforeSuccess: 1, failure: new TimeoutException("transient"));
        BackgroundJobMetrics metrics = new();
        using StagedUploadPurgeService service = new(store, metrics);
        await service.StartAsync(CancellationToken.None);
        try
        {
            await WaitUntilAsync(() => metrics.ReadPurge().Status == "retrying", TimeSpan.FromSeconds(10));
        }
        finally
        {
            await StopPromptlyAsync(service);
        }
        PurgeJobSummary result = metrics.ReadPurge();
        Assert.Equal("cancelled", result.LastOutcome);
        Assert.Null(result.NextExpectedAtUtc);
        Assert.Equal(1, result.Attempts);
    }

    [Fact]
    public async Task WorkerTransientFailureRetriesWithDelayThenSucceeds()
    {
        FakeStagedUploadStore store = new(failuresBeforeSuccess: 1, failure: new TimeoutException("transient"));
        BackgroundJobMetrics metrics = new();
        StagedUploadPurgeService service = new(store, metrics);

        await service.StartAsync(CancellationToken.None);
        try
        {
            // The first retry delay is 5 seconds by design.
            await WaitUntilAsync(() => metrics.ReadPurge().Status == "waiting", TimeSpan.FromSeconds(15));
            Assert.Equal(2, store.PurgeCalls);
            Assert.Equal(2, metrics.ReadPurge().Attempts);
            Assert.Equal("succeeded", metrics.ReadPurge().LastOutcome);
        }
        finally
        {
            await StopPromptlyAsync(service);
        }
    }

    private FileSystemStagedUploadStore CreateStore(
        int purgeBatchSize = 100,
        IDbContextFactory<ServerOperationalDbContext>? factory = null)
    {
        StagedUploadOptions options = new()
        {
            RootDirectory = _rootDir,
            PurgeBatchSize = purgeBatchSize,
        };
        return new FileSystemStagedUploadStore(factory ?? _factory, _clock, Options.Create(options));
    }

    private TestDbContextFactory CreateFactory(params IInterceptor[] interceptors)
    {
        DbContextOptionsBuilder<ServerOperationalDbContext> builder = new DbContextOptionsBuilder<ServerOperationalDbContext>()
            .UseSqlite($"Data Source={_dbPath};Default Timeout=30");
        if (interceptors.Length > 0)
        {
            builder.AddInterceptors(interceptors);
        }

        return new TestDbContextFactory(builder.Options);
    }

    private async Task<SeededUpload> SeedAsync(
        DateTimeOffset expiresAt,
        string payload,
        bool createFile = true,
        bool consumed = false,
        bool asDirectory = false,
        string? rawExpiresAtUtc = null,
        string? storageRelativePath = null)
    {
        string uploadId = Guid.NewGuid().ToString("N");
        string relativePath = storageRelativePath ?? $"{Guid.NewGuid():N}.stage";
        string fullPath = Path.Combine(_rootDir, relativePath);
        long sizeBytes = Encoding.UTF8.GetByteCount(payload);

        if (asDirectory)
        {
            Directory.CreateDirectory(fullPath);
        }
        else if (createFile && storageRelativePath is null)
        {
            await File.WriteAllTextAsync(fullPath, payload);
        }

        await using ServerOperationalDbContext db = await _factory.CreateDbContextAsync();
        db.StagedUploads.Add(new ServerStagedUploadRow
        {
            UploadId = uploadId,
            ActorUserId = 1,
            SessionTokenHash = "test-session-hash",
            CycleCode = "collegial",
            SchoolYear = "2026/2027",
            TargetKind = "massar-roster",
            OriginalFileName = "original-name.xlsx",
            ContentSha256 = "test-sha256",
            SizeBytes = sizeBytes,
            StorageRelativePath = relativePath,
            CreatedAtUtc = FormatUtc(Now.AddHours(-2)),
            ExpiresAtUtc = rawExpiresAtUtc ?? FormatUtc(expiresAt),
            Consumed = consumed,
        });
        await db.SaveChangesAsync();

        return new SeededUpload(uploadId, relativePath, fullPath);
    }

    private async Task<bool> RowExistsAsync(string uploadId)
    {
        await using ServerOperationalDbContext db = await _factory.CreateDbContextAsync();
        return await db.StagedUploads.AsNoTracking().AnyAsync(u => u.UploadId == uploadId);
    }

    private static string FormatUtc(DateTimeOffset timestamp) =>
        timestamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (!condition())
        {
            if (stopwatch.Elapsed > timeout)
            {
                Assert.Fail($"Condition was not met within {timeout}.");
            }

            await Task.Delay(25);
        }
    }

    private static async Task StopPromptlyAsync(StagedUploadPurgeService service)
    {
        Task stopTask = service.StopAsync(CancellationToken.None);
        Task completed = await Task.WhenAny(stopTask, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.Same(stopTask, completed);
        await stopTask;
    }

    private sealed record SeededUpload(string UploadId, string RelativePath, string FullPath);

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class TestDbContextFactory(DbContextOptions<ServerOperationalDbContext> options)
        : IDbContextFactory<ServerOperationalDbContext>
    {
        public ServerOperationalDbContext CreateDbContext() => new(options);

        public Task<ServerOperationalDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new ServerOperationalDbContext(options));
        }
    }

    private sealed class CancelAfterFirstDeleteInterceptor(CancellationTokenSource cts) : DbCommandInterceptor
    {
        private int _fired;

        public bool Armed { get; set; }

        public override ValueTask<int> NonQueryExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            int result,
            CancellationToken cancellationToken)
        {
            if (Armed && Interlocked.Exchange(ref _fired, 1) == 0)
            {
                cts.Cancel();
            }

            return base.NonQueryExecutedAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class FakeStagedUploadStore(int failuresBeforeSuccess = 0, Exception? failure = null)
        : IServerStagedUploadStore
    {
        private int _purgeCalls;

        public int PurgeCalls => Volatile.Read(ref _purgeCalls);

        public Task<int> PurgeExpiredAsync(CancellationToken ct = default)
        {
            int call = Interlocked.Increment(ref _purgeCalls);
            if (call <= failuresBeforeSuccess)
            {
                return Task.FromException<int>(failure ?? new TimeoutException("transient"));
            }

            return Task.FromResult(0);
        }

        public Task<ImportStagedUploadResponse> StageAsync(
            Stream content, string originalFileName, long actorUserId, string sessionTokenHash,
            string cycleCode, string schoolYear, string targetKind, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<StagedUploadClaim> OpenVerifiedClaimAsync(
            string uploadId, long actorUserId, string sessionTokenHash,
            string cycleCode, string schoolYear, string targetKind, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task ConsumeAndDeleteAsync(
            string uploadId, long actorUserId, string sessionTokenHash, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
