# ImportCenter.Absences

## Overview

Monthly student absence import processing, validation, diff calculation, and persistence within the Import Center pipeline (`Pencil2.Application.ImportCenter.Absences`).

## Interface

- `[AbsenceDiff.cs:AbsenceChangeKind]` — `public enum AbsenceChangeKind` (`New`, `Changed`, `Unchanged`, `Cleared`, `SkippedBlank`).
- `[AbsenceDiff.cs:AbsenceChange]` — `public sealed record AbsenceChange` (`RowNumber`, `StudentCode`, `StudentName`, `Month`, `AbsenceType`, `OldDays`, `OldHours`, `NewDays`, `NewHours`, `Kind`).
- `[AbsenceDiff.cs:AbsenceDiff]` — `public sealed record AbsenceDiff` (`New`, `Changed`, `Unchanged`, `Cleared`, `SkippedBlank`, `Changes`, `TotalChanges`).
- `[AbsencesValidator.cs:AbsencesValidator]` — `public sealed class AbsencesValidator : IKindImportValidator` (`Kind`, `ValidateAsync`).
- `[AbsencesCommitter.cs:AbsencesCommitter]` — `public sealed class AbsencesCommitter : IKindImportCommitter` (`Kind`, `CommitAsync`).

## Invariants

- `[AbsencesValidator.cs:AbsencesValidator.ValidateAsync]` — Requires non-null `rows` and `context` (`ArgumentNullException.ThrowIfNull`). Rejects rows with empty student code (`ImportErrorCodes.UnknownStudent`), unregistered students (`ImportErrorCodes.UnknownStudent` or `ImportErrorCodes.ForeignCycle`), invalid months (`ImportErrorCodes.InvalidMonth`), duplicate student-month-type (`ImportErrorCodes.DuplicateStudentMonth`), non-negative/multiple-of-0.5 day numbers and non-negative hour numbers (`ImportErrorCodes.InvalidAbsenceNumber`), and values out of range (days 0..31, hours 0..300) (`ImportErrorCodes.AbsenceOutOfRange`). If `IAcademicWriteGuard` is present, refuses closed school year/month (`AcademicWriteGuardErrorCodes.YearClosed`).
- `[AbsencesValidator.cs:AbsencesValidator.EvaluateRosterGaps]` — Produces warnings for active students in the target section missing from import file (`ImportErrorCodes.RosterGap`), section mismatches (`ImportErrorCodes.SectionMismatch`), overwriting manual daily records (`ImportErrorCodes.ManualRowsOverwritten`), and differences with daily absence sums (`ImportErrorCodes.DayDetailDiffers`).
- `[AbsencesCommitter.cs:AbsencesCommitter.CommitAsync]` — Requires non-null `validRows`, `review`, and `context` (`ArgumentNullException.ThrowIfNull`). Skips cells rejected with `Field=month` during review, parses Latin digits with comma/dot normalization, treats zero days and hours as cleared records, and invokes `AbsenceService.ImportMonthlyAsync` within `IUnitOfWork.ExecuteAsync`.

## Side Effects

- `[AbsencesCommitter.cs:AbsencesCommitter.CommitCoreAsync]` — Writes monthly absence records to the database via `AbsenceService.ImportMonthlyAsync` inside `IUnitOfWork.ExecuteAsync`.
- `[AbsencesValidator.cs:AbsencesValidator.ValidateAsync]` — None (read-only queries to `IStudentRepository`, `IAbsenceRepository`, and optional `IAcademicWriteGuard`).

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
