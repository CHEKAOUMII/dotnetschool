# Audit

## Overview

Entity Framework Core audit log persistence, change interceptor, soft-delete enforcement, sensitive field redaction, admin audit reader, and periodic retention purger (`Pencil2.Infrastructure.Audit`).

## Interface

- `[AuditEntityConfiguration.cs:AuditEntityConfiguration]` — `public sealed class AuditEntityConfiguration : IEntityTypeConfiguration<AuditLogEntry>`.
- `[AuditLogEntry.cs:AuditLogEntry]` — `public sealed class AuditLogEntry` (`Id`, `UtcAt`, `ActorUserId`, `Action`, `EntityType`, `EntityId`, `CycleCode`, `BeforeJson`, `AfterJson`, `Reason`).
- `[AuditReader.cs:IAuditReader]` / `[AuditReader.cs:AuditReader]` — `public sealed class AuditReader : IAuditReader` (`GetAsync`, `ListAsync`, `RestoreAsync`).
- `[AuditRedaction.cs:AuditRedaction]` — `public static class AuditRedaction` exposing `AnnotationName = "Audit:Redacted"`, `Mask = "***"`, and `IsAuditRedacted` extensions.
- `[AuditRetentionService.cs:AuditRetentionService]` — `public sealed class AuditRetentionService` exposing `DefaultRetentionDays = 730` and `PurgeAsync(CancellationToken)`.
- `[AuditSaveChangesInterceptor.cs:AuditSaveChangesInterceptor]` — `public sealed class AuditSaveChangesInterceptor : SaveChangesInterceptor` exposing `WithReason(string?)`.
- `[EfImportAuditSink.cs:EfImportAuditSink]` — `public sealed class EfImportAuditSink : IImportAuditSink`.
- `[EfTimetableAuditSink.cs:EfTimetableAuditSink]` — `public sealed class EfTimetableAuditSink : ITimetableAuditSink`.

## Invariants

- `[AuditSaveChangesInterceptor.cs:AuditSaveChangesInterceptor.SavingChangesAsync]` — Converts `EntityState.Deleted` on `ISoftDeletable` entities to a `DeletedAt` update. It records audit rows in the primary transaction and redacts properties marked with `IsAuditRedacted` using `"***"`. During a confirmed correction, `IsOwnedPassTwoAudit` lets `ClosedYearBackstop` verify ownership of the exact rows created in the second save.
- `[AuditRetentionService.cs:AuditRetentionService.ResolveRetentionDays]` — Enforces a retention floor of 365 days (`MinRetentionDays`), falling back to 730 days (`DefaultRetentionDays`) for blank or unparseable settings.
- `[AuditRetentionService.cs:AuditRetentionService.PurgeAsync]` — Purges expired audit entries in chunks of 500 and records an un-intercepted `AuditAction.Purged` summary row.

## Side Effects

- `[AuditSaveChangesInterceptor.cs:AuditSaveChangesInterceptor]` — Inserts audit log entries into the database during DbContext operations.
- `[AuditRetentionService.cs:AuditRetentionService.PurgeAsync]` — Executes raw `DELETE` SQL queries against `audit_log` and persists purged summary log entries.
- `[AuditReader.cs:AuditReader.RestoreAsync]` — Resets entity `DeletedAt` properties in SQLite and persists recovery audit records.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj`
