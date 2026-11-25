// Import-boundary ticket 03/04: persistence port for the general import-attempt
// ledger. The store owns the import_batches table; callers never touch it
// directly. Authorization stays with the caller — FindAsync is an internal
// persistence read, not a permission-free application history endpoint.

using Pencil2.Domain.Importing;

namespace Pencil2.Application.ImportCenter;

/// <summary>
/// Persistence contract for durable import attempts. CreateStarted commits the
/// <see cref="ImportBatchStatus.Started"/> row on its own; Complete joins the
/// ambient unit of work when one is active, so domain writes, audit and the
/// terminal outcome commit or roll back together.
/// </summary>
public interface IImportBatchStore
{
    /// <summary>
    /// Creates the Started attempt row and returns its generated id.
    /// This is a short, standalone metadata operation: it must refuse to run
    /// inside an already-active ambient data unit (e.g. by throwing
    /// <see cref="InvalidOperationException"/>), because the Started row must
    /// commit before any academic write begins and must survive a rolled-back
    /// import.
    /// </summary>
    /// <param name="batch">
    /// The Started attempt to persist; must describe an uncommitted Started
    /// state with no finish timestamp, zero result counters and a non-empty
    /// executor identity.
    /// </param>
    Task<long> CreateStartedAsync(ImportBatch batch, CancellationToken ct = default);

    /// <summary>
    /// Conditionally changes the Started row to the completion's terminal status,
    /// exactly once. Joins the ambient unit of work when one is active; otherwise
    /// owns a short standalone operation so the outcome commits on its own.
    /// </summary>
    /// <remarks>
    /// The Started-to-terminal transition must rely on actual persistence
    /// concurrency/transaction protection (a conditional update matching the
    /// stored Started status), not a read-then-write race; the first terminal
    /// outcome wins. Returns false when the batch is missing or already terminal.
    /// Rejections: a Started status, negative counters and a default finish time are
    /// refused (the Started-status, negative-counter and default-time cases are also
    /// rejected by the <see cref="ImportBatchCompletion"/> contract itself); a completion
    /// whose finish timestamp precedes the stored start is refused.
    /// <paramref name="batchId"/> must be positive.
    /// </remarks>
    /// <returns>True when this call applied the transition; false otherwise.</returns>
    Task<bool> CompleteAsync(long batchId, ImportBatchCompletion completion, CancellationToken ct = default);

    /// <summary>
    /// Loads one attempt row by id. Internal persistence port: callers must apply
    /// their own authorization before exposing the result to any user-visible
    /// surface. Attempts whose context cannot be resolved must not become globally
    /// visible through this call.
    /// </summary>
    Task<ImportBatch?> FindAsync(long batchId, CancellationToken ct = default);
}
