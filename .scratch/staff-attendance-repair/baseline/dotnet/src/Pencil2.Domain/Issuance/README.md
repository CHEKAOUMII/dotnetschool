# Issuance

## Overview

Academic calculation issuance records, durable printing provenance, snapshot hash tracking, and issuance lifecycle statuses (`Pencil2.Domain.Issuance`).

## Interface

- `[CalculationIssuanceRecord.cs:CalculationIssuanceStatus]` — `public static class CalculationIssuanceStatus` exposing lifecycle statuses `Prepared` (`"prepared"`), `Submitted` (`"submitted"`), `Cancelled` (`"cancelled"`), and `Failed` (`"failed"`).
- `[CalculationIssuanceRecord.cs:CalculationIssuanceRecord]` — `public sealed class CalculationIssuanceRecord : AuditableEntity, IAudited` (`IssuanceKey`, `DocumentSchoolYear`, `DataSchoolYear`, `CycleCode`, `StudentCode`, `StudentId`, `StudentName`, `RuleSetId`, `RuleRevision`, `Algorithm`, `ReferenceDate`, `ReferenceDateSource`, `ReferenceDateLabel`, `Status`, `IsBlank`, `IsLegacy`, `IsProvisional`, `GeneralAverage`, `Term1Average`, `Term2Average`, `PassingText`, `Mention`, `GradingSnapshotJson`, `GradingSnapshotHash`, `Destination`, `ActorUserId`, `ActorName`, `PreparedAt`, `SubmittedAt`, `FailureReason`).

## Invariants

- `[CalculationIssuanceRecord.cs:CalculationIssuanceRecord]` — Captures minimal academic calculation snapshot and provenance without personal, health, or socioeconomic tabs; defaults `Status` to `CalculationIssuanceStatus.Prepared` (`"prepared"`) and `GradingSnapshotJson` to `"{}"`.
- `[CalculationIssuanceRecord.cs:CalculationIssuanceStatus]` — Implements four discrete lifecycle status states (`prepared`, `submitted`, `cancelled`, `failed`) across the print submission lifecycle.

## Side Effects

- None

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Domain.Tests/Pencil2.Domain.Tests.csproj`
