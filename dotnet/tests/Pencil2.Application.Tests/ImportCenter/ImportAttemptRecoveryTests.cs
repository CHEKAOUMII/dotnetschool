using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Importing;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter;

public sealed class ImportAttemptRecoveryTests
{
    private static readonly DateTime StartedAt = new(2026, 11, 4, 9, 0, 0, DateTimeKind.Utc);
    private const string LiveExecutor = "live-executor";
    private const string DeadExecutor = "dead-executor";

    [Fact]
    public async Task UnprovenExclusionLeavesStartedUnconfirmedAndDoesNotWrite()
    {
        var store = new MemoryRecoveryStore(Clean(1, DeadExecutor));
        var recovery = new ImportAttemptRecovery(store, new FixedClock());

        IReadOnlyList<ImportAttemptResolution> results =
            await recovery.ReconcileAsync(ImportExecutorExclusion.Unproven, LiveExecutor, CancellationToken.None);

        ImportAttemptResolution only = Assert.Single(results);
        Assert.Equal(1, only.AttemptId);
        Assert.Equal(ImportBatchStatus.Started, only.Status);
        Assert.Equal(ImportErrorCodes.AttemptOutcomeUnconfirmed, only.ReasonCode);
        Assert.False(only.OutcomeConfirmed);
        Assert.Empty(store.Interrupted);
    }

    [Fact]
    public async Task ProvenStopWithNoCommittedWriteMarksInterruptedOnce()
    {
        var store = new MemoryRecoveryStore(Clean(4, DeadExecutor));
        var recovery = new ImportAttemptRecovery(store, new FixedClock());

        IReadOnlyList<ImportAttemptResolution> results =
            await recovery.ReconcileAsync(ImportExecutorExclusion.Proven, LiveExecutor, CancellationToken.None);

        ImportAttemptResolution only = Assert.Single(results);
        Assert.Equal(ImportBatchStatus.Interrupted, only.Status);
        Assert.Equal(ImportErrorCodes.ExecutorInterrupted, only.ReasonCode);
        Assert.True(only.OutcomeConfirmed);
        Assert.Equal(4, Assert.Single(store.Interrupted));
        Assert.Equal(ImportBatchStatus.Interrupted, store.Rows[4].Status);
    }

    [Fact]
    public async Task TheLiveExecutorAndAContradictoryStartedRowStayUnconfirmed()
    {
        ImportAttemptRecoveryRow live = Clean(1, LiveExecutor);
        ImportAttemptRecoveryRow graded = Clean(2, DeadExecutor) with { GradeBatchId = 9 };
        ImportAttemptRecoveryRow counted = Clean(3, DeadExecutor) with { CommittedCount = 1 };
        var store = new MemoryRecoveryStore(live, graded, counted);
        var recovery = new ImportAttemptRecovery(store, new FixedClock());

        IReadOnlyList<ImportAttemptResolution> results =
            await recovery.ReconcileAsync(ImportExecutorExclusion.Proven, LiveExecutor, CancellationToken.None);

        Assert.Equal(3, results.Count);
        Assert.All(results, result =>
        {
            Assert.Equal(ImportBatchStatus.Started, result.Status);
            Assert.False(result.OutcomeConfirmed);
            Assert.Equal(ImportErrorCodes.AttemptOutcomeUnconfirmed, result.ReasonCode);
        });
        Assert.Empty(store.Interrupted);
    }

    [Fact]
    public async Task ACommittedSuccessIsNotOverwrittenWhenInterruptionLoses()
    {
        var store = new MemoryRecoveryStore(Clean(8, DeadExecutor));
        store.OnInterrupt = id =>
        {
            store.Rows[id] = store.Rows[id] with
            {
                Status = ImportBatchStatus.Succeeded,
                ErrorCode = null,
                CommittedCount = 2,
            };
            return false;
        };
        var recovery = new ImportAttemptRecovery(store, new FixedClock());

        ImportAttemptResolution result = Assert.Single(
            await recovery.ReconcileAsync(ImportExecutorExclusion.Proven, LiveExecutor, CancellationToken.None));

        Assert.Equal(ImportBatchStatus.Succeeded, result.Status);
        Assert.True(result.OutcomeConfirmed);
        Assert.Null(result.ReasonCode);
        Assert.Equal(ImportBatchStatus.Succeeded, store.Rows[8].Status);
        Assert.Equal(2, store.Rows[8].CommittedCount);
    }

    [Fact]
    public async Task ACommittedPartialSuccessIsKeptWhenTheResponseWasLost()
    {
        var store = new MemoryRecoveryStore(Clean(9, DeadExecutor));
        store.OnInterrupt = id =>
        {
            store.Rows[id] = store.Rows[id] with
            {
                Status = ImportBatchStatus.Partial,
                CommittedCount = 1,
                RejectedCount = 1,
            };
            return false;
        };
        var recovery = new ImportAttemptRecovery(store, new FixedClock());

        ImportAttemptResolution result = Assert.Single(
            await recovery.ReconcileAsync(ImportExecutorExclusion.Proven, LiveExecutor, CancellationToken.None));

        Assert.Equal(ImportBatchStatus.Partial, result.Status);
        Assert.True(result.OutcomeConfirmed);
        Assert.Equal(ImportBatchStatus.Partial, store.Rows[9].Status);
    }

    private static ImportAttemptRecoveryRow Clean(long id, string executor) =>
        new(id, ImportBatchStatus.Started, executor, 0, 0, 0, null, null, null);

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() =>
            new(2026, 11, 4, 10, 0, 0, TimeSpan.Zero);
    }

    private sealed class MemoryRecoveryStore : IImportAttemptRecoveryStore
    {
        public MemoryRecoveryStore(params ImportAttemptRecoveryRow[] rows)
        {
            Rows = rows.ToDictionary(row => row.Id);
        }

        public Dictionary<long, ImportAttemptRecoveryRow> Rows { get; }

        public List<long> Interrupted { get; } = [];

        public Func<long, bool>? OnInterrupt { get; set; }

        public Task<IReadOnlyList<ImportAttemptRecoveryRow>> ListStartedAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ImportAttemptRecoveryRow>>(
                Rows.Values.Where(row => row.Status == ImportBatchStatus.Started).OrderBy(row => row.Id).ToArray());

        public Task<ImportAttemptRecoveryRow?> FindRecoveryAsync(long batchId, CancellationToken ct = default) =>
            Task.FromResult(Rows.TryGetValue(batchId, out ImportAttemptRecoveryRow? row) ? row : null);

        public Task<bool> TryMarkInterruptedAsync(
            long batchId, DateTime finishedAtUtc, string reasonCode, CancellationToken ct = default)
        {
            if (OnInterrupt is not null)
            {
                return Task.FromResult(OnInterrupt(batchId));
            }

            if (!Rows.TryGetValue(batchId, out ImportAttemptRecoveryRow? row)
                || row.Status != ImportBatchStatus.Started)
            {
                return Task.FromResult(false);
            }

            Rows[batchId] = row with
            {
                Status = ImportBatchStatus.Interrupted,
                FinishedAtUtc = finishedAtUtc,
                ErrorCode = reasonCode,
            };
            Interrupted.Add(batchId);
            return Task.FromResult(true);
        }
    }
}
