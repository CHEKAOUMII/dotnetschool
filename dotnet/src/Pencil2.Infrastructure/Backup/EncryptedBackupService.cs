// F11: encrypted online backup with rotation + validated restore.
// Flow: WAL checkpoint -> VACUUM INTO temp file -> PRAGMA rekey (temp is plaintext until
// rekeyed, lives only in the protected data folder) -> SHA-256 manifest -> rotate.
// Restore validates everything first, safety-copies the live DB (*.pre-restore-*), then swaps.

using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Migrations;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;

namespace Pencil2.Infrastructure.Backup;

public sealed class EncryptedBackupService : IBackupService
{
    private readonly string _dbPath;
    private readonly string _backupDir;
    private readonly BackupOptions _options;
    private readonly Func<byte[]?> _keyProvider;
    private readonly TimeProvider _clock;
    private readonly string? _keyFilePath;
    private readonly string? _latestSchemaVersion;

    public EncryptedBackupService(
        string dbPath,
        string dataDirectory,
        Func<byte[]?> keyProvider,
        BackupOptions? options = null,
        TimeProvider? clock = null,
        string? keyFilePath = null,
        string? latestSchemaVersion = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dbPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        SqliteConnectionFactory.EnsureInitialized();
        _dbPath = dbPath;
        _options = options ?? new BackupOptions();
        _keyProvider = keyProvider;
        _clock = clock ?? TimeProvider.System;
        _backupDir = Path.Combine(dataDirectory, _options.DirectoryName);
        // H8: the wrapped DB key (keys.json) is required to read a backup; copy it
        // beside every backup so a restore does not depend on the live key file.
        _keyFilePath = keyFilePath ?? Path.Combine(dataDirectory, new EncryptionOptions().KeyFileName);
        _latestSchemaVersion = latestSchemaVersion ?? FindLatestKnownMigration();
    }

