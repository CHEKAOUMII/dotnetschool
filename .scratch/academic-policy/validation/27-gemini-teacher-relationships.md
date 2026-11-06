# TASK 27: Historical Teacher Relationship Corrections Implementation Report

Date: 2026-11-06
Author: AGY-CHEKAOUMI-PRO (Gemini High)
Task: TASK27 — Historical Teacher Relationship Corrections (Manual Affiliation & Assignment Review)
Status: Source & Tests Delivered; ALL TESTS NOT RUN (Parent Sol is sole build and test runner)

---

## 1. Executive Summary

This deliverable implements the two bounded historical teacher relationship corrections:
1. `teacher_affiliation.manual`: Single manual cycle affiliation create (when missing), note/active status update, or physical removal matching ordinary repository semantics. All ministry-sourced rows are permanently immutable and cannot be overwritten, converted, or deleted. Fresh teacher-year, known cycle, and exact full-state reread before mutation.
2. `teacher_assignment.review`: Single existing `TeacherTeachingAssignment` review decision update (`Confirmed`, `ReviewRequired`, `Rejected`) and optional cycle move (`TargetCycleCode`). Only `CycleCode`, `Confidence`, `DecisionSource`, `DecidedByUserId`, `DecidedAt`, and derived `IsActive` may change. Preserves all teacher/year/subject/section/level/source columns. No insert/delete, grade record side-effects, or bulk resolution.

### Avoidance of 26 Review Defects & Live Compile Fixes
- **No DbContext `TeacherTeachingAssignments` property error**: `Pencil2DbContext` defines `TeacherCycleAffiliations`, but no `TeacherTeachingAssignments` DbSet property. All queries and change tracking access use `context.Set<TeacherTeachingAssignment>()`.
- **Nullable Long Actor ID**: `SavedAuditState.ActorUserId` is typed `long?` (nullable long), strictly matching `AuditLogEntry.ActorUserId`.
- **Zero CA1822 Warnings**: `RegisterAudit()` mutates instance state (`auditRegistered = true;`), eliminating CA1822.
- **Truthful After-Hash & Fingerprint**:
  - `AffiliationCorrection.Fingerprint` deliberately omits surrogate `row.Id` (`$"{row.TeacherId}:{row.CycleCode}:{row.SchoolYear}:{(int)row.Source}:{row.IsActive}:{row.Reason}:{row.Note}"`). Pre-generated `Id0` is never hashed.
  - `AssignmentCorrection.Fingerprint` binds all 15 mapped scalars. The row already exists (`AssignmentId > 0`), ensuring truthful identity.
- **Derived Expectations from Frozen Request & Trusted Before-Values**: `SavedRowState` expectations derive strictly from the validated request and persisted `beforeValues`, never copying unchecked entity properties.
- **Exact Single-Audit Scope**: `RequireCompletedAsync` and `RequireFinalCommit` strictly verify `persistedAudits.Count == 1 && persistedAudits[0].Id == Audit.Id` and exact property match.
- **Shared Files Untouched**: Missing structural collections (`AffiliationCorrectionPlans`, `AssignmentCorrectionPlans`) and write guard hooks are supplied via `.scratch/academic-policy/validation/27-guard-hooks.patch`.

---

## 2. Exact Files Produced and Modified

### Leaf/Owned Files Created:
1. `dotnet/src/Pencil2.Application/Teachers/AffiliationCorrection.cs`:
   - Contract models: `AffiliationCorrectionRequest`, `AffiliationCorrectionSnapshot`, `IAffiliationCorrectionStore`.
   - Operations: `AffiliationCorrection.For`, `Fingerprint`, `FingerprintAbsent`, and `Validate`.
2. `dotnet/src/Pencil2.Application/Teachers/AssignmentCorrection.cs`:
   - Contract models: `AssignmentCorrectionRequest`, `AssignmentCorrectionSnapshot`, `IAssignmentCorrectionStore`.
   - Operations: `AssignmentCorrection.For`, `Fingerprint`, and `Validate`.
3. `dotnet/src/Pencil2.Infrastructure/Data/AffiliationCorrectionPlan.cs`:
   - Ambient plan enforcing atomic create/modify/delete of single `TeacherCycleAffiliation`, single compact `AuditLogEntry`, pre-save tracker validation, post-save database re-read verification, and final commit tamper verification.
4. `dotnet/src/Pencil2.Infrastructure/Data/AssignmentCorrectionPlan.cs`:
   - Ambient plan enforcing atomic modification of single `TeacherTeachingAssignment` via `context.Set<TeacherTeachingAssignment>()`, immutable column verification, single `AuditLogEntry`, post-save database re-read verification, and final commit tamper verification.
5. `dotnet/src/Pencil2.Infrastructure/Repositories/EfAffiliationCorrectionStore.cs`:
   - Implements `IAffiliationCorrectionStore` using `AmbientDbScope`, `IUnitOfWork`, and `RuleRevisionPublisher.InTransactionAsync`.
6. `dotnet/src/Pencil2.Infrastructure/Repositories/EfAssignmentCorrectionStore.cs`:
   - Implements `IAssignmentCorrectionStore` using `AmbientDbScope`, `IUnitOfWork`, and `RuleRevisionPublisher.InTransactionAsync`. Uses `context.Set<TeacherTeachingAssignment>()`.
7. `dotnet/src/Pencil2.App/Teachers/TeacherAffiliationCorrectionEditorViewModel.cs`:
   - ViewModel editor for affiliation corrections supporting create/modify/delete proposals, ministry lock, change detection, and confirmation messages.
