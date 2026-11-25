# ImportCenter

## Overview

Centralized data import pipeline orchestrator, handling template matching, file preflight checks, staging, multi-source validation, transactional committing, batch history ledgers, and grade import rollbacks (`Pencil2.Application.ImportCenter`).

## Subdirectories & Boundaries

- Absences: [Absences/README.md](./Absences/README.md) - Monthly student absence import review, validation, diff calculation, and persistence.
- Fet: [Fet/README.md](./Fet/README.md) - FET timetable import processing, section and teacher mapping with Arabic similarity matching.
- Ministry: [Ministry/README.md](./Ministry/README.md) - Official ministry reference catalogs and French-to-Arabic label translations.
- NotesCc: [NotesCc/README.md](./NotesCc/README.md) - Massar continuous assessment workbook metadata parsing and marker extraction.
- Ppr: [Ppr/README.md](./Ppr/README.md) - PPR teacher registry import validation, aliases seeding, and ministry affiliations.

## Interface

- `[ImportPipeline.cs:ImportPipeline]` — `public sealed class ImportPipeline` coordinating preview, staging, and commit lifecycle (`PreviewAsync`, `PreviewWithRowsAsync`, `CommitAsync`, `DiscardStage`, `InvalidatePendingStages`, `ImportKind`, `ImportContext`, `ImportPreview`, `ImportRow`, `RowReject`, `ImportReviewReport`, `ImportCommitResult`, `IImportReader`, `ImportReadResult`, `IKindImportReader`, `IImportValidator`, `IKindImportValidator`, `IImportCommitter`, `IKindImportCommitter`, `ImportTemplateException`, `ImportReadException`, `ImportCommitException`).
- `[ImportPreflight.cs:ImportPreflight]` — File preflight validation (`Evaluate`, `Decide`, `CycleLabelAr`, `DetectCycleFromLevelLabel`, `PreflightDecision`, `PreflightCheck`, `PreflightResult`).
- `[ImportStageStore.cs:ImportStageStore]` — Thread-safe staging cache for parsed files (`Register`, `Claim`, `Discard`, `InvalidatePending`, `Complete`, `Release`, `ImportStageToken`, `ImportStageStatus`, `ImportStage`).
- `[MassarTemplateMatcher.cs:MassarTemplateMatcher]` — Template identification engine (`GetStudentTemplate`, `GetTemplate`, `FindHeaderRow`, `MapHeaderPositions`, `ExtractMetadata`, `TemplateDefinition`, `TemplatesCatalog`, `HeaderBinding`, `SheetMetadata`, `ParsedSheetResult`).
- `[GradesValidator.cs:GradesValidator]` & `[GradesCommitter.cs:GradesCommitter]` — Grade import processing (`[GradeDiff.cs:GradeDiff]`, `[GradeDiff.cs:GradeChange]`).
- `[GradeImportUndoService.cs:GradeImportUndoService]` — `public sealed class GradeImportUndoService : IGradeImportUndo` (`UndoLatestAsync`, `ListUndoableAsync`, `GradeUndoResult`, `[IGradeImportStore.cs:IGradeImportStore]`, `GradeRestoreRow`).
- `[StudentsValidator.cs:StudentsValidator]` & `[StudentsCommitter.cs:StudentsCommitter]` — Roster import processing.
- `[StudentStatusValidator.cs:StudentStatusValidator]` & `[StudentStatusValidator.cs:StudentStatusCommitter]` — Status import processing (`StudentStatusMapping`).
- `[DepartedStudentsDetector.cs:DepartedStudentsDetector]` (`Find`) & `[DestinationSwitch.cs:DestinationSwitch]`.
- `[ImportBatchHistoryService.cs:ImportBatchHistoryService]` — Batch ledger query service (`ListAsync`, `GetAsync`, `[IImportBatchHistoryReader.cs:IImportBatchHistoryReader]`, `[IImportBatchStore.cs:IImportBatchStore]`, `[ImportBatchCompletion.cs:ImportBatchCompletion]`, `[ImportBatchOutcomes.cs:ImportBatchOutcomes]`, `[ImportBatchSummary.cs:ImportBatchSummary]`).
- `[ImportAudit.cs:IImportAuditSink]`, `[ImportAudit.cs:IImportLifecycleAuditSink]`, `[ImportAudit.cs:AbsenceImportSummary]`.
- `[ImportNormalizer.cs:ImportNormalizer]` — String, Arabic-folding, digit, date, and strict number normalization utilities.
- `[ITimetableDataStore.cs:ITimetableDataStore]` — Timetable persistence port for imported schedules.
- `[ImportErrorCodes.cs:ImportErrorCodes]` (`ImportSaveState`, `ImportFailure`) & `[ImportValidationException.cs:ImportValidationException]`.

## Invariants

- `[ImportPipeline.cs:ImportPipeline]` — Requires `IUnitOfWork` whenever `IImportAuditSink` or `IImportBatchStore` is supplied; binds `CycleCode` and `ActorUserId` from `IActorProvider`, enforces `Capability.ImportWrite` and `IAcademicWriteGuard` on preview/commit, verifies source (and companion) SHA-256 hashes before/after reading and at commit, re-runs validation inside the commit unit (filtering only row-scope rejects where `RowNumber > 0 && Field is null`), and rolls back refused commits.
- `[ImportPreflight.cs:ImportPreflight.Evaluate]` — Blocks immediately on missing `SchoolYear`/`CycleCode` (`DestinationContextUnavailable`); delegates NotesCC files (`NotesCcMetadata.IsNotesCc`) to `EvaluateNotesCc` (where `O5`, `D13`, `C5`, and row-15 markers are authoritative).
- `[ImportStageStore.cs:ImportStageStore]` — Synchronizes via `_gate`; `Claim` admits only `Pending` stages with matching `_contextRevision` and `ExpiresAtUtc > now` (30-minute default lifetime); `InvalidatePending` increments `_contextRevision` and clears pending tokens.
- `[GradeImportUndoService.cs:GradeImportUndoService.UndoLatestAsync]` — Requires `Capability.GradesWrite` via `IAcademicWriteGuard`, verifies the batch is the latest open batch (`GetLatestOpenBatchAsync`) in scope, and rejects the entire undo (`GradeUndoConflict`) if any `GradeImportChange` mismatches current `GradeRecord` values.
- `[IImportBatchStore.cs:IImportBatchStore]` & `[ImportBatchHistoryService.cs:ImportBatchHistoryService]` — `CreateStartedAsync` must run outside an ambient data transaction and `CompleteAsync` enforces valid terminal outcomes; history reads enforce `Capability.ImportWrite`, actor/year/cycle scoping, and strip unknown-context records.

## Side Effects

- `[ImportPipeline.cs:ImportPipeline]` and committers — Reads source/companion files on disk for hashing/parsing, manages `ImportStageStore` tokens, creates and completes `IImportBatchStore` ledger rows, commits domain entities inside `IUnitOfWork.ExecuteAsync`, and emits `IImportAuditSink.RecordCommittedAsync` when `SaveState != ImportSaveState.NoneSaved`.
- `[GradeImportUndoService.cs:GradeImportUndoService]` — Deletes/restores modified grade records and marks batches undone in `IGradeImportStore` inside `IUnitOfWork.ExecuteAsync`.
- `[MassarTemplateMatcher.cs:MassarTemplateMatcher.LoadCatalog]` — Lazily reads embedded resource `massar-templates.json` on first `Catalog` access.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
