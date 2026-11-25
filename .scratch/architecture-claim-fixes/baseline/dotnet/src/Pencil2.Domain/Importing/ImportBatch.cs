// Import-boundary tickets 02–04: durable import-attempt metadata. A batch row
// records what one authenticated, authorized attempt did; it is not academic
// data and carries no raw payload columns, so it stays out of
// AuditableEntity/IAudited (generic audit serialization must not capture it).
// Raw retention is inactive this wave; RawCoverage stays "not_captured".

namespace Pencil2.Domain.Importing;

/// <summary>
/// Lifecycle of one authenticated, authorized import execution attempt.
/// <see cref="Started"/> is the only non-terminal status; every other value is
/// terminal and is reached at most once per attempt. Two concurrent requests
/// may each create an attempt, but the stage claim permits only one data
/// execution; the loser ends <see cref="Rejected"/>.
/// </summary>
public enum ImportBatchStatus
{
    Started,
    Succeeded,
    Partial,
    Rejected,
    NoOp,
    Failed,
    Cancelled,
    Interrupted,
}

/// <summary>
/// General import-attempt ledger row (<c>import_batches</c>). GradeBatchId is the
/// existing grade ledger identity — never the general import id — kept so grade
/// undo and per-cell change history survive alongside this metadata.
/// </summary>
public sealed class ImportBatch
{
    public long Id { get; set; }

    public long ActorUserId { get; set; }

    public string? Kind { get; set; }

    public string? SchoolYear { get; set; }

    public string? CycleCode { get; set; }

    public string? SourceFileName { get; set; }

    public string? SourceSha256 { get; set; }

    /// <summary>Identity of the process instance running the attempt.</summary>
    public string ExecutorInstanceId { get; set; } = string.Empty;

    public DateTime StartedAtUtc { get; set; }

    public DateTime? FinishedAtUtc { get; set; }

    public ImportBatchStatus Status { get; set; } = ImportBatchStatus.Started;

    public int CommittedCount { get; set; }

    public int SkippedCount { get; set; }

    public int RejectedCount { get; set; }

    /// <summary>
    /// Unit of committed work, e.g. student or grade_cell. RejectedCount counts
    /// diagnostics, which may refer to a whole source row or an individual cell.
    /// </summary>
    public string? CountUnit { get; set; }

    public string? ErrorCode { get; set; }

    /// <summary>Grade ledger id; null for non-grade attempts and for attempts that committed nothing.</summary>
    public int? GradeBatchId { get; set; }

    /// <summary>Marker for retained source evidence; <c>not_captured</c> until the raw-evidence gate opens.</summary>
    public string RawCoverage { get; set; } = "not_captured";
}
