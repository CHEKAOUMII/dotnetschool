# Issuance

## Overview

Durable academic calculation issuance tracking, profile snapshot generation, SHA-256 fingerprinting, and audit evidence access control for printed documents (`Pencil2.Application.Issuance`).

## Interface

- `[AcademicGradingSnapshot.cs:AcademicGradingSnapshot]` — `public sealed record AcademicGradingSnapshot` capturing calculation state (`FromProfile`, `SerializeAndHash`, `Deserialize`, `ValidateHeaderConsistency`).
- `[ICalculationIssuanceStore.cs:ICalculationIssuanceStore]` — `public interface ICalculationIssuanceStore` (`PrepareAsync`, `MarkSubmittedAsync`, `MarkCancelledAsync`, `MarkFailedAsync`, `GetByIdAsync`, `GetByKeyAsync`, `AuthorizedGetByIdAsync`, `AuthorizedGetByKeyAsync`, `ListByStudentAsync`, `AuthorizedListByStudentAsync`, `AuthorizedPrepareAsync`, `AuthorizedMarkSubmittedAsync`, `AuthorizedMarkCancelledAsync`, `AuthorizedMarkFailedAsync`).
- `[IssuanceEntitlement.cs:IssuanceEntitlement]` — `public static class IssuanceEntitlement` evaluating actor authorization (`RequireRead`, `RequireWrite`).

## Invariants

- `[IssuanceEntitlement.cs:IssuanceEntitlement.RequireRead]` — Requires a non-null actor holding `Capability.PageView("student-profile-prototype")` with matching session cycle scope when `expectedCycleCode` is provided.
- `[IssuanceEntitlement.cs:IssuanceEntitlement.RequireWrite]` — Requires non-null actor, non-whitespace `recordCycleCode`, `Capability.PageView("student-profile-prototype")`, and exact `Ordinal` match between actor cycle and `recordCycleCode.Trim()`.
- `[AcademicGradingSnapshot.cs:AcademicGradingSnapshot.FromProfile]` — Sanitizes snapshot payloads to immutable academic evaluation fields and sorted `SubjectAverages` (`StringComparer.Ordinal`), omits medical/socioeconomic/contact data, and defaults `Incomplete`/`OfficialExportBlocked`/`IsProvisional` to `true` when `profile.Averages` is null (unless `blank` is true).
- `[ICalculationIssuanceStore.cs:ICalculationIssuanceStore]` — Default interface implementations for `AuthorizedPrepareAsync` and `AuthorizedMark*Async` forward directly to `PrepareAsync`/`Mark*Async` unless overridden by a store implementation.

## Side Effects

- `[ICalculationIssuanceStore.cs:ICalculationIssuanceStore]` — Creates and mutates calculation issuance tracking records, print statuses, and failure diagnostics in persistent storage.
- `[AcademicGradingSnapshot.cs:AcademicGradingSnapshot]`, `[IssuanceEntitlement.cs:IssuanceEntitlement]` — None (pure model creation and authorization validation).

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
