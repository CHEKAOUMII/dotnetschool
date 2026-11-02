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

    /// <summary>Validates key, manifest hash, integrity_check and schema version. Never mutates.</summary>
    Task<BackupValidationResult> ValidateBackupAsync(string backupPath, CancellationToken cancellationToken = default);

    /// <summary>Validates, safety-copies the live DB, then swaps in the backup. Caller must restart.</summary>
    Task RestoreBackupAsync(string backupPath, CancellationToken cancellationToken = default);

    IReadOnlyList<BackupManifest> ListBackups();
}
