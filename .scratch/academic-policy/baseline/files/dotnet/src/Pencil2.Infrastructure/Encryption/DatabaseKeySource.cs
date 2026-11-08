using System.Security.Cryptography;

namespace Pencil2.Infrastructure.Encryption;

/// <summary>
/// Holds the unwrapped database key between login and lock. Null until unlock;
/// opening an encrypted database with a null key fails closed (SqliteException).
/// </summary>
public sealed class DatabaseKeySource
{
    private readonly object _sync = new();
    private byte[]? _key;

    public byte[]? Key
    {
        get
        {
            lock (_sync)
            {
                // M33: never hand out the live buffer; callers may zero or
                // mutate what they receive.
                return _key is null ? null : (byte[])_key.Clone();
            }
        }
        set
        {
            lock (_sync)
            {
                if (ReferenceEquals(_key, value))
                {
                    return;
                }

                if (_key != null)
                {
                    CryptographicOperations.ZeroMemory(_key);
                }

                _key = value is null ? null : (byte[])value.Clone();
            }
        }
    }

    public bool IsProvisioned
    {
        get
        {
            lock (_sync)
            {
                return _key != null;
            }
        }
    }

    /// <summary>
    /// Production provisioning: stores a defensive copy of <paramref name="key"/>
    /// (the caller's buffer is never retained) after zeroing any previous key.
    /// </summary>
    public void Provision(byte[] key)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (_sync)
        {
            if (_key != null)
            {
                CryptographicOperations.ZeroMemory(_key);
            }

            _key = (byte[])key.Clone();
        }
    }

    /// <summary>
    /// Unlocks via <paramref name="unlock"/> (e.g. <c>manager.UnlockWithDpapi</c>),
    /// provisions a copy, and zeroes the intermediate buffer.
    /// </summary>
    public void ProvisionFrom(Func<byte[]> unlock)
    {
        ArgumentNullException.ThrowIfNull(unlock);
        byte[] key = unlock();
        try
        {
            Provision(key);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            if (_key != null)
            {
                CryptographicOperations.ZeroMemory(_key);
                _key = null;
            }
        }

        // R4: pooled connections still hold the old key on their native handles.
        // Lock/logout must drop them, not just the managed key buffer.
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }
}
