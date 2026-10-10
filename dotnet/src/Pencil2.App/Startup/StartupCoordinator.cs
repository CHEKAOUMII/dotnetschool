// Startup sequence (plan G1): unlock DB key -> migrate -> first-run? -> login.
// Keeps all key/DB orchestration out of App.xaml.cs and out of the views.
using Microsoft.EntityFrameworkCore;
using Pencil2.App.Services;
using Pencil2.App.Settings;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Serilog;

namespace Pencil2.App.Startup;

/// <summary>How the user proves key ownership when DPAPI unlock fails.</summary>
public enum UnlockMode
{
    Password,
    RecoveryKey,
}

public sealed record UnlockAttempt(UnlockMode Mode, string Secret);

public sealed class StartupCoordinator
{
    private readonly Pencil2Options _options;
    private readonly DatabaseKeyManager _keys;
    private readonly DatabaseKeySource _keySource;
    private readonly IDbContextFactory<Pencil2DbContext> _factory;

    public StartupCoordinator(
        Pencil2Options options,
        DatabaseKeyManager keys,
        DatabaseKeySource keySource,
        IDbContextFactory<Pencil2DbContext> factory)
    {
        _options = options;
        _keys = keys;
        _keySource = keySource;
        _factory = factory;
    }

    public bool EncryptionEnabled => _options.EncryptionEnabled;

    /// <summary>True when the key file does not exist yet (very first run).</summary>
    public bool KeyFileMissing => EncryptionEnabled && !_keys.IsInitialized;

    /// <summary>
    /// Provisions the DB key. DPAPI first; on failure asks <paramref name="prompt"/> for the
    /// admin password or recovery key (null = cancel). Returns false when the user gave up.
    /// </summary>
    public async Task<bool> UnlockAsync(Func<string?, Task<UnlockAttempt?>> prompt)
    {
        if (!EncryptionEnabled || KeyFileMissing || _keySource.IsProvisioned)
        {
            return true;
        }

        try
        {
            _keySource.ProvisionFrom(_keys.UnlockWithDpapi);
            return true;
        }
        catch (KeyUnlockException ex)
        {
            Log.Warning(ex, "DPAPI unlock failed; falling back to password / recovery key");
        }

        string? error = null;
        while (true)
        {
            UnlockAttempt? attempt = await prompt(error).ConfigureAwait(true);
            if (attempt is null)
            {
                return false;
            }

            try
            {
                _keySource.ProvisionFrom(() => attempt.Mode == UnlockMode.RecoveryKey
                    ? _keys.UnlockWithRecoveryKey(attempt.Secret)
                    : _keys.UnlockWithPassword(attempt.Secret));
                return true;
            }
            catch (Exception ex) when (ex is KeyUnlockException or ArgumentException)
            {
                error = ex.Message;
            }
        }
    }

    /// <summary>Applies pending EF migrations (creates the encrypted file on first run).</summary>
    public async Task MigrateAsync()
    {
        await using Pencil2DbContext db = await _factory.CreateDbContextAsync().ConfigureAwait(false);
        await db.Database.MigrateAsync().ConfigureAwait(false);
    }

    public async Task<bool> HasAnyUserAsync()
    {
        await using Pencil2DbContext db = await _factory.CreateDbContextAsync().ConfigureAwait(false);
        return await db.Users.AnyAsync().ConfigureAwait(false);
    }
}

/// <summary>First-run backend: key hierarchy + recovery key + initial admin (F8/F9).</summary>
public sealed class FirstRunSetupService : IFirstRunSetup
{
    private readonly StartupCoordinator _startup;
    private readonly DatabaseKeyManager _keys;
    private readonly DatabaseKeySource _keySource;
    private readonly IUserAdminStore _users;
    private string? _recoveryKey;

    public FirstRunSetupService(
        StartupCoordinator startup,
        DatabaseKeyManager keys,
        DatabaseKeySource keySource,
        IUserAdminStore users)
    {
        _startup = startup;
        _keys = keys;
        _keySource = keySource;
        _users = users;
    }

    public async Task<bool> IsSetupRequiredAsync(CancellationToken ct = default)
    {
        if (_startup.KeyFileMissing)
        {
            return true;
        }

        return !await _startup.HasAnyUserAsync().ConfigureAwait(false);
    }

    public async Task CreateInitialAdminAsync(string name, string email, string password, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("اسم المدير مطلوب");
        }

        if (string.IsNullOrWhiteSpace(password) || password.Length < 8)
        {
            throw new ArgumentException("كلمة المرور مطلوبة (8 أحرف على الأقل)");
        }

        if (_startup.EncryptionEnabled)
        {
            if (_startup.KeyFileMissing)
            {
                _recoveryKey = _keys.Initialize(password);
            }

            if (!_keySource.IsProvisioned)
            {
                _keySource.ProvisionFrom(_keys.UnlockWithDpapi);
            }
        }

        await _startup.MigrateAsync().ConfigureAwait(false);
        if (await _startup.HasAnyUserAsync().ConfigureAwait(false))
        {
            throw new InvalidOperationException("الإعداد الأولي تم مسبقا");
        }

        await _users.CreateAsync(
            new CreateUserRequest(
                name.Trim(),
                string.IsNullOrWhiteSpace(email) ? string.Empty : email.Trim().ToLowerInvariant(),
                WellKnownRoles.Admin,
                password,
                [CycleCodes.Collegial, CycleCodes.Qualifiant, CycleCodes.Primary]),
            ct).ConfigureAwait(false);
    }

    public Task<string> GenerateRecoveryKeyAsync(CancellationToken ct = default)
    {
        if (!_startup.EncryptionEnabled)
        {
            return Task.FromResult("التشفير معطل (وضع التطوير): لا يوجد مفتاح استرداد");
        }

        if (_recoveryKey is null)
        {
            byte[] dbKey = _keySource.Key ?? throw new InvalidOperationException("قاعدة البيانات غير مفتوحة");
            _recoveryKey = _keys.RegenerateRecoveryKey(dbKey);
        }

        return Task.FromResult(_recoveryKey);
    }

    public Task ConfirmRecoveryKeySavedAsync(CancellationToken ct = default)
    {
        _recoveryKey = null;
        return Task.CompletedTask;
    }
}
