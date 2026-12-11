using Pencil2.Domain.Importing;

namespace Pencil2.Application.ImportCenter;

/// <summary>
/// Reconciles durable <see cref="ImportBatchStatus.Started"/> attempts after startup.
/// It never replays an import. <see cref="ImportBatchStatus.Interrupted"/> is written
/// only when exclusion is proven, the executor is not this process, and the row shows
/// no committed write. Anything less stays <c>Started</c> and is reported unconfirmed.
/// A committed success or partial success is left as stored.
/// </summary>
public sealed class ImportAttemptRecovery
{
    private readonly IImportAttemptRecoveryStore _store;
    private readonly TimeProvider _clock;

    public ImportAttemptRecovery(IImportAttemptRecoveryStore store, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _clock = clock ?? TimeProvider.System;
    }

    public Task<IReadOnlyList<ImportAttemptResolution>> ReconcileAsync(
        ImportExecutorExclusion exclusion,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(exclusion);
        return ReconcileAsync(exclusion, ImportExecutorIdentity.Current, ct);
    }

    internal async Task<IReadOnlyList<ImportAttemptResolution>> ReconcileAsync(
        ImportExecutorExclusion exclusion,
        string liveExecutorId,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(exclusion);
        IReadOnlyList<ImportAttemptRecoveryRow> started =
            await _store.ListStartedAsync(ct).ConfigureAwait(false);
        if (started.Count == 0)
        {
            return [];
        }

        bool proven = exclusion.PreviousExecutorsCannotRun
            && !string.IsNullOrWhiteSpace(liveExecutorId);
        var resolutions = new List<ImportAttemptResolution>(started.Count);
        foreach (ImportAttemptRecoveryRow row in started)
        {
            resolutions.Add(await ReconcileOneAsync(row, proven, liveExecutorId, ct).ConfigureAwait(false));
        }

        return resolutions;
    }

    private async Task<ImportAttemptResolution> ReconcileOneAsync(
        ImportAttemptRecoveryRow row,
        bool proven,
        string liveExecutorId,
        CancellationToken ct)
    {
        if (!proven || !CanInterrupt(row, liveExecutorId))
        {
            return Unconfirmed(row);
        }

        bool marked = await _store.TryMarkInterruptedAsync(
            row.Id,
            _clock.GetUtcNow().UtcDateTime,
            ImportErrorCodes.ExecutorInterrupted,
            ct).ConfigureAwait(false);
        if (marked)
        {
            return new ImportAttemptResolution(
                row.Id,
                ImportBatchStatus.Interrupted,
                ImportErrorCodes.ExecutorInterrupted,
                OutcomeConfirmed: true);
        }

        ImportAttemptRecoveryRow? current = await _store.FindRecoveryAsync(row.Id, ct).ConfigureAwait(false);
        if (current is null)
        {
            return Unconfirmed(row);
        }

        if (current.Status is ImportBatchStatus.Succeeded or ImportBatchStatus.Partial)
        {
            return new ImportAttemptResolution(
                current.Id,
                current.Status,
                current.ErrorCode,
                OutcomeConfirmed: true);
        }

        if (current.Status == ImportBatchStatus.Started)
        {
            return Unconfirmed(current);
        }

        return new ImportAttemptResolution(
            current.Id,
            current.Status,
            current.ErrorCode,
            OutcomeConfirmed: true);
    }

    private static bool CanInterrupt(ImportAttemptRecoveryRow row, string liveExecutorId) =>
        row.Status == ImportBatchStatus.Started
        && !string.IsNullOrWhiteSpace(row.ExecutorInstanceId)
        && !string.Equals(row.ExecutorInstanceId, liveExecutorId, StringComparison.Ordinal)
        && row.CommittedCount == 0
        && row.SkippedCount == 0
        && row.RejectedCount == 0
        && row.GradeBatchId is null
        && row.FinishedAtUtc is null;

    private static ImportAttemptResolution Unconfirmed(ImportAttemptRecoveryRow row) =>
        new(row.Id, ImportBatchStatus.Started, ImportErrorCodes.AttemptOutcomeUnconfirmed, OutcomeConfirmed: false);
}
