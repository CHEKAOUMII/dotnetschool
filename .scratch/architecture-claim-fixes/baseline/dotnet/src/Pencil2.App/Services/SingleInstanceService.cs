// F14: single-instance guard + packaging-spike outcome.
//
// SPIKE DECISION (Velopack vs MSIX): recommend Velopack (matches plan §9.2
// default #4). Rationale: per-user install without cert management, simple
// delta updates from a file share, no Store/packaging pipeline needed for
// school PCs; MSIX stays an option if the owner later needs Store or strict
// enterprise deployment. Per-user data lives in %LOCALAPPDATA%\Pencil2
// (see Pencil2Options) and survives uninstall/reinstall either way.
using System.Security.Cryptography;
using System.Text;
using Pencil2.App.Settings;

namespace Pencil2.App.Services;

/// <summary>
/// Named-mutex single-instance guard. The second instance exits; argument
/// forwarding to the first instance is a hook for the entry point.
/// </summary>
public sealed class SingleInstanceService : IDisposable
{
    private readonly string _mutexName;
    private readonly Func<string, (Mutex? Mutex, bool CreatedNew)> _createMutex;
    private Mutex? _mutex;
    private bool _disposed;

    public SingleInstanceService(Pencil2Options options)
        : this(options, CreateMutex)
    {
    }

    internal SingleInstanceService(
        Pencil2Options options,
        Func<string, (Mutex? Mutex, bool CreatedNew)> createMutex)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(createMutex);
        _mutexName = BuildMutexName(options.DataDir);
        _createMutex = createMutex;
    }

    public bool IsFirstInstance { get; private set; }

    /// <summary>Raised in the first instance when another copy starts.</summary>
    public event EventHandler<IReadOnlyList<string>>? SecondInstanceStarted;

    public bool TryAcquire(IReadOnlyList<string>? args = null)
    {
        bool createdNew;
        try
        {
            (Mutex? mutex, bool wasCreatedNew) = _createMutex(_mutexName);
            createdNew = wasCreatedNew;
            _mutex = mutex;
            IsFirstInstance = createdNew;
        }
        catch (UnauthorizedAccessException)
        {
            IsFirstInstance = false;
            _mutex?.Dispose();
            _mutex = null;
            return false;
        }

        if (!createdNew)
        {
            _mutex?.Dispose();
            _mutex = null;
        }

        return createdNew;
    }

    internal static string BuildMutexName(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        string normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataDirectory))
            .ToUpperInvariant();
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return @"Global\Pencil2_SingleInstance_v2_" + Convert.ToHexString(hash.AsSpan(0, 16));
    }

    private static (Mutex? Mutex, bool CreatedNew) CreateMutex(string name)
    {
        Mutex mutex = new(initiallyOwned: true, name, out bool createdNew);
        return (mutex, createdNew);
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
