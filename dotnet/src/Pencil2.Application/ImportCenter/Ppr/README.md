# ImportCenter.Ppr

## Overview

PPR (Numéro de Somme / Payroll Number) teacher registry import validation and commit processing, maintaining teacher master data, aliases, and ministry affiliations (`Pencil2.Application.ImportCenter.Ppr`).

## Interface

- `[PprTeachersCommitter.cs:PprTeachersCommitter]` — `public sealed class PprTeachersCommitter : IImportCommitter` (`Kind`, `CommitAsync`).
- `[PprTeachersValidator.cs:PprTeachersValidator]` — `public sealed class PprTeachersValidator : IKindImportValidator` (`Kind`, `ValidateAsync`).
- `[PprCycleMap.cs:PprCycleMap]` — `public static class PprCycleMap` (`TryMap`, `Parse`, `ParseCandidates`): the single cycle-code map shared by the XML reader, validator, and committer. Ministry aliases (`2A`/`3A`/`00`/`10`/`collegial`/`qualifiant`/`primary` and canonical codes) normalize to canonical codes; unmapped tokens pass through at commit time so configured institution codes keep working, and stay diagnosable at preview time.
- `[PprTeacherSummary.cs:PprTeacherSummary]` — `public sealed record PprTeacherSummary` (`Destination`, `New`, `Changed`, `Unchanged`): PPR preview counts. Exposed to the preview through `ImportReviewReport.PprSummary`.
- `[PprTeacherNameResolver.cs:PprTeacherNameResolver]` — shared Arabic/French name fallback for validator preview and committer: a row needs either name; an absent Arabic source name never overwrites a stored Arabic name with the French fallback (the fallback only fills a new/missing name).

## Invariants

- `[PprTeachersValidator.cs:PprTeachersValidator.ValidatePpr]` — Requires non-null `rows` and `context` (`ArgumentNullException.ThrowIfNull`). Excludes soft-deleted teachers (`DeletedAt is null`), validates PPR number format against `^[0-9]{5,9}$` (`ImportErrorCodes.PprInvalid`, `ImportErrorCodes.PprMissing`), and rejects duplicate PPRs within the file (`ImportErrorCodes.PprDuplicate`).
- `[PprTeachersValidator.cs:PprTeachersValidator.ValidateRow]` — Rejects rows missing both `full_name` and `full_name_fr` (`ImportErrorCodes.TeacherNameMissing`). Change classification mirrors the committer's effective Arabic name, so an absent Arabic source name is not by itself a change. Institution cycle checks run once per distinct code per validation (mapped codes plus unmapped tokens, which may be configured institution codes); warnings cover empty/unknown cycles (`ImportErrorCodes.PprCycleEmpty`, `ImportErrorCodes.PprCycleUnknown`), known cycles outside the institution (`ImportErrorCodes.PprCycleNotInInstitution`), school code mismatches, and out-of-range dates; `CanCommit` is true iff `summary.ValidRows > 0`.
- `[PprTeachersCommitter.cs:PprTeachersCommitter.CommitAsync]` — Requires `Capability.TeachersWrite` via `AccessPolicy.Require`, executing within `IUnitOfWork.ExecuteAsync`. Preserves existing non-empty fields on merge, resolves the display name through `PprTeacherNameResolver`, sets `ScopeType` via `MinistryFunctionClassifier.Classify`, forces `Active = true` and `Source = "agent_xml"`, updates teachers only when `TeacherSnapshot.From` changes, seeds only aliases that are not already stored exactly (manual aliases untouched), caches institution-cycle answers for the whole commit, and calls `AffiliationService.ApplyMinistryImportAsync` only when the desired ministry set actually differs from the stored rows (manual rows win; an empty usable set never deactivates). The result counts each teacher once if its teacher row, aliases, or affiliations changed, reports `PartiallySaved` when rejects remain, and sets `IsNoOp` only for a change-free, reject-free commit of validated rows.

## Side Effects

- `[PprTeachersCommitter.cs:PprTeachersCommitter.CommitCoreAsync]` — Reads and modifies teacher records via `ITeacherImportStore.AddAsync`/`UpdateAsync`, seeds teacher aliases via `ITeacherImportStore.UpsertAliasAsync`, and applies ministry affiliations via `AffiliationService.ApplyMinistryImportAsync` within `IUnitOfWork.ExecuteAsync`.
- `[PprTeachersValidator.cs:PprTeachersValidator.ListStoredTeachers]` — None (read-only queries to `ITeacherRepository` and `IAffiliationRepository`).

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
