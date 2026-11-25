// F11: encrypted online backup with rotation + validated restore.
// Flow: WAL checkpoint -> VACUUM INTO <name>.db.partial -> normalize to a
// rollback journal -> validate/hash the partial read-only -> write the manifest
// atomically -> write the key sidecar -> rename .partial to .db LAST -> rotate.
// Restore copies the backup once, validates/hashes that staged copy (never the
// source), rekeys it to the live key, then swaps. The sidecar carries DPAPI plus
// the confirmed recovery slot (D-RF3); the password slot never leaves the machine.

using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Pencil2.Infrastructure.Migrations;

namespace Pencil2.Infrastructure.Backup;

public sealed class EncryptedBackupService : IBackupService
{
    /// <summary>D-RF3: pre-restore safety copies keep the last three snapshots.</summary>
    private const int PreRestoreKeepCount = 3;

    private readonly string _dbPath;
    private readonly string _backupDir;
    private readonly BackupOptions _options;
    private readonly Func<byte[]?> _keyProvider;
    private readonly TimeProvider _clock;
    private readonly string? _keyFilePath;
    private readonly string? _latestSchemaVersion;
    private readonly IRecoveryKeyPrompt? _recoveryPrompt;

    public EncryptedBackupService(
        string dbPath,
        string dataDirectory,
        Func<byte[]?> keyProvider,
        BackupOptions? options = null,
        TimeProvider? clock = null,
        string? keyFilePath = null,
        string? latestSchemaVersion = null,
        IRecoveryKeyPrompt? recoveryPrompt = null)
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
        _latestSchemaVersion = latestSchemaVersion ?? MigrationCatalog.LatestMigrationId;
        _recoveryPrompt = recoveryPrompt;
    }

    public BackupOptions Options => _options;

    /// <summary>Test hook: invoked after each durability step to inject a failure.</summary>
    internal Action<string>? FaultInjection { get; set; }

    public Task<BackupManifest> CreateBackupAsync(CancellationToken cancellationToken = default) => CreateBackupAsync(BackupReason.Routine, cancellationToken);

    public async Task<BackupManifest> CreateBackupAsync(
        BackupReason reason,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(_backupDir);
        SweepStaleArtifacts();
        byte[]? key = _keyProvider();
        string? finalPath = null;
        string? partialPath = null;
        try
        {
            (string fileName, string path) = NextBackupName();
            finalPath = path;
            partialPath = path + ".partial";
            // stale copies are swept by SweepStaleArtifacts() at the start of CreateBackupAsync

            using (var connection = SqliteConnectionFactory.Create(_dbPath))
            {
                await SqliteConnectionFactory.ApplyKeyAndPragmasAsync(connection, key, cancellationToken)
                    .ConfigureAwait(false);
                using var cmd = connection.CreateCommand();
                cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                cmd.CommandText = $"VACUUM INTO '{partialPath.Replace("'", "''", StringComparison.Ordinal)}';";
                await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            // Pooled connections keep the new file open; release them before
            // normalizing/hashing.
            SqliteConnection.ClearAllPools();
            cancellationToken.ThrowIfCancellationRequested();
            FaultInjection?.Invoke("partial-written");

            // SQLCipher's VACUUM INTO writes the copy with the source database's
            // key, so it is normally already encrypted. Only rekey if a provider
            // produced plaintext. Normalize to a rollback journal so the partial
            // can be validated read-only without creating -wal/-shm sidecars.
            if (key is not null && !SqliteConnectionFactory.TryValidateKeyReadOnly(partialPath, key))
            {
                if (SqliteConnectionFactory.TryValidateKeyReadOnly(partialPath, null))
                {
                    SqliteConnectionFactory.Rekey(partialPath, oldKey: null, newKey: key);
                }
                else
                {
                    // A WAL-mode copy can refuse a read-only probe until its WAL is
                    // folded; normalize under the live key and let the probe retry.
                    NormalizeBackupCopy(partialPath, key);
                }
            }

            NormalizeBackupCopy(partialPath, key);
            SqliteConnection.ClearAllPools();
            DeleteSidecarFiles(partialPath);
            if (!SqliteConnectionFactory.TryValidateKeyReadOnly(partialPath, key))
            {
                throw new InvalidOperationException(
                    "Backup creation failed: the copy cannot be opened with the database key.");
            }

            string sha256 = ComputeSha256(partialPath);
            long sequence = NextSequence();
            var manifest = new BackupManifest(
                FileName: fileName,
                Sha256: sha256,
                CreatedUtc: _clock.GetUtcNow().UtcDateTime,
                Encrypted: key != null,
                SchemaVersion: ReadSchemaVersion(partialPath, key),
                AppVersion: GetType().Assembly.GetName().Version?.ToString(),
                Sequence: sequence,
                Reason: reason);

            // The manifest is fsynced to a temp file and moved into place before
            // the .db appears, so a reader never sees a truncated manifest.
            string manifestPath = ManifestPath(path);
            await WriteManifestTempAsync(manifestPath, manifest, cancellationToken).ConfigureAwait(false);
            FaultInjection?.Invoke("manifest-temp-written");
            File.Move(manifestPath + ".tmp", manifestPath, overwrite: true);
            FaultInjection?.Invoke("manifest-written");

            CopyKeyFileBesideBackup(path);
            FaultInjection?.Invoke("sidecar-written");

            // Rename the database LAST: until this line there is no .db artifact.
            File.Move(partialPath, path);
            partialPath = null;
            FaultInjection?.Invoke("renamed");

            Rotate(path);
            return manifest;
        }
        catch
        {
            // A failed or cancelled backup must leave neither a .db nor a partial
            // file (nor the manifest/sidecar that describe it).
            if (partialPath is not null)
            {
                DeleteFileSet(partialPath);
            }

            if (finalPath is not null)
            {
                DeleteFileSet(finalPath);
                TryDeleteFile(ManifestPath(finalPath));
                TryDeleteFile(ManifestPath(finalPath) + ".tmp");
                TryDeleteFile(BackupKeyPath(finalPath));
            }

            throw;
        }
        finally
        {
            ZeroKey(key);
        }
    }

    public async Task<BackupManifest> ExportBackupAsync(
        string destinationDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
        string targetDir = Path.GetFullPath(destinationDirectory);
        if (File.Exists(targetDir))
        {
            throw new IOException("The destination path is a file, not a directory.");
        }

        byte[]? key = _keyProvider();
        string stagedPath = Path.Combine(
            Path.GetTempPath(), $"pencil2-backup-export-{Guid.NewGuid():N}.db");
        string? finalPath = null;
        string? partialPath = null;
        try
        {
            if (key is not null && (string.IsNullOrWhiteSpace(_keyFilePath) || !File.Exists(_keyFilePath)))
            {
                throw new InvalidOperationException(
                    "Portable encrypted backup requires a valid database key file.");
            }

            using (var connection = SqliteConnectionFactory.Create(_dbPath))
            {
                await SqliteConnectionFactory.ApplyKeyAndPragmasAsync(connection, key, cancellationToken)
                    .ConfigureAwait(false);
                using var cmd = connection.CreateCommand();
                cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                cmd.CommandText = $"VACUUM INTO '{stagedPath.Replace("'", "''", StringComparison.Ordinal)}';";
                await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            SqliteConnection.ClearAllPools();
            cancellationToken.ThrowIfCancellationRequested();

            if (key is not null && !SqliteConnectionFactory.TryValidateKeyReadOnly(stagedPath, key))
            {
                if (SqliteConnectionFactory.TryValidateKeyReadOnly(stagedPath, null))
                {
                    SqliteConnectionFactory.Rekey(stagedPath, oldKey: null, newKey: key);
                }
                else
                {
                    NormalizeBackupCopy(stagedPath, key);
                }
            }

            NormalizeBackupCopy(stagedPath, key);
            SqliteConnection.ClearAllPools();
            DeleteSidecarFiles(stagedPath);
            if (!SqliteConnectionFactory.TryValidateKeyReadOnly(stagedPath, key))
            {
                throw new InvalidOperationException(
                    "Backup creation failed: the copy cannot be opened with the database key.");
            }

            string sha256 = ComputeSha256(stagedPath);
            string? schemaVersion = ReadSchemaVersion(stagedPath, key);

            Directory.CreateDirectory(targetDir);
            (string fileName, string path) = NextBackupNameIn(targetDir);
            finalPath = path;
            partialPath = path + ".partial";

            await CopyFileDurableAsync(stagedPath, partialPath, cancellationToken).ConfigureAwait(false);
            FaultInjection?.Invoke("partial-written");

            string writtenSha256 = ComputeSha256(partialPath);
            if (!string.Equals(sha256, writtenSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException("Exported backup hash verification failed on the destination storage.");
            }

            long sequence = Math.Max(MaxSequenceIn(_backupDir), MaxSequenceIn(targetDir)) + 1;
            var manifest = new BackupManifest(
                FileName: fileName,
                Sha256: sha256,
                CreatedUtc: _clock.GetUtcNow().UtcDateTime,
                Encrypted: key != null,
                SchemaVersion: schemaVersion,
                AppVersion: GetType().Assembly.GetName().Version?.ToString(),
                Sequence: sequence,
                Reason: BackupReason.Manual);

            string manifestPath = ManifestPath(path);
            await WriteManifestTempAsync(manifestPath, manifest, cancellationToken).ConfigureAwait(false);
            FaultInjection?.Invoke("manifest-temp-written");
            File.Move(manifestPath + ".tmp", manifestPath, overwrite: true);
            FaultInjection?.Invoke("manifest-written");

            CopyKeyFileBesideBackup(path);
            if (key is not null && !File.Exists(BackupKeyPath(path)))
            {
                throw new InvalidOperationException("Backup key sidecar could not be written.");
            }

            FaultInjection?.Invoke("sidecar-written");

            // Rename the database LAST: until this line there is no .db artifact.
            // Never rotate or sweep unrelated files in a user-chosen directory.
            File.Move(partialPath, path);
            partialPath = null;
            FaultInjection?.Invoke("renamed");

            return manifest;
        }
        catch
        {
            if (partialPath is not null)
            {
                DeleteFileSet(partialPath);
            }

            if (finalPath is not null)
            {
                DeleteFileSet(finalPath);
                TryDeleteFile(ManifestPath(finalPath));
                TryDeleteFile(ManifestPath(finalPath) + ".tmp");
                TryDeleteFile(BackupKeyPath(finalPath));
                TryDeleteFile(BackupKeyPath(finalPath) + ".tmp");
            }

            throw;
        }
        finally
        {
            DeleteFileSet(stagedPath);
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

        // Earlier probes may leave pooled handles: drop them so hashing and cleanup
        // are not blocked by our own connections.
        SqliteConnection.ClearAllPools();
        byte[]? key = _keyProvider();
        BackupProbe? probe = null;
        string probePath = Path.Combine(
            Path.GetTempPath(), "pencil2-backup-probe-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            probe = await ProbeAsync(
                backupPath, probePath, key, allowRecoveryPrompt: false, cancellationToken).ConfigureAwait(false);
            return new BackupValidationResult(probe.IsValid, probe.Error, probe.Manifest, probe.SchemaVersion);
        }
        finally
        {
            DeleteFileSet(probePath);
            if (probe?.OpenKey is not null && !ReferenceEquals(probe.OpenKey, key))
            {
                ZeroKey(probe.OpenKey);
            }

            ZeroKey(key);
        }
    }

    public async Task RestoreBackupAsync(string backupPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupPath);
        byte[]? key = _keyProvider();
        string tempPath = $"{_dbPath}.restore-{Guid.NewGuid():N}";
        BackupProbe? probe = null;
        try
        {
            // Copy and validate ONE staged file; the source is never read again.
            probe = await ProbeAsync(
                backupPath, tempPath, key, allowRecoveryPrompt: true, cancellationToken).ConfigureAwait(false);
            if (!probe.IsValid)
            {
                throw new InvalidOperationException($"Restore refused: {probe.Error}");
            }

            cancellationToken.ThrowIfCancellationRequested();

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

            if (!ReferenceEquals(probe.OpenKey, key))
            {
                if (key is null)
                {
                    throw new InvalidOperationException(
                        "Restore refused: encryption is disabled but the backup is encrypted.");
                }

                SqliteConnectionFactory.Rekey(tempPath, probe.OpenKey, key);
            }

            // Fold any copied WAL into the staged copy and leave it in rollback
            // journal mode, then delete every staged sidecar before the move.
            NormalizeBackupCopy(tempPath, key);
            SqliteConnection.ClearAllPools();
            DeleteSidecarFiles(tempPath);

            File.Move(tempPath, _dbPath, overwrite: true);

            foreach (string suffix in suffixes)
            {
                if (suffix.Length > 0)
                {
                    TryDeleteFile(_dbPath + suffix);
                }
            }

            SqliteConnection.ClearAllPools();
            if (!SqliteConnectionFactory.TryValidateKeyReadOnly(_dbPath, key))
            {
                RollbackPreRestore(stamp, suffixes);
                throw new InvalidOperationException(
                    "Restore failed post-swap validation (wrong key or corrupt copy); the previous database was restored.");
            }

            PrunePreRestoreCopies();
        }
        finally
        {
            DeleteFileSet(tempPath);
            if (probe?.OpenKey is not null && !ReferenceEquals(probe.OpenKey, key))
            {
                ZeroKey(probe.OpenKey);
            }

            ZeroKey(key);
        }
    }

    /// <summary>Restores an encrypted backup under the caller's exclusive data-directory reservation.</summary>
    public async Task RestorePortableBackupAsync(
        string backupPath, string recoveryKey, DatabaseKeyManager destinationKeys,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(recoveryKey);
        if (string.Equals(Path.GetFullPath(backupPath), Path.GetFullPath(_dbPath), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Select a backup file outside the live database path.");
        }

        byte[]? key = _keyProvider();
        bool keyCreated = false;
        BackupProbe? probe = null;
        string stagedPath = $"{_dbPath}.restore-{Guid.NewGuid():N}";
        try
        {
            if (key is null && (File.Exists(_dbPath) || destinationKeys.IsInitialized))
            {
                throw new InvalidOperationException("Unlock the destination database before restoring a backup.");
            }

            probe = await ProbeAsync(backupPath, stagedPath, key, allowRecoveryPrompt: false,
                cancellationToken, portableRecoveryKey: recoveryKey).ConfigureAwait(false);
            if (!probe.IsValid || probe.OpenKey is null)
            {
                throw new InvalidOperationException($"Restore refused: {probe.Error}");
            }

            bool provisionDestination = key is null;
            key ??= DatabaseKeyManager.GenerateDatabaseKey();
            PreparePortableCopy(stagedPath, probe.OpenKey, key);
            cancellationToken.ThrowIfCancellationRequested();

            if (provisionDestination)
            {
                // Persist the matching key first so a crash after the swap leaves an unlockable database.
                destinationKeys.InitializeForRecovery(key, recoveryKey);
                keyCreated = true;
            }

            CommitPortableCopy(stagedPath, key, destinationKeys, cancellationToken);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            DeleteFileSet(stagedPath);
            ZeroKey(probe?.OpenKey);
            ZeroKey(key);
            if (keyCreated)
            {
                destinationKeys.RemoveUnusedRecoveryKey();
            }
        }
    }

    private static void PreparePortableCopy(string stagedPath, byte[] sourceKey, byte[] destinationKey)
    {
        if (!CryptographicOperations.FixedTimeEquals(sourceKey, destinationKey))
        {
            SqliteConnectionFactory.Rekey(stagedPath, sourceKey, destinationKey);
        }

        NormalizeBackupCopy(stagedPath, destinationKey);
        if (!SqliteConnectionFactory.TryValidateKeyReadOnly(stagedPath, destinationKey))
        {
            throw new InvalidOperationException("The staged backup could not be opened with the destination key.");
        }

        SqliteConnection.ClearAllPools();
        DeleteSidecarFiles(stagedPath);
    }

    private void CommitPortableCopy(
        string stagedPath, byte[] destinationKey, DatabaseKeyManager destinationKeys, CancellationToken cancellationToken)
    {
        SqliteConnection.ClearAllPools();
        bool hasDestination = File.Exists(_dbPath);
        if (hasDestination)
        {
            // A single-file swap must never leave an old WAL associated with the new database.
            NormalizeBackupCopy(_dbPath, destinationKey);
            SqliteConnection.ClearAllPools();
            string stamp = _clock.GetUtcNow().ToString("yyyyMMdd-HHmmss-fffffff", System.Globalization.CultureInfo.InvariantCulture);
            File.Copy(_dbPath, $"{_dbPath}.pre-restore-{stamp}", overwrite: false);
        }

        foreach (string suffix in new[] { "-wal", "-shm", "-journal" })
        {
            if (File.Exists(_dbPath + suffix))
            {
                throw new InvalidOperationException("Close all connections to the destination database before restoring.");
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        // The old password owner may be a different person in the restored dataset.
        Action restorePasswordSlot = destinationKeys.RetirePasswordForRestore(destinationKey);
        try
        {
            File.Move(stagedPath, _dbPath, overwrite: hasDestination);
        }
        catch
        {
            restorePasswordSlot();
            throw;
        }

        PrunePreRestoreCopies();
    }

    /// <summary>
    /// Copies the backup and its -wal/-shm once, hashes the staged copy against
    /// the manifest, picks an opening key (live, sidecar DPAPI, or recovery
    /// prompt), then checks integrity and schema on that same staged copy.
    /// </summary>
    private async Task<BackupProbe> ProbeAsync(
        string backupPath,
        string tempPath,
        byte[]? key,
        bool allowRecoveryPrompt,
        CancellationToken cancellationToken,
        string? portableRecoveryKey = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        BackupManifest? manifest = null;
        string manifestPath = ManifestPath(backupPath);
        if (File.Exists(manifestPath))
        {
            try
            {
                string json = await File.ReadAllTextAsync(manifestPath, cancellationToken).ConfigureAwait(false);
                manifest = JsonSerializer.Deserialize<BackupManifest>(json);
            }
            catch (JsonException)
            {
                return BackupProbe.Invalid("Backup manifest is corrupt.", null);
            }

            if (manifest is null)
            {
                return BackupProbe.Invalid("Backup manifest is corrupt.", null);
            }
        }

        if (portableRecoveryKey is not null && (manifest?.Encrypted != true || !File.Exists(BackupKeyPath(backupPath))))
        {
            return BackupProbe.Invalid("An encrypted backup, its manifest and its key sidecar are required.", manifest);
        }

        File.Copy(backupPath, tempPath, overwrite: false);
        if (portableRecoveryKey is null)
        {
            CopyLegacyBackupSidecars(backupPath, tempPath);
        }

        if (manifest is not null)
        {
            string actual = ComputeSha256(tempPath);
            if (!string.Equals(manifest.Sha256, actual, StringComparison.OrdinalIgnoreCase))
            {
                return BackupProbe.Invalid("Manifest hash mismatch; file is corrupt or tampered.", manifest);
            }
        }

        byte[]? openKey = key;
        byte[]? sidecarKey = null;
        bool transferred = false;
        try
        {
            if (portableRecoveryKey is not null)
            {
                sidecarKey = TryUnlockBackupWithRecoveryKey(backupPath, tempPath, portableRecoveryKey);
                if (sidecarKey is null)
                {
                    return BackupProbe.Invalid("The recovery key does not open this backup.", manifest);
                }

                openKey = sidecarKey;
            }
            else if (!SqliteConnectionFactory.TryValidateKeyReadOnly(tempPath, openKey))
            {
                // A backup older than the last key rotation carries its own
                // keys.json. Its DPAPI slot opens it on this machine; another
                // profile needs the recovery key captured in that sidecar.
                sidecarKey = TryUnlockBackupSidecar(backupPath, tempPath);
                if (sidecarKey is not null &&
                    SqliteConnectionFactory.TryValidateKeyReadOnly(tempPath, sidecarKey))
                {
                    openKey = sidecarKey;
                }
                else
                {
                    ZeroKey(sidecarKey);
                    sidecarKey = null;
                    if (!allowRecoveryPrompt || _recoveryPrompt is null)
                    {
                        return BackupProbe.Invalid(
                            "Backup cannot be opened with the current key or the key file stored beside it.",
                            manifest);
                    }

                    string? recoveryKey = await _recoveryPrompt
                        .PromptAsync(backupPath, cancellationToken).ConfigureAwait(false);
                    if (recoveryKey is null)
                    {
                        return BackupProbe.Invalid(
                            "Restore cancelled: the recovery key was not provided.", manifest);
                    }

                    sidecarKey = TryUnlockBackupWithRecoveryKey(backupPath, tempPath, recoveryKey);
                    if (sidecarKey is null)
                    {
                        return BackupProbe.Invalid("The recovery key does not open this backup.", manifest);
                    }

                    openKey = sidecarKey;
                }
            }

            string integrity = SqliteConnectionFactory.IntegrityCheckReadOnly(tempPath, openKey);
            if (!string.Equals(integrity, "ok", StringComparison.OrdinalIgnoreCase))
            {
                return BackupProbe.Invalid($"integrity_check failed: {integrity}", manifest);
            }

            List<string> appliedMigrations = ReadAppliedMigrations(tempPath, openKey);
            if (portableRecoveryKey is not null && appliedMigrations.Count == 0)
            {
                return BackupProbe.Invalid("The backup has no Pencil2 schema history.", manifest);
            }

            string? schema = appliedMigrations
                .OrderByDescending(id => id, StringComparer.Ordinal)
                .FirstOrDefault();
            if (IsNewerSchema(schema))
            {
                return BackupProbe.Invalid(
                    $"Backup schema '{schema}' is newer than this app's schema '{_latestSchemaVersion}'; " +
                    "update the app before restoring.",
                    manifest,
                    schema);
            }

            string? unknownMigration = appliedMigrations
                .FirstOrDefault(id => !MigrationCatalog.CompiledMigrationIds.Contains(id));
            if (unknownMigration is not null)
            {
                return BackupProbe.Invalid(
                    $"Backup contains unknown migration '{unknownMigration}'; use a build that recognizes it.",
                    manifest,
                    unknownMigration);
            }

            transferred = true;
            return new BackupProbe(true, null, manifest, schema, openKey);
        }
        finally
        {
            if (sidecarKey is not null && !transferred)
            {
                ZeroKey(sidecarKey);
            }
        }
    }

    private static byte[]? TryUnlockBackupWithRecoveryKey(string backupPath, string stagedPath, string recoveryKey)
    {
        try
        {
            return DatabaseKeyManager.UnlockKeyFileWithRecoveryKey(BackupKeyPath(backupPath), recoveryKey, stagedPath);
        }
        catch (Exception ex) when (ex is KeyUnlockException or CryptographicException or FormatException or ArgumentException)
        {
            return null;
        }
    }

    private static void CopyLegacyBackupSidecars(string backupPath, string tempPath)
    {
        foreach (string suffix in new[] { "-wal", "-shm" })
        {
            if (File.Exists(backupPath + suffix))
            {
                File.Copy(backupPath + suffix, tempPath + suffix, overwrite: false);
            }
        }
    }

    private static void ZeroKey(byte[]? key)
    {
        if (key is not null)
        {
            CryptographicOperations.ZeroMemory(key);
        }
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

    private static void DeleteFileSet(string path)
    {
        TryDeleteFile(path);
        DeleteSidecarFiles(path);
    }

    private static void DeleteSidecarFiles(string path)
    {
        foreach (string suffix in new[] { "-wal", "-shm", "-journal" })
        {
            TryDeleteFile(path + suffix);
        }
    }

    /// <summary>
    /// Opens the file read-write only to fold a WAL and persist the rollback
    /// journal mode. This runs on a staged/partial copy, never on the source
    /// backup, so validation itself stays read-only.
    /// </summary>
    private static void NormalizeBackupCopy(string dbPath, byte[]? key)
    {
        using var connection = SqliteConnectionFactory.Create(dbPath);
        SqliteConnectionFactory.ApplyKeyOnly(connection, key);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
        cmd.ExecuteNonQuery();
        cmd.CommandText = "PRAGMA journal_mode=DELETE;";
        cmd.ExecuteNonQuery();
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
                else if (suffix.Length > 0)
                {
                    // The old database had no sidecar for this suffix; do not
                    // leave one from the rejected swap behind.
                    TryDeleteFile(_dbPath + suffix);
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
                if (manifest != null && File.Exists(Path.Combine(_backupDir, manifest.FileName)))
                {
                    result.Add(manifest);
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                // Skip unreadable manifests; the .db files remain restorable via Validate.
            }
        }

        result.Sort((a, b) =>
        {
            int seq = b.Sequence.CompareTo(a.Sequence);
            return seq != 0 ? seq : string.Compare(b.FileName, a.FileName, StringComparison.Ordinal);
        });
        return result;
    }

    private static string ManifestPath(string backupPath) => backupPath + ".manifest.json";

    private static string BackupKeyPath(string backupPath) => backupPath + ".keys.json";

    /// <summary>
    /// Unlocks the keys.json captured beside a backup through its DPAPI slot. The
    /// probe path selects the pending key after a crash mid-rotation and is never
    /// mutated. Returns null for a missing/tampered sidecar.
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

    private void CopyKeyFileBesideBackup(string backupPath)
    {
        if (_keyFilePath is null || !File.Exists(_keyFilePath))
        {
            return; // plaintext/dev mode: there is no key file to preserve
        }

        // D-RF3: DPAPI plus the confirmed recovery-key slot, never the password
        // slot. The backup can therefore be recovered on another PC/profile with
        // the recovery key that was valid when it was made.
        DatabaseKeyManager.WriteBackupKeyFile(_keyFilePath, BackupKeyPath(backupPath));
    }

    private static string ComputeSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static List<string> ReadAppliedMigrations(string dbPath, byte[]? key)
    {
        try
        {
            using SqliteConnection connection = SqliteConnectionFactory.OpenReadOnly(dbPath);
            SqliteConnectionFactory.ApplyKeyOnly(connection, key);
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT MigrationId FROM __EFMigrationsHistory;";
            using SqliteDataReader reader = cmd.ExecuteReader();
            List<string> migrations = [];
            while (reader.Read())
            {
                string? migration = Convert.ToString(
                    reader["MigrationId"], System.Globalization.CultureInfo.InvariantCulture);
                if (!string.IsNullOrEmpty(migration))
                {
                    migrations.Add(migration);
                }
            }

            return migrations;
        }
        catch (SqliteException)
        {
            return [];
        }
    }

    private static string? ReadSchemaVersion(string dbPath, byte[]? key) =>
        ReadAppliedMigrations(dbPath, key)
            .OrderByDescending(id => id, StringComparer.Ordinal)
            .FirstOrDefault();

    private static async Task WriteManifestTempAsync(
        string manifestPath,
        BackupManifest manifest,
        CancellationToken cancellationToken)
    {
        string tempPath = manifestPath + ".tmp";
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(manifest);
        try
        {
            await using (var stream = new FileStream(
                tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await stream.WriteAsync(json, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    private static async Task CopyFileDurableAsync(
        string sourcePath,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        await using var source = new FileStream(
            sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        await using var destination = new FileStream(
            destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await source.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
        await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
        destination.Flush(flushToDisk: true);
    }

    private (string FileName, string Path) NextBackupName() => NextBackupNameIn(_backupDir);

    private (string FileName, string Path) NextBackupNameIn(string directory)
    {
        string stamp = _clock.GetUtcNow().ToString(
            "yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        string baseName = $"{_options.FilePrefix}-{stamp}";
        // M32: the stamp has one-second resolution, so a second backup in the
        // same second would make VACUUM INTO fail on an existing file. The
        // zero-padded suffix also keeps filename order = creation order for
        // rotation (_ sorts after .).
        for (int sequence = 1; ; sequence++)
        {
            string fileName = sequence == 1 ? baseName + ".db" : $"{baseName}_{sequence:000000}.db";
            string path = Path.Combine(directory, fileName);
            if (!File.Exists(path)
                && !File.Exists(path + ".partial")
                && !File.Exists(ManifestPath(path))
                && !File.Exists(BackupKeyPath(path)))
            {
                return (fileName, path);
            }
        }
    }

    private void PrunePreRestoreCopies()
    {
        string? directory = Path.GetDirectoryName(_dbPath);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
        {
            return;
        }

        string prefix = Path.GetFileName(_dbPath) + ".pre-restore-";
        try
        {
            var stale = Directory.EnumerateFiles(directory, prefix + "*")
                .Select(Path.GetFileName)
                .Where(name => name is not null && name.Length >= prefix.Length + 15)
                .GroupBy(name => name!.Substring(prefix.Length, 15), StringComparer.Ordinal)
                .OrderByDescending(group => group.Key, StringComparer.Ordinal)
                .Skip(PreRestoreKeepCount);
            foreach (var group in stale)
            {
                foreach (string? name in group)
                {
                    if (name is not null)
                    {
                        TryDeleteFile(Path.Combine(directory, name));
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: pruning must not fail an otherwise successful restore.
        }
    }

    private void Rotate(string justCreatedPath)
    {
        if (!Directory.Exists(_backupDir))
        {
            return;
        }

        // M31: rotate every .db, not only those with a readable manifest, and
        // always keep the backup that was just created (KeepCount <= 0 would
        // otherwise delete it immediately).
        var sets = new List<BackupSetInfo>();
        var schemaVersions = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (string dbPath in Directory.GetFiles(_backupDir, "*.db"))
        {
            string manifestPath = ManifestPath(dbPath);
            long sequence = 0;
            DateTime createdUtc = File.GetCreationTimeUtc(dbPath);
            BackupReason reason = BackupReason.Routine;

            if (File.Exists(manifestPath))
            {
                try
                {
                    var manifest = JsonSerializer.Deserialize<BackupManifest>(File.ReadAllText(manifestPath));
                    if (manifest is not null)
                    {
                        sequence = manifest.Sequence;
                        createdUtc = manifest.CreatedUtc;
                        reason = manifest.Reason ?? BackupReason.Routine;
                        schemaVersions[dbPath] = manifest.SchemaVersion;
                    }
                }
                catch (Exception ex) when (ex is JsonException or IOException)
                {
                    // unreadable manifests count as 0 sequence, Routine reason
                }
            }

            sets.Add(new BackupSetInfo(dbPath, sequence, createdUtc, reason));
        }

        string? requiredPreMigrationPath = FindRequiredPreMigrationRestorePoint(
            sets,
            schemaVersions,
            justCreatedPath);
        var toDelete = BackupRetention.SelectForDeletion(
            sets,
            _options,
            _clock.LocalTimeZone,
            justCreatedPath,
            requiredPreMigrationPath);
        foreach (var stale in toDelete)
        {
            DeleteFileSet(stale.DbPath);
            TryDeleteFile(ManifestPath(stale.DbPath));
            TryDeleteFile(BackupKeyPath(stale.DbPath));
        }
    }

    private string? FindRequiredPreMigrationRestorePoint(
        IReadOnlyList<BackupSetInfo> sets,
        Dictionary<string, string?> schemaVersions,
        string justCreatedPath)
    {
        BackupSetInfo? justCreated = sets.FirstOrDefault(
            set => string.Equals(set.DbPath, justCreatedPath, StringComparison.OrdinalIgnoreCase));
        if (!schemaVersions.TryGetValue(justCreatedPath, out string? currentSchema)
            || string.IsNullOrWhiteSpace(currentSchema)
            || string.IsNullOrWhiteSpace(_latestSchemaVersion)
            || string.CompareOrdinal(currentSchema, _latestSchemaVersion) >= 0)
        {
            return null;
        }

        bool integrityUpgradeInProgress = currentSchema is SchemaIntegrityMigrationHistory.IndexMigration
            or SchemaIntegrityMigrationHistory.CompositeKeyMigration;
        if (!integrityUpgradeInProgress && justCreated?.Reason != BackupReason.PreMigration)
        {
            return null;
        }

        string backupMustPrecede = integrityUpgradeInProgress
            ? SchemaIntegrityMigrationHistory.PreviousIndexMigration
            : currentSchema;
        return sets
            .Where(set =>
                set.Reason == BackupReason.PreMigration
                && !string.Equals(set.DbPath, justCreatedPath, StringComparison.OrdinalIgnoreCase)
                && schemaVersions.TryGetValue(set.DbPath, out string? schema)
                && !string.IsNullOrWhiteSpace(schema)
                && string.CompareOrdinal(schema, backupMustPrecede) < 0)
            .OrderByDescending(set => schemaVersions[set.DbPath], StringComparer.Ordinal)
            .ThenByDescending(set => set.Sequence)
            .Select(set => set.DbPath)
            .FirstOrDefault();
    }

    /// <summary>
    /// Computes the next monotonic sequence number for backups in the backup folder.
    /// MAX + 1 is safe because SingleInstanceService guarantees one process per data folder
    /// and DatabaseLifecycle serializes backup operations.
    /// </summary>
    internal long NextSequence() => MaxSequenceIn(_backupDir) + 1;

    private static long MaxSequenceIn(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return 0;
        }

        long maxSequence = 0;
        try
        {
            foreach (string manifestPath in Directory.EnumerateFiles(directory, "*.manifest.json"))
            {
                try
                {
                    var manifest = JsonSerializer.Deserialize<BackupManifest>(File.ReadAllText(manifestPath));
                    if (manifest is not null && manifest.Sequence > maxSequence)
                    {
                        maxSequence = manifest.Sequence;
                    }
                }
                catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
                {
                    // Unreadable manifests count as sequence 0
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }

        return maxSequence;
    }

    /// <summary>
    /// Sweeps leftover partial backups, temporary manifests, and orphan sidecars
    /// left by crashed or cancelled backup attempts.
    /// </summary>
    private void SweepStaleArtifacts()
    {
        if (!Directory.Exists(_backupDir))
        {
            return;
        }

        try
        {
            foreach (string file in Directory.EnumerateFiles(_backupDir, "*.partial*"))
            {
                DeleteFileSet(file);
            }

            foreach (string file in Directory.EnumerateFiles(_backupDir, "*.tmp"))
            {
                TryDeleteFile(file);
            }

            foreach (string manifestPath in Directory.EnumerateFiles(_backupDir, "*.manifest.json"))
            {
                string dbPath = manifestPath.Substring(0, manifestPath.Length - ".manifest.json".Length);
                if (!File.Exists(dbPath))
                {
                    TryDeleteFile(manifestPath);
                }
            }

            foreach (string keyPath in Directory.EnumerateFiles(_backupDir, "*.keys.json"))
            {
                string dbPath = keyPath.Substring(0, keyPath.Length - ".keys.json".Length);
                if (!File.Exists(dbPath))
                {
                    TryDeleteFile(keyPath);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort cleanup under the lifecycle gate
        }
    }

    /// <summary>
    /// Sweeps leftover staging databases and sidecars left behind by an interrupted restore.
    /// </summary>
    public void SweepStaleRestoreStaging()
    {
        string? directory = Path.GetDirectoryName(_dbPath);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
        {
            return;
        }

        string prefix = Path.GetFileName(_dbPath) + ".restore-";
        try
        {
            foreach (string file in Directory.EnumerateFiles(directory, prefix + "*"))
            {
                DeleteFileSet(file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort
        }
    }

    private sealed record BackupProbe(
        bool IsValid,
        string? Error,
        BackupManifest? Manifest,
        string? SchemaVersion,
        byte[]? OpenKey)
    {
        public static BackupProbe Invalid(
            string error,
            BackupManifest? manifest,
            string? schemaVersion = null) =>
            new(false, error, manifest, schemaVersion, null);
    }
}
