# Task 30: Historical Grade Teacher Identity Correction Delivery Report

## 1. Executive Summary
- **Task**: 30 — Historical Grade Teacher Identity Correction (`grade.teacher.update`).
- **Authorization**: Requires `GradesWrite` + `TeachersWrite` + `YearReopen` AND actual manager roles `Admin`, `Principal`, or `Developer` (`AssignmentReviewService.IsManager`; `Roles.Director` does not exist).
- **Scope**: Genuine historical academic year (`year < SchoolYearCalendar.FromTimeProvider(clock)` using standard August 1 – July 31 boundaries). Current and future academic years are strictly refused.
- **Canonical Target Teacher & Affiliation Discipline**:
  - Requires positive canonical target `TeacherId > 0`.
  - Target teacher must be active in the same academic year (`teacher.SchoolYear == grade.SchoolYear`, `teacher.Active == true`, `teacher.DeletedAt == null`).
  - Target teacher must have an effective, active cycle affiliation for the grade's cycle (`TeacherCycleAffiliation.IsActive == true` and `CycleCode == grade.CycleCode`).
  - Target state is reviewed and frozen in `ReviewedTeacherTarget` before confirmation; re-read and validated freshly inside the transaction, with drift refused.
  - `TeacherName` is derived solely from the canonical target entity (`targetTeacher.FullName`), and new `TeacherResolution = "resolved"`. Neither name nor resolution is caller-editable; arbitrary strings, unlinking, and teacher creation are blocked.
  - Old resolution is preserved in the full 22-property SHA-256 fingerprint without assuming database enum constraints.
- **Exact Bounded Mutation**:
  - Target entity: `GradeRecord`, single existing row identified by canonical invariant `GradeId`.
  - Exactly `TeacherId`, `TeacherName`, and `TeacherResolution` change alongside legitimate advancing `UpdatedAt`.
  - Every other mapped scalar remains intact: `Grade`, `Absence`, `StudentCode`, `Section`, `Subject`, `SubjectCode`, `Assessment`, `Semester`, `MassarStudentId`, `SourceFileName`, `SourceSha256`, `ImportBatchId`, `CreatedAt`, and `DeletedAt`.
  - Transient `[NotMapped]` property `HasCellValue` is excluded from fingerprints and change tracking.
  - Change tracker integrity: rejects forged tracker originals and pending unrelated work without detaching.
  - Verification: independently asserts exact row, target teacher/affiliation stability, audit cardinality, and total grade scope at completion AND final commit.
- **Compact Teacher-Identity Audit & Interceptor Skip**:
  - `GradeRecord` is `IAudited`. To prevent duplicate generic audits and raw mark/file dumps, `GradeTeacherCorrectionPlan` produces one compact teacher-identity audit (`BeforeJson` and `AfterJson` hold only teacher identity metadata).
  - Supplies an exact managed-plan + same-confirmation interceptor skip in `AuditSaveChangesInterceptor.cs` (`GradeTeacherCorrectionPlan.IsManagedCorrectionEffect`), never an operation-name-only skip.
  - Prior audits are recorded and checked; missing, replaced, or backdated audits trigger rollback.
  - Advancing `TimeProvider` timestamps are validated within the legitimate write window `[startUtc, context.UtcNow]` rather than freezing a fragile pre-save guess.
- **Savepoint Isolation**:
  - Executes inside `RuleRevisionPublisher.InTransactionAsync` savepoint boundary, allowing outer caller transaction work to survive and retry if the correction fails.
- **UI Seam**:
  - Reachable directly from `GradesSheetsViewModel.SelectedRow` in `GradesSheetsView.xaml`.
  - Sibling teacher correction action button and dedicated `GradeTeacherCorrectionEditorView.xaml`.
  - Canonical teacher selector ComboBox populated from production directory/affiliations.
  - Localized Arabic consequence warning explaining that numeric marks remain intact and prior stored issuances are preserved while subsequent documents may reflect the updated teacher.
  - Proposal and opening stamp frozen before mandatory-reason dialog; cancels on blank reason, selection drift, or context mutation.
- **Test Execution Status**: `ALL TESTS EXPLICITLY NOT RUN`. The subagent runs no compilers, formatters, or test suites; execution is strictly reserved for parent Sol.

---

## 2. Deliverables & Created/Modified Files

### Application Layer
- [GradeTeacherCorrection.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Grades/GradeTeacherCorrection.cs):
  - Target records `ReviewedTeacherTarget`, `EligibleTeacherOption`, `GradeTeacherCorrectionRequest`, `GradeTeacherCorrectionSnapshot`.
  - Persistence port interface `IGradeTeacherCorrectionStore`.
  - Domain helpers `GradeTeacherCorrection`: operation constant `grade.teacher.update`, operation descriptor generator (`For`), request input validator (`Validate`), 22-property SHA-256 fingerprint generator (`Fingerprint`), and compact audit JSON serializer (`TeacherAuditJson`).
