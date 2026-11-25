// Task 9 / D-RF8: one owner for the database lifecycle. Normal reads and
// writes take the shared side; backup, restore and lock take the exclusive
// side. The gate is writer-preferring so a waiting backup or restore cannot be
// starved by a steady stream of page loads.
namespace Pencil2.App.Services;

/// <summary>States of the process-wide database lifecycle (D-RF8).</summary>
public enum DatabaseLifecycleState
{
    /// <summary>No database key is available; no work may start.</summary>
    Locked,

    /// <summary>The database is open for normal shared work.</summary>
    Open,

    /// <summary>An exclusive backup is running.</summary>
    BackingUp,

    /// <summary>An exclusive restore is running; the app relaunches afterwards.</summary>
    Restoring,

    /// <summary>Terminal state: the database was swapped and the app must restart.</summary>
    Closing,
}

/// <summary>
/// Async reader/writer gate plus the lifecycle state machine. Page activation and
/// <see cref="Pencil2.Application.Data.IUnitOfWork"/> work take the shared side
/// through <see cref="RunSharedAsync{T}(Func{CancellationToken, Task{T}}, CancellationToken)"/>;
/// backup and restore take the exclusive side. The writer-preferring turnstile
/// queues new readers behind a waiting writer.
/// </summary>
/// <remarks>
/// Re-entrancy is tracked per async flow by <see cref="RunSharedAsync{T}"/> and
/// <see cref="RunExclusiveAsync{T}"/>. A direct <see cref="EnterSharedAsync"/>
/// call nested inside another shared flow is intentionally not re-entrant: use a
/// Run helper for nested work. Exclusive work cannot be entered from a flow that
/// already holds the shared side (that would self-deadlock).
/// </remarks>
public sealed class DatabaseLifecycle : IDisposable
{
    private readonly SemaphoreSlim _turnstile = new(1, 1);
    private readonly SemaphoreSlim _roomEmpty = new(1, 1);
    private readonly SemaphoreSlim _readersMutex = new(1, 1);
    private readonly object _stateSync = new();
    private readonly AsyncLocal<int> _sharedDepth = new();
    private readonly AsyncLocal<int> _exclusiveDepth = new();
    private int _readers;
    private DatabaseLifecycleState _state = DatabaseLifecycleState.Locked;

    /// <summary>Current state; every transition is made under a lock.</summary>
    public DatabaseLifecycleState State
    {
        get
        {
            lock (_stateSync)
            {
                return _state;
            }
        }
    }

    /// <summary>Marks the database open after the key is provisioned or migrated.</summary>
    public void MarkOpen()
    {
        lock (_stateSync)
        {
            _state = _state switch
            {
                DatabaseLifecycleState.Locked or DatabaseLifecycleState.Open
                    or DatabaseLifecycleState.BackingUp or DatabaseLifecycleState.Restoring
                    => DatabaseLifecycleState.Open,
                _ => throw new InvalidOperationException(
                    $"The database lifecycle is {_state}; it cannot reopen."),
            };
        }
    }

    /// <summary>Marks a backup as running. Call while holding the exclusive side.</summary>
    public void MarkBackingUp() => Transition(
        DatabaseLifecycleState.BackingUp,
        DatabaseLifecycleState.Open);

    /// <summary>Marks a restore as running. Call while holding the exclusive side.</summary>
    public void MarkRestoring() => Transition(
        DatabaseLifecycleState.Restoring,
        DatabaseLifecycleState.Open);

    /// <summary>Marks the database as closing after a successful restore.</summary>
    public void MarkClosing() => Transition(
        DatabaseLifecycleState.Closing,
        DatabaseLifecycleState.Open,
        DatabaseLifecycleState.Restoring);

    /// <summary>Locks the database (D-RF6). Call while holding the exclusive side.</summary>
    public void MarkLocked() => Transition(
        DatabaseLifecycleState.Locked,
        DatabaseLifecycleState.Open);

