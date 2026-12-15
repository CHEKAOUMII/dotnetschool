// Stages 14+15 integration: one stateless worker pass. The runner depends
// only on delegates so the orchestration (ordering, independent legs,
// aggregated exit codes) is testable synthetically, while production
// composition binds the delegates to the real unit-14 transfer pipeline and
// the real unit-15 archive sweep (see DirectorLifecycleComposition).
//
// Restart recovery is structural, not stored anywhere in this process: the
// transfer pipeline resumes every in-flight operation from its last
// succeeded step (director.transfer_steps) and the archive sweep recomputes
// overdue state from the stored purge_at, so a killed or missed scheduler
// run is simply repeated by the next single run. Nothing here loops,
// sleeps, or keeps in-memory progress between runs.

namespace Pencil2.Server.DirectorLicensing;

/// <summary>Outcome of one worker pass. Counts are the real service results; a failed leg is reported, never converted into a success.</summary>
internal sealed record DirectorLifecycleRunResult(
    int ExitCode,
    int TransfersProcessed,
    int ArchivesBecamePurgePending,
    int ArchivesBecamePurgeOverdue,
    string? ErrorCode);

/// <summary>Executes stages 14 (due transfers) and 15 (archive maintenance) for a single run.</summary>
internal sealed class DirectorLifecycleRunner
{
    internal const int ExitOk = 0;
    internal const int ExitDependencyFailure = 1;
    internal const int ExitRefused = 2;

    private readonly Func<CancellationToken, Task<IReadOnlyList<DirectorTransferRecord>>> _runDueTransfers;
    private readonly Func<CancellationToken, Task<DirectorArchiveSweepResult>> _sweepDueArchives;

    internal DirectorLifecycleRunner(
        Func<CancellationToken, Task<IReadOnlyList<DirectorTransferRecord>>> runDueTransfers,
        Func<CancellationToken, Task<DirectorArchiveSweepResult>> sweepDueArchives)
    {
        _runDueTransfers = runDueTransfers ?? throw new ArgumentNullException(nameof(runDueTransfers));
        _sweepDueArchives = sweepDueArchives ?? throw new ArgumentNullException(nameof(sweepDueArchives));
    }

    /// <summary>
    /// Runs due cutoffs first, then the archive sweep (contracts section 8:
    /// due cutoffs and purge blockers before restore/alert work). The legs
    /// are independent: a transfer failure does not skip archive overdue
    /// tracking and vice versa, but any failure makes the pass exit non-zero
    /// with the first stable error code. Per-operation transfer failures are
    /// already recorded durably by the pipeline (failed steps retry next
    /// run); a thrown exception here means the leg itself could not run.
    /// </summary>
    internal async Task<DirectorLifecycleRunResult> RunOnceAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        int transfersProcessed = 0;
        int becamePending = 0;
        int becameOverdue = 0;
        string? errorCode = null;

        try
        {
            IReadOnlyList<DirectorTransferRecord> processed = await _runDueTransfers(ct).ConfigureAwait(false);
            transfersProcessed = processed.Count;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            errorCode = DirectorLifecycleOptions.ErrorCodes.DependencyUnavailable;
        }

        try
        {
            DirectorArchiveSweepResult sweep = await _sweepDueArchives(ct).ConfigureAwait(false);
            becamePending = sweep.BecamePurgePending;
            becameOverdue = sweep.BecamePurgeOverdue;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            errorCode ??= DirectorLifecycleOptions.ErrorCodes.DependencyUnavailable;
        }

        return new DirectorLifecycleRunResult(
            errorCode is null ? ExitOk : ExitDependencyFailure,
            transfersProcessed,
            becamePending,
            becameOverdue,
            errorCode);
    }

    /// <summary>Maps a thrown cancellation from the command timeout to a stable refusal result instead of an unhandled failure.</summary>
    internal static DirectorLifecycleRunResult TimedOutResult() => new(
        ExitDependencyFailure, 0, 0, 0, DirectorLifecycleOptions.ErrorCodes.TimedOut);
}
