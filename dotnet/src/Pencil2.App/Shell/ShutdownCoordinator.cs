// Task 18: exit backup runs while the shell stays visible instead of blocking
// OnExit on a dead UI thread. Task 9 / D-RF8: the backup task is recorded as
// soon as it starts, and OnExit / SessionEnding wait for that task instead of
// starting a second backup.
using Pencil2.App.Services;
using Pencil2.Infrastructure.Backup;

namespace Pencil2.App.Shell;

/// <summary>
/// Coordinates the exit backup. The first close request shows the shutdown
/// overlay, starts <see cref="IBackupService.CreateBackupAsync"/> off the UI
/// thread and records the task before awaiting it. The backup then invokes
/// <c>close</c> (which re-enters and proceeds); a backup failure is logged,
/// surfaced through the awaited presentation callback on a normal close, and
/// still closes. A second close request while the backup runs is ignored.
/// Returns true when the window may close immediately.
/// </summary>
public sealed class ShutdownCoordinator(
    IBackupService backup,
    Action<bool> setOverlayVisible,
    Action<Exception> logBackupFailure,
    DatabaseLifecycle? lifecycle = null,
    TimeProvider? timeProvider = null,
    Func<Exception, Task>? presentBackupFailure = null)
{
    /// <summary>Bound for the normal close, OnExit and Windows session-ending waits.</summary>
    public static readonly TimeSpan ExitBackupTimeout = TimeSpan.FromSeconds(30);

    private const int Idle = 0;
    private const int Running = 1;
    private const int Completed = 2;

    private readonly IBackupService _backup = backup ?? throw new ArgumentNullException(nameof(backup));
    private readonly Action<bool> _setOverlayVisible =
        setOverlayVisible ?? throw new ArgumentNullException(nameof(setOverlayVisible));
    private readonly Action<Exception> _logBackupFailure =
        logBackupFailure ?? throw new ArgumentNullException(nameof(logBackupFailure));
    private readonly Func<Exception, Task>? _presentBackupFailure = presentBackupFailure;
    private readonly DatabaseLifecycle? _lifecycle = lifecycle;
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private int _state;
    private Task? _backupTask;

    /// <summary>True once the backup task started (success or failure).</summary>
    public bool BackupAttempted { get; private set; }

    /// <summary>True once the backup finished; the re-entrant close may proceed.</summary>
    public bool IsCompleted => Volatile.Read(ref _state) == Completed;

    internal bool IsDatabaseClosing => _lifecycle?.State == DatabaseLifecycleState.Closing;

    /// <summary>
    /// Normal window close. The wait is bounded by
    /// <see cref="ExitBackupTimeout"/> so a stuck backup cannot keep the shell
    /// open indefinitely.
    /// </summary>
    public Task<bool> RequestCloseAsync(Action close) =>
        RequestCloseAsync(close, ExitBackupTimeout);

    public Task<bool> RequestCloseAsync(Action close, TimeSpan timeout) =>
        RequestCloseAsync(close, timeout, presentFailure: true);

    /// <summary>
    /// Starts (or re-enters) the close path. <paramref name="timeout"/> bounds the
    /// wait for the backup; the close proceeds afterwards either way. When
    /// <paramref name="presentFailure"/> is false (Windows session ending), a
    /// failure is only logged so shutdown never waits on an interactive prompt.
    /// </summary>
    public async Task<bool> RequestCloseAsync(Action close, TimeSpan timeout, bool presentFailure)
    {
        ArgumentNullException.ThrowIfNull(close);
        if (Volatile.Read(ref _state) == Completed)
        {
            return true;
        }

        // A restore already swapped the database and must relaunch the app; a
        // fresh exit backup of the swapped file is pointless and would be
        // rejected by the closing lifecycle gate.
        if (_lifecycle?.State == DatabaseLifecycleState.Closing)
        {
            Volatile.Write(ref _state, Completed);
            close();
            return false;
        }

        if (Interlocked.CompareExchange(ref _state, Running, Idle) != Idle)
        {
            return Volatile.Read(ref _state) == Completed;
        }

        _setOverlayVisible(true);
        var cts = new CancellationTokenSource();
        Task<BackupManifest> backupTask = Task.Run(() => _backup.CreateBackupAsync(BackupReason.Routine, cts.Token));
        Volatile.Write(ref _backupTask, backupTask);
        BackupAttempted = true;
        try
        {
            await AwaitBoundedAsync(backupTask, timeout, continueOnCapturedContext: true);
        }
        catch (TimeoutException) when (!backupTask.IsCompleted)
        {
            cts.Cancel();
            await ReportFailureAsync(
                new TimeoutException($"The exit backup did not finish within {timeout}."),
                presentFailure).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            await ReportFailureAsync(ex, presentFailure).ConfigureAwait(true);
        }
        finally
        {
            _setOverlayVisible(false);
            _ = backupTask.ContinueWith(
                t =>
                {
                    _ = t.Exception;
                    cts.Dispose();
                },
                TaskScheduler.Default);
        }

        Volatile.Write(ref _state, Completed);
        close();
        return false;
    }

    /// <summary>
    /// Logs the failure and, for a normal close, awaits the owner-visible warning
    /// before the caller closes the window. A presentation failure must not stop
    /// shutdown, so it is logged and the close continues.
    /// </summary>
    private async Task ReportFailureAsync(Exception failure, bool presentFailure)
    {
        if (!presentFailure || _presentBackupFailure is null)
        {
            _logBackupFailure(failure);
            return;
        }

        try
        {
            await _presentBackupFailure(failure).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logBackupFailure(failure);
            _logBackupFailure(ex);
        }
    }

    /// <summary>
    /// Waits for the recorded exit backup without starting another one. Used by
    /// <c>Application.OnExit</c> and Windows session ending; a timeout or backup
    /// failure is reported by the close path, so this only reports completion.
    /// </summary>
    public async Task<bool> WaitForBackupAsync(TimeSpan timeout)
    {
        Task? backupTask = Volatile.Read(ref _backupTask);
        if (backupTask is null)
        {
            return true;
        }

        try
        {
            await AwaitBoundedAsync(backupTask, timeout, continueOnCapturedContext: false);
            return true;
        }
        catch (TimeoutException) when (!backupTask.IsCompleted)
        {
            return false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Task 22 / P2.5: the timeout runs on the coordinator's <see cref="TimeProvider"/>,
    /// so tests advance a fake clock instead of sleeping. Throws like
    /// <c>Task.WaitAsync(TimeSpan)</c>: the task's own failure on success, a
    /// <see cref="TimeoutException"/> when the bound elapses first.
    /// </summary>
    private async Task AwaitBoundedAsync(Task task, TimeSpan timeout, bool continueOnCapturedContext)
    {
        if (timeout == Timeout.InfiniteTimeSpan)
        {
            await task.ConfigureAwait(continueOnCapturedContext);
            return;
        }

        Task delay = Task.Delay(timeout, _timeProvider, CancellationToken.None);
        if (await Task.WhenAny(task, delay).ConfigureAwait(continueOnCapturedContext) != task)
        {
            _ = task.ContinueWith(
                static t => _ = t.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            throw new TimeoutException();
        }

        await task.ConfigureAwait(continueOnCapturedContext);
    }
}
