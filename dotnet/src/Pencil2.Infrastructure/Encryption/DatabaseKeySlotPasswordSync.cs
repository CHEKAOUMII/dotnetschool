// D3: re-wraps the database-key password slot when the first-run admin's
// login password changes, so the unlock password never drifts from the login.

using Pencil2.Application.SettingsMin;

namespace Pencil2.Infrastructure.Encryption;

public sealed class DatabaseKeySlotPasswordSync : IDatabaseKeyPasswordSlot
{
    private readonly DatabaseKeyManager _keys;
    private readonly DatabaseKeySource _keySource;

    public DatabaseKeySlotPasswordSync(DatabaseKeyManager keys, DatabaseKeySource keySource)
    {
        _keys = keys;
        _keySource = keySource;
    }

    public Task<long> GetOwnerUserIdAsync(CancellationToken ct = default) =>
        Task.FromResult(_keys.IsInitialized ? _keys.PasswordOwnerUserId : 0);

    public Task<bool> RewrapAsync(long userId, string newPassword, CancellationToken ct = default)
    {
        if (!_keys.IsInitialized || _keys.PasswordOwnerUserId != userId)
        {
            return Task.FromResult(false);
        }

        byte[] dbKey = _keySource.Key
            ?? throw new InvalidOperationException("قاعدة البيانات غير مفتوحة؛ تعذر تحديث كلمة فك التشفير");
        try
        {
            _keys.ChangePassword(dbKey, newPassword);
            return Task.FromResult(true);
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(dbKey);
        }
    }
}
