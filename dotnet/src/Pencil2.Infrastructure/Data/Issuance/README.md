# Issuance

## Overview

Entity Framework Core configuration and immutability lifecycle guard for academic calculation issuance audit records (`Pencil2.Infrastructure.Data.Issuance`).

## Interface

- `[CalculationIssuanceConfiguration.cs:CalculationIssuanceConfiguration]` — `public sealed class CalculationIssuanceConfiguration : IEntityTypeConfiguration<CalculationIssuanceRecord>`.
- `[CalculationIssuanceGuard.cs:CalculationIssuanceGuard]` — `internal static class CalculationIssuanceGuard` exposing `ThrowIfBlocked(Pencil2DbContext db)`.

## Invariants

- `[CalculationIssuanceConfiguration.cs:CalculationIssuanceConfiguration.Configure]` — Maps table `calculation_issuances` with unique partial index on `IssuanceKey` (`WHERE deleted_at IS NULL`), composite partial index on `(student_code, document_school_year)`, audit redaction on `GradingSnapshotJson`, and concurrency tokens on `Status` and `UpdatedAt`.
- `[CalculationIssuanceGuard.cs:CalculationIssuanceGuard.ThrowIfBlocked]` — Prohibits deletion or setting `DeletedAt`; freezes submitted or terminal issuance records; restricts mutable properties in `Prepared` state to `Status`, `SubmittedAt`, `Destination`, `FailureReason`, and `UpdatedAt` transitioning exclusively to `Submitted`, `Cancelled`, or `Failed`, throwing `InvalidOperationException` otherwise.

## Side Effects

- None

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj`
