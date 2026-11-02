// F11: backup settings + manifest model.
// Backups are encrypted (re-keyed with the DB key, itself recoverable via the recovery key)
// and always accompanied by a SHA-256 manifest sidecar.

namespace Pencil2.Infrastructure.Backup;

public enum BackupReason
{
    Routine,
    PreMigration,
    KeyRotation,
    Manual
}

public sealed record BackupSetInfo(
    string DbPath,
    long Sequence,
    DateTime CreatedUtc,
    BackupReason Reason);

public sealed class BackupOptions
{
    public const string SectionName = "Backup";

    public string DirectoryName { get; set; } = "backups";

    /// <summary>Rotation: keep the N most recent backups (default 10).</summary>
    public int KeepCount { get; set; } = 10;

    /// <summary>D-SF1: keep the newest backup of each of the N most recent calendar days with backups.</summary>
    public int KeepDailyDays { get; set; } = 14;

    /// <summary>D-SF1: keep the N most recent pre-migration backups.</summary>
    public int KeepPreMigration { get; set; } = 3;

    public string FilePrefix { get; set; } = "pencil2-backup";
}

public sealed record BackupManifest(
    string FileName,
    string Sha256,
    DateTime CreatedUtc,
    bool Encrypted,
    string? SchemaVersion,
    string? AppVersion,
    long Sequence = 0,
    BackupReason? Reason = null);
