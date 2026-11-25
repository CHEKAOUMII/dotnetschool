# ImportCenter.Ppr

## Overview

PPR (Numéro de Somme / Payroll Number) teacher registry import validation and commit processing, maintaining teacher master data, aliases, and ministry affiliations (`Pencil2.Application.ImportCenter.Ppr`).

## Interface

- `[PprTeachersCommitter.cs:PprTeachersCommitter]` — `public sealed class PprTeachersCommitter : IImportCommitter` (`Kind`, `CommitAsync`).
- `[PprTeachersValidator.cs:PprTeachersValidator]` — `public sealed class PprTeachersValidator : IKindImportValidator` (`Kind`, `ValidateAsync`).

## Invariants

- `[PprTeachersValidator.cs:PprTeachersValidator.ValidatePpr]` — Requires non-null `rows` and `context` (`ArgumentNullException.ThrowIfNull`). Excludes soft-deleted teachers (`DeletedAt is null`), validates PPR number format against `^[0-9]{5,9}$` (`ImportErrorCodes.PprInvalid`, `ImportErrorCodes.PprMissing`), and rejects duplicate PPRs within the file (`ImportErrorCodes.PprDuplicate`).
- `[PprTeachersValidator.cs:PprTeachersValidator.ValidateRow]` — Rejects rows missing both `full_name` and `full_name_fr` (`ImportErrorCodes.TeacherNameMissing`). Emits warnings for missing teachers previously recorded via `SourceMinistryFile` (`ImportErrorCodes.MissingTeacherWarning`), unknown/non-institution cycles (`ImportErrorCodes.UnknownCycleWarning`), school code mismatches, and out-of-range dates; `CanCommit` is true iff `summary.ValidRows > 0`.
- `[PprTeachersCommitter.cs:PprTeachersCommitter.CommitAsync]` — Requires `Capability.TeachersWrite` via `AccessPolicy.Require`, executing within `IUnitOfWork.ExecuteAsync`. Preserves existing non-empty fields on merge, sets `ScopeType` via `MinistryFunctionClassifier.Classify`, forces `Active = true` and `Source = "agent_xml"`, updates teachers only when `TeacherSnapshot.From` changes, seeds non-conflicting aliases, and skips ministry affiliation import when no requested cycle is an institution cycle.

## Side Effects

- `[PprTeachersCommitter.cs:PprTeachersCommitter.CommitCoreAsync]` — Reads and modifies teacher records via `ITeacherImportStore.AddAsync`/`UpdateAsync`, seeds teacher aliases via `ITeacherImportStore.UpsertAliasAsync`, and applies ministry affiliations via `AffiliationService.ApplyMinistryImportAsync` within `IUnitOfWork.ExecuteAsync`.
- `[PprTeachersValidator.cs:PprTeachersValidator.ListStoredTeachers]` — None (read-only queries to `ITeacherRepository` and `IAffiliationRepository`).

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
