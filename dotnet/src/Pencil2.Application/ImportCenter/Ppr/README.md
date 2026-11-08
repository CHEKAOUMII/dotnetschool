# ImportCenter.Ppr

## Overview

PPR (Numéro de Somme / Payroll Number) teacher registry import validation and commit processing, maintaining teacher master data, aliases, and ministry affiliations (`Pencil2.Application.ImportCenter.Ppr`).

## Interface

- `[PprTeachersCommitter.cs:PprTeachersCommitter]` — `public sealed class PprTeachersCommitter : IImportCommitter` (`Kind`, `CommitAsync`).
- `[PprTeachersValidator.cs:PprTeachersValidator]` — `public sealed class PprTeachersValidator : IKindImportValidator` (`Kind`, `ValidateAsync`).

## Invariants

- `[PprTeachersValidator.cs:PprTeachersValidator.ValidatePpr]` — Requires non-null `rows` and `context` (`ArgumentNullException.ThrowIfNull`). Validates PPR number format against `^[0-9]{5,9}$` (`ImportErrorCodes.PprInvalid`, `ImportErrorCodes.PprMissing`), and rejects duplicate PPRs within the file (`ImportErrorCodes.PprDuplicate`).
- `[PprTeachersValidator.cs:PprTeachersValidator.ValidateRow]` — Requires `full_name` or `full_name_fr` (`ImportErrorCodes.TeacherNameMissing`). Emits warnings for missing teachers previously recorded in the year (`ImportErrorCodes.MissingTeacherWarning`), unknown/non-institution cycles (`ImportErrorCodes.UnknownCycleWarning`), school code mismatches, and out-of-range dates.
- `[PprTeachersCommitter.cs:PprTeachersCommitter.CommitAsync]` — Requires `Capability.TeachersWrite` via `AccessPolicy.Require`, executing within `IUnitOfWork.ExecuteAsync`. Derives teacher scope using `MinistryFunctionClassifier.Classify`, seeds aliases for Arabic full name, French full name, reversed names ("last token first"), and previous names when renamed, skipping aliases owned by another teacher.

## Side Effects

- `[PprTeachersCommitter.cs:PprTeachersCommitter.CommitCoreAsync]` — Modifies teacher records via `ITeacherImportStore.AddAsync`/`UpdateAsync`, seeds teacher aliases via `ITeacherImportStore.UpsertAliasAsync`, and applies ministry affiliations via `AffiliationService.ApplyMinistryImportAsync` within `IUnitOfWork.ExecuteAsync`.
- `[PprTeachersValidator.cs:PprTeachersValidator.ValidateAsync]` — None (read-only queries to `ITeacherRepository` and `IAffiliationRepository`).

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