    public async Task<BackupManifest> CreateBackupAsync(CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(_backupDir);
        byte[]? key = _keyProvider();
        try
        {
            string stamp = _clock.GetUtcNow().ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        string baseName = $"{_options.FilePrefix}-{stamp}";
        string fileName = baseName + ".db";
        string path = Path.Combine(_backupDir, fileName);
        // M32: the stamp has one-second resolution, so a second backup in the
        // same second would make VACUUM INTO fail on an existing file. The
        // zero-padded suffix also keeps filename order = creation order for
        // rotation (_ sorts after .).
        for (int sequence = 2; File.Exists(path); sequence++)
        {
            fileName = $"{baseName}_{sequence:000000}.db";
            path = Path.Combine(_backupDir, fileName);
        }

        using (var connection = SqliteConnectionFactory.Create(_dbPath))
        {
            await SqliteConnectionFactory.ApplyKeyAndPragmasAsync(connection, key, cancellationToken)
                .ConfigureAwait(false);
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            cmd.CommandText = $"VACUUM INTO '{path.Replace("'", "''", StringComparison.Ordinal)}';";
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // Pooled connections keep the new file open; release them before hashing/rekeying.
        SqliteConnection.ClearAllPools();

        // SQLCipher's VACUUM INTO writes the copy with the source database's key, so the
        // file is normally already encrypted. Only rekey if a provider produced plaintext.
        if (key != null && !SqliteConnectionFactory.TryValidateKey(path, key))
        {
            SqliteConnectionFactory.Rekey(path, oldKey: null, newKey: key);
        }

        SqliteConnection.ClearAllPools();

        var manifest = new BackupManifest(
            FileName: fileName,
            Sha256: ComputeSha256(path),
            CreatedUtc: _clock.GetUtcNow().UtcDateTime,
            Encrypted: key != null,
            SchemaVersion: ReadSchemaVersion(path, key),
            AppVersion: GetType().Assembly.GetName().Version?.ToString());
        await File.WriteAllTextAsync(ManifestPath(path), JsonSerializer.Serialize(manifest), cancellationToken)
            .ConfigureAwait(false);
        CopyKeyFileBesideBackup(path);

        Rotate();
        return manifest;
        }
        finally
        {
            ZeroKey(key);
        }
    }

    public async Task<BackupValidationResult> ValidateBackupAsync(
        string backupPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupPath);
        if (!File.Exists(backupPath))
        {
            return new BackupValidationResult(false, "Backup file not found.", null, null);
        }

        // Earlier probes (integrity/schema reads) leave pooled handles on the file: drop them
        // so hashing and a following restore swap are not blocked by our own connections.
        SqliteConnection.ClearAllPools();
        BackupManifest? manifest = null;
        string manifestPath = ManifestPath(backupPath);
        if (File.Exists(manifestPath))
        {
            string json = await File.ReadAllTextAsync(manifestPath, cancellationToken).ConfigureAwait(false);
            manifest = JsonSerializer.Deserialize<BackupManifest>(json);
            string actual = ComputeSha256(backupPath);
            if (manifest == null ||
                !string.Equals(manifest.Sha256, actual, StringComparison.OrdinalIgnoreCase))
            {
                return new BackupValidationResult(false, "Manifest hash mismatch; file is corrupt or tampered.", manifest, null);
            }
        }

        byte[]? key = _keyProvider();
        byte[]? sidecarKey = null;
        try
        {
            // M: validate a temporary copy, not the artifact itself. Opening the
            // backup with WAL pragmas creates sidecars and fails on read-only media.
            string probePath = Path.Combine(
                Path.GetTempPath(), "pencil2-backup-probe-" + Guid.NewGuid().ToString("N") + ".db");
            try
            {
            File.Copy(backupPath, probePath, overwrite: false);
            foreach (string suffix in new[] { "-wal", "-shm" })
            {
                if (File.Exists(backupPath + suffix))
                {
                    File.Copy(backupPath + suffix, probePath + suffix, overwrite: false);
                }
            }

            byte[]? openKey = key;
            if (!SqliteConnectionFactory.TryValidateKey(probePath, openKey))
            {
                // Task 5: a backup older than the last key rotation carries its
                // own keys.json. Its DPAPI slot still opens it on this machine.
                sidecarKey = TryUnlockBackupSidecar(backupPath, probePath);
                if (sidecarKey is null ||
                    !SqliteConnectionFactory.TryValidateKey(probePath, sidecarKey))
                {
                    return new BackupValidationResult(
                        false,
                        "Backup cannot be opened with the current key or the key file stored beside it.",
                        manifest,
                        null);
                }

                openKey = sidecarKey;
            }

            string integrity = SqliteConnectionFactory.IntegrityCheck(probePath, openKey);
            if (!string.Equals(integrity, "ok", StringComparison.OrdinalIgnoreCase))
            {
                return new BackupValidationResult(false, $"integrity_check failed: {integrity}", manifest, null);
            }

            string? schema = ReadSchemaVersion(probePath, openKey);
            if (IsNewerSchema(schema))
            {
                return new BackupValidationResult(
                    false,
                    $"Backup schema '{schema}' is newer than this app's schema '{_latestSchemaVersion}'; " +
                    "update the app before restoring.",
                    manifest,
                    schema);
            }

            return new BackupValidationResult(true, null, manifest, schema);
        }
        finally
        {
            ClearPool(probePath);
            foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
            {
                TryDeleteFile(probePath + suffix);
            }
        }
        }
        finally
        {
            ZeroKey(key);
            ZeroKey(sidecarKey);
        }
    }

