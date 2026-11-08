# ImportCenter

## Overview

Central orchestrator for data import pipelines, supporting drag-and-drop file ingestion for Massar exports, student rosters, absences, grades, and FET timetable XML files (`Pencil2.App.ImportCenter`).

## Interface

- `[ImportCenterViewModel.cs:ImportCenterViewModel]` — `public sealed partial class ImportCenterViewModel : PageViewModel, IPageActivation` orchestrating import cards, active batches, and file drop handling.
- `[ImportTypeCardViewModel.cs:ImportCardStatus]` — `public enum ImportCardStatus` (`Ready`, `Importing`, `Done`, `Failed`).
- `[ImportTypeCardViewModel.cs:ImportTypeCardViewModel]` — `public sealed class ImportTypeCardViewModel : ObservableObject`.
- `[ImportBatchPlanner.cs:BatchDestination]` — `public sealed record BatchDestination(string SchoolYear, string CycleCode)`.
- `[ImportBatchPlanner.cs:ImportBatchPlanner]` — `public static class ImportBatchPlanner` exposing batch plan resolution.
- `[AbsenceBatchItem.cs:AbsenceBatchStatus]` — `public enum AbsenceBatchStatus`.
- `[AbsenceBatchItem.cs:AbsenceBatchItem]` — `public sealed class AbsenceBatchItem : ObservableObject`.
- `[BatchFileItem.cs:BatchFileStatus]` — `public enum BatchFileStatus`.
- `[BatchFileItem.cs:BatchFileItem]` — `public sealed class BatchFileItem : ObservableObject`.
- `[BatchGroupItem.cs:BatchGroupItem]` — `public sealed class BatchGroupItem : ObservableObject`.
- `[DepartedStudentItem.cs:DepartedStudentItem]` — `public sealed class DepartedStudentItem : ObservableObject`.
- `[RecentImportItem.cs:RecentImportItem]` — `public sealed class RecentImportItem : ObservableObject`.

## Invariants

- `[ImportCenterViewModel.cs:ImportCenterViewModel.HandleFileDrop]` — Validates dropped file extensions and headers against expected formats before staging batch items.
- `[ImportCenterViewModel.cs:ImportCenterViewModel.ActivateAsync]` — Polls `ImportResumeSlot` to resume deferred file imports across destination switches.
- `[ImportBatchPlanner.cs:ImportBatchPlanner.Plan]` — Enforces that destination school year and stage cycle are designated prior to executing batch ingestion.

## Side Effects

- `[ImportCenterViewModel.Batch.cs:ImportCenterViewModel]` — Reads import files from disk and writes ingested entities to SQLite.
- `[ImportCenterViewModel.cs:ImportCenterViewModel]` — Clears consumed handoff tokens from `ImportResumeSlot`.

## Subdirectories & Boundaries

- Views: [Views](./Views/README.md) — WPF user control view displaying import cards, drop zones, and batch progression status.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
