# Timetable

## Overview

Interactive timetable workspace, activity scheduling, collision validation (teachers, rooms, sections, cross-cycle occupancy), move logic simulation, XML/JSON/CSV change reporting, grade reassignment synchronization, and atomic publication services (`Pencil2.Application.Timetable`).

## Interface

- `[TimetableWorkspace.cs:TimetableWorkspace]` & `[ITimetableWorkspace.cs:ITimetableWorkspace]` — Active timetable editing workspace and session state (`ITimetableWorkspaceSession`, `TimetableWorkspaceSession`, `TimetableDraftChangedEventArgs`, `WorkspaceExitChoice`).
- `[TimetableSaveService.cs:TimetableSaveService]` & `[ITimetableSaveService.cs:ITimetableSaveService]` — Publication service (`TimetableSaveRequest`, `TimetableSaveResult`, `TimetableSaveStatus`).
- `[TimetableValidator.cs:TimetableValidator]` & `[ITimetableValidator.cs:ITimetableValidator]` — Multi-criteria collision and rule validator (`TimetableValidationContext`, `TimetableValidationPolicy`, `TimetableValidationResult`, `TimetableValidationDiagnostic`, `TimetableViolation`, `TimetableViolationKind`, `ViolationSeverity`).
- `[TimetableDocument.cs:TimetableDocument]` & `[TimetableDocumentCodec.cs:TimetableDocumentCodec]` — Timetable document model (`CurrentVersion = 4`) and JSON serialization, plus metadata records (`TimetableMetadata.cs`, `ActivitySourceMetadata`, `RoomIdentity`, `StudentGroupReference`, `SubjectIdentity`, `TeacherIdentity`, `TeacherKeyResolver`).
- `[TimetableActivity.cs:TimetableActivity]` — Activity definitions, days, time slots, and spans (`TimetableSlots`, `TimetableSlot`, `DayPeriod`, `LessonCell`, `MergedBlock`, `TimetableSlotNormalizer`, `NormalizedSlot`, `TimetableDays`, `TimetableSpan`).
- `[TimetableChangeSet.cs:TimetableChangeSet]` & `[TimetableWorkspaceChangeReport.cs:TimetableWorkspaceChangeReport]` — Change detection, operation logs, and redistribution batches (`TimetableApplyResult`, `TimetableOperation`, `TimetableOperationKind`, `TimetableChangeState`, `TimetableRedistributionRow`, `TimetableRedistributionBatchBuilder`, `TimetableCandidateTeachersProvider`, `ICandidateTeachersProvider`, `RedistributionCandidateTeacher`, `OrderCandidatesForSubject`).
- `[TimetableMoveLogic.cs:TimetableMoveLogic]` — In-memory drag-and-drop move simulation (`TimetableMovePreviewResult`).
- `[TimetableJsonChangeReportExporter.cs:TimetableJsonChangeReportExporter]`, `[TimetableCsvChangeReportExporter.cs:TimetableCsvChangeReportExporter]`, `[TimetableXmlExporter.cs:TimetableXmlExporter]` — Export generators.
- `[GradeReassignmentReviewService.cs:GradeReassignmentReviewService]` & `[GradeReassignmentSaveParticipant.cs:GradeReassignmentSaveParticipant]` — Synchronizes teaching assignments with grade rosters (`TimetableGradeSyncIntent`, `GradeReassignmentParticipantFactory`, `ITimetableGradeSyncParticipantFactory`), enforcing target-teacher education-cycle affiliation upfront via `IGradeStore.IsTeacherEligibleForCycleAsync`.
- `[OtherCycleOccupancy.cs:OtherCycleOccupancy]` — Cross-cycle teacher and room occupancy tracking (`OtherCycleTeacherSlot`, `OtherCycleRoomSlot`).
- `[ITimetableAuditSink.cs:ITimetableAuditSink]` & `[ITimetableSaveParticipant.cs:ITimetableSaveParticipant]`.
- `[TimetableExceptions.cs]` — Exceptions: `TimetableSlotException`, `TimetableSpanException`, `TimetableDocumentException`, `TimetableConcurrencyException`, `TimetableAuditRollbackException`, `GradeReassignmentConcurrencyException`, `GradeReassignmentRollbackException`.