    public async Task RestoreBackupAsync(string backupPath, CancellationToken cancellationToken = default)
    {
        BackupValidationResult validation = await ValidateBackupAsync(backupPath, cancellationToken).ConfigureAwait(false);
        if (!validation.IsValid)
        {
            throw new InvalidOperationException($"Restore refused: {validation.Error}");
        }

        byte[]? key = _keyProvider();
        byte[]? sidecarKey = null;
        try
        {
            // Task 9 / D-RF8: callers hold the database lifecycle's exclusive side,
            // so no gated query can race the swap. Pooled connections from before
            // the gate (and direct reads outside it) still hold handles and the old
            // key: release them before swapping files.
            SqliteConnection.ClearAllPools();
            string stamp = _clock.GetUtcNow().ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
            string[] suffixes = [string.Empty, "-wal", "-shm", "-journal"];
            foreach (string suffix in suffixes)
            {
                string live = _dbPath + suffix;
                if (File.Exists(live))
                {
                    File.Copy(live, $"{_dbPath}.pre-restore-{stamp}{suffix}", overwrite: true);
                }
            }

        // M26: stage the restore beside the live DB, validate the staged file,
        // then move it into place. A crash can no longer leave a half-copied
        // live database.
        string tempPath = $"{_dbPath}.restore-{Guid.NewGuid():N}";
        try
        {
            File.Copy(backupPath, tempPath, overwrite: false);
            SqliteConnection.ClearAllPools();

            byte[]? openKey = key;
            if (!SqliteConnectionFactory.TryValidateKey(tempPath, openKey))
            {
                // Task 5: fall back to the key sidecar captured with the backup,
                // then re-key the staged copy to the live key so the next startup
                // opens it with the current keys.json.
                sidecarKey = TryUnlockBackupSidecar(backupPath, tempPath);
                if (sidecarKey is null ||
                    !SqliteConnectionFactory.TryValidateKey(tempPath, sidecarKey))
                {
                    throw new InvalidOperationException(
                        "Restore refused: the backup cannot be opened with the current key " +
                        "or the key file stored beside it.");
                }

                openKey = sidecarKey;
            }

            if (!ReferenceEquals(openKey, key))
            {
                if (key is null)
                {
                    throw new InvalidOperationException(
                        "Restore refused: encryption is disabled but the backup is encrypted.");
                }

                SqliteConnectionFactory.Rekey(tempPath, openKey, key);
            }

            if (!SqliteConnectionFactory.TryValidateKey(tempPath, key))
            {
                throw new InvalidOperationException(
                    "Restore refused: the backup cannot be opened with the current key.");
            }

            File.Move(tempPath, _dbPath, overwrite: true);
        }
        finally
        {
            foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
            {
                TryDeleteFile(tempPath + suffix);
            }
        }

        foreach (string suffix in new[] { "-wal", "-shm", "-journal" })
        {
            string stale = _dbPath + suffix;
            if (File.Exists(stale))
            {
                File.Delete(stale);
            }
        }

        SqliteConnection.ClearAllPools();
        if (!SqliteConnectionFactory.TryValidateKey(_dbPath, key))
        {
            RollbackPreRestore(stamp, suffixes);
            throw new InvalidOperationException(
                "Restore failed post-swap validation (wrong key or corrupt copy); the previous database was restored.");
        }
        }
        finally
        {
            ZeroKey(key);
            ZeroKey(sidecarKey);
        }
    }

    private static void ZeroKey(byte[]? key)
    {
        if (key is not null)
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static void ClearPool(string dbPath)
    {
        using var connection = SqliteConnectionFactory.Create(dbPath);
        SqliteConnection.ClearPool(connection);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best effort: the caller reports the primary failure
        }
    }

