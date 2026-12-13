using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Pencil2.Contracts;

namespace Pencil2.App.InputProtection;

internal sealed record PendingDraft<T>(DraftReceipt Receipt, T Sent, DateTimeOffset Started);
internal sealed record DraftSnapshot<T>(int Format, long Revision, DateTimeOffset Edited, T Working, PendingDraft<T>? Pending);

/// <summary>Only sealed bytes reach disk. Both Windows DPAPI and the server-issued
/// per-account, per-destination secret are needed on a shared workstation.</summary>
internal sealed class DraftFile<T> : IDisposable
{
    private const int Limit = 2 * 1024 * 1024;
    private readonly string _path;
    private readonly byte[] _key;
    private readonly byte[] _receiptKey;
    internal string NewOperationId() => DraftOperationIds.Create(_receiptKey);
    private byte[]? _etag;
    private long _revision;
    private readonly object _gate = new();
    private bool _closed;

    internal DraftFile(string directory, DraftAccessResponse access, DraftTarget target)
    {
        if (access.Key.Length != 32 || access.UserId <= 0 || string.IsNullOrWhiteSpace(access.Institution)
            || string.IsNullOrWhiteSpace(access.Deployment))
        {
            throw new CryptographicException();
        }
        byte[] scope = JsonSerializer.SerializeToUtf8Bytes(new
            { access.Deployment, access.Institution, access.UserId, target });
        _receiptKey = DraftOperationIds.DeriveKey(access.Key);
        _key = HMACSHA256.HashData(access.Key, scope);
        _path = Path.Combine(directory, Convert.ToHexString(SHA256.HashData(scope)) + ".draft");
    }

    internal bool Matches(DraftAccessResponse access, DraftTarget target)
    {
        using var other = new DraftFile<T>(Path.GetDirectoryName(_path)!, access, target);
        return CryptographicOperations.FixedTimeEquals(_key, other._key);
    }

    internal DraftSnapshot<T>? Read()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            if (!File.Exists(_path)) { return null; }
            byte[] bytes = ReadBounded();
            byte[] plain = ProtectedData.Unprotect(bytes, _key, DataProtectionScope.CurrentUser);
            try
            {
                var item = JsonSerializer.Deserialize<DraftSnapshot<T>>(plain);
                if (item is not { Format: 1, Revision: > 0 } || item.Working is null)
                {
                    throw new InvalidDataException();
                }
                _etag = SHA256.HashData(bytes);
                _revision = item.Revision;
                return item;
            }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
    }

    private byte[] ReadBounded()
    {
        using var stream = File.OpenRead(_path);
        if (stream.Length is <= 0 or > Limit) { throw new InvalidDataException(); }
        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    // A stale writer (including a second running desktop) cannot replace or resurrect a newer file.
    internal bool Commit(long revision, DraftSnapshot<T>? value)
    {
        lock (_gate)
        {
            if (_closed || revision <= _revision) { return false; }
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            using var lease = new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.Write,
                FileShare.None, 1, FileOptions.DeleteOnClose);
            if (File.Exists(_path) != (_etag is not null)
                || (_etag is not null && !CryptographicOperations.FixedTimeEquals(_etag, SHA256.HashData(ReadBounded()))))
            {
                throw new IOException();
            }
            if (value is null)
            {
                File.Delete(_path);
                _etag = null;
            }
            else
            {
                byte[] plain = JsonSerializer.SerializeToUtf8Bytes(value);
                byte[] sealedBytes;
                try { sealedBytes = ProtectedData.Protect(plain, _key, DataProtectionScope.CurrentUser); }
                finally { CryptographicOperations.ZeroMemory(plain); }
                if (sealedBytes.Length > Limit) { throw new InvalidDataException(); }
                string temp = _path + "." + Path.GetRandomFileName();
                try
                {
                    using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        stream.Write(sealedBytes);
                        stream.Flush(flushToDisk: true);
                    }
                    File.Move(temp, _path, overwrite: true);
                    _etag = SHA256.HashData(sealedBytes);
                }
                finally { File.Delete(temp); }
            }
            _revision = revision;
            return true;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _closed = true;
            CryptographicOperations.ZeroMemory(_key);
            CryptographicOperations.ZeroMemory(_receiptKey);
        }
    }
}
