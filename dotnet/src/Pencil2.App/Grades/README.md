# Grades

## Overview

Manages academic score entry, grade sheet calculations, subject averages, teacher assignment corrections, and historical score audit workflows (`Pencil2.App.Grades`).

## Interface

- `[GradesViewModels.cs:GradeRowViewModel]` — `public sealed class GradeRowViewModel : ObservableObject` exposing student row fields (`Id`, `StudentCode`, `StudentName`, `Subject`, `Semester`, `Absence`, `Grade`, `IsDirty`, `HasParseError`) and `MarkClean()`.
- `[GradesViewModels.cs:GradeCorrectionEditorViewModel]` — `public sealed class GradeCorrectionEditorViewModel : PageViewModel` managing historical grade value / justified-absence correction edits.
- `[GradesViewModels.cs:GradesSheetsViewModel]` — `public sealed partial class GradesSheetsViewModel : PageViewModel, IPageActivation, IDisposable` managing paginated grade entry (`Filter`, `Rows`, `SaveCommand`, `LoadCommand`), historical grade correction (`BeginCorrectionCommand`, `CorrectionEditor`, `CanCorrect`), and historical teacher identity correction (`BeginTeacherCorrectionCommand`, `TeacherCorrectionEditor`, `CanCorrectTeacher`).
- `[GradesViewModels.cs:StudentResultRow]` — `public sealed class StudentResultRow` holding computed term/general averages, `Mention`, `Comment`, `PassingText`, `Metadata`, and `IsIncomplete`.
- `[GradesViewModels.cs:GradesResultsViewModel]` — `public sealed class GradesResultsViewModel : PageViewModel, IPageActivation` exposing `Results`, `SchoolYear`, `CycleCode`, `ClassName`, `ReferenceDate`, `ReferenceDateText`, `ReferenceDateSelection`, `ReferenceDateLabel`, `OfficialExportBlocked`, `ExportStatusLabel`, `StatusMessage`, and `ComputeCommand`.
- `[GradeTeacherCorrectionEditorViewModel.cs:GradeTeacherCorrectionEditorViewModel]` — `public sealed class GradeTeacherCorrectionEditorViewModel : PageViewModel` exposing `AvailableTeachers`, `SelectedTeacher`, `HasSelectedTeacher`, `WarningNotice`, `ConfirmCommand`, and `CancelCommand`.

## Invariants

- `[GradesViewModels.cs:GradesSheetsViewModel.LoadAsync]` — Prompts via `IMessageService.ConfirmAsync` before discarding unsaved dirty edits; evaluates `IAcademicWriteGuard` (`AcademicWriteIntent.ForGrade`) to set `IsReadOnly` and `CanSave`.
- `[GradesViewModels.cs:GradesSheetsViewModel.SaveAsync]` — Rejects saves when `IsReadOnly` or any dirty row has `HasParseError`; validates every dirty row via `GradeEntryValidation.Validate` before calling `GradeService.SaveManyAsync` so one invalid row prevents partial persistence.
- `[GradesSheetsViewModel.Correction.cs:GradesSheetsViewModel]` / `[GradesSheetsViewModel.TeacherCorrection.cs:GradesSheetsViewModel]` — Enables `CanCorrect` / `CanCorrectTeacher` only on read-only historical rows (`IsReadOnly && SelectedRow.Id > 0`) when `CorrectionEligibility.CanCorrectHistoricalYear` passes, `actor.CycleCode == Filter.CycleCode`, and `CorrectionStamp.SelectedYear == Filter.SchoolYear` (plus `AssignmentReviewService.IsManager` and `Capability.TeachersWrite` for teacher corrections); re-verifies captured context (`IsCurrent` / `IsCurrentTeacherCorrection`) and non-empty confirmation reason before executing `ConfirmedCorrection`.
- `[GradesViewModels.cs:GradesResultsViewModel.ComputeAsync]` — Resolves `CalculationReferenceDate` and `IStageRuleSetStore.GetForCalculationAsync`, computes `StudentAverages`, and sets `OfficialExportBlocked = true` whenever rules/policy are missing, `IsHistoricalDefault` is true, any student row is incomplete, or mention/comment lookup fails.

## Side Effects

- `[GradesViewModels.cs:GradesSheetsViewModel.SaveAsync]` — Persists dirty `GradeRecord` batches atomically via `GradeService.SaveManyAsync`.
- `[GradesSheetsViewModel.Correction.cs:GradesSheetsViewModel.ConfirmGradeCorrectionAsync]` / `[GradesSheetsViewModel.TeacherCorrection.cs:GradesSheetsViewModel.ConfirmGradeTeacherCorrectionAsync]` — Prompts for mandatory reason via `IMessageService.ConfirmAsync`, executes `GradeService.CorrectHistoricalGradeAsync` / `CorrectHistoricalGradeTeacherAsync` inside `ConfirmedCorrection`, and reloads the sheet.

## Subdirectories & Boundaries

- Views: [Views](./Views/README.md) — WPF user controls for grade sheets, results summaries, and teacher correction dialogs.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
