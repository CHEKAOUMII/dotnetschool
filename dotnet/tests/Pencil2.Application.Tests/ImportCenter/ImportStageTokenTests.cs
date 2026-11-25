using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Tests.Auth;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter;

/// <summary>
/// Task 19 (N18): commit accepts only a preview-issued token, re-checks the source
/// and re-validates the staged rows before touching data.
/// </summary>
public sealed class ImportStageTokenTests : IDisposable
{
    private static readonly ActorContext Writer =
        new(1, "collegial", new HashSet<string> { "principal" });

    private readonly string _path = Path.Combine(
        Path.GetTempPath(), $"pencil2-stage-{Guid.NewGuid():N}.csv");

    public ImportStageTokenTests() => File.WriteAllText(_path, "code\nS1\n");

    public void Dispose()
    {
        try
        {
            File.Delete(_path);
        }
        catch (IOException)
        {
        }
    }

    private sealed class Reader : IImportReader
    {
        public bool CanRead(string fileName) => true;

        public Task<IReadOnlyList<ImportRow>> ReadAsync(
            string path, ImportKind kind, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ImportRow>>(
            [
                new ImportRow(1, new Dictionary<string, string?> { ["code"] = "S1" }),
                new ImportRow(2, new Dictionary<string, string?> { ["code"] = "S2" }),
            ]);
    }

    private sealed class Validator : IImportValidator
    {
        public int Calls { get; private set; }

        public Func<int, ImportReviewReport>? ReportFactory { get; set; }

        public ImportKind Kind => ImportKind.MassarStudents;

        public Task<ImportReviewReport> ValidateAsync(
            IReadOnlyList<ImportRow> rows, string fileName, ImportContext context, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(ReportFactory is null
                ? Review(rows.Count, Array.Empty<RowReject>())
                : ReportFactory(Calls));
        }
    }

    private sealed class PausedReader : IImportReader
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool CanRead(string fileName) => true;

        public async Task<IReadOnlyList<ImportRow>> ReadAsync(
            string path, ImportKind kind, CancellationToken ct = default)
        {
            Started.TrySetResult();
            await Continue.Task.WaitAsync(ct);
            return await new Reader().ReadAsync(path, kind, ct);
        }
    }

    private sealed class Committer : IImportCommitter
    {
        public int Calls { get; private set; }

        public IReadOnlyList<ImportRow> LastRows { get; private set; } = Array.Empty<ImportRow>();

        public ImportKind Kind => ImportKind.MassarStudents;

        public Task<ImportCommitResult> CommitAsync(
            IReadOnlyList<ImportRow> validRows, ImportReviewReport review, ImportContext context,
            CancellationToken ct = default)
        {
            Calls++;
            LastRows = validRows;
            return Task.FromResult(new ImportCommitResult(
                Kind, review.FileName, validRows.Count, 0, Array.Empty<RowReject>(), ImportSaveState.FullySaved));
        }
    }

    private sealed class PausedCommitter : IImportCommitter
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Calls { get; private set; }

        public ImportKind Kind => ImportKind.MassarStudents;

