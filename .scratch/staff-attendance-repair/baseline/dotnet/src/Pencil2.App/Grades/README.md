# Grades

## Overview

Manages academic score entry, grade sheet calculations, subject averages, teacher assignment corrections, and historical score audit workflows (`Pencil2.App.Grades`).

## Interface

- `[GradesViewModels.cs:GradeRowViewModel]` — `public sealed class GradeRowViewModel : ObservableObject` exposing student scores, test marks, and computed averages.
- `[GradesViewModels.cs:GradeCorrectionEditorViewModel]` — `public sealed class GradeCorrectionEditorViewModel : PageViewModel`.
- `[GradesViewModels.cs:GradesSheetsViewModel]` — `public sealed partial class GradesSheetsViewModel : PageViewModel, IPageActivation, IDisposable` managing class score sheets, active subjects, and calculations.
- `[GradeTeacherCorrectionEditorViewModel.cs:GradeTeacherCorrectionEditorViewModel]` — `public sealed class GradeTeacherCorrectionEditorViewModel : PageViewModel` managing teacher correction overrides.

## Invariants

- `[GradesViewModels.cs:GradesSheetsViewModel.ActivateAsync]` — Loads subjects, students, and grading rules for the active cycle, calculating averages using configured subject weightings.
- `[GradesSheetsViewModel.Correction.cs:GradesSheetsViewModel]` — Enforces audit correction eligibility rules prior to altering historically sealed grades.

## Side Effects

- `[GradesViewModels.cs:GradesSheetsViewModel.SaveAsync]` — Persists updated grades and evaluation remarks to the database.
- `[GradesSheetsViewModel.Correction.cs:GradesSheetsViewModel]` — Logs audit correction entries via `ICorrectionStore`.

## Subdirectories & Boundaries

- Views: [Views](./Views/README.md) — WPF user controls for grade sheets, results summaries, and teacher correction dialogs.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
