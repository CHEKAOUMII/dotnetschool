# Correspondence

## Overview

Manages incoming and outgoing administrative letters, notices, and correspondence documentation associated with student records and school years (`Pencil2.App.Correspondence`).

## Interface

- `[CorrespondenceViewModel.cs:CorrespondenceViewModel]` — `public sealed class CorrespondenceViewModel : PageViewModel, IPageActivation` exposing `SchoolYear`, `Candidates`, `Letters`, `IsEmpty`, `IsReadOnly`, `ReadOnlyReason`, `StatusMessage`, `RefreshCommand`, `SaveCommand`, `MarkPrintedCommand`, `PreviewCommand`, `PrintCommand`, and `ClearFiltersCommand`.
- `[AbsenceCorrespondenceModels.cs:AbsenteeCandidateRow]` — `public sealed class AbsenteeCandidateRow : ObservableObject` representing threshold-filtered candidates and selection state.
- `[Documents/AbsenceCorrespondenceDocument.cs:AbsenceCorrespondencePdfDocument]` & `[Documents/AbsenceCorrespondenceDocument.cs:AbsenceCorrespondenceFlowDocumentBuilder]` — Branded PDF and FlowDocument builders for individual and batch absentee letters.

## Invariants

- `[CorrespondenceViewModel.cs:CorrespondenceViewModel.ActivateAsync]` — Validates active school year from `ISchoolYearProvider`; aborts list loading if school year is unspecified.
- `[CorrespondenceViewModel.cs:CorrespondenceViewModel.SaveAsync]` — Stamps outgoing letter entities with the active session school year before persisting.
- `[CorrespondenceViewModel.cs:CorrespondenceViewModel.UpdateReadOnlyState]` — Evaluates `IAcademicWriteGuard` (`Capability.CorrespondenceWrite`) for `SchoolYear` and disables write commands (`PrintCommand`, `SaveCommand`, `MarkPrintedCommand`) on read-only/historical years while keeping `PreviewCommand` enabled.

## Side Effects

- `[CorrespondenceViewModel.cs:CorrespondenceViewModel.SaveAsync]` — Writes correspondence records to the database.
- `[CorrespondenceViewModel.cs:CorrespondenceViewModel.MarkPrintedAsync]` — Updates printed timestamp flags in the database.

## Subdirectories & Boundaries

- Views: [Views](./Views/README.md) — WPF user control view for displaying and composing correspondence.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
