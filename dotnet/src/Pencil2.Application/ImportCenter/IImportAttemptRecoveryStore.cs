namespace Pencil2.Application.ImportCenter;

/// <summary>
/// Metadata operations for reconciling <c>Started</c> import attempts. Implementations
/// list and update attempt rows only; they do not replay an import or read raw evidence.
/// <see cref="TryMarkInterruptedAsync"/> must be a conditional update that loses to any
/// terminal outcome already stored, including a committed success or partial success.
/// </summary>
public interface IImportAttemptRecoveryStore
{
    Task<IReadOnlyList<ImportAttemptRecoveryRow>> ListStartedAsync(CancellationToken ct = default);

    Task<ImportAttemptRecoveryRow?> FindRecoveryAsync(long batchId, CancellationToken ct = default);

    /// <summary>
    /// Marks a clean <c>Started</c> row <c>Interrupted</c> in its own short transaction.
    /// Returns false when the row is missing or no longer a clean started attempt, and
    /// must not change a row that already has a terminal status.
    /// </summary>
    Task<bool> TryMarkInterruptedAsync(
        long batchId,
        DateTime finishedAtUtc,
        string reasonCode,
        CancellationToken ct = default);
}
