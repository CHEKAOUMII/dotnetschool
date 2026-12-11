// F8: key hierarchy for the SQLCipher database key (random 256-bit).
// The DB key is wrapped three ways so a lost admin password is recoverable:
//   (a) DPAPI CurrentUser — silent unlock on the same machine/user,
//   (b) KEK = PBKDF2-SHA256(admin password) + AES-GCM,
//   (c) recovery key (160-bit) + PBKDF2 + AES-GCM.
// v2 adds an indirection: the slots wrap a random master key, and the live DB key
// is sealed under that master. Rotating the DB key therefore only rewrites one
// sealed field, while password/recovery/DPAPI slots keep wrapping the same master.
// Rotation writes Pending slots beside the current ones before the SQLCipher rekey,
// so a crash at any point still leaves an unlockable key file.
// D-RF4: a recovery-key regeneration first writes a recovery-only Pending record;
// the DB-key rotation and promotion happen only when the user confirms the key is
// saved. Unlock drops an unconfirmed recovery stage and never adopts it.
//
// Rotation cannot rewrap a slot whose secret is not presented (the recovery secret
// is never kept in memory), so the master is stable across password changes.
// D-HP1: an old keys.json plus its old password/recovery key reveals the master
// permanently; if the attacker also copies the current keys.json, that master
// unseals the current DB key. See threat-model.md section 5. Backup sidecars
// exclude the password slot but carry DPAPI plus the confirmed recovery slot
// (D-RF3); full new-master rotation is still pending.
//
// Requires NuGet: System.Security.Cryptography.ProtectedData (Windows-only app).

using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pencil2.Infrastructure.Encryption;

public sealed class KeyUnlockException : Exception
{
    public const string DefaultCode = "UNLOCK_FAILED";

    public KeyUnlockException(string message, string code = DefaultCode)
        : base(message)
    {
        Code = string.IsNullOrWhiteSpace(code) ? DefaultCode : code;
    }

    public KeyUnlockException(string message, Exception inner, string code = DefaultCode)
        : base(message, inner)
    {
        Code = string.IsNullOrWhiteSpace(code) ? DefaultCode : code;
    }

    public string Code { get; }
}

public sealed class DatabaseKeyManager
{
    private const int DbKeyBytes = 32;
    private const int MasterKeyBytes = 32;
    private const int SaltBytes = 16;
    private const int NonceBytes = 12;
    private const int TagBytes = 16;

    /// <summary>H16/M22: stored iteration counts may not request unbounded CPU.</summary>
    private const int MaxKdfIterations = 2_000_000;

    private readonly string _keyFilePath;
    private readonly string? _dbPath;
    private readonly EncryptionOptions _options;

