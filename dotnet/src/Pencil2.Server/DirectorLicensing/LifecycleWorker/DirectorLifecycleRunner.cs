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
    string? ErrorCode,
    int ArchivesSealed = 0,
    int ArchivesReserved = 0,
    int ArchivesHeld = 0,
    int ExistingSchoolsActivated = 0,
    int ExternalLedgerEntriesWritten = 0);

/// <summary>Executes stages 14 (due transfers) and 15 (archive sealing, sweep, handover, external ledger sync) for a single run.</summary>
internal sealed class DirectorLifecycleRunner
{
    internal const int ExitOk = 0;
    internal const int ExitDependencyFailure = 1;
    internal const int ExitRefused = 2;

    private readonly Func<CancellationToken, Task<IReadOnlyList<DirectorTransferRecord>>> _runDueTransfers;
    private readonly Func<CancellationToken, Task<DirectorArchiveSweepResult>> _sweepDueArchives;
    private readonly Func<CancellationToken, Task<DirectorArchiveSealPassResult>>? _sealPendingArchives;
    private readonly Func<CancellationToken, Task<int>>? _handoverExistingSchools;
    private readonly Func<CancellationToken, Task<int>>? _activateFirstSchools;
    private readonly Func<CancellationToken, Task<int>>? _syncExternalLedger;

    internal DirectorLifecycleRunner(
        Func<CancellationToken, Task<IReadOnlyList<DirectorTransferRecord>>> runDueTransfers,
        Func<CancellationToken, Task<DirectorArchiveSweepResult>> sweepDueArchives)
        : this(runDueTransfers, sweepDueArchives, null, null, null, null)
    {
    }

    internal DirectorLifecycleRunner(
        Func<CancellationToken, Task<IReadOnlyList<DirectorTransferRecord>>> runDueTransfers,
        Func<CancellationToken, Task<DirectorArchiveSweepResult>> sweepDueArchives,
        Func<CancellationToken, Task<DirectorArchiveSealPassResult>>? sealPendingArchives,
        Func<CancellationToken, Task<int>>? handoverExistingSchools,
        Func<CancellationToken, Task<int>>? activateFirstSchools,
        Func<CancellationToken, Task<int>>? syncExternalLedger)
    {
        _runDueTransfers = runDueTransfers ?? throw new ArgumentNullException(nameof(runDueTransfers));
        _sweepDueArchives = sweepDueArchives ?? throw new ArgumentNullException(nameof(sweepDueArchives));
        _sealPendingArchives = sealPendingArchives;
        _handoverExistingSchools = handoverExistingSchools;
        _activateFirstSchools = activateFirstSchools;
        _syncExternalLedger = syncExternalLedger;
    }

    /// <summary>
    /// Runs due cutoffs first, then external ledger sync, archive sealing,
    /// due sweep (atomic deadline recheck/reserve/hold), existing-school
    /// handover/clean-generation activation, first-school activation, and
    /// final external ledger sync. The legs are independent: a failure in one
    /// leg does not skip archive overdue tracking, and any failure makes the
    /// pass exit non-zero with the first stable error code.
    /// </summary>
    internal async Task<DirectorLifecycleRunResult> RunOnceAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        int transfersProcessed = 0;
        int archivesSealed = 0;
        int archivesHeld = 0;
        int archivesReserved = 0;
        int becamePending = 0;
        int becameOverdue = 0;
        int existingActivated = 0;
        int ledgerWritten = 0;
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

        if (_syncExternalLedger is not null)
        {
            try
            {
                ledgerWritten += await _syncExternalLedger(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                errorCode ??= DirectorLifecycleOptions.ErrorCodes.ExternalLedgerInvalid;
            }
        }

        if (_sealPendingArchives is not null)
        {
            try
            {
                DirectorArchiveSealPassResult seal = await _sealPendingArchives(ct).ConfigureAwait(false);
                archivesSealed = seal.SealedCount;
                archivesHeld += seal.HeldCount;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                errorCode ??= DirectorLifecycleOptions.ErrorCodes.DependencyUnavailable;
            }
        }

        try
        {
            DirectorArchiveSweepResult sweep = await _sweepDueArchives(ct).ConfigureAwait(false);
            becamePending = sweep.BecamePurgePending;
            becameOverdue = sweep.BecamePurgeOverdue;
            archivesReserved = sweep.BecameReserved;
            archivesHeld += sweep.BecameHold;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            errorCode ??= DirectorLifecycleOptions.ErrorCodes.DependencyUnavailable;
        }

        if (_handoverExistingSchools is not null)
        {
            try
            {
                existingActivated = await _handoverExistingSchools(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                errorCode ??= DirectorLifecycleOptions.ErrorCodes.DependencyUnavailable;
            }
        }

        if (_activateFirstSchools is not null)
        {
            try
            {
                _ = await _activateFirstSchools(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                errorCode ??= DirectorLifecycleOptions.ErrorCodes.DependencyUnavailable;
            }
        }

        if (_syncExternalLedger is not null)
        {
            try
            {
                ledgerWritten += await _syncExternalLedger(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                errorCode ??= DirectorLifecycleOptions.ErrorCodes.ExternalLedgerInvalid;
            }
        }

        return new DirectorLifecycleRunResult(
            errorCode is null ? ExitOk : ExitDependencyFailure,
            transfersProcessed,
            becamePending,
            becameOverdue,
            errorCode,
            ArchivesSealed: archivesSealed,
            ArchivesReserved: archivesReserved,
            ArchivesHeld: archivesHeld,
            ExistingSchoolsActivated: existingActivated,
            ExternalLedgerEntriesWritten: ledgerWritten);
    }

    /// <summary>Maps a thrown cancellation from the command timeout to a stable refusal result instead of an unhandled failure.</summary>
    internal static DirectorLifecycleRunResult TimedOutResult() => new(
        ExitDependencyFailure, 0, 0, 0, DirectorLifecycleOptions.ErrorCodes.TimedOut);
}