    /// <summary>Takes the shared side for the lifetime of the returned lease.</summary>
    public async Task<IAsyncDisposable> EnterSharedAsync(CancellationToken ct = default)
    {
        EnsureEntryAllowed();
        await _turnstile.WaitAsync(ct).ConfigureAwait(false);
        bool holdsRoom = false;
        try
        {
            await _readersMutex.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (_readers == 0)
                {
                    // A reader arriving after a restore must not touch the swapped
                    // file: the post-wait state check refuses it below.
                    await _roomEmpty.WaitAsync(ct).ConfigureAwait(false);
                    holdsRoom = true;
                }

                if (State != DatabaseLifecycleState.Open)
                {
                    throw new InvalidOperationException(
                        $"The database lifecycle is {State}; shared work cannot start.");
                }

                _readers++;
            }
            finally
            {
                _readersMutex.Release();
            }

            _turnstile.Release();
            return new SharedLease(this);
        }
        catch
        {
            if (holdsRoom)
            {
                _roomEmpty.Release();
            }

            _turnstile.Release();
            throw;
        }
    }

    /// <summary>Takes the exclusive side for the lifetime of the returned lease.</summary>
    public async Task<IAsyncDisposable> EnterExclusiveAsync(CancellationToken ct = default)
    {
        EnsureEntryAllowed();
        await _turnstile.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _roomEmpty.WaitAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            _turnstile.Release();
            throw;
        }

        if (State != DatabaseLifecycleState.Open)
        {
            _roomEmpty.Release();
            _turnstile.Release();
            throw new InvalidOperationException(
                $"The database lifecycle is {State}; exclusive work cannot start.");
        }

        return new ExclusiveLease(this);
    }

    /// <summary>Runs <paramref name="work"/> on the shared side, re-entrantly if the flow already holds it.</summary>
    public async Task RunSharedAsync(Func<CancellationToken, Task> work, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (HoldsSharedOrExclusive())
        {
            await work(ct).ConfigureAwait(false);
            return;
        }

        await using IAsyncDisposable lease = await EnterSharedAsync(ct).ConfigureAwait(false);
        _sharedDepth.Value++;
        try
        {
            await work(ct).ConfigureAwait(false);
        }
        finally
        {
            _sharedDepth.Value--;
        }
    }

    /// <summary>Result-returning <see cref="RunSharedAsync(Func{CancellationToken, Task}, CancellationToken)"/>.</summary>
    public async Task<T> RunSharedAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (HoldsSharedOrExclusive())
        {
            return await work(ct).ConfigureAwait(false);
        }

        await using IAsyncDisposable lease = await EnterSharedAsync(ct).ConfigureAwait(false);
        _sharedDepth.Value++;
        try
        {
            return await work(ct).ConfigureAwait(false);
        }
        finally
        {
            _sharedDepth.Value--;
        }
    }

    /// <summary>Runs <paramref name="work"/> on the exclusive side.</summary>
    public async Task RunExclusiveAsync(Func<CancellationToken, Task> work, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (_exclusiveDepth.Value > 0)
        {
            await work(ct).ConfigureAwait(false);
            return;
        }

        ThrowIfSharedHeld();
        await using IAsyncDisposable lease = await EnterExclusiveAsync(ct).ConfigureAwait(false);
        _exclusiveDepth.Value++;
        try
        {
            await work(ct).ConfigureAwait(false);
        }
        finally
        {
            _exclusiveDepth.Value--;
        }
    }

    /// <summary>Result-returning <see cref="RunExclusiveAsync(Func{CancellationToken, Task}, CancellationToken)"/>.</summary>
    public async Task<T> RunExclusiveAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (_exclusiveDepth.Value > 0)
        {
            return await work(ct).ConfigureAwait(false);
        }

        ThrowIfSharedHeld();
        await using IAsyncDisposable lease = await EnterExclusiveAsync(ct).ConfigureAwait(false);
        _exclusiveDepth.Value++;
        try
        {
            return await work(ct).ConfigureAwait(false);
        }
        finally
        {
            _exclusiveDepth.Value--;
        }
    }

    private bool HoldsSharedOrExclusive() => _sharedDepth.Value > 0 || _exclusiveDepth.Value > 0;

    public void Dispose()
    {
        _turnstile.Dispose();
        _roomEmpty.Dispose();
        _readersMutex.Dispose();
        GC.SuppressFinalize(this);
    }

    private void ThrowIfSharedHeld()
    {
        if (_sharedDepth.Value > 0)
        {
            throw new InvalidOperationException(
                "Exclusive database work cannot start while the same flow holds the shared side.");
        }
    }

    private void EnsureEntryAllowed()
    {
        DatabaseLifecycleState state = State;
        if (state is DatabaseLifecycleState.Locked or DatabaseLifecycleState.Closing)
        {
            throw new InvalidOperationException(
                $"The database lifecycle is {state}; no work can start.");
        }
    }

    private void Transition(DatabaseLifecycleState target, params DatabaseLifecycleState[] allowed)
    {
        lock (_stateSync)
        {
            if (_state == target)
            {
                return;
            }

            if (Array.IndexOf(allowed, _state) < 0)
            {
                throw new InvalidOperationException(
                    $"The database lifecycle cannot move from {_state} to {target}.");
            }

            _state = target;
        }
    }

    private async ValueTask ReleaseSharedAsync()
    {
        await _readersMutex.WaitAsync().ConfigureAwait(false);
        try
        {
            _readers--;
            if (_readers == 0)
            {
                _roomEmpty.Release();
            }
        }
        finally
        {
            _readersMutex.Release();
        }
    }

    private void ReleaseExclusive()
    {
        _roomEmpty.Release();
        _turnstile.Release();
    }

    private sealed class SharedLease(DatabaseLifecycle owner) : IAsyncDisposable
    {
        private int _disposed;

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            await owner.ReleaseSharedAsync().ConfigureAwait(false);
        }
    }

    private sealed class ExclusiveLease(DatabaseLifecycle owner) : IAsyncDisposable
    {
        private int _disposed;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.ReleaseExclusive();
            }

            return ValueTask.CompletedTask;
        }
    }
}