        public async Task<ImportCommitResult> CommitAsync(
            IReadOnlyList<ImportRow> validRows, ImportReviewReport review, ImportContext context,
            CancellationToken ct = default)
        {
            Calls++;
            Started.TrySetResult();
            await Continue.Task.WaitAsync(ct);
            return new ImportCommitResult(
                Kind, review.FileName, validRows.Count, 0, Array.Empty<RowReject>(), ImportSaveState.FullySaved);
        }
    }

    private sealed class AuditSink : IImportAuditSink
    {
        public int Calls { get; private set; }

        public Task RecordCommittedAsync(
            ImportCommitResult result, ImportContext context, CancellationToken ct = default)
        {
            Calls++;
            return Task.CompletedTask;
        }
    }

    private sealed class ImmediateUnit : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) =>
            work(ct);

        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) =>
            work(ct);
    }

    // Context() uses the 2025/2026 school year, so the pipeline's guard clock
    // must sit inside that year (1 Aug 2025 - 31 Jul 2026). Without an injected
    // clock the guard uses the system year and Preview fails before the reader
    // runs, leaving Token null. The same clock instance backs the stage store
    // so preview/commit observe one deterministic instant.
    private static FixedTestClock CurrentYearClock() =>
        new(new DateTimeOffset(2025, 10, 24, 9, 0, 0, TimeSpan.Zero));

    private static ImportReviewReport Review(int validRows, IReadOnlyList<RowReject> rejects) =>
        new(ImportKind.MassarStudents, "students.csv", 2, validRows, rejects, Array.Empty<string>(), true);

    private static ImportContext Context() =>
        new("2025/2026", "INST1", "collegial", 1);

    private static ImportPipeline Pipeline(
        Validator validator, IImportCommitter committer, AuditSink? audit = null, ImportStageStore? stages = null,
        FixedTestClock? clock = null)
    {
        FixedTestClock effectiveClock = clock ?? CurrentYearClock();
        return new(
            [new Reader()],
            [validator],
            [committer],
            new StubActorProvider(Writer),
            auditSink: audit,
            unitOfWork: audit is null ? null : new ImmediateUnit(),
            stages: stages ?? new ImportStageStore(effectiveClock),
            clock: effectiveClock);
    }

    [Fact]
    public async Task DoubleCommitReturnsAlreadyCommittedAndWritesOneAuditRow()
    {
        var validator = new Validator();
        var committer = new Committer();
        var audit = new AuditSink();
        ImportPipeline pipeline = Pipeline(validator, committer, audit);

        ImportPreview preview = await pipeline.PreviewAsync(
            ImportKind.MassarStudents, _path, Context());
        Assert.NotNull(preview.Token);

        var (first, firstFailure) = await pipeline.CommitAsync(preview.Token!);
        var (second, secondFailure) = await pipeline.CommitAsync(preview.Token!);

        Assert.Null(firstFailure);
        Assert.NotNull(first);
        Assert.Null(second);
        Assert.NotNull(secondFailure);
        Assert.Equal(ImportErrorCodes.AlreadyCommitted, secondFailure.Code);
        Assert.Equal(1, committer.Calls);
        Assert.Equal(1, audit.Calls);
        Assert.Equal(2, validator.Calls);
    }

    [Fact]
    public async Task FileChangedAfterPreviewIsRejectedWithSourceChanged()
    {
        var committer = new Committer();
        var audit = new AuditSink();
        ImportPipeline pipeline = Pipeline(new Validator(), committer, audit);

        ImportPreview preview = await pipeline.PreviewAsync(
            ImportKind.MassarStudents, _path, Context());
        await File.AppendAllTextAsync(_path, "S3\n");

        var (result, failure) = await pipeline.CommitAsync(preview.Token!);

        Assert.Null(result);
        Assert.NotNull(failure);
        Assert.Equal(ImportErrorCodes.SourceChanged, failure.Code);
        Assert.Equal(ImportSaveState.NoneSaved, failure.SaveState);
        Assert.Equal(0, committer.Calls);
        Assert.Equal(0, audit.Calls);
    }

    [Fact]
    public async Task ExpiredTokenIsRejectedWithoutCommitting()
    {
        var clock = CurrentYearClock();
        var store = new ImportStageStore(clock);
        var committer = new Committer();
        ImportPipeline pipeline = Pipeline(new Validator(), committer, stages: store, clock: clock);

        ImportPreview preview = await pipeline.PreviewAsync(
            ImportKind.MassarStudents, _path, Context());
        clock.Now = clock.Now.Add(ImportStageStore.DefaultLifetime).Add(TimeSpan.FromSeconds(1));

        var (result, failure) = await pipeline.CommitAsync(preview.Token!);

        Assert.Null(result);
        Assert.NotNull(failure);
        Assert.Equal(ImportErrorCodes.StageExpired, failure.Code);
        Assert.Equal(0, committer.Calls);
    }

    [Fact]
    public void StoreHoldsAFullFolderOfLivePreviewsForThirtyMinutes()
    {
        var clock = CurrentYearClock();
        var store = new ImportStageStore(clock);
        IReadOnlyList<ImportRow> rows = [new ImportRow(1, new Dictionary<string, string?> { ["code"] = "S1" })];

        var tokens = new List<ImportStageToken>();
        for (int index = 0; index < 400; index++)
        {
            tokens.Add(store.Register(
                ImportKind.Grades,
                $"notes-{index}.xlsx",
                string.Empty,
                null,
                rows,
                Review(1, Array.Empty<RowReject>()),
                Context()));
        }

        Assert.Equal(400, tokens.Select(token => token.Id).Distinct().Count());
        Assert.Equal(TimeSpan.FromMinutes(30), ImportStageStore.DefaultLifetime);
        ImportStageUsage usage = store.GetUsage();
        Assert.Equal(400, usage.LiveStages);
        Assert.Equal(400, usage.LiveRows);
        Assert.True(usage.LiveEstimatedBytes > 0);
        Assert.Equal(0, usage.CommittedTombstones);

        clock.Now = clock.Now.AddMinutes(29);
        foreach (ImportStageToken token in tokens)
        {
            ImportStage? stage = store.Claim(token, out string? error);
            Assert.NotNull(stage);
            Assert.Null(error);
        }

        Assert.Equal(400, store.GetUsage().LiveStages);
    }

    [Fact]
    public async Task BudgetExhaustionReturnsStructuredNoneSavedFailureWithoutRegisteringToken()
    {
        var clock = CurrentYearClock();
        var store = new ImportStageStore(
            clock,
            budget: new ImportStageBudgetOptions(
                MaxLiveStages: 2,
                MaxTotalRows: 100,
                MaxTotalEstimatedBytes: 1_000_000));
        ImportPipeline pipeline = Pipeline(
            new Validator(), new Committer(), stages: store, clock: clock);

        ImportPreview first = await pipeline.PreviewAsync(
            ImportKind.MassarStudents, _path, Context());
        ImportPreview second = await pipeline.PreviewAsync(
            ImportKind.MassarStudents, _path, Context());
        ImportPreview blocked = await pipeline.PreviewAsync(
            ImportKind.MassarStudents, _path, Context());

        Assert.NotNull(first.Token);
        Assert.NotNull(second.Token);
        Assert.Null(blocked.Review);
        Assert.Null(blocked.Token);
        Assert.NotNull(blocked.Failure);
        Assert.Equal(ImportErrorCodes.StageCapacityExceeded, blocked.Failure.Code);
        Assert.Equal(ImportSaveState.NoneSaved, blocked.Failure.SaveState);
        Assert.Equal(2, store.GetUsage().LiveStages);
    }

    [Fact]
    public void RowAndByteBudgetCeilingsRejectOversizedPreviewWithoutLeakingBudget()
    {
        var clock = CurrentYearClock();
        IReadOnlyList<ImportRow> rows =
        [
            new ImportRow(1, new Dictionary<string, string?> { ["code"] = "S1" }),
            new ImportRow(2, new Dictionary<string, string?> { ["code"] = "S2" }),
        ];
        ImportReviewReport review = Review(2, Array.Empty<RowReject>());

        var rowStore = new ImportStageStore(
            clock,
            budget: new ImportStageBudgetOptions(
                MaxLiveStages: 10,
                MaxTotalRows: 2,
                MaxTotalEstimatedBytes: 1_000_000));
        Assert.True(rowStore.TryRegister(
            ImportKind.MassarStudents, "one.csv", "one.csv", null, rows, review, Context(),
            out ImportStageToken? firstRowToken, out string? firstRowError));
        Assert.NotNull(firstRowToken);
        Assert.Null(firstRowError);
        ImportStageUsage rowUsageBefore = rowStore.GetUsage();

        Assert.False(rowStore.TryRegister(
            ImportKind.MassarStudents, "two.csv", "two.csv", null, rows, review, Context(),
            out ImportStageToken? rejectedRowToken, out string? rejectedRowError));
        Assert.Null(rejectedRowToken);
        Assert.Equal(ImportErrorCodes.StageCapacityExceeded, rejectedRowError);
        Assert.Equal(rowUsageBefore, rowStore.GetUsage());

        var byteStore = new ImportStageStore(
            clock,
            budget: new ImportStageBudgetOptions(
                MaxLiveStages: 10,
                MaxTotalRows: 100,
                MaxTotalEstimatedBytes: 700));
        Assert.True(byteStore.TryRegister(
            ImportKind.MassarStudents, "one.csv", "one.csv", null, rows, review, Context(),
            out ImportStageToken? firstByteToken, out string? firstByteError));
        Assert.NotNull(firstByteToken);
        Assert.Null(firstByteError);
        ImportStageUsage byteUsageBefore = byteStore.GetUsage();

        Assert.False(byteStore.TryRegister(
            ImportKind.MassarStudents, "two.csv", "two.csv", null, rows, review, Context(),
            out ImportStageToken? rejectedByteToken, out string? rejectedByteError));
        Assert.Null(rejectedByteToken);
        Assert.Equal(ImportErrorCodes.StageCapacityExceeded, rejectedByteError);
        Assert.Equal(byteUsageBefore, byteStore.GetUsage());
    }

    [Fact]
    public async Task DiscardTerminalCompletionAndExpiryEachReleaseBudgetAndAdmitNewPreview()
    {
        var clock = CurrentYearClock();
        var store = new ImportStageStore(
            clock,
            budget: new ImportStageBudgetOptions(
                MaxLiveStages: 1,
                MaxTotalRows: 100,
                MaxTotalEstimatedBytes: 1_000_000));
        ImportPipeline pipeline = Pipeline(
            new Validator(), new Committer(), stages: store, clock: clock);

        ImportPreview first = await pipeline.PreviewAsync(
            ImportKind.MassarStudents, _path, Context());
        Assert.NotNull(first.Token);
        ImportPreview blocked = await pipeline.PreviewAsync(
            ImportKind.MassarStudents, _path, Context());
        Assert.Equal(ImportErrorCodes.StageCapacityExceeded, blocked.Failure?.Code);

        pipeline.DiscardStage(first.Token);
        ImportStageUsage afterDiscard = store.GetUsage();
        Assert.Equal(0, afterDiscard.LiveStages);
        Assert.Equal(0, afterDiscard.LiveRows);
        Assert.Equal(0, afterDiscard.LiveEstimatedBytes);

        ImportPreview committedPreview = await pipeline.PreviewAsync(
            ImportKind.MassarStudents, _path, Context());
        Assert.NotNull(committedPreview.Token);
        var (committed, commitFailure) = await pipeline.CommitAsync(committedPreview.Token);
        Assert.NotNull(committed);
        Assert.Null(commitFailure);
        ImportStageUsage afterCommit = store.GetUsage();
        Assert.Equal(0, afterCommit.LiveStages);
        Assert.Equal(0, afterCommit.LiveRows);
        Assert.Equal(0, afterCommit.LiveEstimatedBytes);
        Assert.Equal(1, afterCommit.CommittedTombstones);

        ImportPreview replacement = await pipeline.PreviewAsync(
            ImportKind.MassarStudents, _path, Context());
        Assert.NotNull(replacement.Token);
        var (_, replayFailure) = await pipeline.CommitAsync(committedPreview.Token);
        Assert.Equal(ImportErrorCodes.AlreadyCommitted, replayFailure?.Code);

        clock.Now = clock.Now.Add(ImportStageStore.DefaultLifetime).AddSeconds(1);
        ImportPreview afterExpiry = await pipeline.PreviewAsync(
            ImportKind.MassarStudents, _path, Context());
        Assert.NotNull(afterExpiry.Token);
        ImportStageUsage usageAfterExpiry = store.GetUsage();
        Assert.Equal(1, usageAfterExpiry.LiveStages);
        Assert.Equal(0, usageAfterExpiry.CommittedTombstones);
    }

    [Fact]
    public async Task InFlightCommitRetainsBudgetUntilCompleteAndReleasesOnFailureWithContextChange()
    {
        var clock = CurrentYearClock();
        var store = new ImportStageStore(
            clock,
            budget: new ImportStageBudgetOptions(
                MaxLiveStages: 1,
                MaxTotalRows: 100,
                MaxTotalEstimatedBytes: 1_000_000));
        var committer = new PausedCommitter();
        ImportPipeline pipeline = Pipeline(
            new Validator(), committer, stages: store, clock: clock);
        ImportPreview preview = await pipeline.PreviewAsync(
            ImportKind.MassarStudents, _path, Context());
        Assert.NotNull(preview.Token);
        using var cancellation = new CancellationTokenSource();

        Task<(ImportCommitResult? Result, ImportFailure? Failure)> commit =
            pipeline.CommitAsync(preview.Token, cancellation.Token);
        await committer.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        ImportStageUsage whileCommitting = store.GetUsage();
        Assert.Equal(1, whileCommitting.LiveStages);
        Assert.Equal(2, whileCommitting.LiveRows);
        Assert.True(whileCommitting.LiveEstimatedBytes > 0);

        ImportPreview blocked = await pipeline.PreviewAsync(
            ImportKind.MassarStudents, _path, Context());
        Assert.Equal(ImportErrorCodes.StageCapacityExceeded, blocked.Failure?.Code);
        Assert.Equal(whileCommitting, store.GetUsage());

        Assert.Equal(0, store.InvalidatePending());
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => commit);
        ImportStageUsage afterRelease = store.GetUsage();
        Assert.Equal(0, afterRelease.LiveStages);
        Assert.Equal(0, afterRelease.LiveRows);
        Assert.Equal(0, afterRelease.LiveEstimatedBytes);
        Assert.Equal(0, afterRelease.CommittedTombstones);

        var (_, staleFailure) = await pipeline.CommitAsync(preview.Token);
        Assert.Equal(ImportErrorCodes.StageExpired, staleFailure?.Code);
        ImportPreview replacement = await pipeline.PreviewAsync(
            ImportKind.MassarStudents, _path, Context());
        Assert.NotNull(replacement.Token);
        Assert.Equal(1, store.GetUsage().LiveStages);
    }

    [Fact]
    public async Task ActiveCommitSurvivesExpiryCleanupAndRejectsConcurrentCommit()
    {
        var clock = CurrentYearClock();
        var store = new ImportStageStore(clock);
        var committer = new PausedCommitter();
        ImportPipeline pipeline = Pipeline(new Validator(), committer, stages: store, clock: clock);
        ImportPreview preview = await pipeline.PreviewAsync(ImportKind.MassarStudents, _path, Context());
        Assert.NotNull(preview.Token);

        Task<(ImportCommitResult? Result, ImportFailure? Failure)> first = pipeline.CommitAsync(preview.Token);
        await committer.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        clock.Now = clock.Now.AddMinutes(31);
        ImportPreview cleanupPreview = await pipeline.PreviewAsync(
            ImportKind.MassarStudents, _path, Context());
        pipeline.DiscardStage(cleanupPreview.Token);
        var (_, concurrentFailure) = await pipeline.CommitAsync(preview.Token);
        Assert.Equal(ImportErrorCodes.AlreadyCommitted, concurrentFailure?.Code);

        committer.Continue.SetResult();
        var (committed, failure) = await first;
        Assert.Null(failure);
        Assert.NotNull(committed);
        ImportStageUsage usage = store.GetUsage();
        Assert.Equal(0, usage.LiveStages);
        Assert.Equal(0, usage.LiveRows);
        Assert.Equal(0, usage.LiveEstimatedBytes);
        Assert.Equal(1, usage.CommittedTombstones);
        var (_, secondFailure) = await pipeline.CommitAsync(preview.Token);
        Assert.Equal(ImportErrorCodes.AlreadyCommitted, secondFailure?.Code);
    }

    [Fact]
    public async Task CancelledCommitCanBeRetriedBeforeExpiry()
    {
        var committer = new PausedCommitter();
        ImportPipeline pipeline = Pipeline(new Validator(), committer);
        ImportPreview preview = await pipeline.PreviewAsync(ImportKind.MassarStudents, _path, Context());
        Assert.NotNull(preview.Token);
        using var cancellation = new CancellationTokenSource();

        Task<(ImportCommitResult? Result, ImportFailure? Failure)> first = pipeline.CommitAsync(preview.Token, cancellation.Token);
        await committer.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

        committer.Continue.SetResult();
        var (committed, failure) = await pipeline.CommitAsync(preview.Token);
        Assert.Null(failure);
        Assert.NotNull(committed);
    }

    [Fact]
    public async Task DiscardDuringCommitDoesNotEraseCompletedStage()
    {
        var committer = new PausedCommitter();
        ImportPipeline pipeline = Pipeline(new Validator(), committer);
        ImportPreview preview = await pipeline.PreviewAsync(ImportKind.MassarStudents, _path, Context());
        Assert.NotNull(preview.Token);

        Task<(ImportCommitResult? Result, ImportFailure? Failure)> first = pipeline.CommitAsync(preview.Token);
        await committer.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        pipeline.DiscardStage(preview.Token);
        committer.Continue.SetResult();
        var (committed, failure) = await first;
        Assert.Null(failure);
        Assert.NotNull(committed);
        var (_, secondFailure) = await pipeline.CommitAsync(preview.Token);
        Assert.Equal(ImportErrorCodes.AlreadyCommitted, secondFailure?.Code);
    }

    [Fact]
    public async Task CommitRevalidatesAndDropsRowsTheSecondReviewRejects()
    {
        var validator = new Validator
        {
            ReportFactory = call => call == 1
                ? Review(2, Array.Empty<RowReject>())
                : Review(1, [new RowReject(2, "STUDENT_CODE_MISSING", null)]),
        };
        var committer = new Committer();
        ImportPipeline pipeline = Pipeline(validator, committer);

        ImportPreview preview = await pipeline.PreviewAsync(
            ImportKind.MassarStudents, _path, Context());
        var (result, failure) = await pipeline.CommitAsync(preview.Token!);

        Assert.Null(failure);
        Assert.NotNull(result);
        Assert.Equal(2, validator.Calls);
        Assert.Equal(1, committer.Calls);
        Assert.Equal(1, Assert.Single(committer.LastRows).RowNumber);
    }

    [Fact]
    public async Task CommitRejectedWhenActorUserIdDiffersFromStage()
    {
        var validator = new Validator();
        var committer = new Committer();
        var clock = CurrentYearClock();
        var store = new ImportStageStore(clock);
        ImportPipeline pipeline1 = new(
            [new Reader()],
            [validator],
            [committer],
            new StubActorProvider(new ActorContext(1, "collegial", new HashSet<string> { "principal" })),
            stages: store,
            clock: clock);

        ImportPreview preview = await pipeline1.PreviewAsync(
            ImportKind.MassarStudents, _path, Context());
        Assert.NotNull(preview.Token);

        ImportPipeline pipeline2 = new(
            [new Reader()],
            [validator],
            [committer],
            new StubActorProvider(new ActorContext(2, "collegial", new HashSet<string> { "principal" })),
            stages: store,
            clock: clock);

        var (result, failure) = await pipeline2.CommitAsync(preview.Token!);

        Assert.Null(result);
        Assert.NotNull(failure);
        Assert.Equal(ImportErrorCodes.Forbidden, failure.Code);
        Assert.Equal(0, committer.Calls);
    }

    [Fact]
    public async Task CommitRejectedWhenActorCycleDiffersFromStage()
    {
        var validator = new Validator();
        var committer = new Committer();
        var clock = CurrentYearClock();
        var store = new ImportStageStore(clock);
        ImportPipeline pipeline1 = new(
            [new Reader()],
            [validator],
            [committer],
            new StubActorProvider(new ActorContext(1, "collegial", new HashSet<string> { "principal" })),
            stages: store,
            clock: clock);

        ImportPreview preview = await pipeline1.PreviewAsync(
            ImportKind.MassarStudents, _path, Context());
        Assert.NotNull(preview.Token);

        ImportPipeline pipeline2 = new(
            [new Reader()],
            [validator],
            [committer],
            new StubActorProvider(new ActorContext(1, "qualifiant", new HashSet<string> { "principal" })),
            stages: store,
            clock: clock);

        var (result, failure) = await pipeline2.CommitAsync(preview.Token!);

        Assert.Null(result);
        Assert.NotNull(failure);
        Assert.Equal(ImportErrorCodes.CycleMismatch, failure.Code);
        Assert.Equal(0, committer.Calls);
    }

    [Fact]
    public async Task InvalidatePendingPreventsReplayAfterSwitchingAwayAndBack()
    {
        var validator = new Validator();
        var committer = new Committer();
        var clock = CurrentYearClock();
        var store = new ImportStageStore(clock);
        ImportPipeline pipeline = new(
            [new Reader()],
            [validator],
            [committer],
            new StubActorProvider(new ActorContext(1, "collegial", new HashSet<string> { "principal" })),
            stages: store,
            clock: clock);

        ImportPreview preview = await pipeline.PreviewAsync(
            ImportKind.MassarStudents, _path, Context());
        Assert.NotNull(preview.Token);

        // Context switch away (e.g. year or cycle changed in session) invalidates pending stages
        store.InvalidatePending();

        // Switching back to the original context does not allow reusing the old token
        var (result, failure) = await pipeline.CommitAsync(preview.Token!);

        Assert.Null(result);
        Assert.NotNull(failure);
        Assert.Equal(ImportErrorCodes.StageExpired, failure.Code);
        Assert.Equal(0, committer.Calls);
    }

    [Fact]
    public async Task InvalidatePendingPreservesClaimedInFlightCommits()
    {
        var committer = new PausedCommitter();
        var clock = CurrentYearClock();
        var store = new ImportStageStore(clock);
        ImportPipeline pipeline = Pipeline(new Validator(), committer, stages: store, clock: clock);
        ImportPreview preview = await pipeline.PreviewAsync(ImportKind.MassarStudents, _path, Context());
        Assert.NotNull(preview.Token);

        Task<(ImportCommitResult? Result, ImportFailure? Failure)> commitTask = pipeline.CommitAsync(preview.Token);
        await committer.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // While commit is in-flight (Status == Committing), a destination/context switch occurs
        int invalidated = store.InvalidatePending();
        Assert.Equal(0, invalidated); // Claimed stage was not pending, so not removed

        committer.Continue.SetResult();
        var (committed, failure) = await commitTask;

        Assert.Null(failure);
        Assert.NotNull(committed);
        Assert.Equal(1, committer.Calls);
    }

    [Fact]
    public async Task ContextChangeDuringCancelledCommitPreventsRetryOfOldToken()
    {
        var committer = new PausedCommitter();
        ImportPipeline pipeline = Pipeline(new Validator(), committer);
        ImportPreview preview = await pipeline.PreviewAsync(ImportKind.MassarStudents, _path, Context());
        Assert.NotNull(preview.Token);
        using var cancellation = new CancellationTokenSource();

        var committing = pipeline.CommitAsync(preview.Token, cancellation.Token);
        await committer.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        pipeline.InvalidatePendingStages();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => committing);

        committer.Continue.SetResult();
        var (result, failure) = await pipeline.CommitAsync(preview.Token);

        Assert.Null(result);
        Assert.Equal(ImportErrorCodes.StageExpired, failure?.Code);
        Assert.Equal(1, committer.Calls);
    }

    [Fact]
    public async Task ContextChangeDuringPreviewPreventsLateTokenFromBeingCommitted()
    {
        var reader = new PausedReader();
        var committer = new Committer();
        var clock = CurrentYearClock();
        ImportPipeline pipeline = new(
            [reader], [new Validator()], [committer], new StubActorProvider(Writer),
            stages: new ImportStageStore(clock), clock: clock);

        var previewing = pipeline.PreviewAsync(ImportKind.MassarStudents, _path, Context());
        await reader.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        pipeline.InvalidatePendingStages();
        reader.Continue.SetResult();
        ImportPreview preview = await previewing;
        Assert.NotNull(preview.Token);

        var (result, failure) = await pipeline.CommitAsync(preview.Token);

        Assert.Null(result);
        Assert.Equal(ImportErrorCodes.StageExpired, failure?.Code);
        Assert.Equal(0, committer.Calls);

        var freshPreview = await pipeline.PreviewAsync(ImportKind.MassarStudents, _path, Context());
        Assert.NotNull(freshPreview.Token);
        var (freshResult, freshFailure) = await pipeline.CommitAsync(freshPreview.Token);
        Assert.Null(freshFailure);
        Assert.NotNull(freshResult);
    }

    [Fact]
    public async Task PreviewForNonCurrentYearReturnsFailureWithoutToken()
    {
        var committer = new Committer();
        ImportPipeline pipeline = Pipeline(new Validator(), committer);

        ImportPreview preview = await pipeline.PreviewAsync(
            ImportKind.MassarStudents, _path, new ImportContext("2024/2025", "INST1", "collegial", 1));

        Assert.Null(preview.Token);
        Assert.NotNull(preview.Failure);
        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, preview.Failure.Code);
        Assert.Equal(0, committer.Calls);
    }

    [Fact]
    public void BudgetOptionsDefaultsAndValidationEnforcePositiveCeilingsAndRegisterThrowsWhenExhausted()
    {
        ImportStageBudgetOptions defaults = ImportStageBudgetOptions.Default;
        Assert.Equal(600, defaults.MaxLiveStages);
        Assert.Equal(250_000, defaults.MaxTotalRows);
        Assert.Equal(128L * 1024 * 1024, defaults.MaxTotalEstimatedBytes);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ImportStageStore(budget: new ImportStageBudgetOptions(MaxLiveStages: 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ImportStageStore(budget: new ImportStageBudgetOptions(MaxTotalRows: 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ImportStageStore(budget: new ImportStageBudgetOptions(MaxTotalEstimatedBytes: -1)));

        var clock = CurrentYearClock();
        var store = new ImportStageStore(clock, budget: new ImportStageBudgetOptions(MaxLiveStages: 1));
        ImportRow[] rows = [new ImportRow(1, new Dictionary<string, string?> { ["code"] = "S1" })];
        ImportReviewReport review = Review(1, Array.Empty<RowReject>());

        store.Register(ImportKind.MassarStudents, "one.csv", "one.csv", null, rows, review, Context());

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() =>
            store.Register(ImportKind.MassarStudents, "two.csv", "two.csv", null, rows, review, Context()));
        Assert.Equal(ImportErrorCodes.StageCapacityExceeded, ex.Message);
    }

    [Fact]
    public void CommittedTombstonesEvictOldestExpiringEntriesAtCapAndRejectNonCommittingComplete()
    {
        var clock = CurrentYearClock();
        var store = new ImportStageStore(
            clock,
            lifetime: TimeSpan.FromMinutes(30),
            budget: new ImportStageBudgetOptions(
                MaxLiveStages: 5_000,
                MaxTotalRows: 100_000,
                MaxTotalEstimatedBytes: 128L * 1024 * 1024));
        ImportRow[] rows = [new ImportRow(1, new Dictionary<string, string?> { ["code"] = "S1" })];
        ImportReviewReport review = Review(1, Array.Empty<RowReject>());

        Assert.True(store.TryRegister(
            ImportKind.MassarStudents, "pending.csv", "pending.csv", null, rows, review, Context(),
            out ImportStageToken? pendingOnly, out _));
        store.Complete(pendingOnly!);
        Assert.Equal(0, store.GetUsage().CommittedTombstones);
        Assert.Equal(1, store.GetUsage().LiveStages);
        store.Discard(pendingOnly);

        ImportStageToken? earliestCompleted = null;
        ImportStageToken? latestCompleted = null;
        for (int i = 0; i < 4097; i++)
        {
            Assert.True(store.TryRegister(
                ImportKind.MassarStudents, $"f{i}.csv", $"f{i}.csv", null, rows, review, Context(),
                out ImportStageToken? token, out _));
            Assert.NotNull(store.Claim(token!, out _));
            store.Complete(token!);
            earliestCompleted ??= token;
            latestCompleted = token;
            clock.Now = clock.Now.AddMilliseconds(1);
        }

        ImportStageUsage usage = store.GetUsage();
        Assert.Equal(0, usage.LiveStages);
        Assert.Equal(4096, usage.CommittedTombstones);

        Assert.Null(store.Claim(earliestCompleted!, out string? evictedError));
        Assert.Equal(ImportErrorCodes.StageExpired, evictedError);
        Assert.Null(store.Claim(latestCompleted!, out string? retainedError));
        Assert.Equal(ImportErrorCodes.AlreadyCommitted, retainedError);
    }
}