    private void RollbackPreRestore(string stamp, string[] suffixes)
    {
        try
        {
            SqliteConnection.ClearAllPools();
            foreach (string suffix in suffixes)
            {
                string safetyCopy = $"{_dbPath}.pre-restore-{stamp}{suffix}";
                if (File.Exists(safetyCopy))
                {
                    File.Copy(safetyCopy, _dbPath + suffix, overwrite: true);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(
                $"Restore validation failed and rollback of the safety copy failed: {ex.Message}", ex);
        }
    }

    public IReadOnlyList<BackupManifest> ListBackups()
    {
        if (!Directory.Exists(_backupDir))
        {
            return [];
        }

        var result = new List<BackupManifest>();
        foreach (string manifestPath in Directory.EnumerateFiles(_backupDir, "*.manifest.json"))
        {
            try
            {
                var manifest = JsonSerializer.Deserialize<BackupManifest>(File.ReadAllText(manifestPath));
                if (manifest != null)
                {
                    result.Add(manifest);
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                // Skip unreadable manifests; the .db files remain restorable via Validate.
            }
        }

        result.Sort((a, b) => string.Compare(b.FileName, a.FileName, StringComparison.Ordinal));
        return result;
    }

    private static string ManifestPath(string backupPath) => backupPath + ".manifest.json";

    private static string BackupKeyPath(string backupPath) => backupPath + ".keys.json";

    /// <summary>
    /// Task 5: unlocks the keys.json captured beside a backup through its DPAPI
    /// slot. The probe path selects the pending key after a crash mid-rotation
    /// and is never mutated. Returns null for a missing/tampered sidecar.
    /// </summary>
    private static byte[]? TryUnlockBackupSidecar(string backupPath, string probePath)
    {
        string keyPath = BackupKeyPath(backupPath);
        if (!File.Exists(keyPath))
        {
            return null;
        }

        try
        {
            return DatabaseKeyManager.UnlockKeyFileWithDpapi(keyPath, probePath);
        }
        catch (Exception ex) when (ex is KeyUnlockException or CryptographicException
            or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private bool IsNewerSchema(string? schema) =>
        schema is not null
        && _latestSchemaVersion is not null
        && string.CompareOrdinal(schema, _latestSchemaVersion) > 0;

    /// <summary>
    /// The newest migration compiled into this build. Migration ids sort
    /// chronologically, so an ordinal comparison detects a newer backup.
    /// </summary>
    private static string? FindLatestKnownMigration()
    {
        string? latest = null;
        foreach (Type type in typeof(Pencil2DbContext).Assembly.GetTypes())
        {
            string? id = type.GetCustomAttribute<MigrationAttribute>(inherit: false)?.Id;
            if (id is not null && (latest is null || string.CompareOrdinal(id, latest) > 0))
            {
                latest = id;
            }
        }

        return latest;
    }

    private void CopyKeyFileBesideBackup(string backupPath)
    {
        if (_keyFilePath is null || !File.Exists(_keyFilePath))
        {
            return; // plaintext/dev mode: there is no key file to preserve
        }

        // Task 5 / R4: restore only uses the DPAPI slot. Never copy the password
        // or recovery slots beside a backup: a pre-rotation sidecar would otherwise
        // let an old secret unwrap the stable master.
        DatabaseKeyManager.WriteDpapiOnlyKeyFile(_keyFilePath, BackupKeyPath(backupPath));
    }

    private static string ComputeSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static string? ReadSchemaVersion(string dbPath, byte[]? key)
    {
        try
        {
            using var connection = SqliteConnectionFactory.Create(dbPath);
            SqliteConnectionFactory.ApplyKeyAndPragmas(connection, key);
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId DESC LIMIT 1;";
            return Convert.ToString(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (SqliteException)
        {
            return null;
        }
    }

    private void Rotate()
    {
        if (!Directory.Exists(_backupDir))
        {
            return;
        }

        // M31: rotate every .db, not only those with a readable manifest, and
        // always keep the backup that was just created (KeepCount <= 0 would
        // otherwise delete it immediately).
        int keep = Math.Max(1, _options.KeepCount);
        string[] files = Directory.GetFiles(_backupDir, "*.db");
        Array.Sort(files, (a, b) => string.Compare(
            Path.GetFileName(b), Path.GetFileName(a), StringComparison.Ordinal));
        foreach (string stalePath in files.Skip(keep))
        {
            TryDelete(stalePath);
            TryDelete(ManifestPath(stalePath));
            TryDelete(BackupKeyPath(stalePath));
        }

        static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best effort: a locked old backup must not fail the new one.
            }
        }
    }
}