## Invariants

- `[TimetableValidator.cs:TimetableValidator.Validate]` — Strictly evaluates required fields, slot/duration bounds (`H1..H4` without midday crossing), intra-document pairwise overlaps (teacher, student group, room, exempting `IsSameJointActivity`), cross-cycle occupancy (`OtherCycleOccupancy`, exempting `IsProvenJointActivity`), per-track daily workload (`<= MaxDailyPeriodsPerClass`), internal gaps, duplicate subjects, and incomplete-check unavailability when `OtherCycles.CannotProveAvailability` is true; caches validated baselines in `ConditionalWeakTable`.
- `[TimetableWorkspace.cs:TimetableWorkspace.ApplyChangeSet]` & `[TimetableWorkspace.cs:TimetableWorkspace.SaveAsync]` — Rejects invalid candidate documents without mutating draft/undo state, enforces single-flight `SaveAsync` via `Interlocked.CompareExchange`, blocks mutations while `IsSaving` is true, and clears `_redoStack` on any new edit.
- `[TimetableWorkspaceSession.cs:TimetableWorkspaceSession]` — Forbids switching destination while `CurrentWorkspace.IsDirty` is true and never overwrites an active dirty workspace on `NotifyExternalModificationAsync`.
- `[TimetableSaveService.cs:TimetableSaveService.SaveAsync]` — Requires `Capability.TimetableWrite`, actor cycle matching `request.CycleCode` (unless `Admin`/`Developer`), `Capability.PageView("timetable-redistribution")` for redistribution/grade-sync intents, `Capability.RuleEdit` for policy updates, `IAcademicWriteGuard.EnsureWritableAsync`, optimistic concurrency (`ExpectedRevision`, `ExpectedGenerationId`), and atomic rollback via `TimetableAuditRollbackException` or `GradeReassignmentRollbackException`.
- `[TimetableDocumentCodec.cs:TimetableDocumentCodec]` — Decodes JSON with `Raw.Activities` authoritative over `Raw.Timetables` and always serializes `Version = 4` with rebuilt `Timetables` projections.

## Side Effects

- `[TimetableWorkspace.cs:TimetableWorkspace]` — Mutates in-memory draft, undo/redo stacks, pending/committed operations, and `GradeSyncIntents`, and fires `DraftChanged`.
- `[TimetableWorkspaceSession.cs:TimetableWorkspaceSession]` — Reads `ITimetableDataStore`, tracks active workspace state, and triggers background refreshes on `NotifyExternalModification`.
- `[TimetableSaveService.cs:TimetableSaveService.SaveAsync]` — Persists timetable documents and policy updates via `ITimetableDataStore.UpsertAsync`, executes `GradeReassignmentSaveParticipant` (`IGradeStore.ReassignTeacherAsync`) and custom participants, and logs audit events to `ITimetableAuditSink` inside `IUnitOfWork.ExecuteAsync`.
- `[TimetableJsonChangeReportExporter.cs:TimetableJsonChangeReportExporter]`, `[TimetableCsvChangeReportExporter.cs:TimetableCsvChangeReportExporter]`, `[TimetableXmlExporter.cs:TimetableXmlExporter]` — Write UTF-8 (with optional BOM for CSV/XML) streams or files to disk (`ExportAsync`, `ExportToFileAsync`).
- `[TimetableValidator.cs:TimetableValidator]` — Updates static `BaselineCache` (`ConditionalWeakTable`) while leaving documents unmutated; `[TimetableMoveLogic.cs:TimetableMoveLogic]` — None.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
