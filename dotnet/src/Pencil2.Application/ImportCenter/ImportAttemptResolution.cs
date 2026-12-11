using Pencil2.Domain.Importing;

namespace Pencil2.Application.ImportCenter;

/// <summary>
/// Proof that no previous import executor can still be running. Without it, recovery
/// leaves every <see cref="ImportBatchStatus.Started"/> attempt unconfirmed and does not
/// mark it <see cref="ImportBatchStatus.Interrupted"/>.
/// </summary>
/// <param name="PreviousExecutorsCannotRun">
/// True only when an exclusive process gate for this database has already been acquired,
/// so a previous executor of the same data directory cannot still run.
/// </param>
public sealed record ImportExecutorExclusion(bool PreviousExecutorsCannotRun)
{
    public static ImportExecutorExclusion Unproven { get; } = new(false);

    public static ImportExecutorExclusion Proven { get; } = new(true);
}

/// <summary>
/// One attempt's decided or still-open outcome. This is the result contract other
/// workers display: <see cref="ReasonCode"/> is the stable failure or interruption
/// code when one was recorded, and <see cref="OutcomeConfirmed"/> is false while the
/// attempt remains <see cref="ImportBatchStatus.Started"/>.
/// </summary>
public sealed record ImportAttemptResolution(
    long AttemptId,
    ImportBatchStatus Status,
    string? ReasonCode,
    bool OutcomeConfirmed);

/// <summary>
/// Started-row projection used by recovery. It carries no source file name, hash,
/// or raw evidence.
/// </summary>
public sealed record ImportAttemptRecoveryRow(
    long Id,
    ImportBatchStatus Status,
    string ExecutorInstanceId,
    int CommittedCount,
    int SkippedCount,
    int RejectedCount,
    int? GradeBatchId,
    DateTime? FinishedAtUtc,
    string? ErrorCode);
