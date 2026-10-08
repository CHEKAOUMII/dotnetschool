// F14: single-instance guard + packaging-spike outcome.
//
// SPIKE DECISION (Velopack vs MSIX): recommend Velopack (matches plan §9.2
// default #4). Rationale: per-user install without cert management, simple
// delta updates from a file share, no Store/packaging pipeline needed for
// school PCs; MSIX stays an option if the owner later needs Store or strict
// enterprise deployment. Per-user data lives in %LOCALAPPDATA%\Pencil2
// (see Pencil2Options) and survives uninstall/reinstall either way.
namespace Pencil2.App.Services;

/// <summary>
/// Named-mutex single-instance guard. The second instance exits; argument
/// forwarding to the first instance is a hook for the entry point.
/// </summary>
public sealed class SingleInstanceService : IDisposable
{
    public const string MutexName = @"Global\Pencil2_SingleInstance_v1";

    private Mutex? _mutex;
    private bool _disposed;

    public bool IsFirstInstance { get; private set; }

    /// <summary>Raised in the first instance when another copy starts.</summary>
    public event EventHandler<IReadOnlyList<string>>? SecondInstanceStarted;

    public bool TryAcquire(IReadOnlyList<string>? args = null)
    {
        _mutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);
        IsFirstInstance = createdNew;
        if (!createdNew)
        {
            _mutex.Dispose();
            _mutex = null;
        }

        return createdNew;
    }

    internal void NotifySecondInstance(IReadOnlyList<string> args) =>
        SecondInstanceStarted?.Invoke(this, args);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (IsFirstInstance)
        {
            try
            {
                _mutex?.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // Mutex was never acquired; nothing to release.
            }
        }

        _mutex?.Dispose();
        _mutex = null;
    }
}
