# ImportCenter

## Overview

Central orchestrator for data import pipelines, supporting drag-and-drop and folder ingestion for Massar student rosters, PPR teachers, FET timetables, NotesCC grade batches, Massar absence batches, and student statuses (`Pencil2.App.ImportCenter`).

## Interface

- `[ImportCenterViewModel.cs:ImportCenterViewModel]` — `public sealed partial class ImportCenterViewModel : PageViewModel, IPageActivation` managing import type cards, single-file preview/commit (`PreviewAsync`, `CommitAsync`), file drops (`HandleFileDrop`), departed-student review, recent audit history and grade-batch undo, and CSV/clipboard reject reporting.
- `[ImportCenterViewModel.Batch.cs:ImportCenterViewModel]` — Grades batch partial exposing `BatchFiles`, `OtherBatchGroups`, `ActiveBatchGroup`, `SelectedBatchFile`, `LoadFilesCommand`, `ChooseFolderCommand`, `CommitAllCommand`, `SwitchToGroupCommand`, `CancelBatchCommand`, `ChangesConfirmed`, `CanCommitBatch`, and `Dispose`.
- `[ImportCenterViewModel.AbsencesBatch.cs:ImportCenterViewModel]` — Absences batch partial exposing `AbsenceBatchFiles`, `SelectedAbsenceBatchFile`, `PendingAbsenceBatchPaths`, `LoadAbsencesBatchCommand`, `CommitAllAbsencesCommand`, `CancelAbsenceBatchCommand`, `ClearAbsenceBatchCommand`, `LoadAbsencesBatchAsync`, `CommitAllAbsencesAsync`, and `ClearAbsenceBatch`.
- `[ImportCenterViewModel.Fet.cs:ImportCenterViewModel]` — FET 3-step mapping partial exposing `FetSubjectMappings`, `UnmatchedSubjectMappings`, `MatchedSubjectMappings`, `FetMappings`, `FetSectionMappings`, `MappingStep`, `IsMappingPanelVisible`, `IsFetTimetableLoaded`, `TotalUnresolvedCount`, `IsHistoricalYear`, `IsFutureYear`, `CanCorrectMappings`, `SaveSubjectMappingsCommand`, `SaveMappingsCommand`, `SaveSectionMappingsCommand`, `ReviewMappingsCommand`, `SkipMappingsCommand`, and step navigation commands.
- `[ImportCenterViewModel.Fet.cs:FetSubjectMappingItem]` — `public sealed class FetSubjectMappingItem : ObservableObject` (with `[ImportCenterViewModel.Fet.cs:FetSubjectCatalogOptionItem]` record).
- `[ImportCenterViewModel.Fet.cs:FetTeacherMappingItem]` — `public sealed class FetTeacherMappingItem : ObservableObject` (with `[ImportCenterViewModel.Fet.cs:FetTeacherCandidateOption]` record).
- `[ImportCenterViewModel.Fet.cs:FetSectionMappingItem]` — `public sealed class FetSectionMappingItem : ObservableObject` (with `[ImportCenterViewModel.Fet.cs:FetSectionOptionItem]` record).
- `[ImportTypeCardViewModel.cs:ImportCardStatus]` — `public enum ImportCardStatus` (`NotImported`, `Imported`, `NeedsAttention`).
- `[ImportTypeCardViewModel.cs:ImportTypeCardViewModel]` — `public sealed class ImportTypeCardViewModel : ObservableObject`.
- `[ImportBatchPlanner.cs:BatchDestination]` — `public sealed record BatchDestination(string GroupKey, string SchoolYear, string CycleCode, string CycleLabelAr, bool IsKnownCycle)`.
- `[ImportBatchPlanner.cs:ImportBatchPlanner]` — `public static class ImportBatchPlanner` exposing `FilterPaths`, `CollectFolder`, `ResolveTimestamp`, `ResolveDestination`, `AssignDestination`, `BuildDestination`, `DuplicateKey`, `MarkDuplicates`, `BuildGroups`, and `SameSchoolYear`.
- `[AbsenceBatchItem.cs:AbsenceBatchStatus]` — `public enum AbsenceBatchStatus` (`Pending`, `Ready`, `Blocked`, `Duplicate`, `Committed`, `Failed`, `Skipped`).
- `[AbsenceBatchItem.cs:AbsenceBatchItem]` — `public sealed class AbsenceBatchItem : ObservableObject`.
- `[BatchFileItem.cs:BatchFileStatus]` — `public enum BatchFileStatus` (`Pending`, `Ready`, `Blocked`, `Duplicate`, `Committed`, `Failed`).
- `[BatchFileItem.cs:BatchFileItem]` — `public sealed class BatchFileItem : ObservableObject`.
- `[BatchGroupItem.cs:BatchGroupItem]` — `public sealed class BatchGroupItem : ObservableObject`.
- `[DepartedStudentItem.cs:DepartedStudentItem]` — `public sealed class DepartedStudentItem : ObservableObject`.
- `[RecentImportItem.cs:RecentImportItem]` — `public sealed class RecentImportItem`.

