# Timetable

## Overview

Interactive timetable workspace, activity scheduling, collision validation (teachers, rooms, sections, cross-cycle occupancy), move logic simulation, XML/JSON/CSV change reporting, grade reassignment synchronization, and atomic publication services (`Pencil2.Application.Timetable`).

## Interface

- `[TimetableWorkspace.cs:TimetableWorkspace]` & `[ITimetableWorkspace.cs:ITimetableWorkspace]` — Active timetable editing workspace and session state (`ITimetableWorkspaceSession`, `TimetableWorkspaceSession`).
- `[TimetableSaveService.cs:TimetableSaveService]` & `[ITimetableSaveService.cs:ITimetableSaveService]` — Publication service (`TimetableSaveRequest`, `TimetableSaveResult`, `TimetableSaveStatus`).
- `[TimetableValidator.cs:TimetableValidator]` & `[ITimetableValidator.cs:ITimetableValidator]` — Multi-criteria collision and rule validator (`TimetableValidationContext`, `TimetableValidationPolicy`, `TimetableValidationResult`, `TimetableValidationDiagnostic`, `TimetableViolation`, `TimetableViolationKind`, `ViolationSeverity`).
- `[TimetableDocument.cs:TimetableDocument]` & `[TimetableDocumentCodec.cs:TimetableDocumentCodec]` — Timetable document model and serialization.
- `[TimetableActivity.cs:TimetableActivity]` — Activity definitions, time slots, and spans (`TimetableSlots`, `TimetableSlot`, `DayPeriod`, `TimetableDays`, `TimetableSpan`).
- `[TimetableChangeSet.cs:TimetableChangeSet]` & `[TimetableWorkspaceChangeReport.cs:TimetableWorkspaceChangeReport]` — Change detection and operation logs (`TimetableOperation`, `TimetableOperationKind`, `TimetableChangeState`).
- `[TimetableMoveLogic.cs:TimetableMoveLogic]` — In-memory drag-and-drop move simulation (`TimetableMovePreviewResult`).
- `[TimetableJsonChangeReportExporter.cs:TimetableJsonChangeReportExporter]`, `[TimetableCsvChangeReportExporter.cs:TimetableCsvChangeReportExporter]`, `[TimetableXmlExporter.cs:TimetableXmlExporter]` — Export generators.
- `[GradeReassignmentReviewService.cs:GradeReassignmentReviewService]` & `[GradeReassignmentSaveParticipant.cs:GradeReassignmentSaveParticipant]` — Synchronizes teaching assignments with grade rosters.
- `[OtherCycleOccupancy.cs:OtherCycleOccupancy]` — Cross-cycle teacher and room occupancy tracking.
- `[ITimetableAuditSink.cs:ITimetableAuditSink]` & `[ITimetableSaveParticipant.cs:ITimetableSaveParticipant]`.
- Exceptions: `TimetableSlotException`, `TimetableSpanException`, `TimetableDocumentException`, `TimetableConcurrencyException`, `TimetableAuditRollbackException`, `GradeReassignmentConcurrencyException`, `GradeReassignmentRollbackException`.

## Invariants

- `[TimetableValidator.cs:TimetableValidator.Validate]` — Strictly evaluates room availability, teacher double-booking, student group schedule conflicts, cross-cycle occupancy (`OtherCycleOccupancy`), and period boundary crossings.
- `[TimetableSaveService.cs:TimetableSaveService.SaveAsync]` — Requires `Capability.TimetableWrite`, evaluates optimistic concurrency tokens against database revisions, rejects documents with blocking severity violations, and coordinates transaction rollbacks upon participant failure.
- `[TimetableDocumentCodec.cs:TimetableDocumentCodec]` — Enforces valid timetable structural schemas during deserialization without silently discarding unmapped nodes.

## Side Effects

- `[TimetableSaveService.cs:TimetableSaveService]` — Writes committed timetable activity schedules, updates grade assignment links via `GradeReassignmentSaveParticipant`, and logs audit events to `ITimetableAuditSink`.
- `[TimetableValidator.cs:TimetableValidator]`, `[TimetableMoveLogic.cs:TimetableMoveLogic]` — None (pure computational validation and workspace projection).

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
