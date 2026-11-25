# Auth

## Overview

Authentication infrastructure services providing PBKDF2-SHA256 password hashing with legacy Electron scrypt verification and transparent credential upgrade on login (`Pencil2.Infrastructure.Auth`).

## Interface

- `[PasswordHasher.cs:PasswordHasher]` — `public sealed class PasswordHasher : IPasswordHasher` exposing `Hash(string)`, `Verify(string, string?)`, and `NeedsRehash(string?)`.
- `[Scrypt.cs:Scrypt]` — `internal static class Scrypt` exposing `DeriveKey(byte[], byte[], int, int, int, int)` (delegating to `Pencil2.Infrastructure.Encryption.ScryptKdf.DeriveKey`).

## Invariants

- `[PasswordHasher.cs:PasswordHasher.Hash]` — Generates standard format `pbkdf2$600000$<saltHex>$<keyHex>` using 16-byte random salt, 600,000 PBKDF2 iterations, SHA-256, and 32-byte derived keys.
- `[PasswordHasher.cs:PasswordHasher.Verify]` — Verifies legacy `scrypt` (N=16384, r=8, p=1, 64-byte key length) and `pbkdf2` hashes using constant-time comparison (`CryptographicOperations.FixedTimeEquals`); bounds PBKDF2 iterations at `Pbkdf2MaxIterations = 2,000,000` and requires derived key length `Pbkdf2KeyLength = 32` to prevent CPU/memory exhaustion.
- `[PasswordHasher.cs:PasswordHasher.NeedsRehash]` — Returns `true` for all legacy `scrypt` hashes and any PBKDF2 iteration count differing from 600,000, triggering rehash upon successful authentication.

## Side Effects

- None

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj`
