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

        clock.Now = clock.Now.AddMinutes(29);
        foreach (ImportStageToken token in tokens)
        {
            ImportStage? stage = store.Claim(token, out string? error);
            Assert.NotNull(stage);
            Assert.Null(error);
        }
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
        await pipeline.PreviewAsync(ImportKind.MassarStudents, _path, Context());
        var (_, concurrentFailure) = await pipeline.CommitAsync(preview.Token);
        Assert.Equal(ImportErrorCodes.AlreadyCommitted, concurrentFailure?.Code);

        committer.Continue.SetResult();
        var (committed, failure) = await first;
        Assert.Null(failure);
        Assert.NotNull(committed);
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
}
