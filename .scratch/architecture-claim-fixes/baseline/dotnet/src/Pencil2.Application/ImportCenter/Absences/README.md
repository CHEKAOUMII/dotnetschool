# ImportCenter.Absences

## Overview

Monthly student absence import processing, validation, diff calculation, and persistence within the Import Center pipeline (`Pencil2.Application.ImportCenter.Absences`).

## Interface

- `[AbsenceDiff.cs:AbsenceChangeKind]` — `public enum AbsenceChangeKind` (`New`, `Changed`, `Unchanged`, `Cleared`, `SkippedBlank`).
- `[AbsenceDiff.cs:AbsenceChange]` — `public sealed record AbsenceChange` (`RowNumber`, `StudentCode`, `StudentName`, `Month`, `AbsenceType`, `OldDays`, `OldHours`, `NewDays`, `NewHours`, `Kind`).
- `[AbsenceDiff.cs:AbsenceDiff]` — `public sealed record AbsenceDiff` (`New`, `Changed`, `Unchanged`, `Cleared`, `SkippedBlank`, `Changes`, `TotalChanges = New + Changed + Cleared`).
- `[AbsencesValidator.cs:AbsencesValidator]` — `public sealed class AbsencesValidator : IKindImportValidator` (`Kind => ImportKind.Absences`, `ValidateAsync` overloads).
- `[AbsencesCommitter.cs:AbsencesCommitter]` — `public sealed class AbsencesCommitter : IKindImportCommitter` (`Kind => ImportKind.Absences`, `CommitAsync` overloads).

## Invariants

- `[AbsencesValidator.cs:AbsencesValidator.EvaluateRow]` — Requires non-null `rows` and `context` (`ArgumentNullException.ThrowIfNull`). Rejects rows with blank normalized student code (`ImportErrorCodes.UnknownStudent`), unregistered students (`ImportErrorCodes.UnknownStudent` or `ImportErrorCodes.ForeignCycle`), invalid/missing months (`ImportErrorCodes.InvalidMonth`), duplicate `(studentCode, canonicalMonth, AbsenceType)` keys (`ImportErrorCodes.DuplicateStudentMonth`), invalid numbers (`ImportErrorCodes.InvalidAbsenceNumber`: non-finite, negative, or days not a 0.5 multiple), and out-of-range values (days 0..31, hours 0..300) (`ImportErrorCodes.AbsenceOutOfRange`). If `IAcademicWriteGuard` is present, refuses closed school year/month (`decision.Code ?? AcademicWriteGuardErrorCodes.YearClosed`).
- `[AbsencesValidator.cs:AbsencesValidator.BuildSummary]` — `canCommit` is `true` iff `diff.TotalChanges > 0 && acc.ValidRowCount > 0`. Evaluates warnings for active students in the target section missing from the import file (`ImportErrorCodes.RosterGap`), section mismatches (`ImportErrorCodes.SectionMismatch`), overwriting manual daily records (`ImportErrorCodes.ManualRowsOverwritten`), and differences with daily absence sums (`ImportErrorCodes.DayDetailDiffers`).
- `[AbsencesCommitter.cs:AbsencesCommitter.CommitCoreAsync]` — Requires non-null `validRows`, `review`, and `context` (`ArgumentNullException.ThrowIfNull`). Skips `(row.RowNumber, canonicalMonth)` pairs present in `review.Rejects`, parses Latin digits with comma/dot normalization, treats zero days and hours as cleared records (`IsCleared = true`), sets `ImportSaveState` (`NoneSaved`, `PartiallySaved`, `FullySaved`), and invokes `AbsenceService.ImportMonthlyAsync` within `IUnitOfWork.ExecuteAsync`.

## Side Effects

- `[AbsencesCommitter.cs:AbsencesCommitter.CommitCoreAsync]` — Queries `IAbsenceRepository.ListByYearAsync` and writes monthly absence records via `AbsenceService.ImportMonthlyAsync` inside `IUnitOfWork.ExecuteAsync`.
- `[AbsencesValidator.cs:AbsencesValidator.LoadLookupStateAsync]` — None (read-only queries to `IStudentRepository`, `IAbsenceRepository`, and optional `IAcademicWriteGuard`).

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
