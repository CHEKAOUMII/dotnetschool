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

- `[ImportPipeline.cs:ImportPipeline]` — `public sealed class ImportPipeline` coordinating the preview, staging, and commit lifecycle (`PreviewAsync`, `CommitAsync`, `DiscardStage`, `InvalidatePendingStages`, `ImportKind`, `ImportContext`, `ImportPreview`, `ImportRow`, `RowReject`, `ImportReviewReport`, `ImportCommitResult`, `IImportReader`, `ImportReadResult`, `IKindImportReader`, `IImportValidator`, `IKindImportValidator`, `IImportCommitter`, `IKindImportCommitter`, `ImportTemplateException`, `ImportReadException`, `ImportCommitException`). `PreviewAsync` is the single preview entry point: `ImportPreview` exposes only a typed `Review`, a structured `Failure`, and an optional opaque `Token`; validated raw rows stay inside `ImportStageStore`. Kind-specific data is carried through typed summaries (`FetSummary`, `AbsenceDiff`, and `StudentCoverage`), and `StudentCoverage` is preserved from `ImportReviewReport` onto `ImportCommitResult`.
- `[ImportPreflight.cs:ImportPreflight]` — File preflight validation (`Evaluate`, `Decide`, `CycleLabelAr`, `DetectCycleFromLevelLabel`, `PreflightDecision`, `PreflightCheck`, `PreflightResult`).
- `[ImportStageStore.cs:ImportStageStore]` — Thread-safe, aggregate-bounded staging cache for parsed files (`TryRegister`, `Register`, `Claim`, `Discard`, `InvalidatePending`, `Complete`, `Release`, `GetUsage`, `ImportStageToken`, `ImportStageStatus`, `ImportStage`, `ImportStageBudgetOptions`, `ImportStageUsage`). The pipeline uses `TryRegister` to receive an error code when capacity is exhausted. The original `Register` method throws on capacity exhaustion.
- `[MassarTemplateMatcher.cs:MassarTemplateMatcher]` — Template identification engine (`GetStudentTemplate`, `GetTemplate`, `FindHeaderRow`, `MapHeaderPositions`, `ExtractMetadata`, `TemplateDefinition`, `TemplatesCatalog`, `HeaderBinding`, `SheetMetadata`, `ParsedSheetResult`).
- `[GradesValidator.cs:GradesValidator]` & `[GradesCommitter.cs:GradesCommitter]` — Grade import processing (`[GradeDiff.cs:GradeDiff]`, `[GradeDiff.cs:GradeChange]`).
- `[GradeImportUndoService.cs:GradeImportUndoService]` — `public sealed class GradeImportUndoService : IGradeImportUndo` (`UndoLatestAsync`, `ListUndoableAsync`, `GradeUndoResult`, `[IGradeImportStore.cs:IGradeImportStore]`, `GradeRestoreRow`).
- `[StudentsValidator.cs:StudentsValidator]` & `[StudentsCommitter.cs:StudentsCommitter]` — Roster import processing.
- `[StudentStatusValidator.cs:StudentStatusValidator]` & `[StudentStatusValidator.cs:StudentStatusCommitter]` — Status import processing (`StudentStatusMapping`).
- `[DepartedStudentsDetector.cs:DepartedStudentsDetector]` (`StudentRosterCoverage`, `ExtractCoverage`, `Find`) & `[DestinationSwitch.cs:DestinationSwitch]`.
- `[ImportBatchHistoryService.cs:ImportBatchHistoryService]` — Batch ledger query service (`ListAsync`, `GetAsync`, `[IImportBatchHistoryReader.cs:IImportBatchHistoryReader]`, `[IImportBatchStore.cs:IImportBatchStore]`, `[ImportBatchCompletion.cs:ImportBatchCompletion]`, `[ImportBatchOutcomes.cs:ImportBatchOutcomes]`, `[ImportBatchSummary.cs:ImportBatchSummary]`).
- `[ImportAudit.cs:IImportAuditSink]`, `[ImportAudit.cs:IImportLifecycleAuditSink]`, `[ImportAudit.cs:AbsenceImportSummary]`.
- `[ImportNormalizer.cs:ImportNormalizer]` — String, Arabic-folding, digit, date, and strict number normalization utilities.
- `[ITimetableDataStore.cs:ITimetableDataStore]` — Timetable persistence port for imported schedules.
- `[ImportErrorCodes.cs:ImportErrorCodes]` (`ImportSaveState`, `ImportFailure`) & `[ImportValidationException.cs:ImportValidationException]`.

## Invariants

