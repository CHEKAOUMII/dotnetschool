# Issuance

## Overview

Durable academic calculation issuance tracking, profile snapshot generation, SHA-256 fingerprinting, and audit evidence access control for printed documents (`Pencil2.Application.Issuance`).

## Interface

- `[AcademicGradingSnapshot.cs:AcademicGradingSnapshot]` — `public sealed record AcademicGradingSnapshot` capturing calculation state (`FromProfile`, `ComputeFingerprint`, `ToJson`).
- `[ICalculationIssuanceStore.cs:ICalculationIssuanceStore]` — `public interface ICalculationIssuanceStore` (`PrepareAsync`, `MarkSubmittedAsync`, `MarkCancelledAsync`, `MarkFailedAsync`, `GetByIdAsync`, `GetByKeyAsync`, `AuthorizedGetByIdAsync`, `AuthorizedGetByKeyAsync`, `ListByStudentAsync`, `AuthorizedListByStudentAsync`).
- `[IssuanceEntitlement.cs:IssuanceEntitlement]` — `public static class IssuanceEntitlement` evaluating actor authorization (`RequireRead`, `RequireWrite`).

## Invariants

- `[IssuanceEntitlement.cs:IssuanceEntitlement.RequireRead]` — Requires an authenticated actor holding `Capability.PageView("student-profile-prototype")` with matching session cycle scope.
- `[IssuanceEntitlement.cs:IssuanceEntitlement.RequireWrite]` — Enforces actor cycle matching `recordCycleCode` and verified profile page capability; rejects unauthenticated callers.
- `[AcademicGradingSnapshot.cs:AcademicGradingSnapshot.FromProfile]` — Sanitizes snapshot payloads by omitting all sensitive medical, socioeconomic, and contact information, preserving only immutable academic evaluation fields and deterministic calculations.

## Side Effects

- `[ICalculationIssuanceStore.cs:ICalculationIssuanceStore]` — Creates and mutates calculation issuance tracking records, print statuses, and failure diagnostics in persistent storage.
- `[AcademicGradingSnapshot.cs:AcademicGradingSnapshot]`, `[IssuanceEntitlement.cs:IssuanceEntitlement]` — None (pure model creation and authorization validation).

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
