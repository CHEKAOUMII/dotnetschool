using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Pencil2.Application.ImportCenter;
using Pencil2.Contracts;
using Pencil2.Domain.Importing;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Server.ImportCenter;

/// <summary>
/// Import-attempt store that owns the server lease for one commit execution:
/// it acquires the lease when the Started attempt is created, renews it with a
/// heartbeat while the import runs, and fences terminal completion against it.
/// </summary>
/// <remarks>
/// Keep renewing across transaction retries. Finalization locks the fence in
/// the data transaction. Only await heartbeat shutdown after that lock is
/// released, since renewal may be waiting for the same database rows.
/// </remarks>
public sealed class LeasedImportBatchStore : IImportBatchStore, IAsyncDisposable
{
    public static readonly TimeSpan DefaultLeaseDuration = TimeSpan.FromSeconds(120);

    private readonly IImportBatchStore _inner;
    private readonly IImportLeaseManager _leaseManager;
    private readonly AmbientDbScope _ambient;
    private readonly TimeProvider _clock;
    private readonly long _actorUserId;
    private readonly string _cycleCode;
    private readonly string _schoolYear;
    private readonly string _targetKind;
    private readonly TimeSpan _leaseDuration;
    private readonly TimeSpan _heartbeatInterval;

    private ImportLeaseResponse? _activeLease;
    private CancellationTokenSource? _heartbeatStop;
    private Task? _heartbeatTask;
    private int _disposed;

    public LeasedImportBatchStore(
        IImportBatchStore inner,
        IImportLeaseManager leaseManager,
        AmbientDbScope ambient,
        TimeProvider clock,
        long actorUserId,
        string cycleCode,
        string schoolYear,
        string targetKind,
        TimeSpan? leaseDuration = null,
        TimeSpan? heartbeatInterval = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _leaseManager = leaseManager ?? throw new ArgumentNullException(nameof(leaseManager));
        _ambient = ambient ?? throw new ArgumentNullException(nameof(ambient));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _actorUserId = actorUserId;
        _cycleCode = cycleCode;
        _schoolYear = schoolYear;
        _targetKind = targetKind;
        _leaseDuration = leaseDuration ?? DefaultLeaseDuration;
        _heartbeatInterval = heartbeatInterval ?? TimeSpan.FromTicks(_leaseDuration.Ticks / 3);
        if (_leaseDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(leaseDuration), "Lease duration must be positive.");
        }

        if (_heartbeatInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(heartbeatInterval), "Heartbeat interval must be positive.");
        }
    }

    public ImportLeaseResponse? ActiveLease => _activeLease;

    public async Task<long> CreateStartedAsync(ImportBatch batch, CancellationToken ct = default)
    {
        long batchId = await _inner.CreateStartedAsync(batch, ct).ConfigureAwait(false);
        try
        {
            _activeLease = await _leaseManager.AcquireLeaseAsync(
                batchId,
                _actorUserId,
                _cycleCode,
                _schoolYear,
                _targetKind,
                _leaseDuration,
                ct).ConfigureAwait(false);
            StartHeartbeat(_activeLease);
            return batchId;
        }
        catch
        {
            try
            {
                await _inner.CompleteAsync(
                    batchId,
                    new ImportBatchCompletion(
                        ImportBatchStatus.Failed,
                        _clock.GetUtcNow().UtcDateTime,
                        ErrorCode: ImportLeaseConflictException.DefaultErrorCode),
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception cleanupError)
            {
                Serilog.Log.Warning("Could not close import attempt {BatchId} after lease failure. ErrorType={ErrorType}",
                    batchId, cleanupError.GetType().Name);
            }

            throw;
        }
    }

    public async Task<bool> CompleteAsync(
        long batchId,
        ImportBatchCompletion completion,
        CancellationToken ct = default)
    {
        ImportLeaseResponse lease = _activeLease
            ?? throw new InvalidOperationException("Cannot complete an import without a lease.");
        bool valid;
        if (_ambient.HasActiveUnit)
        {
            valid = await VerifyInActiveTransactionAsync(lease, batchId, ct).ConfigureAwait(false);
        }
        else if (completion.Status is ImportBatchStatus.Failed or ImportBatchStatus.Cancelled or ImportBatchStatus.Rejected)
        {
            valid = await _leaseManager.VerifyFencingTokenAsync(batchId, lease.FencingToken, ct)
                .ConfigureAwait(false);
        }
        else
        {
            throw new InvalidOperationException("Import completion requires the active data transaction.");
        }

        if (!valid)
        {
            throw new ImportLeaseFencedException(
                $"Import attempt {batchId} lease '{lease.LeaseId}' has been fenced.");
        }

        return await _inner.CompleteAsync(batchId, completion, ct).ConfigureAwait(false);
    }

    public Task<ImportBatch?> FindAsync(long batchId, CancellationToken ct = default) =>
        _inner.FindAsync(batchId, ct);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await StopHeartbeatAsync().ConfigureAwait(false);

        if (_activeLease is { } lease)
        {
            _activeLease = null;
            try
            {
                await _leaseManager.ReleaseLeaseAsync(
                    lease.LeaseId,
                    lease.FencingToken,
                    _actorUserId,
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is ImportLeaseFencedException or ImportLeaseConflictException)
            {
                // Lease already released, expired, or fenced.
            }
        }
    }

    private async Task<bool> VerifyInActiveTransactionAsync(
        ImportLeaseResponse lease,
        long batchId,
        CancellationToken ct)
    {
        await using DbContextLease contextLease = _ambient.Lease();
        Pencil2DbContext context = contextLease.Context;
        DbTransaction transaction = context.Database.CurrentTransaction?.GetDbTransaction()
            ?? throw new InvalidOperationException("Import completion requires the active data transaction.");

        return await _leaseManager.VerifyAndLockFencingTokenInTransactionAsync(
            context.Database.GetDbConnection(),
            transaction,
            batchId,
            lease.FencingToken,
            _actorUserId,
            _cycleCode,
            _schoolYear,
            ct).ConfigureAwait(false);
    }

    private void StartHeartbeat(ImportLeaseResponse lease)
    {
        _heartbeatStop = new CancellationTokenSource();
        CancellationToken token = _heartbeatStop.Token;
        _heartbeatTask = RunHeartbeatAsync(lease, token);
    }

    private async Task RunHeartbeatAsync(ImportLeaseResponse lease, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(_heartbeatInterval, _clock, token).ConfigureAwait(false);
                try
                {
                    await _leaseManager.HeartbeatAsync(
                        lease.LeaseId,
                        lease.FencingToken,
                        _actorUserId,
                        _leaseDuration,
                        token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (ImportLeaseFencedException)
                {
                    break;
                }
                catch (Exception error) when (error is DbException or TimeoutException or ImportLeaseConflictException)
                {
                    Serilog.Log.Warning("Import lease renewal failed, will retry. ErrorType={ErrorType}", error.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Renewal stopped by finalization or disposal.
        }
    }

    private void SignalHeartbeatStop()
    {
        try
        {
            _heartbeatStop?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already stopped and disposed.
        }
    }

    private async Task StopHeartbeatAsync()
    {
        SignalHeartbeatStop();
        if (_heartbeatTask is { } heartbeat)
        {
            try
            {
                await heartbeat.ConfigureAwait(false);
            }
            catch (Exception error)
            {
                Serilog.Log.Error("Import lease renewal stopped unexpectedly. ErrorType={ErrorType}", error.GetType().Name);
            }
        }

        _heartbeatTask = null;
        _heartbeatStop?.Dispose();
        _heartbeatStop = null;
    }
}
