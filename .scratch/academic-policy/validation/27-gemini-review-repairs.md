# Issue 27 Substantive Review Repairs: Historical Teacher Relationship Corrections

**Date**: 2026-11-06  
**Agent**: AGY-CHEKAOUMI-PRO / gemini-3.8-flash (Implementer)  
**Parent / Reviewer**: Sol  
**Scope**: Substantive review repair for Issue 27 responding directly to `.scratch/academic-policy/validation/27-sol-review.md` findings and authoritative rulings in `.scratch/academic-policy/issues/27-historical-teacher-relationship-corrections.md`.  
**Execution Status**: ALL TESTS NOT RUN (Strict implementer boundary; parent owns all build/test/format execution).

---

## 1. Summary of Repairs Mapped to Review Findings

### Finding 1: Freeze Before Confirmation Across All 3 Surfaces
- **Problem**: Previous code built requests and called `CorrectionExecution.Prepare` *after* `IMessageService.ConfirmAsync`. Fields modified while the modal dialog was open resulted in unreviewed writes. Additionally, opening context wasn't capturing session cycle, stamp, generation, and wasn't subscribing to context changes.
- **Repair**:
  - Implemented across all 3 surfaces:
    1. `TeacherDetailViewModel.Correction.cs` (Drawer Affiliation): Captured opening context (`TeacherId`, `SchoolYear`, `CycleCode`, `ActorId`, `Roles`, `SessionCycle`, `CorrectionSessionStamp`, `Generation`). Subscribed to `ICorrectionSessionEvents.ContextChanged` and `ISchoolYearProvider.ActiveYearChanged`. Freezes proposal and calls `_corrections.Prepare` *before* `_messages.ConfirmAsync`. Post-dialog verifies context staleness and rejects if any editor field mutated during the dialog.
    2. `TeacherDetailViewModel.Correction.cs` (Drawer Assignment): Captured opening context (`AssignmentId`, `TeacherId`, `SchoolYear`, `CycleCode`, `ActorId`, `Roles`, `SessionCycle`, `CorrectionSessionStamp`, `Generation`). Prepares pending correction *before* dialog. Rejects on post-dialog mutation.
    3. `TeachersViewModel.Correction.cs` (Teacher List Affiliation): Captured opening context (`ListAffiliationCorrectionContext` with `CorrectionSessionStamp`, `SessionCycle`, `Generation`). Subscribed to `ContextChanged` and `ActiveYearChanged`. Prepares pending proposal *before* dialog. Rejects post-dialog mutation.
  - Rejection explicitly cancels the editor, leaves no database changes, and displays a user-facing Arabic message: `"تغيرت قيم التصحيح أثناء نافذة التأكيد؛ يرجى إعادة المحاولة."`.

### Finding 2: Real Rendered UI Controls and Bindings
- **Problem**: The drawer only had begin buttons with no rendered editable fields or confirm/cancel bindings. The teacher list had no correction entrypoint or editor view at all.
- **Repair**:
  - Created real typed editable controls:
    - `TeacherAffiliationCorrectionEditorView.xaml` / `.xaml.cs`: Displays teacher name, cycle, old vs proposed state, editable `TextBox` for Note, `CheckBox` for IsActive, `Ui:InfoBar` for scope notice, and real buttons bound to `ConfirmCommand` (`IAsyncRelayCommand`) and `CancelCommand` (`IRelayCommand`).
    - `TeacherAssignmentCorrectionEditorView.xaml` / `.xaml.cs`: Displays teacher, subject, section, level, source, old decision vs proposed decision, `ComboBox` for TargetCycle, `ComboBox` for Confidence, read-only decision metadata (`DecisionSource`, `DecidedAt`), warning alerts for cross-cycle moves and cycle change consequences, and real buttons bound to `ConfirmCommand` (`IAsyncRelayCommand`) and `CancelCommand` (`IRelayCommand`).
  - Embedded in all 3 surfaces:
    - `TeacherDetailView.xaml`: Embedded `TeacherAssignmentCorrectionEditorView` within the assignments card and `TeacherAffiliationCorrectionEditorView` within the affiliations card, gated by `HasAssignmentCorrectionEditor` / `HasAffiliationCorrectionEditor`.
    - `TeachersView.xaml`: Added cycle input `AffiliationCycleCode` and button `"تصحيح الانتماء"` in filters, added a `"تصحيح"` button column in `DataGrid.Columns` bound to `BeginAffiliationCorrectionCommand`, and embedded `TeacherAffiliationCorrectionEditorView` above the main data grid.

