# Identity

## Overview

Domain entity records for user accounts, cycle access grants, system settings, school identity metadata, page role permissions, and transient login-attempt tracking (`Pencil2.Domain.Identity`).

## Interface

- `[IdentityRecords.cs:UserAccount]` — `public sealed class UserAccount : IAudited` (`Id`, `Name`, `Email`, `Role`, `PasswordHash`, `Disabled`, `MustChangePassword`, `LastLoginAt`, `CreatedAt`).
- `[IdentityRecords.cs:UserCycleAccessRow]` — `public sealed class UserCycleAccessRow : IAudited` (`UserId`, `CycleCode`).
- `[IdentityRecords.cs:SettingRow]` — `public sealed class SettingRow : IAudited` (`Key`, `Value`).
- `[IdentityRecords.cs:SchoolIdentityRow]` — `public sealed class SchoolIdentityRow : IAudited` (`Key`, `Value`).
- `[IdentityRecords.cs:PageRoleAccessRow]` — `public sealed class PageRoleAccessRow : IAudited` (`PageKey`, `Role`, `Allowed`).
- `[IdentityRecords.cs:LoginAttemptRow]` — `public sealed class LoginAttemptRow` (`UserId`, `Attempts`, `LockedUntilMs`, `UpdatedAtMs`).

## Invariants

- `[IdentityRecords.cs:UserAccount]` — Implements `IAudited` without soft-delete (`ISoftDeletable`); accounts are deactivated via `Disabled` rather than soft-deleted, and `Role` defaults to `"viewer"`.
- `[IdentityRecords.cs:PageRoleAccessRow]` — `Allowed` defaults to `true`; `PageKey` and `Role` default to `string.Empty`.
- `[IdentityRecords.cs:LoginAttemptRow]` — Transient rate-limiting record that intentionally omits `IAudited` and soft-delete markers; `LockedUntilMs` and `UpdatedAtMs` store millisecond timestamps as `long`.

## Side Effects

- None

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Domain.Tests/Pencil2.Domain.Tests.csproj`
