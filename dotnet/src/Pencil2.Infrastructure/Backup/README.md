# Backup

## Overview

Encrypted online SQLite backup generation, three-tier rotation retention policy, SHA-256 manifest sidecar creation, backup validation, and safe restore workflows (`Pencil2.Infrastructure.Backup`).

## Interface

- `[BackupOptions.cs:BackupReason]` — `public enum BackupReason` (`Routine`, `PreMigration`, `KeyRotation`, `Manual`).
- `[BackupOptions.cs:BackupSetInfo]` — `public sealed record BackupSetInfo(string DbPath, long Sequence, DateTime CreatedUtc, BackupReason Reason)`.
- `[BackupOptions.cs:BackupOptions]` — `public sealed class BackupOptions` (`SectionName = "Backup"`, `DirectoryName = "backups"`, `KeepCount = 10`, `KeepDailyDays = 14`, `KeepPreMigration = 3`, `FilePrefix = "pencil2-backup"`).
- `[BackupOptions.cs:BackupManifest]` — `public sealed record BackupManifest(string FileName, string Sha256, DateTime CreatedUtc, bool Encrypted, string? SchemaVersion, string? AppVersion, long Sequence = 0, BackupReason? Reason = null)`.
- `[IBackupService.cs:BackupValidationResult]` — `public sealed record BackupValidationResult(bool IsValid, string? Error, BackupManifest? Manifest, string? SchemaVersion)`.
- `[IBackupService.cs:IBackupService]` — `public interface IBackupService` exposing `CreateBackupAsync`, `ValidateBackupAsync`, `RestoreBackupAsync`, `ListBackups`, and `SweepStaleRestoreStaging`.
- `[BackupRetention.cs:BackupRetention]` — `public static class BackupRetention` exposing `SelectForDeletion(IReadOnlyList<BackupSetInfo>, BackupOptions, TimeZoneInfo, string)`.
- `[IRecoveryKeyPrompt.cs:IRecoveryKeyPrompt]` — `public interface IRecoveryKeyPrompt` exposing `PromptAsync(string, CancellationToken)`.
- `[EncryptedBackupService.cs:EncryptedBackupService]` — `public sealed class EncryptedBackupService : IBackupService`.

## Invariants

- `[BackupRetention.cs:BackupRetention.SelectForDeletion]` — Retains the newly created set, the newest `KeepCount` sets (default 10), daily snapshots across `KeepDailyDays` calendar days (default 14), and `KeepPreMigration` pre-migration snapshots (default 3). The encrypted backup service also protects the pre-`0025` restore point while the revised schema-integrity chain is pending through `0027`.
- `[EncryptedBackupService.cs:EncryptedBackupService.CreateBackupAsync]` — Performs online checkpointing, `VACUUM INTO` a `.partial` staging file, verifies SHA-256 hash against manifest, copies key sidecar (`.keys.json`), renames `.partial` to `.db` as the final atomic step, and rotates expired sets.
- `[EncryptedBackupService.cs:EncryptedBackupService.ValidateBackupAsync]` — Validates manifest checksum, verifies key unwrapping via DPAPI or operator recovery prompt, runs PRAGMA `quick_check` / `integrity_check`, and compares migration schema versions without altering the live database.

## Side Effects

- `[EncryptedBackupService.cs:EncryptedBackupService.CreateBackupAsync]` — Writes encrypted database backups, manifests, and key sidecars to disk; deletes rotated backup files.
- `[EncryptedBackupService.cs:EncryptedBackupService.RestoreBackupAsync]` — Backs up the active live database, re-keys candidate backup copy, and replaces live database files.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj`
