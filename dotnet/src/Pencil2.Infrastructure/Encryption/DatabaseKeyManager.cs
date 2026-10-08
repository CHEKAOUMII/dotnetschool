// F8: key hierarchy for the SQLCipher database key (random 256-bit).
// The DB key is wrapped three ways so a lost admin password is recoverable:
//   (a) DPAPI CurrentUser — silent unlock on the same machine/user,
//   (b) KEK = PBKDF2-SHA256(admin password) + AES-GCM,
//   (c) recovery key (160-bit) + PBKDF2 + AES-GCM.
// Password change re-wraps slot (b) only; the DB is never re-encrypted.
// Requires NuGet: System.Security.Cryptography.ProtectedData (Windows-only app).

using System.Security.Cryptography;
using System.Text.Json;

namespace Pencil2.Infrastructure.Encryption;

public sealed class KeyUnlockException : Exception
{
    public KeyUnlockException(string message)
        : base(message)
    {
    }

    public KeyUnlockException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

public sealed class DatabaseKeyManager
{
    private const int DbKeyBytes = 32;
    private const int SaltBytes = 16;
    private const int NonceBytes = 12;
    private const int TagBytes = 16;

    private readonly string _keyFilePath;
    private readonly EncryptionOptions _options;

    public DatabaseKeyManager(string dataDirectory, EncryptionOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        _options = options ?? new EncryptionOptions();
        _keyFilePath = Path.Combine(dataDirectory, _options.KeyFileName);
    }

    public bool IsInitialized => File.Exists(_keyFilePath);

    /// <summary>First run: generates DB key + recovery key, writes key file. Returns formatted recovery key.</summary>
    public string Initialize(string adminPassword)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(adminPassword);
        if (IsInitialized)
        {
            throw new InvalidOperationException("Key file already exists.");
        }

        byte[] dbKey = RandomNumberGenerator.GetBytes(DbKeyBytes);
        try
        {
            byte[] recoveryRaw = RecoveryKey.Generate();
            try
            {
                var file = new KeyFile(
                    Version: 1,
                    DpapiWrappedKey: Convert.ToBase64String(ProtectDpapi(dbKey)),
                    Password: WrapWithPassword(dbKey, adminPassword),
                    Recovery: WrapWithRecovery(dbKey, recoveryRaw));
                Save(file);
                return RecoveryKey.Format(recoveryRaw);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(recoveryRaw);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dbKey);
        }
    }

    public byte[] UnlockWithDpapi()
    {
        try
        {
            return UnprotectDpapi(Convert.FromBase64String(Load().DpapiWrappedKey));
        }
        catch (Exception ex) when (ex is not KeyUnlockException)
        {
            throw new KeyUnlockException("DPAPI unlock failed (different user/machine or corrupt key file).", ex);
        }
    }