### Finding 3: Full Affiliation Identity and Mapped Id Contract
- **Problem**: `TeacherCycleAffiliation` has a mapped `Id` scalar (`Teacher.cs:54`), but the fingerprint deliberately omitted it and a unit test asserted its omission. In addition, creation audit suffered from an `Id = 0` flaw when audited before EF persistence.
- **Repair**:
  - `AffiliationCorrection.cs`: Re-included `Id` in `Fingerprint(TeacherCycleAffiliation row)` and added `ExpectedRowId` to `AffiliationCorrectionRequest`. Included `ExpectedRowId` in `InputDigest`.
  - `AffiliationCorrectionTests.cs`: Replaced the wrong omission test with `FingerprintIncludesMappedIdAndFullStateIdentity`, verifying that row replacement (same-business delete/reinsert) creates a distinct surrogate `Id` and alters the fingerprint.
  - Atomic staged creation in `AffiliationCorrectionPlan.cs`: Handled `AffiliationCorrectionAction.Created` via a 2-phase staged commit within the single unit of work transaction:
    - Phase 1 (`InsertingRow`): Attaches and saves the `TeacherCycleAffiliation` row, generating the actual database `Id`.
    - Phase 2 (`InsertingAudit`): Takes the generated `Id`, truthfully computes `postStateHash = AffiliationCorrection.Fingerprint(newAffiliation)`, constructs the `AuditLogEntry` with actual `Id` and `AfterJson`, saves audit, and verifies completion.
  - Existing manual affiliation `Reason` is verified immutable (`StoredReason != null && StoredReason != request.Reason` throws `InvalidOperationException`); only `Note` and `IsActive` are modified. Physical removal only targets exact reviewed `Id`. Ministry rows are never overwritten or deleted.

### Finding 4: Time-Independent Audit Baseline and Exact Scope Verification
- **Problem**: Plans counted audits via `UtcAt >= writeTime`, which fails on fixed-clock repeated corrections and cannot detect backdated or extra audits.
- **Repair**:
  - `AffiliationCorrectionPlan.cs` & `AssignmentCorrectionPlan.cs`:
    - Froze prior audit IDs (`HashSet<int> priorAuditIds`) and full prior audit baseline records (`priorAuditsBaseline`) at plan initialization.
    - Verified that all prior audits remain completely untouched (`MatchesSavedAudit`), exactly 1 new derived audit matching the plan's saved audit exists (`newAudits.Count == 1 && newAudits[0].Id == savedAudit.Id`), and total count equals `priorAuditIds.Count + 1`. Works under fixed clock and catches backdated/extra/altered audits.
    - Scoped baselines frozen and verified at completion and in `RequireFinalCommit`:
      - Affiliation: All other cycle affiliations for teacher and year (`otherCyclesBaseline`) verified unchanged, teacher baseline verified unchanged.
      - Assignment: All other assignments for teacher and year (`otherAssignmentsBaseline`) verified unchanged, teacher baseline verified unchanged, and grade records count (`context.Grades.CountAsync(...)`) verified strictly unchanged.
    - Full atomicity: Plan registration in `Pencil2DbContext` final commit loop verifies confirmation and effect integrity through external commit. Rollback restores plan state via `RuleRevisionPublisher`.

