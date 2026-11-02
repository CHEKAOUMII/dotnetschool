// D3: re-wraps the database-key password slot when the first-run admin's
// login password changes, so the unlock password never drifts from the login.

using Pencil2.Application.SettingsMin;
using Pencil2.Infrastructure.Backup;

namespace Pencil2.Infrastructure.Encryption;

public sealed class DatabaseKeySlotPasswordSync : IDatabaseKeyPasswordSlot
{
    private readonly DatabaseKeyManager _keys;
    private readonly DatabaseKeySource _keySource;
    private readonly IBackupService? _backup;

    public DatabaseKeySlotPasswordSync(
        DatabaseKeyManager keys,
        DatabaseKeySource keySource,
        IBackupService? backup = null)
    {
        _keys = keys;
        _keySource = keySource;
        _backup = backup;
    }

    public Task<long> GetOwnerUserIdAsync(CancellationToken ct = default) =>
        Task.FromResult(_keys.IsInitialized ? _keys.PasswordOwnerUserId : 0);

    public async Task<bool> StagePasswordAsync(
        long userId, string newPassword, CancellationToken ct = default)
    {
        if (!_keys.IsInitialized || _keys.PasswordOwnerUserId != userId)
        {
            return false;
        }

        byte[] dbKey = _keySource.Key
            ?? throw new InvalidOperationException("قاعدة البيانات غير مفتوحة؛ تعذر تحديث كلمة فك التشفير");
        try
        {
            // PBKDF2 is CPU-bound: keep it off the UI thread while the unit is open.
            await Task.Run(() => _keys.StagePassword(dbKey, newPassword), ct).ConfigureAwait(false);
            return true;
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(dbKey);
        }
    }

    public async Task<bool> PromoteStagedPasswordAsync(
        long userId, CancellationToken ct = default)
    {
        if (!_keys.IsInitialized || _keys.PasswordOwnerUserId != userId)
        {
            return false;
        }

        byte[] dbKey = _keySource.Key
            ?? throw new InvalidOperationException("قاعدة البيانات غير مفتوحة؛ تعذر تحديث كلمة فك التشفير");
        try
        {
            // R4: a restore point exists before the DB key rotates.
            if (_backup is not null)
            {
                await _backup.CreateBackupAsync(BackupReason.KeyRotation, ct).ConfigureAwait(false);
            }

            // SQLCipher rekey is CPU/file bound: keep it off the UI thread.
            byte[] rotated = await Task.Run(
                () => _keys.PromoteStagedPassword(dbKey),
                ct).ConfigureAwait(false);
            try
            {
                // P1: the live key source must follow the rekey immediately. A
                // second rotation in this session verifies against the new key.
                _keySource.Provision(rotated);
            }
            finally
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(rotated);
            }

            return true;
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(dbKey);
        }
    }
}