- [GradeStore.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Grades/GradeStore.cs):
  - Narrow seam extension to `GradeService`:
    - Constructor accepts optional `IGradeTeacherCorrectionStore? teacherCorrectionStore = null`.
    - Added `GetTeacherCorrectionSnapshotAsync`: checks manager role (`AssignmentReviewService.IsManager`), capabilities (`GradesWrite` + `TeachersWrite`), cycle match.
    - Added `ListEligibleTeachersAsync`: returns active affiliated teachers for the school year and cycle.
    - Added `CorrectHistoricalGradeTeacherAsync`: enforces genuine historical year, manager role, `YearReopen` + `GradesWrite` + `TeachersWrite`, cycle check, confirmed operation equality, and routes through `_guard.Require` with `AcademicWriteIntent`.

### Infrastructure Layer
- [GradeTeacherCorrectionPlan.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/GradeTeacherCorrectionPlan.cs):
  - Manages single-row grade teacher correction lifecycle.
  - Binds single `AuditLogEntry` with compact teacher metadata.
  - `Allows(entry)`: permits only the registered `GradeRecord` in `Modified` state with exact non-teacher property equality and `AuditLogEntry` in `Added` state; detects forged tracker originals.
  - `RequirePendingEffectsUnchanged()`: rejects unexpected pending changes in the tracker before `SaveChanges`.
  - `IsManagedCorrectionEffect(context, entry, correction)`: supplies exact managed-plan + same-confirmation hook for `ClosedYearBackstop` and `AuditSaveChangesInterceptor`.
  - `RequireCompletedAsync`: validates persisted database state against independent business expectations, verifies legitimate advancing timestamps, asserts prior audits preserved, detects extra/replaced audits, and confirms target teacher/affiliation stability.
  - `RequireFinalCommit()`: re-asserts all database invariants at final unit-of-work commit.
- [EfGradeTeacherCorrectionStore.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeTeacherCorrectionStore.cs):
  - Implements `IGradeTeacherCorrectionStore`.
  - `ReadSnapshotAsync`: reads untracked grade and student name, computes full SHA-256 fingerprint.
  - `ListEligibleTeachersAsync`: queries active `TeacherCycleAffiliation` rows for the year and cycle, joins active `Teacher` entities, and returns `EligibleTeacherOption` with affiliation IDs.
  - `CorrectAsync`: coordinates execution inside `_unitOfWork.ExecuteAsync` and `RuleRevisionPublisher.InTransactionAsync` savepoint; independently verifies actor manager roles, fresh untracked DB state, target teacher & affiliation validity, tracker cleanliness, applies changes, and verifies completion through the plan.

### UI Layer (WPF / MVVM)
- [GradeTeacherCorrectionEditorViewModel.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Grades/GradeTeacherCorrectionEditorViewModel.cs):
  - Presents student details, old teacher name / id / resolution, ComboBox of eligible teachers (`AvailableTeachers`), Arabic consequence warning notice, and `ConfirmCommand` / `CancelCommand`.
- [GradeTeacherCorrectionEditorView.xaml](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Grades/Views/GradeTeacherCorrectionEditorView.xaml) & [.xaml.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Grades/Views/GradeTeacherCorrectionEditorView.xaml.cs):
  - Right-to-left UI card with row context, warning InfoBar, ComboBox for candidate teacher selection, and confirmation/cancellation buttons.
- [GradesSheetsViewModel.TeacherCorrection.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Grades/GradesSheetsViewModel.TeacherCorrection.cs):
  - Sibling partial class of `GradesSheetsViewModel`.
  - `CanCorrectTeacher`: verifies historical year, active row, manager role (`AssignmentReviewService.IsManager`), and required capabilities (`YearReopen` + `GradesWrite` + `TeachersWrite`).
  - `BeginTeacherCorrectionAsync`: freezes context, fetches snapshot and eligible teachers, opens `TeacherCorrectionEditor`.
  - `ConfirmGradeTeacherCorrectionAsync`: freezes request, prepares `PendingCorrection`, requests mandatory reason via `messages.ConfirmAsync` with detailed Arabic warning, verifies no drift during dialog, executes correction, and reloads on success.
  - `CancelTeacherCorrection()` & `RaiseTeacherCorrectionState()`.
- [GradesViewModels.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Grades/GradesViewModels.cs):
  - Initialized `BeginTeacherCorrectionCommand` in constructor.
  - Updated `IsReadOnly` setter to raise teacher correction state.
  - Updated `Dispose()` to call `CancelTeacherCorrection()`.
- [GradesSheetsView.xaml](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Grades/Views/GradesSheetsView.xaml):
  - Added toolbar button "تصحيح هوية الأستاذ" bound to `BeginTeacherCorrectionCommand`.
  - Added container displaying `GradeTeacherCorrectionEditorView` when `TeacherCorrectionEditor` is active.
- [GradeTeacherCorrectionComposition.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/GradeTeacherCorrectionComposition.cs):
  - DI registration helper `AddGradeTeacherCorrections` registering `IGradeTeacherCorrectionStore` -> `EfGradeTeacherCorrectionStore`.

