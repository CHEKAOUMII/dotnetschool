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

- `[ImportPipeline.cs:ImportPipeline]` — `public class ImportPipeline` coordinating import lifecycle stages (`ImportKind`, `ImportContext`, `ImportPreview`, `ImportRow`, `RowReject`, `ImportReviewReport`, `ImportCommitResult`, `IKindImportReader`, `IKindImportValidator`, `IKindImportCommitter`).
- `[ImportPreflight.cs:ImportPreflight]` — File preflight validation (`PreflightDecision`, `PreflightCheck`, `PreflightResult`).
- `[ImportStageStore.cs:ImportStageStore]` — Staging cache for parsed files (`ImportStageToken`, `ImportStageStatus`, `ImportStage`).
- `[MassarTemplateMatcher.cs:MassarTemplateMatcher]` — Template identification engine (`TemplateDefinition`, `TemplatesCatalog`, `HeaderBinding`, `SheetMetadata`, `ParsedSheetResult`).
- `[GradesValidator.cs:GradesValidator]` & `[GradesCommitter.cs:GradesCommitter]` — Grade import processing (`GradeDiff`, `GradeChange`).
- `[GradeImportUndoService.cs:GradeImportUndoService]` — `public class GradeImportUndoService : IGradeImportUndo` (`UndoAsync`, `GradeUndoResult`, `IGradeImportStore`, `GradeRestoreRow`).
- `[StudentsValidator.cs:StudentsValidator]` & `[StudentsCommitter.cs:StudentsCommitter]` — Roster import processing.
- `[StudentStatusValidator.cs:StudentStatusValidator]` & `[StudentStatusValidator.cs:StudentStatusCommitter]` — Status import processing (`StudentStatusMapping`).
- `[DepartedStudentsDetector.cs:DepartedStudentsDetector]` — Identifies missing or departed students across import iterations.
- `[ImportBatchHistoryService.cs:ImportBatchHistoryService]` — Batch ledger query service (`IImportBatchHistoryReader`, `IImportBatchStore`, `ImportBatchCompletion`, `ImportBatchOutcomes`, `ImportBatchSummary`).
- `[ImportAudit.cs:IImportAuditSink]` & `[ImportAudit.cs:IImportLifecycleAuditSink]` — Audit recording sinks.
- `[ImportNormalizer.cs:ImportNormalizer]` — String and number normalization utilities.
- `[ITimetableDataStore.cs:ITimetableDataStore]` — Timetable persistence port for imported schedules.
- `[ImportErrorCodes.cs:ImportErrorCodes]` & `[ImportErrorCodes.cs:ImportSaveState]`.

## Invariants

- `[ImportPipeline.cs:ImportPipeline.ExecuteAsync]` — Requires `Capability.ImportWrite`; enforces matching school year and cycle between active actor session and file metadata during preflight inspection.
- `[ImportStageStore.cs:ImportStageStore]` — Staging tokens have bounded lifespans; invalidates expired tokens and rejects double-committing previously applied batches.
- `[GradeImportUndoService.cs:GradeImportUndoService.UndoAsync]` — Restores prior cell values strictly from historical batch delta logs; throws if the batch has already been undone or records have subsequent mutations.

## Side Effects

- `[ImportPipeline.cs:ImportPipeline]` and committers — Insert, update, and commit records into domain entity repositories within `IUnitOfWork` transactions, and write import ledger entries to `IImportBatchStore` and `IImportLifecycleAuditSink`.
- `[GradeImportUndoService.cs:GradeImportUndoService]` — Reverts modified grade records in `IGradeImportStore`.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
