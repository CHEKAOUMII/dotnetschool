# Importing

## Overview

General import-attempt lifecycle status enumeration and metadata ledger entity (`Pencil2.Domain.Importing`).

## Interface

- `[ImportBatch.cs:ImportBatchStatus]` — `public enum ImportBatchStatus` (`Started`, `Succeeded`, `Partial`, `Rejected`, `NoOp`, `Failed`, `Cancelled`, `Interrupted`).
- `[ImportBatch.cs:ImportBatch]` — `public sealed class ImportBatch` (`Id`, `ActorUserId`, `Kind`, `SchoolYear`, `CycleCode`, `SourceFileName`, `SourceSha256`, `ExecutorInstanceId`, `StartedAtUtc`, `FinishedAtUtc`, `Status`, `CommittedCount`, `SkippedCount`, `RejectedCount`, `CountUnit`, `ErrorCode`, `GradeBatchId`, `RawCoverage`).

## Invariants

- `[ImportBatch.cs:ImportBatch]` — Intentionally omits `AuditableEntity` and `IAudited` inheritance so generic audit interception does not serialize import ledger rows, and defines no raw source payload columns.
- `[ImportBatch.cs:ImportBatchStatus]` — `Started` is the sole non-terminal status; `Succeeded`, `Partial`, `Rejected`, `NoOp`, `Failed`, `Cancelled`, and `Interrupted` are terminal outcomes reached at most once per attempt.
- `[ImportBatch.cs:ImportBatch.Status]` — Defaults to `ImportBatchStatus.Started`.
- `[ImportBatch.cs:ImportBatch.RawCoverage]` — Non-nullable string defaulting to `"not_captured"`.
- `[ImportBatch.cs:ImportBatch.GradeBatchId]` — Holds the separate `int?` grade import ledger identifier (distinct from the general `long` `ImportBatch.Id`), remaining `null` for non-grade imports or attempts with zero committed changes.

## Side Effects

- None

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Domain.Tests/Pencil2.Domain.Tests.csproj`