### Test Suites
- [GradeTeacherCorrectionTests.cs](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.Application.Tests/Grades/GradeTeacherCorrectionTests.cs):
  - Application unit tests covering:
    - Operation descriptor matching specification.
    - Full 22-property SHA-256 fingerprinting (mapped scalars tested individually; NotMapped `HasCellValue` confirmed ignored).
    - Validation rules (positive teacher ID, reviewed target consistency, active teacher & affiliation requirements).
    - Role gate enforcement (`Roles.Admin`, `Roles.Principal`, `Roles.Developer` allowed; `Roles.Teacher` and non-managers forbidden).
    - Current and future school years refusal (`AcademicWriteGuardErrorCodes.NonCurrentYear`).
- [GradeTeacherCorrectionIntegrationTests.cs](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.Infrastructure.Tests/Data/GradeTeacherCorrectionIntegrationTests.cs):
  - Guarded migrated SQLite integration tests covering:
    - Positive guarded correction: updates only `TeacherId`, `TeacherName`, `TeacherResolution = "resolved"`, and `UpdatedAt`. Every other scalar (grade, absence, student, section, subject, assessment, semester, source files, import batch, created/deleted timestamps) remains identical.
    - Compact teacher-only audit: verifies exactly 1 new audit with actor ID, cycle code, reason, and teacher-only JSON (no numeric or import dumps).
    - Advancing clock: verifies legitimate advancing timestamp stamping on both grade and audit without pre-save guess failures.
    - Target teacher drift: refusal when target teacher is inactivated or deleted in DB before save.
    - Target affiliation drift: refusal when target teacher cycle affiliation is inactivated or missing.
    - Stale snapshot / concurrent change refusal.
    - Forged tracker originals: detection and complete rollback.
    - Audit failure rollback: SQLite trigger aborting audit insertion triggers complete rollback.
    - Hostile extra audit detection and rollback.
    - Nested savepoint failure: failure inside correction savepoint rolls back only its savepoint; outer caller work survives and commits.
    - Replay refusal of already consumed confirmation.
- [GradeTeacherCorrectionUiTests.cs](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.App.Tests/Grades/GradeTeacherCorrectionUiTests.cs):
  - App UI and MVVM tests covering:
    - `CanCorrectTeacher` conditions (manager role, historical year, selected row).
    - `BeginTeacherCorrectionCommand` opening editor and populating eligible teachers.
    - ComboBox selection enabling `ConfirmCommand`.
    - Successful confirmation with reason executing correction and reloading data.
    - Blank reason or user cancellation aborting without write.
    - Context drift during dialog (session stamp change / logout) aborting correction.
    - Real rendered WPF visual tree check via `WpfTestApp.Run` verifying ComboBox bindings and button states.
    - DI composition test verifying `AddGradeTeacherCorrections` registration.

---

## 3. Parent-Owned Hooks Patch
The additive patch for parent-owned shared files is provided in [.scratch/academic-policy/validation/30-guard-hooks.patch](file:///D:/Projects/dotnetschool/.scratch/academic-policy/validation/30-guard-hooks.patch):
1. `Pencil2.Application/Auth/AcademicWriteGuard.cs`:
   - Adds historical evaluation check allowing `GradeTeacherCorrection.Operation` with `Capability.GradesWrite`, verifying matching `GradeId`, actor, cycle, and section.
2. `Pencil2.Infrastructure/Data/ClosedYearBackstop.cs`:
   - Adds `GradeTeacherCorrection.Operation` to entry filter and delegates to `GradeTeacherCorrectionPlan.IsConfirmed` in `IsConfirmedEffect`.
3. `Pencil2.Infrastructure/Audit/AuditSaveChangesInterceptor.cs`:
   - Adds exact managed-plan + same-confirmation interceptor skip for `GradeTeacherCorrection.Operation` using `GradeTeacherCorrectionPlan.IsManagedCorrectionEffect`.
4. `Pencil2.Infrastructure/Data/Pencil2DbContext.cs`:
   - Adds `GradeTeacherCorrectionPlans` collection and calls `plan.RequireFinalCommit()` in `RequireValidCorrections()`.
5. `Pencil2.Infrastructure/Data/StageRules/RuleRevisionPublisher.cs`:
   - Captures `gradeTeacherCorrectionPlans` array and restores it in the savepoint rollback `finally` block.
6. `Pencil2.Infrastructure/Data/ServiceCollectionExtensions.cs`:
   - Registers `services.AddTransient<IGradeTeacherCorrectionStore, EfGradeTeacherCorrectionStore>()`.
7. `Pencil2.App/Services/AppHostFactory.cs`:
   - Registers `services.AddGradeTeacherCorrections()`.

---

## 4. Verification Instructions for Parent Sol
Parent Sol may apply the patch and run:
```bash
git apply .scratch/academic-policy/validation/30-guard-hooks.patch
dotnet test dotnet/tests/Pencil2.Application.Tests --filter FullyQualifiedName~GradeTeacherCorrectionTests
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests --filter FullyQualifiedName~GradeTeacherCorrectionIntegrationTests
dotnet test dotnet/tests/Pencil2.App.Tests --filter FullyQualifiedName~GradeTeacherCorrectionUiTests
```
