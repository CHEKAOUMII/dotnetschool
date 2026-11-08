// Import-boundary ticket 04 (metadata milestone): scoped read port over the
// import-attempt ledger, kept separate from the writer IImportBatchStore so the
// writer contract and its existing doubles stay untouched. Infrastructure
// implements it with WHERE-clause scoping; it is an internal persistence
// boundary, not a permission-free history endpoint. Authorization and
// known-context resolution happen in ImportBatchHistoryService before this
// port is called.

namespace Pencil2.Application.ImportCenter;

/// <summary>
/// Read-only port for the general import-attempt ledger. Implementations must
/// scope rows in the query itself (never load-then-filter), project typed
/// summaries directly, and stay free of raw-evidence access.
/// </summary>
public interface IImportBatchHistoryReader
{
    /// <summary>
    /// One actor's attempts bound to <paramref name="schoolYear"/> and
    /// <paramref name="cycleCode"/>, newest first (start time desc, then id desc),
    /// capped at <paramref name="maxCount"/>. Attempts with unknown context are
    /// excluded by the scope predicate. <paramref name="schoolYear"/> and
    /// <paramref name="cycleCode"/> are expected to be already validated/trimmed
    /// by the caller.
    /// </summary>
    Task<IReadOnlyList<ImportBatchSummary>> ListInScopeAsync(
        long actorUserId,
        string schoolYear,
        string cycleCode,
        int maxCount,
        CancellationToken ct = default);

    /// <summary>
    /// The actor's own attempt with the given id, regardless of bound context —
    /// null when missing or owned by someone else. The caller applies the final
    /// year/cycle scope or the minimal unknown-context projection; no other
    /// actor's row is ever returned.
    /// </summary>
    Task<ImportBatchSummary?> FindOwnAsync(
        long batchId,
        long actorUserId,
        CancellationToken ct = default);
}