### Finding 5: Cycles Catalog and Request Binding
- **Problem**: `CycleAccess` allows managers any non-blank cycle code; destination cycles were not validated against real cycles in the transaction, and the proposed guard used broad `StartsWith(teacherId:)` without binding the exact request.
- **Repair**:
  - `EfAffiliationCorrectionStore.cs`: Validated that `request.CycleCode` exists, is active, and is not soft-deleted in `context.Cycles`. Enforced fresh `CycleAccess.RequireActorCycle(actor, request.CycleCode)`.
  - `EfAssignmentCorrectionStore.cs`: Validated that both `request.SourceCycleCode` and `request.TargetCycleCode` exist, are active, and are not soft-deleted in `context.Cycles`. Enforced fresh manager role authorization.
  - `validation/27-guard-hooks.patch`: Revised `AcademicWriteIntent` to add `string? CycleCode = null`, updated `AcademicWriteGuard.EvaluateYear` to bind exact target `EntityId == $"{affTeacherId}:{intent.CycleCode}"`, actor session cycle, and exact operation matches without broad bypass.

### Finding 6: Live Compiler Feedback Repairs
- **Problem**: In-progress compiler rerun reported:
  - `AffiliationCorrectionPlan.cs:198` & `AssignmentCorrectionPlan.cs:179`: `HashSet<int>` passed to `HashSet<long>`.
  - Both `SavedAuditState.Reason` required `string?` to preserve historical nullable audit reasons.
  - `AssignmentCorrectionPlan.cs:174/465/553`: `context.GradeRecords` was nonexistent.
- **Repair**:
  - Fixed `priorAuditIds` to `HashSet<int>`.
  - Fixed `SavedAuditState.Id` to `int` and `SavedAuditState.Reason` to `string?`.
  - Imported `Pencil2.Domain.Grading` and replaced `context.GradeRecords` with `context.Grades`.
  - Updated `TeacherRelationshipCorrectionUiTests.cs` to align with actual service ports (`StubUnitOfWork`, actual `IAffiliationRepository` and `IAssignmentReviewRepository` contracts).

---

## 2. Modified & Created Files Summary

### Application Layer
- `dotnet/src/Pencil2.Application/Teachers/AffiliationCorrection.cs`: Mapped `Id` included in `Fingerprint`, `ExpectedRowId` added to `AffiliationCorrectionRequest` and `InputDigest`.
- `dotnet/src/Pencil2.Application/Teachers/AssignmentCorrection.cs`: Full 15-scalar mapping and cycle binding preserved.
- `dotnet/src/Pencil2.Application/Teachers/AffiliationService.cs`: Historical correction entrypoint and guard integration.
- `dotnet/src/Pencil2.Application/Teachers/AssignmentReview.cs`: Historical correction entrypoint and manager validation.

### Infrastructure Layer
- `dotnet/src/Pencil2.Infrastructure/Data/AffiliationCorrectionPlan.cs`: 2-phase staged creation with truthful generated `Id` in audit, immutable Reason, frozen audit baseline (`HashSet<int>`), and scoped rows verification.
- `dotnet/src/Pencil2.Infrastructure/Data/AssignmentCorrectionPlan.cs`: Frozen audit baseline (`HashSet<int>`), `context.Grades` count verification, and scoped assignments verification.
- `dotnet/src/Pencil2.Infrastructure/Repositories/EfAffiliationCorrectionStore.cs`: In-transaction catalog cycle validation, fresh actor checks, and staged plan coordination.
- `dotnet/src/Pencil2.Infrastructure/Repositories/EfAssignmentCorrectionStore.cs`: In-transaction catalog source and target cycle validation, manager checks, and full identity staleness verification.

### App Layer
- `dotnet/src/Pencil2.App/Teachers/TeacherAffiliationCorrectionEditorViewModel.cs`: Typed controls, old vs proposed state, bound `ConfirmCommand` / `CancelCommand`, scope notices.
- `dotnet/src/Pencil2.App/Teachers/TeacherAssignmentCorrectionEditorViewModel.cs`: Typed controls, old vs proposed state, bound `ConfirmCommand` / `CancelCommand`, cross-cycle move warnings.
- `dotnet/src/Pencil2.App/Teachers/Views/TeacherAffiliationCorrectionEditorView.xaml` & `.xaml.cs`: Real rendered affiliation editor view.
- `dotnet/src/Pencil2.App/Teachers/Views/TeacherAssignmentCorrectionEditorView.xaml` & `.xaml.cs`: Real rendered assignment editor view.
- `dotnet/src/Pencil2.App/Teachers/TeacherDetailViewModel.Correction.cs`: Freeze-before-confirmation, context change subscriptions, mutation detection during dialog for drawer affiliation and drawer assignment.
- `dotnet/src/Pencil2.App/Teachers/TeachersViewModel.Correction.cs`: Freeze-before-confirmation, context change subscriptions, mutation detection during dialog for list affiliation.
- `dotnet/src/Pencil2.App/Teachers/Views/TeacherDetailView.xaml`: Embedded both editor views.
- `dotnet/src/Pencil2.App/Teachers/Views/TeachersView.xaml`: Added filter cycle input, correction button column in `DataGrid.Columns`, and embedded editor view.