    public DatabaseKeyManager(string dataDirectory, EncryptionOptions? options = null, string? dbPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        _options = options ?? new EncryptionOptions();
        if (_options.Pbkdf2Iterations is <= 0 or > MaxKdfIterations)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options), _options.Pbkdf2Iterations,
                $"PBKDF2 iterations must be between 1 and {MaxKdfIterations}.");
        }

        _keyFilePath = Path.Combine(dataDirectory, _options.KeyFileName);
        _dbPath = dbPath;
    }

    /// <summary>Test hook: invoked after each rotation step to simulate a crash.</summary>
    internal Action<string>? FaultInjection { get; set; }

    public bool IsInitialized => File.Exists(_keyFilePath);

    /// <summary>
    /// D3: user id whose login password unwraps the password slot
    /// (the first-run admin); 0 until it is recorded.
    /// </summary>
    public long PasswordOwnerUserId => Load().PasswordOwnerUserId;

    /// <summary>D3: records the first-run admin as the password-slot owner.</summary>
    public void SetPasswordOwner(long userId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userId);
        KeyFile file = Load();
        if (file.Password is null)
        {
            throw new InvalidOperationException("Enroll a password slot before assigning its owner.");
        }

        if (file.PasswordOwnerUserId == userId)
        {
            return;
        }

        Save(file with { PasswordOwnerUserId = userId });
    }

    public void SetInitialPasswordOwner(long userId, string password)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userId);
        KeyFile file = Load();
        if (file.Password is not null)
        {
            if (file.PasswordOwnerUserId != userId)
            {
                Save(file with { PasswordOwnerUserId = userId });
            }

            return;
        }

        byte[] masterKey = UnprotectDpapi(Convert.FromBase64String(file.DpapiWrappedKey));
        try
        {
            Save(file with { Password = WrapWithPassword(masterKey, password), PasswordOwnerUserId = userId, RecoveryOnly = false });
        }
        finally
        {
            Zero(masterKey);
        }
    }

    /// <summary>First run: generates DB key + recovery key, writes key file. Returns formatted recovery key.</summary>
    public string Initialize(string adminPassword)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(adminPassword);
        if (IsInitialized)
        {
            throw new InvalidOperationException("Key file already exists.");
        }

        byte[] dbKey = GenerateDatabaseKey();
        byte[] recoveryRaw = RecoveryKey.Generate();
        try
        {
            SaveInitialKey(dbKey, recoveryRaw, adminPassword);
            return RecoveryKey.Format(recoveryRaw);
        }
        finally
        {
            Zero(recoveryRaw);
            Zero(dbKey);
        }
    }

    internal static byte[] GenerateDatabaseKey() => RandomNumberGenerator.GetBytes(DbKeyBytes);

    internal void InitializeForRecovery(byte[] dbKey, string recoveryKey)
    {
        if (IsInitialized)
        {
            throw new InvalidOperationException("Key file already exists.");
        }

        if (!RecoveryKey.TryParse(recoveryKey, out byte[]? recoveryRaw))
        {
            throw new KeyUnlockException("Malformed recovery key.", "MALFORMED_RECOVERY_KEY");
        }

        try
        {
            SaveInitialKey(dbKey, recoveryRaw, adminPassword: null);
        }
        finally
        {
            Zero(recoveryRaw);
        }
    }

    internal void RemoveUnusedRecoveryKey()
    {
        if (_dbPath is not null && !File.Exists(_dbPath))
        {
            TryDeleteFile(_keyFilePath);
        }
    }

    internal Action RetirePasswordForRestore(byte[] databaseKey)
    {
        KeyFile previous = Load();
        if (previous.Password is null && previous.Pending is null)
        {
            return static () => { };
        }

        KeyFile recovered = NormalizeV2(previous, databaseKey);
        Save(recovered with { Password = null, Pending = null, PasswordOwnerUserId = 0, RecoveryOnly = true });
        return () => Save(previous);
    }

    private void SaveInitialKey(byte[] dbKey, byte[] recoveryRaw, string? adminPassword)
    {
        byte[] masterKey = RandomNumberGenerator.GetBytes(MasterKeyBytes);
        try
        {
            Save(new KeyFile(
                Version: 2,
                DpapiWrappedKey: Convert.ToBase64String(ProtectDpapi(masterKey)),
                Password: adminPassword is null ? null : WrapWithPassword(masterKey, adminPassword),
                Recovery: WrapWithRecovery(masterKey, recoveryRaw),
                DataKey: Seal(dbKey, masterKey),
                RecoveryOnly: adminPassword is null));
        }
        finally
        {
            Zero(masterKey);
        }
    }

    public byte[] UnlockWithDpapi() =>
        UnlockVia(
            file => UnprotectDpapi(Convert.FromBase64String(file.DpapiWrappedKey)),
            pending => UnprotectDpapi(Convert.FromBase64String(pending.DpapiWrappedKey)),
            "DPAPI unlock failed (different user/machine or corrupt key file).",
            KeyUnlockException.DefaultCode);

    public byte[] UnlockWithPassword(string password)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(password);
        return UnlockVia(
            file => file.Password is null
                ? (file.Pending?.Password is null
                    ? throw new KeyUnlockException("No password slot is enrolled for this database.", "NO_PASSWORD_SLOT")
                    : null)
                : UnwrapPassword(file.Password, password),
            pending => pending.Password is null
                ? null
                : UnwrapPassword(pending.Password, password),
            "Wrong password or corrupt key file.",
            "WRONG_PASSWORD");
    }

    public byte[] UnlockWithRecoveryKey(string formattedRecoveryKey)
    {
        if (!RecoveryKey.TryParse(formattedRecoveryKey, out byte[]? recoveryRaw))
        {
            throw new KeyUnlockException("Malformed recovery key.", "MALFORMED_RECOVERY_KEY");
        }

        try
        {
            return UnlockVia(
                file => UnwrapRecovery(file.Recovery, recoveryRaw),
                // D-RF4: a recovery slot is a valid unlock secret only after the
                // rotation was confirmed (the pending record carries a data key).
                pending =>
                {
                    if (pending.Recovery is null)
                    {
                        return null;
                    }

                    if (pending.DataKey is not null)
                    {
                        return UnwrapRecovery(pending.Recovery, recoveryRaw);
                    }

                    byte[] stagedMaster = UnwrapRecovery(pending.Recovery, recoveryRaw);
                    Zero(stagedMaster);
                    throw new KeyUnlockException("Recovery slot is not confirmed.", "RECOVERY_NOT_CONFIRMED");
                },
                "Wrong recovery key or corrupt key file.",
                "WRONG_RECOVERY_KEY");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(recoveryRaw);
        }
    }

    /// <summary>
    /// Task 5: read-only unlock of the key file stored beside a backup. Only the
    /// DPAPI slot is used (silent restore on the same user/machine). When a probe
    /// database is supplied, the returned data key is the one that opens it,
    /// including a pending key left by a crash during rotation.
    /// </summary>
    public static byte[] UnlockKeyFileWithDpapi(string keyFilePath, string? probeDbPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyFilePath);
        // Backup sidecars intentionally omit the password slot: keeping an old
        // password beside a pre-rotation backup would let it unwrap the stable
        // master. The recovery slot is used only through the explicit
        // UnlockKeyFileWithRecoveryKey path after the operator supplies it.
        KeyFile file = LoadFileForDpapi(keyFilePath);
        byte[] master = TryUnwrap(
                () => UnprotectDpapi(Convert.FromBase64String(file.DpapiWrappedKey)),
                out KeyUnlockException? dpapiFailure)
            ?? throw (dpapiFailure ?? new KeyUnlockException(
                "DPAPI unlock failed (different user/machine or corrupt key file)."));
        try
        {
            byte[] current = UnsealDataKey(file, master);
            if (probeDbPath is null || SqliteConnectionFactory.TryValidateKeyReadOnly(probeDbPath, current))
            {
                return current;
            }

            Zero(current);

            if (file.Pending?.DataKey is not null)
            {
                byte[] pending = UnsealDataKey(file.Pending, master);
                if (SqliteConnectionFactory.TryValidateKeyReadOnly(probeDbPath, pending))
                {
                    return pending;
                }

                Zero(pending);
            }

            throw new KeyUnlockException("The backup key file does not open this backup.", "KEY_FILE_CORRUPT");
        }
        finally
        {
            Zero(master);
        }
    }

    /// <summary>
    /// Writes a DPAPI-only backup sidecar (password and recovery slots stripped).
    /// Retained for callers that need a non-portable copy; portable backups use
    /// <see cref="WriteBackupKeyFile"/> so another profile can supply the recovery key.
    /// </summary>
    public static void WriteDpapiOnlyKeyFile(string sourcePath, string destinationPath) =>
        WriteReducedKeyFile(
            sourcePath,
            destinationPath,
            root =>
            {
                root["Password"] = null;
                root["Recovery"] = null;
                if (root["Pending"] is JsonObject pending)
                {
                    if (pending["DataKey"] is null)
                    {
                        // A staged-only record (D-RF4) has nothing a restore can use.
                        root["Pending"] = null;
                    }
                    else
                    {
                        pending["Password"] = null;
                        pending["Recovery"] = null;
                    }
                }
            });

    /// <summary>
    /// D-RF3: writes a portable backup sidecar carrying the DPAPI slot plus the
    /// confirmed recovery-key slot, so the backup restores on another PC/profile
    /// with the recovery key alone. The password slot is low-entropy and never
    /// exported. A pending recovery slot (Task 13's unconfirmed candidate) is not
    /// exported either: only a slot the user has already confirmed may travel.
    /// </summary>
    public static void WriteBackupKeyFile(string sourcePath, string destinationPath) =>
        WriteReducedKeyFile(
            sourcePath,
            destinationPath,
            root =>
            {
                root["Password"] = null;
                if (root["Pending"] is JsonObject pending)
                {
                    if (pending["DataKey"] is null)
                    {
                        // A staged-only record (D-RF4) has nothing a restore can use.
                        root["Pending"] = null;
                    }
                    else
                    {
                        pending["Password"] = null;
                        pending["Recovery"] = null;
                    }
                }
            });

    private static void WriteReducedKeyFile(
        string sourcePath,
        string destinationPath,
        Action<JsonObject> reduce)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        // Validate the source as a real key file before exporting a reduced copy.
        _ = LoadFile(sourcePath);
        JsonObject root = JsonNode.Parse(File.ReadAllText(sourcePath)) as JsonObject
            ?? throw new KeyUnlockException("Key file is corrupt.", "KEY_FILE_CORRUPT");
        reduce(root);

        string tempPath = destinationPath + ".tmp";
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(
                stream,
                new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                writer.Write(root.ToJsonString());
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(destinationPath))
            {
                File.Replace(tempPath, destinationPath, destinationBackupFileName: null);
            }
            else
            {
                File.Move(tempPath, destinationPath);
            }
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    /// <summary>
    /// D-RF3: read-only unlock of a backup sidecar with the recovery key that was
    /// valid when the backup was made. The sidecar has no password slot and no
    /// pending recovery slot. When a probe database is supplied, the returned data
    /// key is the one that opens it (including a pending key left by a rotation).
    /// </summary>
    public static byte[] UnlockKeyFileWithRecoveryKey(
        string keyFilePath,
        string formattedRecoveryKey,
        string? probeDbPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyFilePath);
        if (!RecoveryKey.TryParse(formattedRecoveryKey, out byte[]? recoveryRaw))
        {
            throw new KeyUnlockException("Malformed recovery key.", "MALFORMED_RECOVERY_KEY");
        }

        try
        {
            KeyFile file = LoadFileForDpapi(keyFilePath);
            if (file.Recovery is null)
            {
                throw new KeyUnlockException("The backup key file has no recovery slot.", "KEY_FILE_CORRUPT");
            }

            byte[] master = TryUnwrap(() => UnwrapRecovery(file.Recovery, recoveryRaw), out KeyUnlockException? unwrapFailure)
                ?? throw (unwrapFailure ?? new KeyUnlockException("Wrong recovery key or corrupt key file.", "WRONG_RECOVERY_KEY"));
            try
            {
                byte[] current = UnsealDataKey(file, master);
                if (probeDbPath is null ||
                    SqliteConnectionFactory.TryValidateKeyReadOnly(probeDbPath, current))
                {
                    return current;
                }

                Zero(current);

                if (file.Pending is not null)
                {
                    byte[] pending = UnsealDataKey(file.Pending, master);
                    if (SqliteConnectionFactory.TryValidateKeyReadOnly(probeDbPath, pending))
                    {
                        return pending;
                    }

                    Zero(pending);
                }

                throw new KeyUnlockException("The recovery key does not open this backup.", "WRONG_RECOVERY_KEY");
            }
            finally
            {
                Zero(master);
            }
        }
        finally
        {
            Zero(recoveryRaw);
        }
    }

    /// <summary>
    /// Re-wraps the password slot under <paramref name="newPassword"/> and rotates
    /// the DB key, so the old password and any older keys.json stop opening the
    /// live database. The recovery and DPAPI slots are preserved. The caller owns
    /// the returned key buffer and must zero it after provisioning the live key
    /// source (<see cref="DatabaseKeySource.Provision"/>).
    /// </summary>
    public byte[] ChangePassword(byte[] dbKey, string newPassword)
    {
        ArgumentNullException.ThrowIfNull(dbKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(newPassword);
        return RotateDbKey(dbKey, newPassword, out _);
    }

    /// <summary>
    /// D-RF4: writes a recovery-only pending record and returns the new formatted
    /// recovery key. The live DB key, the rekey and the current slots are
    /// untouched. <see cref="ConfirmRecoveryKey"/> commits the staged slot.
    /// </summary>
    public string StageRecoveryKey(byte[] dbKey)
    {
        ArgumentNullException.ThrowIfNull(dbKey);
        KeyFile file = LoadAndVerify(dbKey, out byte[] masterKey);
        try
        {
            if (file.Pending is not null)
            {
                throw new InvalidOperationException("A key change is already pending.");
            }

            byte[] recoveryRaw = RecoveryKey.Generate();
            try
            {
                var pending = new PendingKey(
                    DpapiWrappedKey: Convert.ToBase64String(ProtectDpapi(masterKey)),
                    Password: null,
                    Recovery: WrapWithRecovery(masterKey, recoveryRaw),
                    DataKey: null);
                Save(file with { Pending = pending });
                return RecoveryKey.Format(recoveryRaw);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(recoveryRaw);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(masterKey);
        }
    }

    /// <summary>
    /// D-RF4: rotates the DB key with the recovery slot staged by
    /// <see cref="StageRecoveryKey"/>, rekeys the live database and promotes the
    /// pending record. The caller owns the returned key buffer and must zero it
    /// after provisioning the live key source (<see cref="DatabaseKeySource.Provision"/>).
    /// </summary>
    public byte[] ConfirmRecoveryKey(byte[] dbKey)
    {
        ArgumentNullException.ThrowIfNull(dbKey);
        KeyFile file = LoadAndVerify(dbKey, out byte[] masterKey);
        try
        {
            PendingKey staged = file.Pending
                ?? throw new InvalidOperationException("No staged recovery key to confirm.");
            if (staged.Recovery is null || staged.DataKey is not null)
            {
                throw new InvalidOperationException("The pending key is not a staged recovery key.");
            }

            return Rotate(file, masterKey, file.Password, staged.Recovery);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(masterKey);
        }
    }

    /// <summary>
    /// Generates a new DB key, writes it as pending, rekeys the live database, then
    /// promotes the pending slots. <paramref name="password"/> optionally re-wraps
    /// the password slot; null keeps the current one.
    /// </summary>
    public byte[] RotateDbKey(byte[] currentKey, string? password, out string? newRecoveryKey)
    {
        ArgumentNullException.ThrowIfNull(currentKey);
        newRecoveryKey = null;
        KeyFile file = LoadAndVerify(currentKey, out byte[] masterKey);
        try
        {
            WrappedSlot? passwordSlot = password is null
                ? file.Password
                : WrapWithPassword(masterKey, password);
            return Rotate(file, masterKey, passwordSlot, file.Recovery);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(masterKey);
        }
    }

    /// <summary>
    /// D-RF18: writes the new password slot as pending while keeping the live DB
    /// key. Fails closed when another rotation is already pending.
    /// </summary>
    public void StagePassword(byte[] currentKey, string newPassword)
    {
        ArgumentNullException.ThrowIfNull(currentKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(newPassword);
        KeyFile file = LoadAndVerify(currentKey, out byte[] masterKey);
        try
        {
            if (file.Pending is { Staged: false })
            {
                throw new InvalidOperationException("A key rotation is already pending.");
            }

            // A stale staged record from an earlier failed reset is safe to replace.
            file = NormalizeV2(file, masterKey);
            var pending = new PendingKey(
                DpapiWrappedKey: Convert.ToBase64String(ProtectDpapi(masterKey)),
                Password: WrapWithPassword(masterKey, newPassword),
                Recovery: file.Recovery,
                DataKey: file.DataKey!,
                Staged: true);
            Save(file with { Pending = pending });
        }
        finally
        {
            CryptographicOperations.ZeroMemory(masterKey);
        }
    }

    /// <summary>
    /// D-RF18: rotates the live DB key with the staged password slot, then
    /// promotes it. Returns the new key for <see cref="DatabaseKeySource"/>.
    /// </summary>
    public byte[] PromoteStagedPassword(byte[] currentKey)
    {
        ArgumentNullException.ThrowIfNull(currentKey);
        KeyFile file = LoadAndVerify(currentKey, out byte[] masterKey);
        byte[]? newDbKey = null;
        try
        {
            PendingKey staged = file.Pending is { Staged: true } pending
                ? pending
                : throw new InvalidOperationException("No staged password slot is pending.");

            newDbKey = RandomNumberGenerator.GetBytes(DbKeyBytes);
            var pendingToPromote = staged with
            {
                DpapiWrappedKey = Convert.ToBase64String(ProtectDpapi(masterKey)),
                DataKey = Seal(newDbKey, masterKey),
                Staged = false,
            };

            // A crash from here on is covered by the standard pending promotion:
            // before the rekey the current data key still opens, after it the
            // pending data key does.
            Save(file with { Pending = pendingToPromote });
            FaultInjection?.Invoke("pending-written");

            if (_dbPath is not null && File.Exists(_dbPath))
            {
                byte[] currentDbKey = UnsealDataKey(file, masterKey);
                try
                {
                    SqliteConnectionFactory.Rekey(_dbPath, currentDbKey, newDbKey);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(currentDbKey);
                }
            }

            FaultInjection?.Invoke("rekeyed");

            Save(file with
            {
                Version = 2,
                DpapiWrappedKey = pendingToPromote.DpapiWrappedKey,
                Password = pendingToPromote.Password ?? file.Password,
                Recovery = pendingToPromote.Recovery ?? file.Recovery,
                DataKey = pendingToPromote.DataKey,
                Pending = null,
            });
            FaultInjection?.Invoke("promoted");

            byte[] result = newDbKey;
            newDbKey = null;
            return result;
        }
        finally
        {
            Zero(newDbKey);
            CryptographicOperations.ZeroMemory(masterKey);
        }
    }

    private static KeyFile NormalizeV2(KeyFile file, byte[] masterKey)
    {
        if (file.Version == 1 || file.DataKey is null)
        {
            byte[] legacyKey = UnsealDataKey(file, masterKey);
            try
            {
                return file with { Version = 2, DataKey = Seal(legacyKey, masterKey) };
            }
            finally
            {
                Zero(legacyKey);
            }
        }

        return file;
    }

    private byte[] Rotate(
        KeyFile current,
        byte[] masterKey,
        WrappedSlot? passwordSlot,
        WrappedSlot recoverySlot)
    {
        byte[] newDbKey = RandomNumberGenerator.GetBytes(DbKeyBytes);
        try
        {
            // Normalise v1 to v2 before writing pending: the current data key is
            // sealed under the same master the slots already wrap.
            if (current.Version == 1 || current.DataKey is null)
            {
                byte[] legacyKey = UnsealDataKey(current, masterKey);
                current = current with { Version = 2, DataKey = Seal(legacyKey, masterKey) };
            }

            SealedDataKey dataKey = Seal(newDbKey, masterKey);
            var pending = new PendingKey(
                DpapiWrappedKey: Convert.ToBase64String(ProtectDpapi(masterKey)),
                Password: passwordSlot,
                Recovery: recoverySlot,
                DataKey: dataKey);

            // Step 2: pending is on disk before the database is touched. A crash
            // here still opens with the current key (the rekey never started).
            Save(current with { Pending = pending });
            FaultInjection?.Invoke("pending-written");

            // Step 3: re-encrypt the live database, then promote.
            if (_dbPath is not null && File.Exists(_dbPath))
            {
                byte[] currentDbKey = UnsealDataKey(current, masterKey);
                try
                {
                    SqliteConnectionFactory.Rekey(_dbPath, currentDbKey, newDbKey);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(currentDbKey);
                }
            }

            FaultInjection?.Invoke("rekeyed");

            // Step 4: pending becomes current and the old slots are dropped.
            Save(current with
            {
                DpapiWrappedKey = pending.DpapiWrappedKey,
                Password = passwordSlot,
                Recovery = recoverySlot,
                DataKey = dataKey,
                Pending = null,
            });
            FaultInjection?.Invoke("promoted");
            return newDbKey;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(newDbKey);
            throw;
        }
    }

    private KeyFile LoadAndVerify(byte[] dbKey, out byte[] masterKey)
    {
        KeyFile file = Load();
        masterKey = UnprotectDpapi(Convert.FromBase64String(file.DpapiWrappedKey));
        byte[] current = UnsealDataKey(file, masterKey);
        try
        {
            if (current.Length != dbKey.Length ||
                !CryptographicOperations.FixedTimeEquals(current, dbKey))
            {
                throw new KeyUnlockException("DB key does not match the key file.");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(current);
        }

        return file;
    }

    private byte[] UnlockVia(
        Func<KeyFile, byte[]?> unwrapCurrent,
        Func<PendingKey, byte[]?> unwrapPending,
        string failureMessage,
        string failureCode)
    {
        KeyFile file = Load();
        byte[]? currentMaster = TryUnwrap(() => unwrapCurrent(file), out KeyUnlockException? currentFailure);
        KeyUnlockException? pendingFailure = null;
        byte[]? pendingMaster = file.Pending is null
            ? null
            : TryUnwrap(() => unwrapPending(file.Pending), out pendingFailure);

        try
        {
            if (currentMaster is not null)
            {
                byte[] current = UnsealDataKey(file, currentMaster);
                if (OpensCurrentDatabase(current))
                {
                    // The live database still uses the current key. A confirmed
                    // rotation that crashed before the rekey keeps the data key but
                    // adopts its new password and recovery slots. A staged-only
                    // record without a data key is dropped, unless it carries a
                    // password slot (the legacy password-reset shape); a staged
                    // recovery slot must never replace the current one (D-RF4).
                    //
                    // D-RF18: a staged password reset that never committed stays on
                    // disk. It is only adopted when the caller actually unlocked
                    // with the staged password (the pendingMaster branch below),
                    // never when the old password still opened the key file.
                    if (file.Pending is { Staged: false })
                    {
                        Save(file.Pending.DataKey is null && file.Pending.Password is null
                            ? file with { Pending = null }
                            : PromotePasswordOnly(file, current, currentMaster));
                    }

                    return current;
                }

                Zero(current);

                // Crash after the rekey: the pending data key is the live one,
                // even when the user unlocked with the old password/DPAPI slot.
                if (file.Pending?.DataKey is not null)
                {
                    byte[] pendingKey = UnsealDataKey(file.Pending, currentMaster);
                    if (OpensCurrentDatabase(pendingKey))
                    {
                        Save(Promote(file));
                        return pendingKey;
                    }

                    Zero(pendingKey);
                }
            }

            if (file.Pending is not null && pendingMaster is not null)
            {
                // Crash after writing the new password slot but before the rekey:
                // the new secret unlocks the master, the database still uses the
                // current data key. Promote the password slot only.
                byte[] current = UnsealDataKey(file, pendingMaster);
                if (OpensCurrentDatabase(current))
                {
                    Save(file.Pending.DataKey is null && file.Pending.Password is null
                        ? file with { Pending = null }
                        : PromotePasswordOnly(file, current, pendingMaster));
                    return current;
                }

                Zero(current);

                if (file.Pending.DataKey is not null)
                {
                    byte[] pendingKey = UnsealDataKey(file.Pending, pendingMaster);
                    if (OpensCurrentDatabase(pendingKey))
                    {
                        Save(Promote(file));
                        return pendingKey;
                    }

                    Zero(pendingKey);
                }
            }

            throw currentFailure ?? pendingFailure ?? new KeyUnlockException(failureMessage, failureCode);
        }
        finally
        {
            Zero(currentMaster);
            Zero(pendingMaster);
        }
    }

    private bool OpensCurrentDatabase(byte[] key) =>
        _dbPath is null || SqliteConnectionFactory.TryValidateKey(_dbPath, key);

    private static KeyFile Promote(KeyFile file)
    {
        PendingKey pending = file.Pending
            ?? throw new InvalidOperationException("No pending key to promote.");
        if (pending.DataKey is null)
        {
            throw new KeyUnlockException("Key file is corrupt.", "KEY_FILE_CORRUPT");
        }

        return file with
        {
            Version = 2,
            DpapiWrappedKey = pending.DpapiWrappedKey,
            Password = pending.Password ?? file.Password,
            Recovery = pending.Recovery ?? file.Recovery,
            DataKey = pending.DataKey,
            Pending = null,
        };
    }

    private static KeyFile PromotePasswordOnly(KeyFile file, byte[] currentDbKey, byte[] masterKey)
    {
        PendingKey pending = file.Pending
            ?? throw new InvalidOperationException("No pending key to promote.");
        // A recovery slot is adopted only from a confirmed rotation (the pending
        // record also carries a data key). A recovery-only stage is dropped by
        // the caller and never reaches this method with that shape.
        WrappedSlot recovery = pending.DataKey is not null && pending.Recovery is not null
            ? pending.Recovery
            : file.Recovery;
        return file with
        {
            Version = 2,
            Password = pending.Password ?? file.Password,
            Recovery = recovery,
            DataKey = Seal(currentDbKey, masterKey),
            Pending = null,
        };
    }

    private static byte[]? TryUnwrap(Func<byte[]?> unwrap, out KeyUnlockException? specificFailure)
    {
        specificFailure = null;
        try
        {
            return unwrap();
        }
        catch (KeyUnlockException ex)
        {
            specificFailure = ex;
            return null;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException)
        {
            specificFailure = new KeyUnlockException("Key file is corrupt.", ex, "KEY_FILE_CORRUPT");
            return null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private static byte[] UnwrapPassword(WrappedSlot slot, string password)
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

    private static byte[] UnwrapRecovery(WrappedSlot slot, byte[] recoveryRaw)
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

    private WrappedSlot WrapWithPassword(byte[] masterKey, string password)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(SaltBytes);
        byte[] kek = DeriveKek(password, salt, _options.Pbkdf2Iterations);
        try
        {
            return Wrap(kek, salt, _options.Pbkdf2Iterations, masterKey);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kek);
        }
    }

    private static WrappedSlot WrapWithRecovery(byte[] masterKey, byte[] recoveryRaw)
    {
        const int recoveryIterations = 100_000; // 160-bit entropy; iterations are defense-in-depth
        byte[] salt = RandomNumberGenerator.GetBytes(SaltBytes);
        byte[] kek = DeriveKek(recoveryRaw, salt, recoveryIterations);
        try
        {
            return Wrap(kek, salt, recoveryIterations, masterKey);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kek);
        }
    }

    private static WrappedSlot Wrap(byte[] kek, byte[] salt, int iterations, byte[] key)
    {
        byte[] nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        byte[] ciphertext = new byte[key.Length];
        byte[] tag = new byte[TagBytes];
        using var aes = new AesGcm(kek, TagBytes);
        aes.Encrypt(nonce, key, ciphertext, tag);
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
        // M22: a truncated slot used to throw OverflowException from new byte[…].
        if (combined.Length != MasterKeyBytes + TagBytes || nonce.Length != NonceBytes)
        {
            throw new KeyUnlockException("Key file is corrupt.", "KEY_FILE_CORRUPT");
        }

        byte[] ciphertext = new byte[MasterKeyBytes];
        byte[] tag = new byte[TagBytes];
        Buffer.BlockCopy(combined, 0, ciphertext, 0, ciphertext.Length);
        Buffer.BlockCopy(combined, ciphertext.Length, tag, 0, TagBytes);
        byte[] plaintext = new byte[ciphertext.Length];
        using var aes = new AesGcm(kek, TagBytes);
        aes.Decrypt(nonce, ciphertext, tag, plaintext);
        return plaintext;
    }

    private static SealedDataKey Seal(byte[] dbKey, byte[] masterKey)
    {
        byte[] nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        byte[] ciphertext = new byte[dbKey.Length];
        byte[] tag = new byte[TagBytes];
        using var aes = new AesGcm(masterKey, TagBytes);
        aes.Encrypt(nonce, dbKey, ciphertext, tag);
        byte[] combined = new byte[ciphertext.Length + tag.Length];
        Buffer.BlockCopy(ciphertext, 0, combined, 0, ciphertext.Length);
        Buffer.BlockCopy(tag, 0, combined, ciphertext.Length, tag.Length);
        return new SealedDataKey(Convert.ToBase64String(nonce), Convert.ToBase64String(combined));
    }

    private static byte[] Unseal(SealedDataKey sealedKey, byte[] masterKey)
    {
        byte[] combined;
        byte[] nonce;
        try
        {
            combined = Convert.FromBase64String(sealedKey.Ciphertext);
            nonce = Convert.FromBase64String(sealedKey.Nonce);
        }
        catch (FormatException ex)
        {
            throw new KeyUnlockException("Key file is corrupt.", ex, "KEY_FILE_CORRUPT");
        }

        if (combined.Length != DbKeyBytes + TagBytes || nonce.Length != NonceBytes)
        {
            throw new KeyUnlockException("Key file is corrupt.", "KEY_FILE_CORRUPT");
        }

        byte[] ciphertext = new byte[DbKeyBytes];
        byte[] tag = new byte[TagBytes];
        Buffer.BlockCopy(combined, 0, ciphertext, 0, ciphertext.Length);
        Buffer.BlockCopy(combined, ciphertext.Length, tag, 0, TagBytes);
        byte[] plaintext = new byte[ciphertext.Length];
        try
        {
            using var aes = new AesGcm(masterKey, TagBytes);
            aes.Decrypt(nonce, ciphertext, tag, plaintext);
        }
        catch (CryptographicException ex)
        {
            throw new KeyUnlockException("Key file is corrupt.", ex, "KEY_FILE_CORRUPT");
        }

        return plaintext;
    }

    /// <summary>v1: the slots wrap the DB key itself. v2: they wrap the master.</summary>
    private static byte[] UnsealDataKey(KeyFile file, byte[] masterKey) =>
        file.Version == 1 || file.DataKey is null
            ? (byte[])masterKey.Clone()
            : Unseal(file.DataKey, masterKey);

    private static byte[] UnsealDataKey(PendingKey pending, byte[] masterKey) =>
        pending.DataKey is null
            ? throw new KeyUnlockException("Key file is corrupt.", "KEY_FILE_CORRUPT")
            : Unseal(pending.DataKey, masterKey);

    private static byte[] DeriveKek(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, MasterKeyBytes);

    private static byte[] DeriveKek(byte[] password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, MasterKeyBytes);

    private static byte[] ProtectDpapi(byte[] key)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Windows DPAPI key wrapping is only supported on Windows.");
        }

        return ProtectedData.Protect(key, null, DataProtectionScope.CurrentUser);
    }

    private static byte[] UnprotectDpapi(byte[] wrapped)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Windows DPAPI key wrapping is only supported on Windows.");
        }

        return ProtectedData.Unprotect(wrapped, null, DataProtectionScope.CurrentUser);
    }

    private static void Zero(byte[]? buffer)
    {
        if (buffer is not null)
        {
            CryptographicOperations.ZeroMemory(buffer);
        }
    }

    private KeyFile Load() => LoadFile(_keyFilePath);

    private static KeyFile LoadFileForDpapi(string keyFilePath)
    {
        if (!File.Exists(keyFilePath))
        {
            throw new KeyUnlockException("Key file is missing; run first-time setup.");
        }

        string json = File.ReadAllText(keyFilePath);
        KeyFile? file;
        try
        {
            file = JsonSerializer.Deserialize<KeyFile>(json);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            throw new KeyUnlockException("Key file is corrupt.", ex, "KEY_FILE_CORRUPT");
        }

        // Backup sidecars legitimately omit Password/Recovery; DPAPI restore only
        // needs the wrapped master and the sealed data key.
        if (file is null
            || file.Version is not (1 or 2)
            || string.IsNullOrWhiteSpace(file.DpapiWrappedKey)
            || (file.Version == 2 && !IsUsableSealedKey(file.DataKey))
            || (file.Pending is not null && !IsUsableDpapiPending(file.Pending)))
        {
            throw new KeyUnlockException("Key file is corrupt.", "KEY_FILE_CORRUPT");
        }

        return file;
    }

    private static KeyFile LoadFile(string keyFilePath)
    {
        if (!File.Exists(keyFilePath))
        {
            throw new KeyUnlockException("Key file is missing; run first-time setup.");
        }

        string json = File.ReadAllText(keyFilePath);
        KeyFile? file;
        try
        {
            file = JsonSerializer.Deserialize<KeyFile>(json);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            throw new KeyUnlockException("Key file is corrupt.", ex, "KEY_FILE_CORRUPT");
        }

        // M22/H16: validate the shape before any unlock path touches it.
        if (file is null
            || file.Version is not (1 or 2)
            || string.IsNullOrWhiteSpace(file.DpapiWrappedKey)
            || (file.Password is null
                ? !file.RecoveryOnly || file.Version != 2 || file.PasswordOwnerUserId != 0
                : !IsUsableSlot(file.Password))
            || !IsUsableSlot(file.Recovery)
            || (file.Version == 2 && !IsUsableSealedKey(file.DataKey))
            || (file.Pending is not null && !IsUsablePending(file.Pending)))
        {
            throw new KeyUnlockException("Key file is corrupt.", "KEY_FILE_CORRUPT");
        }

        return file;
    }

    private static bool IsUsableSlot(WrappedSlot? slot) =>
        slot is not null
        && !string.IsNullOrWhiteSpace(slot.Salt)
        && !string.IsNullOrWhiteSpace(slot.Nonce)
        && !string.IsNullOrWhiteSpace(slot.Ciphertext)
        && slot.Iterations is > 0 and <= MaxKdfIterations;

    private static bool IsUsableSealedKey(SealedDataKey? key) =>
        key is not null
        && !string.IsNullOrWhiteSpace(key.Nonce)
        && !string.IsNullOrWhiteSpace(key.Ciphertext);

    private static bool IsUsablePending(PendingKey pending)
    {
        if (string.IsNullOrWhiteSpace(pending.DpapiWrappedKey)
            || (pending.Password is not null && !IsUsableSlot(pending.Password))
            || (pending.Recovery is not null && !IsUsableSlot(pending.Recovery))
            || (pending.DataKey is not null && !IsUsableSealedKey(pending.DataKey)))
        {
            return false;
        }

        // D-RF4: a pending record may carry only a staged password slot, only a
        // staged recovery slot, or the full rotation set with the new data key.
        return pending.Password is not null || pending.Recovery is not null || pending.DataKey is not null;
    }

    private static bool IsUsableDpapiPending(PendingKey pending) =>
        !string.IsNullOrWhiteSpace(pending.DpapiWrappedKey)
        && (pending.Password is null || IsUsableSlot(pending.Password))
        && (pending.Recovery is null || IsUsableSlot(pending.Recovery))
        && (pending.DataKey is null || IsUsableSealedKey(pending.DataKey));

    private void Save(KeyFile file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_keyFilePath)!);

        // v1 files are upgraded on their first write. DPAPI is available on the
        // same user/machine; if it is not, keep the v1 shape so the file stays valid.
        if (file.Version == 1 || file.DataKey is null)
        {
            try
            {
                byte[] master = UnprotectDpapi(Convert.FromBase64String(file.DpapiWrappedKey));
                try
                {
                    file = file with { Version = 2, DataKey = Seal(master, master) };
                }
                finally
                {
                    Zero(master);
                }
            }
            catch (CryptographicException)
            {
                // Leave the v1 record untouched.
            }
        }

        string json = JsonSerializer.Serialize(file);
        string tempPath = _keyFilePath + ".tmp";
        try
        {
            // H8: a crash while writing must never leave a truncated keys.json —
            // the wrapped DB key in it is the only way to open the database.
            using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                writer.Write(json);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(_keyFilePath))
            {
                // R4: no keys.json.bak; the previous file may hold the old
                // password slot and must not survive a rotation.
                File.Replace(tempPath, _keyFilePath, destinationBackupFileName: null);
            }
            else
            {
                File.Move(tempPath, _keyFilePath);
            }

            TryDeleteFile(_keyFilePath + ".bak");
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: a leftover temp file must not mask the original failure.
        }
    }

    private sealed record WrappedSlot(string Salt, int Iterations, string Nonce, string Ciphertext);

    private sealed record SealedDataKey(string Nonce, string Ciphertext);

    private sealed record PendingKey(
        string DpapiWrappedKey,
        WrappedSlot? Password = null,
        WrappedSlot? Recovery = null,
        SealedDataKey? DataKey = null,
        bool Staged = false);

    private sealed record KeyFile(
        int Version,
        string DpapiWrappedKey,
        WrappedSlot? Password,
        WrappedSlot Recovery,
        SealedDataKey? DataKey = null,
        PendingKey? Pending = null,
        long PasswordOwnerUserId = 0,
        bool RecoveryOnly = false);
}
