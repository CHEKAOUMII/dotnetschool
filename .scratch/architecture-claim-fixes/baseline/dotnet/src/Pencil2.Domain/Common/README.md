# Common

## Overview

Foundational domain contracts, entity base classes, audit markers, actor abstractions, and user-safe exception types shared across `Pencil2.Domain` packages (`Pencil2.Domain.Common`).

## Interface

- `[AuditAction.cs:AuditAction]` — `public enum AuditAction` (`Created = 0`, `Updated = 1`, `Deleted = 2`, `Restored = 3`, `Imported = 4`, `Purged = 5`).
- `[AuditableEntity.cs:ISoftDeletable]` — `public interface ISoftDeletable` exposing `DateTime? DeletedAt { get; set; }`.
- `[AuditableEntity.cs:ICycleScoped]` — `public interface ICycleScoped` exposing `string? CycleCode { get; set; }`.
- `[AuditableEntity.cs:IAudited]` — `public interface IAudited` marker contract for audited core-table entities.
- `[AuditableEntity.cs:AuditableEntity]` — `public abstract class AuditableEntity : ISoftDeletable` providing `Id`, `CreatedAt`, `UpdatedAt`, `DeletedAt`, and computed `IsDeleted`.
- `[ICurrentUser.cs:ICurrentUser]` — `public interface ICurrentUser` exposing `long? UserId { get; }` and `string? UserName { get; }`.
- `[ICurrentUser.cs:SystemCurrentUser]` — `public sealed class SystemCurrentUser : ICurrentUser` singleton (`SystemCurrentUser.Instance`) for non-interactive/system execution.
- `[UserFacingException.cs:UserFacingException]` — `public abstract class UserFacingException : Exception` with virtual `Code` and `Arguments` properties for localized or direct user presentation.
- `[UserFacingException.cs:BusinessRuleException]` — `public sealed class BusinessRuleException : UserFacingException` carrying an optional machine-readable `Code`.

## Invariants

- `[AuditableEntity.cs:AuditableEntity.IsDeleted]` — Computed read-only flag strictly equal to `DeletedAt.HasValue`.
- `[AuditableEntity.cs:AuditableEntity]` — `CreatedAt`, `UpdatedAt`, and `DeletedAt` represent UTC timestamps; transient hard-deleted non-audited entities must not inherit `AuditableEntity`.
- `[ICurrentUser.cs:SystemCurrentUser]` — `SystemCurrentUser.Instance` always reports `UserId == null` and `UserName == "system"`.
- `[UserFacingException.cs:UserFacingException]` — `Exception.Message` must remain safe to display directly to end users; base `Code` defaults to `null` and `Arguments` defaults to `Array.Empty<object?>()` (never `null`).

## Side Effects

- None

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Domain.Tests/Pencil2.Domain.Tests.csproj`
