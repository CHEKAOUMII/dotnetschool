# Encryption

## Overview

SQLCipher database encryption provider, 256-bit key wrapping hierarchy (DPAPI, PBKDF2 password slot, Crockford Base32 recovery key), key source buffer lifecycle, and SQLite connection factories (`Pencil2.Infrastructure.Encryption`).

## Interface

- `[DatabaseKeyManager.cs:KeyUnlockException]` — `public sealed class KeyUnlockException : Exception`.
- `[DatabaseKeyManager.cs:DatabaseKeyManager]` — `public sealed class DatabaseKeyManager` (`Initialize`, `SetPasswordOwner`, `UnlockWithDpapi`, `UnlockWithPassword`, `UnlockWithRecoveryKey`, `UnlockKeyFileWithDpapi`, `UnlockKeyFileWithRecoveryKey`, `WriteDpapiOnlyKeyFile`, `WriteBackupKeyFile`, `ChangePassword`, `StagePassword`, `PromoteStagedPassword`, `StageRecoveryKey`, `ConfirmRecoveryKey`, `RotateDbKey`, `IsInitialized`, `PasswordOwnerUserId`).
- `[DatabaseKeySlotPasswordSync.cs:DatabaseKeySlotPasswordSync]` — `public sealed class DatabaseKeySlotPasswordSync : IDatabaseKeyPasswordSlot` (`GetOwnerUserIdAsync`, `StagePasswordAsync`, `PromoteStagedPasswordAsync`).
- `[DatabaseKeySource.cs:DatabaseKeySource]` — `public sealed class DatabaseKeySource` (`Key`, `IsProvisioned`, `Provision`, `ProvisionFrom`, `Clear`).
- `[EncryptionOptions.cs:EncryptionOptions]` — `public sealed class EncryptionOptions` (`SectionName = "Encryption"`, `Enabled = true`, `KeyFileName = "keys.json"`, `Pbkdf2Iterations = 600_000`).
- `[RecoveryKey.cs:RecoveryKey]` — `public static class RecoveryKey` exposing `EntropyBytes = 20`, `Generate()`, `Format(byte[])`, and `TryParse(string?, out byte[])`.
- `[ScryptKdf.cs:ScryptKdf]` — `public static class ScryptKdf` exposing `DeriveKey(byte[], byte[], int, int, int, int)`.
- `[SqliteConnectionFactory.cs:SqliteConnectionFactory]` — `public static class SqliteConnectionFactory` exposing `EnsureInitialized`, `AssertCipherProvider`, `StandardPragmas`, `BuildConnectionString`, `Create`, `ApplyKeyAndPragmas`, `ApplyKeyAndPragmasAsync`, `TryValidateKey`, `OpenReadOnly`, `ApplyKeyOnly`, `TryValidateKeyReadOnly`, `IntegrityCheckReadOnly`, `Rekey`, and `IntegrityCheck`.

## Invariants

- `[SqliteConnectionFactory.cs:SqliteConnectionFactory.AssertCipherProvider]` — Fails closed if `PRAGMA cipher_version` is blank, refusing to open an encrypted database as plaintext.
- `[SqliteConnectionFactory.cs:SqliteConnectionFactory.ApplyKey]` — Enforces passing raw key bytes directly through `sqlite3_key(handle, span)` before executing any SQL commands or pragmas.
- `[DatabaseKeyManager.cs:DatabaseKeyManager.Initialize]` — Wraps a random 256-bit DB key under a 256-bit master key; wraps the master key under DPAPI CurrentUser, PBKDF2-SHA256 (600,000 iterations), and a 160-bit recovery key.
- `[RecoveryKey.cs:RecoveryKey.TryParse]` — Validates 160-bit (20-byte) Crockford Base32 keys in 8 groups of 4 characters excluding ambiguous characters `I`, `L`, `O`, `U`.

## Side Effects

- `[DatabaseKeyManager.cs:DatabaseKeyManager]` — Writes and updates encrypted key slot files (`keys.json`, `.tmp`, `.bak`) in data directory.
- `[SqliteConnectionFactory.cs:SqliteConnectionFactory.Rekey]` — Executes WAL checkpoint, alters database encryption keys on disk via `sqlite3_rekey`, and clears connection pools.
- `[DatabaseKeySource.cs:DatabaseKeySource.Clear]` — Zeroes memory key buffers with `CryptographicOperations.ZeroMemory` and purges SQLite connection pools.
- `[SqliteConnectionFactory.cs:SqliteConnectionFactory..cctor]` — Registers the native SQLCipher provider via `SQLitePCL.raw.SetProvider`.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj`