- `[ImportPipeline.cs:ImportPipeline]` — Requires `IUnitOfWork` whenever `IImportAuditSink` or `IImportBatchStore` is supplied; binds `CycleCode` and `ActorUserId` from `IActorProvider`, enforces `Capability.ImportWrite` and `IAcademicWriteGuard` on preview/commit, verifies source (and companion) SHA-256 hashes before/after reading and at commit, re-runs validation inside the commit unit (filtering only row-scope rejects where `RowNumber > 0 && Field is null`), and rolls back refused commits.
- `[ImportPreflight.cs:ImportPreflight.Evaluate]` — Blocks immediately on missing `SchoolYear`/`CycleCode` (`DestinationContextUnavailable`); delegates NotesCC files (`NotesCcMetadata.IsNotesCc`) to `EvaluateNotesCc` (where `O5`, `D13`, `C5`, and row-15 markers are authoritative).
- `[ImportPipeline.cs:ImportPipeline.PreviewAsync]` — Stages the reader's rows, review, source identity, and companion metadata only after validation. If `TryRegister` cannot admit the preview, it returns `Review == null`, `Token == null`, and `ImportFailure(Code: ImportErrorCodes.StageCapacityExceeded, SaveState: ImportSaveState.NoneSaved)` so capacity exhaustion is distinguishable from an empty or invalid import.
- `[ImportStageStore.cs:ImportStageStore]` — Synchronizes active stages and committed tombstones via `_gate`. `ImportStageBudgetOptions` defaults to 600 live `Pending`/`Committing` stages, 250,000 total rows, and 128 MiB of deterministic estimated stage bytes; that estimate is accounting for budget growth, not exact CLR heap measurement. `GetUsage` reports `LiveStages`, `LiveRows`, `LiveEstimatedBytes`, and `CommittedTombstones`.
- `[ImportStageStore.cs:ImportStageStore]` — `Claim` admits only `Pending` stages with matching `_contextRevision` and `ExpiresAtUtc > now` (30-minute default lifetime). Both `Pending` and `Committing` stages count toward the budget, including stages returned to `Pending` after a failed commit in the same context. Completion, discard, invalidation, expiry, and release after a context change subtract the row and byte counts reserved for each stage they remove.
- `[ImportStageStore.cs:ImportStageStore.Complete]` — Immediately removes and releases the active stage's rows, review, and metadata before recording only `TokenId -> ExpiresAtUtc` as a committed tombstone. A live tombstone preserves `AlreadyCommitted` replay protection without retaining the staged payload; completion after the original TTL extends duplicate-commit protection by one lifetime, and the store trims expired entries and caps live tombstones at 4,096.
- `[ImportPipeline.cs:ImportReviewReport]` / typed summary records — `FetTimetableSummary.SkippedOtherCycleCodes` records skipped cycles in first-seen order, `AbsenceDiff.Section`, `Month`, and `Layout` carry validator-derived batch metadata, and `StudentRosterCoverage` is extracted from all student rows (including rejected rows) so downstream UI behavior does not need raw rows.
- `[GradeImportUndoService.cs:GradeImportUndoService.UndoLatestAsync]` — Requires `Capability.GradesWrite` via `IAcademicWriteGuard`, verifies the batch is the latest open batch (`GetLatestOpenBatchAsync`) in scope, and rejects the entire undo (`GradeUndoConflict`) if any `GradeImportChange` mismatches current `GradeRecord` values.
- `[IImportBatchStore.cs:IImportBatchStore]` & `[ImportBatchHistoryService.cs:ImportBatchHistoryService]` — `CreateStartedAsync` must run outside an ambient data transaction and `CompleteAsync` enforces valid terminal outcomes; history reads enforce `Capability.ImportWrite`, actor/year/cycle scoping, and strip unknown-context records.

## Side Effects

- `[ImportPipeline.cs:ImportPipeline]` and committers — Reads source/companion files on disk for hashing/parsing, manages `ImportStageStore` tokens, creates and completes `IImportBatchStore` ledger rows, commits domain entities inside `IUnitOfWork.ExecuteAsync`, and emits `IImportAuditSink.RecordCommittedAsync` when `SaveState != ImportSaveState.NoneSaved`.
- `[GradeImportUndoService.cs:GradeImportUndoService]` — Deletes/restores modified grade records and marks batches undone in `IGradeImportStore` inside `IUnitOfWork.ExecuteAsync`.
- `[MassarTemplateMatcher.cs:MassarTemplateMatcher.LoadCatalog]` — Lazily reads embedded resource `massar-templates.json` on first `Catalog` access.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
