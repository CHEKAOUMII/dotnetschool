# Correspondence

## Overview

Manages incoming and outgoing administrative letters, notices, and correspondence documentation associated with student records and school years (`Pencil2.App.Correspondence`).

## Interface

- `[CorrespondenceViewModel.cs:CorrespondenceViewModel]` — `public sealed class CorrespondenceViewModel : PageViewModel, IPageActivation` exposing `SchoolYear`, `Letters`, `IsEmpty`, `StatusMessage`, `RefreshCommand`, `SaveCommand`, and `MarkPrintedCommand`.

## Invariants

- `[CorrespondenceViewModel.cs:CorrespondenceViewModel.ActivateAsync]` — Validates active school year from `ISchoolYearProvider`; aborts list loading if school year is unspecified.
- `[CorrespondenceViewModel.cs:CorrespondenceViewModel.SaveAsync]` — Stamps outgoing letter entities with the active session school year before persisting.

## Side Effects

- `[CorrespondenceViewModel.cs:CorrespondenceViewModel.SaveAsync]` — Writes correspondence records to the database.
- `[CorrespondenceViewModel.cs:CorrespondenceViewModel.MarkPrintedAsync]` — Updates printed timestamp flags in the database.

## Subdirectories & Boundaries

- Views: [Views](./Views/README.md) — WPF user control view for displaying and composing correspondence.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
