using Pencil2.Server.ImportCenter;

namespace Pencil2.Server.Tenancy.Resources;

/// <summary>
/// Raised when tenant file storage cannot accept or serve data (for example a full
/// disk). The message never contains paths, file names or content.
/// </summary>
public sealed class TenantStorageUnavailableException : Exception
{
    public const string DefaultErrorCode = "TENANT_STORAGE_UNAVAILABLE";

    /// <summary>HTTP status this failure maps to at the HTTP boundary.</summary>
    public const int HttpStatusCode = 503;

    public TenantStorageUnavailableException()
        : base("Tenant storage is unavailable.")
    {
    }

    public TenantStorageUnavailableException(string message)
        : base(message)
    {
    }

    public TenantStorageUnavailableException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    public string ErrorCode => DefaultErrorCode;

    public int StatusCode => HttpStatusCode;
}

/// <summary>
/// Platform-wide staged-storage backstop. Per-tenant quotas are enforced durably by
/// each tenant's own staged-upload store against its own database rows; this guard
/// additionally refuses new staging once the aggregate staged bytes under the
/// storage root reach the platform cap, so one (or several) tenants cannot fill the
/// shared disk. Usage is measured from the tenant directories only; foreign entries
/// under the root are ignored.
/// </summary>
public sealed class TenantStorageQuotaGuard
{
    private readonly TenantFileLayout _layout;
    private readonly TenantResourceOptions _options;
    private readonly Lock _gate = new();
    private long _charged;
    private int _writers;

    public TenantStorageQuotaGuard(TenantFileLayout layout, TenantResourceOptions options)
    {
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _options.Validate();
    }

    public long GetTenantStagedBytes(Guid tenantId) =>
        DirectoryBytes(_layout.StagedUploadsDirectory(tenantId));

    public long GetPlatformStagedBytes()
    {
        if (!Directory.Exists(_layout.StorageRoot))
        {
            return 0;
        }

        long total = 0;
        foreach (string directory in Directory.EnumerateDirectories(_layout.StorageRoot))
        {
            string name = Path.GetFileName(directory);
            if (!Guid.TryParseExact(name, "N", out Guid tenantId) || tenantId == Guid.Empty)
            {
                continue;
            }

            total += DirectoryBytes(_layout.StagedUploadsDirectory(tenantId));
        }

        return total;
    }

    // One server process owns this root. Reconcile with disk between groups of
    // overlapping uploads, then charge every chunk before writing it. A slow
    // upload never holds the lock while reading the network or writing a file.
    internal Reservation BeginUpload()
    {
        lock (_gate)
        {
            if (_writers == 0)
            {
                _charged = GetPlatformStagedBytes();
            }
            RequireCapacity(1);
            _writers++;
            return new Reservation(this);
        }
    }

    private void RequireCapacity(int bytes)
    {
        if (bytes > _options.StagedUploadsPlatformMaxTotalBytes - _charged)
        {
            throw new StagedUploadTooLargeException(StagedUploadTooLargeException.QuotaExceededErrorCode,
                "Staged upload would exceed the shared storage quota.");
        }
    }

    internal sealed class Reservation(TenantStorageQuotaGuard owner) : IDisposable
    {
        private bool _disposed;

        public void Charge(int bytes)
        {
            lock (owner._gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                owner.RequireCapacity(bytes);
                owner._charged += bytes;
            }
        }

        public void Dispose()
        {
            lock (owner._gate)
            {
                if (!_disposed)
                {
                    owner._writers--;
                    _disposed = true;
                }
            }
        }
    }

    private static long DirectoryBytes(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return 0;
        }

        long total = 0;
        try
        {
            foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                try
                {
                    total += new FileInfo(file).Length;
                }
                catch (FileNotFoundException)
                {
                    // A file removed mid-scan contributes nothing; the next scan settles.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new TenantStorageUnavailableException("Tenant storage is unavailable.", ex);
        }

        return total;
    }
}
