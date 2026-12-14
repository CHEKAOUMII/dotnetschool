using System.Security.Cryptography;
using System.Text;

namespace Pencil2.App.Services;

/// <summary>
/// Only one desktop instance may use a given data directory.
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

    public bool TryAcquire()
    {
        try
        {
            (_mutex, IsFirstInstance) = _createMutex(_mutexName);
        }
        catch (UnauthorizedAccessException)
        {
            IsFirstInstance = false;
        }

        if (!IsFirstInstance)
        {
            _mutex?.Dispose();
            _mutex = null;
        }

        return IsFirstInstance;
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
