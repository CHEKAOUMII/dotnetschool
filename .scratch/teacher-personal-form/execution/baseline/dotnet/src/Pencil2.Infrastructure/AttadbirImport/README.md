# AttadbirImport

## Overview

Clean-room concept-level mapping and import service contracts for legacy Attadbir (.mdb) CSV exports (`Pencil2.Infrastructure.AttadbirImport`).

## Interface

- `[AttadbirImportService.cs:AttadbirConcept]` — `public enum AttadbirConcept` (`Students`, `Schooling`, `SubjectGrades`, `TeacherSchedule`, `CorrespondenceOut`, `CorrespondenceIn`).
- `[AttadbirImportService.cs:AttadbirConceptMap]` — `public sealed record AttadbirConceptMap(AttadbirConcept Concept, string TargetEntity, IReadOnlyDictionary<string, string> ColumnMap)`.
- `[AttadbirImportService.cs:AttadbirConceptMapping]` — `public static class AttadbirConceptMapping` exposing static `Maps`.
- `[AttadbirImportService.cs:AttadbirReconciliation]` — `public sealed record AttadbirReconciliation(IReadOnlyDictionary<AttadbirConcept, int> SourceCounts, IReadOnlyDictionary<AttadbirConcept, int> MappedCounts, IReadOnlyList<string> Rejects)`.
- `[AttadbirImportService.cs:IAttadbirImportService]` — `public interface IAttadbirImportService` exposing `ReconcileAsync(string, CancellationToken)` and `CommitAsync(string, bool, CancellationToken)`.

## Invariants

- `[AttadbirImportService.cs:AttadbirConceptMapping.Maps]` — Defines clean-room concept mapping from legacy French Access columns to target domain entities (`Student`, `Enrollment`, `Grade`, `TimetableEntry`, `Correspondence`).
- `[AttadbirImportService.cs:IAttadbirImportService]` — Defines the two-step reconcile-then-commit contract (`ReconcileAsync` followed by `CommitAsync(csvFolder, ownerSignedOff, ct)`); no runtime implementation exists in this directory (`None` runtime-enforced invariants).

## Side Effects

- None

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj`