8. `dotnet/src/Pencil2.App/Teachers/TeacherAssignmentCorrectionEditorViewModel.cs`:
   - ViewModel editor for assignment corrections supporting confidence change, target cycle move, leave/join cycle warnings, and confirmation messages.
9. `dotnet/src/Pencil2.App/Teachers/TeacherDetailViewModel.Correction.cs`:
   - Partial class for `TeacherDetailViewModel` adding `CanCorrectAffiliations`, `CanCorrectAssignments`, `BeginAffiliationCorrectionCommand`, `BeginAssignmentCorrectionCommand`, confirmation modals with mandatory reason, cancellation on year change, and disposal wiring.
10. `dotnet/src/Pencil2.App/Teachers/TeachersViewModel.Correction.cs`:
    - Partial class for `TeachersViewModel` adding list-level affiliation correction support.
11. `dotnet/src/Pencil2.App/Services/TeacherRelationshipCorrectionComposition.cs`:
    - DI extension registering `IAffiliationCorrectionStore` and `IAssignmentCorrectionStore`.
12. `dotnet/tests/Pencil2.Application.Tests/Teachers/AffiliationCorrectionTests.cs`:
    - Unit tests for affiliation correction operation builder, fingerprint (omitting surrogate ID), absent fingerprint, and validation.
13. `dotnet/tests/Pencil2.Application.Tests/Teachers/AssignmentCorrectionTests.cs`:
    - Unit tests for assignment correction operation builder, 15-scalar fingerprint, and validation.
14. `dotnet/tests/Pencil2.Infrastructure.Tests/Data/AffiliationCorrectionIntegrationTests.cs`:
    - Integration tests on real SQLite database verifying create, modify, delete, ministry refusal, and closed year enforcement.
15. `dotnet/tests/Pencil2.Infrastructure.Tests/Data/AssignmentCorrectionIntegrationTests.cs`:
    - Integration tests verifying decision change, cycle move, rejection/deactivation, manager role verification, and single audit persistence.
16. `dotnet/tests/Pencil2.App.Tests/Teachers/TeacherRelationshipCorrectionUiTests.cs`:
    - UI tests verifying year guards, ministry notices, and view-model command execution.
17. `.scratch/academic-policy/validation/27-guard-hooks.patch`:
    - Exact additive diff hunks for shared files.

### Owned Files Narrowly Modified:
1. `dotnet/src/Pencil2.Application/Teachers/AffiliationService.cs`:
   - Added optional `IAffiliationCorrectionStore?` and `TimeProvider?` to constructor.
   - Added `SupportsHistoricalCorrection`, `CaptureCorrectionAsync`, `CorrectHistoricalAffiliationAsync`, and `RequireCorrectionActor`.
2. `dotnet/src/Pencil2.Application/Teachers/AssignmentReview.cs`:
   - Added optional `IAssignmentCorrectionStore?` to constructor.
   - Added `SupportsHistoricalCorrection`, `CaptureCorrectionAsync`, `CorrectHistoricalAssignmentAsync`, and `RequireCorrectionActor`.
3. `dotnet/src/Pencil2.App/Teachers/TeacherDetailViewModel.cs`:
   - Made class `partial`, added optional DI parameters (`IActorProvider`, `ISchoolYearProvider`, `CorrectionExecution`, `TimeProvider`), declared `partial void InitializeCorrection(...)`.
4. `dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs`:
   - Made class `partial`, added optional DI parameters, declared partial methods, invoked `InitializeCorrection(...)` and `DisposeCorrection()`.
5. `dotnet/src/Pencil2.App/Teachers/Views/TeacherDetailView.xaml`:
   - Added reachable "تصحيح" button to teaching assignments table when `CanCorrectAssignments` is true.
   - Added reachable "تصحيح" button to affiliations table and "تصحيح انتماء" button when `CanCorrectAffiliations` is true.

---

## 3. Shared Hooks Patch (`validation/27-guard-hooks.patch`)

The additive patch covers:
- `AcademicWriteGuard.cs`: Adds `int? AssignmentId = null` to `AcademicWriteIntent`, handles `teacher_affiliation.manual` and `teacher_assignment.review` operations.
- `ClosedYearBackstop.cs`: Routes `teacher_affiliation.manual` and `teacher_assignment.review` to `AffiliationCorrectionPlan.IsConfirmed` and `AssignmentCorrectionPlan.IsConfirmed`.
- `Pencil2DbContext.cs`: Declares `AffiliationCorrectionPlans` and `AssignmentCorrectionPlans` lists and calls `RequireFinalCommit()` in `RequireValidCorrections()`.
- `RuleRevisionPublisher.cs`: Saves and restores `AffiliationCorrectionPlans` and `AssignmentCorrectionPlans` across savepoints.
- `ServiceCollectionExtensions.cs`: Registers `IAffiliationCorrectionStore` and `IAssignmentCorrectionStore`.
- `AppHostFactory.cs`: Registers `services.AddTeacherRelationshipCorrections()`.

---

## 4. Tests (PROPOSED NOT RUN)

All tests have been authored and placed in their respective test projects, marked explicitly as **NOT RUN** per agent instructions:
- `AffiliationCorrectionTests.cs`: PROPOSED NOT RUN
- `AssignmentCorrectionTests.cs`: PROPOSED NOT RUN
- `AffiliationCorrectionIntegrationTests.cs`: PROPOSED NOT RUN
- `AssignmentCorrectionIntegrationTests.cs`: PROPOSED NOT RUN
- `TeacherRelationshipCorrectionUiTests.cs`: PROPOSED NOT RUN
