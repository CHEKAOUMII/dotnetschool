// Task 18: exit backup runs while the shell stays visible instead of blocking
// OnExit on a dead UI thread.
using Pencil2.Infrastructure.Backup;

namespace Pencil2.App.Shell;

/// <summary>
/// Coordinates the exit backup. The first close request shows the shutdown
/// overlay, awaits <see cref="IBackupService.CreateBackupAsync"/> off the UI
/// thread, then invokes <c>close</c> (which re-enters and proceeds); a backup
/// failure is reported but still closes. A second request while the backup
/// runs is ignored. Returns true when the window may close immediately.
/// </summary>
public sealed class ShutdownCoordinator(
    IBackupService backup,
    Action<bool> setOverlayVisible,
    Action<Exception> logBackupFailure)
{
    private const int Idle = 0;
    private const int Running = 1;
    private const int Completed = 2;

    private readonly IBackupService _backup = backup ?? throw new ArgumentNullException(nameof(backup));
    private readonly Action<bool> _setOverlayVisible =
        setOverlayVisible ?? throw new ArgumentNullException(nameof(setOverlayVisible));
    private readonly Action<Exception> _logBackupFailure =
        logBackupFailure ?? throw new ArgumentNullException(nameof(logBackupFailure));
    private int _state;

    /// <summary>True once the backup was attempted (success or failure).</summary>
    public bool BackupAttempted { get; private set; }

    /// <summary>True once the backup finished; the re-entrant close may proceed.</summary>
    public bool IsCompleted => Volatile.Read(ref _state) == Completed;

    public async Task<bool> RequestCloseAsync(Action close)
    {
        ArgumentNullException.ThrowIfNull(close);
        if (Volatile.Read(ref _state) == Completed)
        {
            return true;
        }

        if (Interlocked.CompareExchange(ref _state, Running, Idle) != Idle)
        {
            return Volatile.Read(ref _state) == Completed;
        }

        _setOverlayVisible(true);
        try
        {
            await Task.Run(() => _backup.CreateBackupAsync()).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logBackupFailure(ex);
        }
        finally
        {
            _setOverlayVisible(false);
        }

        BackupAttempted = true;
        Volatile.Write(ref _state, Completed);
        close();
        return false;
    }
}
