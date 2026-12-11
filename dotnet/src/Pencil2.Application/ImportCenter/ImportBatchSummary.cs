// Import-boundary ticket 04 (metadata milestone): typed immutable metadata
// summary of one import attempt. Never the EF/domain entity, never audit JSON
// and never raw evidence. Counter semantics match ImportBatchCompletion: counts
// describe what committed, skipped or was rejected, not a partition of source
// records. Raw evidence stays unavailable until ticket 05 gates retention.

using Pencil2.Domain.Importing;

namespace Pencil2.Application.ImportCenter;

/// <summary>
/// Immutable metadata view of one attempt in the <c>import_batches</c> ledger.
/// Source hash and executor process identity are deliberately omitted; they are
/// operational diagnostics, not history. Unknown-context refusal attempts are
/// exposed only through <see cref="ImportBatchHistoryService.GetAsync"/> and
/// only minimally (see <see cref="HasKnownContext"/>).
/// </summary>
public sealed record ImportBatchSummary(
    long Id,
    ImportBatchStatus Status,
    DateTime StartedAtUtc,
    DateTime? FinishedAtUtc,
    string? Kind,
    string? SchoolYear,
    string? CycleCode,
    string? SourceFileName,
    string? ErrorCode,
    int CommittedCount,
    int SkippedCount,
    int RejectedCount,
    string? CountUnit,
    int? GradeBatchId,
    string RawCoverage)
{
    /// <summary>
    /// True when the attempt was bound to a school year and cycle. False marks a
    /// minimal unknown-context refusal record: own exact-id exposure only, never
    /// listed, never visible to another actor or to another year/cycle.
    /// </summary>
    public bool HasKnownContext =>
        !string.IsNullOrWhiteSpace(SchoolYear) && !string.IsNullOrWhiteSpace(CycleCode);

    /// <summary>
    /// False while the attempt is still <see cref="ImportBatchStatus.Started"/>.
    /// A started attempt is an unconfirmed outcome until a terminal status is recorded.
    /// </summary>
    public bool OutcomeConfirmed => Status != ImportBatchStatus.Started;
}