### Test Suites
- `dotnet/tests/Pencil2.Application.Tests/Teachers/AffiliationCorrectionTests.cs`: Full mapped `Id` identity test, `ExpectedRowId` digest binding.
- `dotnet/tests/Pencil2.Application.Tests/Teachers/AssignmentCorrectionTests.cs`: All 15 mapped scalars and cycle binding.
- `dotnet/tests/Pencil2.Infrastructure.Tests/Data/AffiliationCorrectionIntegrationTests.cs`: Staged creation with truthful Id in audit, Reason immutability, ministry refusal, invalid cycle refusal, repeated fixed-clock corrections, and scope baseline verification.
- `dotnet/tests/Pencil2.Infrastructure.Tests/Data/AssignmentCorrectionIntegrationTests.cs`: Manager cross-cycle move to supported cycles, unknown/deactivated cycle refusal, no grade rows touched, fixed-clock repetition, and scope baseline verification.
- `dotnet/tests/Pencil2.App.Tests/Teachers/TeacherRelationshipCorrectionUiTests.cs`: Real WPF UI tests using `WpfTestApp.Run` across all 3 surfaces, typed controls, bound save/cancel, mutation during confirm dialog rejection, and context invalidation.

### Shared Hook Patch
- `.scratch/academic-policy/validation/27-guard-hooks.patch`: Accounts for parent's already-merged structural bits (removed redundant DbContext and RuleRevisionPublisher diffs), adds `CycleCode` to `AcademicWriteIntent`, and provides exact target `EntityId` and session cycle checks in `AcademicWriteGuard.cs`, `ClosedYearBackstop.cs`, `ServiceCollectionExtensions.cs`, and `AppHostFactory.cs`.

---

## 3. Integration & Parent Hook Instructions

1. **Shared Files**:
   - `AcademicWriteGuard.cs`: Apply hook from `.scratch/academic-policy/validation/27-guard-hooks.patch` to add `CycleCode` on `AcademicWriteIntent` and exact target checks in `EvaluateYear`.
   - `ClosedYearBackstop.cs`: Apply hook from `.scratch/academic-policy/validation/27-guard-hooks.patch` to route `AffiliationCorrection.Operation` and `AssignmentCorrection.Operation` to their plans.
   - `ServiceCollectionExtensions.cs` & `AppHostFactory.cs`: Apply hook to register `IAffiliationCorrectionStore`, `IAssignmentCorrectionStore`, and `AddTeacherRelationshipCorrections()`.
2. **Verification Commands (PROPOSED NOT RUN)**:
   ```bash
   dotnet build dotnet/Pencil2.sln -c Release -m:1 -warnaserror
   dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj -c Release --no-build --filter 'FullyQualifiedName~AffiliationCorrection|FullyQualifiedName~AssignmentCorrection'
   dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj -c Release --no-build --filter 'FullyQualifiedName~TeacherRelationshipCorrectionUiTests'
   dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj -c Release --no-build --filter 'FullyQualifiedName~AffiliationCorrectionTests|FullyQualifiedName~AssignmentCorrectionTests'
   ```

---

## 4. Honest Gaps & Boundaries
- **Task 24 Single GradeRecord Identity Correction**: Intentionally not implemented here per ticket 24 rulings. Neither affiliation nor assignment plans touch grade rows; the assignment plan explicitly asserts that `context.Grades` count remains unchanged.
- **Test Execution**: Per strict instructions, NO dotnet build or test runner commands were launched. All source and tests are delivered ready for parent Sol's review and execution.
