// F11: backup port. (Application-layer alias, if needed, is owned by another package.)

namespace Pencil2.Infrastructure.Backup;

public sealed record BackupValidationResult(
    bool IsValid,
    string? Error,
    BackupManifest? Manifest,
    string? SchemaVersion);

public interface IBackupService
{
    /// <summary>Creates an encrypted backup + manifest, rotates old ones. Safe to call on exit.</summary>
    Task<BackupManifest> CreateBackupAsync(CancellationToken cancellationToken = default);

    /// <summary>Creates an encrypted backup with reason + manifest, rotates old ones.</summary>
    Task<BackupManifest> CreateBackupAsync(BackupReason reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// Exports a portable backup set (.db, .db.manifest.json, .db.keys.json) into a user-chosen
    /// directory without rotating or deleting pre-existing files in that directory.
    /// </summary>
    Task<BackupManifest> ExportBackupAsync(string destinationDirectory, CancellationToken cancellationToken = default);

    /// <summary>Validates key, manifest hash, integrity_check and schema version. Never mutates.</summary>
    Task<BackupValidationResult> ValidateBackupAsync(string backupPath, CancellationToken cancellationToken = default);

    /// <summary>Validates, safety-copies the live DB, then swaps in the backup. Caller must restart.</summary>
    Task RestoreBackupAsync(string backupPath, CancellationToken cancellationToken = default);

    IReadOnlyList<BackupManifest> ListBackups();

    /// <summary>Sweeps leftover .restore-* staging files from an interrupted restore.</summary>
    void SweepStaleRestoreStaging();
}