    public byte[] UnlockWithPassword(string password)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(password);
        var slot = Load().Password;
        try
        {
            byte[] kek = DeriveKek(password, Convert.FromBase64String(slot.Salt), slot.Iterations);
            try
            {
                return Unwrap(kek, slot);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(kek);
            }
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            throw new KeyUnlockException("Wrong password or corrupt key file.", ex);
        }
    }

    public byte[] UnlockWithRecoveryKey(string formattedRecoveryKey)
    {
        if (!RecoveryKey.TryParse(formattedRecoveryKey, out byte[]? recoveryRaw))
        {
            throw new KeyUnlockException("Malformed recovery key.");
        }

        try
        {
            var slot = Load().Recovery;
            try
            {
                byte[] kek = DeriveKek(recoveryRaw, Convert.FromBase64String(slot.Salt), slot.Iterations);
                try
                {
                    return Unwrap(kek, slot);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(kek);
                }
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException)
            {
                throw new KeyUnlockException("Wrong recovery key or corrupt key file.", ex);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(recoveryRaw);
        }
    }

    /// <summary>Re-wraps the password slot; verifies dbKey against the DPAPI slot first.</summary>
    public void ChangePassword(byte[] dbKey, string newPassword)
    {
        ArgumentNullException.ThrowIfNull(dbKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(newPassword);
        VerifyDbKey(dbKey);
        var file = Load();
        Save(file with { Password = WrapWithPassword(dbKey, newPassword) });
    }

    /// <summary>Rotates the recovery key; verifies dbKey first. Returns the new formatted key.</summary>
    public string RegenerateRecoveryKey(byte[] dbKey)
    {
        ArgumentNullException.ThrowIfNull(dbKey);
        VerifyDbKey(dbKey);
        byte[] recoveryRaw = RecoveryKey.Generate();
        try
        {
            var file = Load();
            Save(file with { Recovery = WrapWithRecovery(dbKey, recoveryRaw) });
            return RecoveryKey.Format(recoveryRaw);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(recoveryRaw);
        }
    }

    private void VerifyDbKey(byte[] dbKey)
    {
        byte[] expected = UnlockWithDpapi();
        try
        {
            if (expected.Length != dbKey.Length ||
                !CryptographicOperations.FixedTimeEquals(expected, dbKey))
            {
                throw new KeyUnlockException("DB key does not match the key file.");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(expected);
        }
    }

    private WrappedSlot WrapWithPassword(byte[] dbKey, string password)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(SaltBytes);
        byte[] kek = DeriveKek(password, salt, _options.Pbkdf2Iterations);
        try
        {
            return Wrap(kek, salt, _options.Pbkdf2Iterations, dbKey);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kek);
        }
    }

    private static WrappedSlot WrapWithRecovery(byte[] dbKey, byte[] recoveryRaw)
    {
        const int recoveryIterations = 100_000; // 160-bit entropy; iterations are defense-in-depth
        byte[] salt = RandomNumberGenerator.GetBytes(SaltBytes);
        byte[] kek = DeriveKek(recoveryRaw, salt, recoveryIterations);
        try
        {
            return Wrap(kek, salt, recoveryIterations, dbKey);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kek);
        }
    }

    private static WrappedSlot Wrap(byte[] kek, byte[] salt, int iterations, byte[] dbKey)
    {
        byte[] nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        byte[] ciphertext = new byte[dbKey.Length];
        byte[] tag = new byte[TagBytes];
        using var aes = new AesGcm(kek, TagBytes);
        aes.Encrypt(nonce, dbKey, ciphertext, tag);
        byte[] combined = new byte[ciphertext.Length + tag.Length];
        Buffer.BlockCopy(ciphertext, 0, combined, 0, ciphertext.Length);
        Buffer.BlockCopy(tag, 0, combined, ciphertext.Length, tag.Length);
        return new WrappedSlot(
            Convert.ToBase64String(salt),
            iterations,
            Convert.ToBase64String(nonce),
            Convert.ToBase64String(combined));
    }

    private static byte[] Unwrap(byte[] kek, WrappedSlot slot)
    {
        byte[] combined = Convert.FromBase64String(slot.Ciphertext);
        byte[] nonce = Convert.FromBase64String(slot.Nonce);
        byte[] ciphertext = new byte[combined.Length - TagBytes];
        byte[] tag = new byte[TagBytes];
        Buffer.BlockCopy(combined, 0, ciphertext, 0, ciphertext.Length);
        Buffer.BlockCopy(combined, ciphertext.Length, tag, 0, TagBytes);
        byte[] plaintext = new byte[ciphertext.Length];
        using var aes = new AesGcm(kek, TagBytes);
        aes.Decrypt(nonce, ciphertext, tag, plaintext);
        return plaintext;
    }

    private static byte[] DeriveKek(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, DbKeyBytes);

    private static byte[] DeriveKek(byte[] password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, DbKeyBytes);

    private static byte[] ProtectDpapi(byte[] dbKey) =>
        ProtectedData.Protect(dbKey, null, DataProtectionScope.CurrentUser);

    private static byte[] UnprotectDpapi(byte[] wrapped) =>
        ProtectedData.Unprotect(wrapped, null, DataProtectionScope.CurrentUser);

    private KeyFile Load()
    {
        if (!IsInitialized)
        {
            throw new KeyUnlockException("Key file is missing; run first-time setup.");
        }

        string json = File.ReadAllText(_keyFilePath);
        return JsonSerializer.Deserialize<KeyFile>(json)
            ?? throw new KeyUnlockException("Key file is corrupt.");
    }

    private void Save(KeyFile file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_keyFilePath)!);
        File.WriteAllText(_keyFilePath, JsonSerializer.Serialize(file));
    }

    private sealed record WrappedSlot(string Salt, int Iterations, string Nonce, string Ciphertext);

    private sealed record KeyFile(int Version, string DpapiWrappedKey, WrappedSlot Password, WrappedSlot Recovery);
}
