# Grades

## Overview

Grade management services, batch persistence, student average computations, subject weighting, teacher reassignment, official export gating, and historical grade correction audits (`Pencil2.Application.Grades`).

## Interface

- `[ExportGates.cs:ExportGates]` — `public static class ExportGates` determining report export eligibility (`IsOfficialExportAllowed`, `IncompleteMetadata`, `CompleteMetadata`).
- `[GradeCorrection.cs:GradeCorrectionRequest]` — Historical grade correction types (`GradeCorrectionRequest`, `GradeCorrectionSnapshot`, `IGradeCorrectionStore`, `GradeCorrection`).
- `[GradeStore.cs:GradeService]` — `public sealed class GradeService` orchestrating grade operations (`ListPaginatedAsync`, `ListByStudentAsync`, `CountAsync`, `ListZeroGradesAsync`, `SaveAsync`, `SaveManyAsync`, `SaveManyWithResultsAsync`, `DeleteAsync`, `PreviewReassignmentAsync`, `ReassignTeacherAsync`).
- `[GradeStore.cs:GradeFilter]` & `[GradeStore.cs:GradePage]` — Query filter and pagination wrapper.
- `[GradeStore.cs:GradeWriteResult]` & `[GradeStore.cs:ResolveGradeTeacherRequest]`.
- `[GradeStore.cs:IGradeStore]` — Persistent storage contract for grades.
- `[GradeStore.cs:GradeEntryValidation]` — `public static class GradeEntryValidation` (`Validate`, `ValidateBatch`).
- `[GradeTeacherCorrection.cs:GradeTeacherCorrection]` — Audit records and stores for teacher identity corrections (`ReviewedTeacherTarget`, `EligibleTeacherOption`, `GradeTeacherCorrectionRequest`, `GradeTeacherCorrectionSnapshot`, `IGradeTeacherCorrectionStore`).
- `[GradeTeacherReassignment.cs:ReassignGradeTeacherRequest]` & `[GradeTeacherReassignment.cs:ReassignGradeTeacherResult]`.
- `[StudentAverages.cs:StudentAverages]` — `public static class StudentAverages` calculating term and annual averages (`TermAverageResult`, `StudentAveragesResult`, `ResultMetadata`, `TermSubjectAverages`).
- `[SubjectAveraging.cs:SubjectAveraging]` — `public static class SubjectAveraging` (`SubjectWeights`, `SubjectAverageResult`, `LegacyWeights`).

## Invariants

- `[ExportGates.cs:ExportGates.IsOfficialExportAllowed]` — Blocks official report generation and export if calculation is flagged incomplete (`Incomplete == true`) or metadata indicates official export is blocked (`OfficialExportBlocked == true`).
- `[GradeStore.cs:GradeService.SaveAsync]` — Requires `Capability.GradesWrite` and validates that the academic intent targets a writable session via `_guard.Require(AcademicWriteIntent.ForGrade(...))`.
- `[GradeStore.cs:GradeEntryValidation.Validate]` — Verifies mark values fall strictly within 0.00 to 20.00 or match recognized absence codes.
- `[GradeCorrection.cs:GradeCorrection]` — Enforces two-step confirmation match against active `ConfirmedCorrection` sessions and fingerprint comparison before mutating historical marks.

## Side Effects

- `[GradeStore.cs:GradeService]` — Creates, updates, reassigns, and soft-deletes grade records in `IGradeStore`.
- `[ExportGates.cs:ExportGates]`, `[StudentAverages.cs:StudentAverages]`, `[SubjectAveraging.cs:SubjectAveraging]` — None (pure computational calculation engines).

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