## Invariants

- `[ImportCenterViewModel.cs:ImportCenterViewModel.ActivateAsync]` — Clears `ImportResumeSlot` (`_resumeSlot?.Clear()`) and runs `RefreshStateAsync`, which builds destination `Context` fail-closed on missing school year/cycle or identity error, disables all cards when context is unavailable, invalidates pending preview stages if year/cycle/actor changed, keeps dependent cards (`Grades`, `Absences`, `StudentStatus`) disabled while `Students == 0`, disables `Orientation` and any card lacking a registered committer, and disables writes without `Capability.ImportWrite` (`CanWrite`).
- `[ImportCenterViewModel.cs:ImportCenterViewModel]` — Both single-file (`CanCommitCore`) and batch (`CanCommitBatchCore`) commits enforce `CanWrite`, valid `Review?.CanCommit`, `ChangesConfirmed` whenever `RequiresChangeConfirmation` is true (`Changed > 0`, `ReplacesExisting`, or `InstitutionCodeMismatch`), and `AcknowledgeStaleFile` whenever `IsStaleFileWarningVisible` (`STALE_FILE`) is active.
- `[ImportBatchPlanner.cs:ImportBatchPlanner]` — `FilterPaths` admits only `.xlsx` files, ignores `~$` lock files, and deduplicates paths case-insensitively; `MarkDuplicates` groups by `(school, year, class, subject, semester)` and marks all but the newest file (by `Timestamp` from `ddMMyyyyHHmmss` filename suffix or last-write time, tie-broken by `Path`) as `BatchFileStatus.Duplicate`.
- `[ImportCenterViewModel.AbsencesBatch.cs:ImportCenterViewModel.ApplyAbsencesDeduplication]` — Groups absence batch items by `(ClassName, Month)` and marks older duplicates (by `ModifiedTimeUtc`, `Path`) as `AbsenceBatchStatus.Skipped` with null `StageToken`.
- `[ImportCenterViewModel.Fet.cs:ImportCenterViewModel]` — Prevents saving FET teacher mappings with duplicate teacher selections (`HasDuplicateTeacherSelection`) or in future years (`IsFutureYear`); historical FET teacher/section updates require `IsHistoricalYear`, `CanCorrectMappings` (`YearReopen` + `ImportWrite`), explicit user confirmation with a non-empty reason via `IMessageService.ConfirmAsync`, and execution through `CorrectionExecution.Prepare`/`ConfirmedCorrection.ExecuteAsync`.

## Side Effects

- `[ImportCenterViewModel.cs:ImportCenterViewModel]` — Previews, stages, commits, and discards files via `ImportPipeline`; clears student year data (`IStudentYearClear.DeleteByYearAsync`), updates departed students (`IStudentRepository.UpdateStatusBulkAsync`), undoes latest grade batches (`IGradeImportUndo.UndoLatestAsync`), reads audit history (`IAuditReader.ListAsync`), writes CSV reject reports (`File.WriteAllText`), copies summaries to `Clipboard`, and displays toasts/prompts via `IUserPrompts`.
- `[ImportCenterViewModel.Batch.cs:ImportCenterViewModel]` — Commits each ready NotesCC batch item sequentially via `ImportPipeline.CommitAsync` and manages `ImportResumeSlot` / `IDestinationSwitcher` if group switching is invoked.
- `[ImportCenterViewModel.AbsencesBatch.cs:ImportCenterViewModel]` — Previews and commits multi-file absence batches sequentially via `ImportPipeline.PreviewWithRowsAsync` and `ImportPipeline.CommitAsync`.
- `[ImportCenterViewModel.Fet.cs:ImportCenterViewModel]` — Saves or historically corrects FET mappings through `FetSubjectMappingService`, `FetTeacherMappingService`, and `FetSectionMappingService`, and deletes/audits cleared FET timetables via `ITimetableDataStore.DeleteAsync` and `IImportLifecycleAuditSink.RecordFetTimetableClearedAsync`.

## Subdirectories & Boundaries

- Views: [Views](./Views/README.md) — WPF user control view displaying import cards, drop zones, and batch progression status.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
