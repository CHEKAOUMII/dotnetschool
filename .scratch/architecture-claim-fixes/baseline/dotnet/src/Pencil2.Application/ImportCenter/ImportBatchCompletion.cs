using Pencil2.Domain.Importing;

namespace Pencil2.Application.ImportCenter;

/// <summary>
/// Validated terminal outcome. Properties cannot be changed by a record copy;
/// the store additionally checks the finish time against the persisted start.
/// </summary>
public sealed record ImportBatchCompletion
{
    public ImportBatchStatus Status { get; }
    public DateTime FinishedAtUtc { get; }
    public int CommittedCount { get; }
    public int SkippedCount { get; }
    public int RejectedCount { get; }
    public string? ErrorCode { get; }
    public int? GradeBatchId { get; }
    public string? CountUnit { get; }

    public ImportBatchCompletion(
        ImportBatchStatus Status,
        DateTime FinishedAtUtc,
        int CommittedCount = 0,
        int SkippedCount = 0,
        int RejectedCount = 0,
        string? ErrorCode = null,
        int? GradeBatchId = null,
        string? CountUnit = null)
    {
        ValidateTerminal(Status, FinishedAtUtc);
        ValidateCounts(CommittedCount, SkippedCount, RejectedCount, GradeBatchId);
        ValidateOutcome(Status, CommittedCount, SkippedCount, RejectedCount);

        this.Status = Status;
        this.FinishedAtUtc = FinishedAtUtc;
        this.CommittedCount = CommittedCount;
        this.SkippedCount = SkippedCount;
        this.RejectedCount = RejectedCount;
        this.ErrorCode = ErrorCode;
        this.GradeBatchId = GradeBatchId;
        this.CountUnit = CountUnit;
    }

    private static void ValidateTerminal(ImportBatchStatus status, DateTime finishedAtUtc)
    {
        if (!Enum.IsDefined(status) || status == ImportBatchStatus.Started)
        {
            throw new ArgumentException("A completion must carry a defined terminal status.", nameof(status));
        }

        if (finishedAtUtc == default)
        {
            throw new ArgumentOutOfRangeException(
                nameof(finishedAtUtc), "A completion must carry a finish timestamp.");
        }
    }

    private static void ValidateCounts(int committed, int skipped, int rejected, int? gradeBatchId)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(committed);
        ArgumentOutOfRangeException.ThrowIfNegative(skipped);
        ArgumentOutOfRangeException.ThrowIfNegative(rejected);
        if (gradeBatchId is <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(gradeBatchId), "A grade ledger id must be positive.");
        }
    }

    private static void ValidateOutcome(ImportBatchStatus status, int committed, int skipped, int rejected)
    {
        bool inconsistent = status switch
        {
            ImportBatchStatus.Succeeded => committed == 0 || skipped != 0 || rejected != 0,
            ImportBatchStatus.Partial => committed == 0,
            ImportBatchStatus.NoOp => committed != 0 || rejected != 0,
            _ => committed != 0,
        };
        if (inconsistent)
        {
            throw new ArgumentException("The counters contradict the terminal outcome.", nameof(status));
        }
    }
}
