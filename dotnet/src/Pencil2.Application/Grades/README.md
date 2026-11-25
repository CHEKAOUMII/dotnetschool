# Grades

## Overview

Grade management services, batch persistence, student average computations, subject weighting, teacher reassignment, official export gating, and historical grade correction audits (`Pencil2.Application.Grades`).

## Interface

- `[ExportGates.cs:ExportGates]` — `public static class ExportGates` determining report export eligibility (`IsOfficialExportAllowed`, `IncompleteMetadata`, `CompleteMetadata`).
- `[GradeCorrection.cs:GradeCorrection]` — Historical grade correction helpers (`Operation`, `For`, `Validate`, `Fingerprint`) and contracts (`GradeCorrectionRequest`, `GradeCorrectionSnapshot`, `IGradeCorrectionStore`).
- `[ClassResultsCalculationService.cs:ClassResultsCalculationService]` / `[IClassResultsCalculationService.cs:IClassResultsCalculationService]` — Pure grade-grouped and cohort council result calculations, including competition ranking and versioned cohort-result fingerprints.
- `[GradeStore.cs:GradeService]` — `public sealed class GradeService` orchestrating grade operations (`ListAsync`, `ListByStudentAsync`, `CountAsync`, `ListZeroGradesAsync`, `SaveAsync`, `SaveManyAsync`, `SaveManyWithResultsAsync`, `DeleteAsync`, `PreviewReassignmentAsync`, `ReassignTeacherAsync`, `GetCorrectionSnapshotAsync`, `CorrectHistoricalGradeAsync`, `GetTeacherCorrectionSnapshotAsync`, `ListEligibleTeachersAsync`, `CorrectHistoricalGradeTeacherAsync`).
- `[GradeStore.cs:GradeFilter]` & `[GradeStore.cs:GradePage]` — Query filter and pagination wrapper.
- `[GradeStore.cs:GradeWriteResult]` & `[GradeStore.cs:ResolveGradeTeacherRequest]` & `[GradeStore.cs:GradeImportCell]`.
- `[GradeStore.cs:IGradeStore]` — Persistent storage contract for grades, including `IsTeacherEligibleForCycleAsync` and transactional `ReassignTeacherAsync`.
- `[GradeStore.cs:GradeEntryValidation]` — `public static class GradeEntryValidation` (`Validate(GradeRecord)`).
- `[GradeTeacherCorrection.cs:GradeTeacherCorrection]` — Audit helpers (`Operation`, `ResolvedResolution`, `For`, `Validate`, `Fingerprint`, `TeacherAuditJson`) and contracts (`ReviewedTeacherTarget`, `EligibleTeacherOption`, `GradeTeacherCorrectionRequest`, `GradeTeacherCorrectionSnapshot`, `IGradeTeacherCorrectionStore`).
- `[GradeTeacherReassignment.cs:ReassignGradeTeacherRequest]` & `[GradeTeacherReassignment.cs:ReassignGradeTeacherResult]`.
- `[StudentAverages.cs:StudentAverages]` — `public static class StudentAverages` calculating term and annual averages (`ComputeTermSubjectAverages`, `ComputeSemesterFirstAnnualAverage`, `ComputeAnnualSubjectAverages`, `ComputeTermAverage`, `ComputeStudentAverages`, `ComputeWeightedGeneralAverage`, `TermAverageResult`, `StudentAveragesResult`, `ResultMetadata`, `TermSubjectAverages`).
- `[SubjectAveraging.cs:SubjectAveraging]` — `public static class SubjectAveraging` (`ActivityMarker`, `BaseSubject`, `IsActivity`, `NormalizeSubjectName`, `GetWeights`, `ComputeSubjectAverage`, `ComputeOfficialSubjectAverage`, `SubjectWeights`, `SubjectAverageResult`, `LegacyWeights`).

## Invariants

- `[StudentAverages.cs:StudentAverages.ComputeSemesterFirstAnnualAverage]` — Combines computed semester averages using their rounded mean, the single available semester rounded, or `null` when neither is available. `ComputeAnnualSubjectAverages` applies this policy per subject for both the student card and profile; `ComputeWeightedGeneralAverage` fails closed (`Incomplete = true`) with `RULES_UNAVAILABLE` or `MISSING_RULE` if active rules or any subject coefficient are missing.
- `[ClassResultsCalculationService.cs:ClassResultsCalculationService]` — `ComputedStudentResult.InputSnapshotHash` remains the unprefixed v1 student-input SHA-256 used by `ComputeGradeGroupedResultsAsync` and legacy persisted-decision fallback comparison.
- `[ClassResultsCalculationService.cs:ClassResultsCalculationService]` — `ComputedCohortStudentResult.TermInputSnapshotHash` is a `"v2:"`-prefixed SHA-256 that binds the student v1 hash to `(ClassRank, ClassCohortSize, IsClassTie, LevelRank, LevelCohortSize, IsLevelTie)` after competition ranks are computed.
- `[SubjectAveraging.cs:SubjectAveraging.ComputeOfficialSubjectAverage]` — Fails closed (`Ok = false`, `Value = null`) when both exams and activities are present and `StageRuleResolver.ResolveWeights` fails; never falls back to `LegacyWeights`.
- `[ExportGates.cs:ExportGates.IsOfficialExportAllowed]` — Blocks official report generation and export if calculation is null, flagged incomplete (`Incomplete == true`), or metadata indicates official export is blocked (`OfficialExportBlocked == true`).
- `[GradeStore.cs:GradeService.SaveAsync]` — Requires `Capability.GradesWrite` and validates that the academic intent targets a writable session via `_guard.Require(AcademicWriteIntent.ForGrade(...))`; binds `CycleCode` from actor context across reads and writes.
- `[GradeStore.cs:GradeEntryValidation.Validate]` — Verifies non-whitespace `SchoolYear`/`CycleCode`/`StudentCode`/`Subject`, known cycle code, entered grade marker, and coerced numeric value within `0..20`.
- `[GradeStore.cs:IGradeStore.ReassignTeacherAsync]` — Requires non-null, non-empty, positive, deduplicated `ExpectedGradeIds` matching the queried grade rows and verifies active target-teacher `TeacherCycleAffiliation` inside the active unit-of-work transaction.
- `[GradeCorrection.cs:GradeCorrection]` & `[GradeTeacherCorrection.cs:GradeTeacherCorrection]` — Enforce historical school year (`< currentYear`), `Capability.YearReopen`, `AssignmentReviewService.IsManager` + `Capability.TeachersWrite` for teacher corrections, active matching `ConfirmedCorrection.Current`, and SHA-256 state fingerprint verification.

## Side Effects

- `[GradeStore.cs:GradeService]` — Mutates `filter.CycleCode`/`record.CycleCode` to the actor's cycle, persists creates/updates/deletes/teacher-reassignments in `IGradeStore`, and commits historical corrections via `IGradeCorrectionStore` and `IGradeTeacherCorrectionStore`.
- `[ClassResultsCalculationService.cs:ClassResultsCalculationService]` — Read-only (queries grade, rule, student, and section ports; performs no writes).
- `[ExportGates.cs:ExportGates]`, `[StudentAverages.cs:StudentAverages]`, `[SubjectAveraging.cs:SubjectAveraging]` — None (pure computational calculation engines).

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
