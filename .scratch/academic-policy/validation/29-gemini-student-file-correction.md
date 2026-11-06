# Task 29: Historical Student File Checklist Cell Correction Delivery Report

## 1. Executive Summary
- **Task**: 29 — Historical Student File Checklist Cell Correction (`student_file.update`).
- **Authorization**: Requires dual capabilities `StudentFilesWrite` + `YearReopen` under active cycle matching student's annual enrollment.
- **Scope**: Genuine historical academic year (`year < SchoolYearCalendar.FromTimeProvider(clock)` using standard August 1 – July 31 boundaries). Current and future academic years are refused.
- **Correction Boundary & Discipline**:
  - Target entity: `StudentFile`, composite entity id `{StudentId}:{DocKey}`.
  - `DocKey`: Opaque case-sensitive data string (trimmed non-blank, non-empty, preserving case, no synthetic enum).
  - One-cell restriction: On existing rows, only `IsPresent` and legitimate `UpdatedAt` change; student identity, school year, cycle, doc key, and other files remain immutable.
  - Unrecorded addition: Deliberately permits adding an unrecorded file cell for the student with generated primary identity and synchronized timestamps (`CreatedAt = UpdatedAt = UtcNow`).
  - Automatic auditing: `StudentFile` is `IAudited`. EF interceptor executes two-phase save (`SaveWithAudit`), capturing the real generated entity ID in `audit_log`, stamping matching timestamps and actor/reason details.
  - Tamper & side-effect verification: `StudentFileCorrectionPlan` asserts exactly one `StudentFile` write and exactly one matching `AuditLogEntry`, verifying before/after snapshots and refusing hostile SQL or extra audit insertions.
  - Savepoint isolation: Executes inside `RuleRevisionPublisher.InTransactionAsync` savepoint, allowing outer caller transaction work to survive and retry on correction failure.
- **Test Execution**: `ALL TESTS NOT RUN` by subagent in accordance with instructions. Builds, formatters, and test runners are exclusively reserved for parent Sol.

---

## 2. Deliverables & Created/Modified Files

### Application Layer
- [StudentFileCorrection.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Students/StudentFileCorrection.cs):
  - Request record `StudentFileCorrectionRequest`, snapshot record `StudentFileCorrectionSnapshot`, store contract `IStudentFileCorrectionStore`.
  - Core domain helper `StudentFileCorrection`: operation name `student_file.update`, input validation, and SHA-256 fingerprint generation (`Fingerprint` / `FingerprintAbsent`).
- [StudentCommands.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Students/StudentCommands.cs):
  - Made partial; added optional `IStudentFileCorrectionStore? fileCorrections = null` constructor parameter and `CorrectHistoricalStudentFileAsync` application entrypoint.

### Infrastructure Layer
- [StudentFileCorrectionPlan.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/StudentFileCorrectionPlan.cs):
  - `IStudentFileCorrectionPlan` and `StudentFileCorrectionPlan` implementation.
  - Tracks single file entry, asserts exact single entity modification/creation, binds audit row, and enforces pre-commit invariants (`RequireCompletedAsync`, `RequirePendingEffectsUnchanged`, `RequireFinalCommit`).
  - Rejects hostile SQL modifications, unexpected entities, or extraneous audit rows.
- [EfStudentFileCorrectionStore.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentFileCorrectionStore.cs):
  - Implements `IStudentFileCorrectionStore` using ambient DB scope and unit of work.
  - Reads accurate snapshots with canonical `StateHash`.
  - Executes one-cell updates or additions within `RuleRevisionPublisher.InTransactionAsync` savepoint boundary and registers the active plan with `Pencil2DbContext`.

### UI Layer (WPF / MVVM)
- [StudentFileCorrectionEditorViewModel.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentFileCorrectionEditorViewModel.cs):
  - Editor VM presenting student details, document key, old status, and toggle for proposed status.
  - Computes localized Arabic change summary (`DescribeChanges()`) and manages `ConfirmCommand` / `CancelCommand`.
- [StudentFileCorrectionEditorView.xaml](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/Views/StudentFileCorrectionEditorView.xaml) & [.xaml.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/Views/StudentFileCorrectionEditorView.xaml.cs):
  - Right-to-left UI card with status radio buttons, Arabic warning consequences, and action buttons.
- [StudentFilesViewModel.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentFilesViewModel.cs):
  - Extended to support selection of student and doc key (`SelectedDocKey` or `NewDocKeyInput`).
  - Enforces `CanCorrectHistoricalFile` requiring `YearReopen` + `StudentFilesWrite` on historical years.
  - Manages `BeginHistoricalCorrectionAsync` and `ConfirmHistoricalFileCorrectionAsync` with mandatory reason prompt (`ConfirmRequest`), cancellation token linking, and drift detection.
- [StudentFilesView.xaml](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/Views/StudentFilesView.xaml):
  - Added student selection panel with document picker combo, new document text input, status indicator, correction trigger button, and embedded correction editor container.
- [StudentFileCorrectionComposition.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/StudentFileCorrectionComposition.cs):
  - DI registration helper `AddStudentFileCorrections` registering `IStudentFileCorrectionStore` -> `EfStudentFileCorrectionStore`.

### Test Suites
- [StudentFileCorrectionTests.cs](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.Application.Tests/Students/StudentFileCorrectionTests.cs):
  - Application unit tests covering operation name, fingerprint digests (all 9 scalar variations), absent state hashes, and validation rules.
- [StudentFileCorrectionIntegrationTests.cs](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.Infrastructure.Tests/Data/StudentFileCorrectionIntegrationTests.cs):
  - Infrastructure integration tests covering:
    - Existing file status update and audit creation.
    - Unrecorded file cell addition with generated surrogate key and matching audit entity ID.
    - Rejection of ordinary non-correction writes in closed/historical years.
    - Missing confirmation and replay refusal.
    - Stale state hash rejection (`BusinessRuleException("CONCURRENT_CHANGE")`).
    - Capability, actor, and cycle mismatch refusal (testing with real `Roles.Teacher` lacking `YearReopen`).
    - Savepoint rollback preserving caller pre-existing work and allowing retry.
    - Hostile extra audit rejection.
    - Moving clock advancing timestamp verification.
    - Hostile SQL tampering detection before final commit.
- [StudentFilesCorrectionUiTests.cs](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.App.Tests/Students/StudentFilesCorrectionUiTests.cs):
  - App UI and MVVM tests covering:
    - Selection and opening of correction editor.
    - Unrecorded document key input.
    - Arabic diff generation (`DescribeChanges`).
    - Mandatory reason enforcement (blank reason refusal).
    - Dialog cancellation and manual cancellation.
    - Session context drift invalidation.
    - Permission and school year guard assertions.
    - Rendered WPF visual tree inspection via `WpfTestApp.Run`.
    - Composition test verifying `AddStudentFileCorrections` registers `IStudentFileCorrectionStore`.

---

## 3. Parent-Owned Hooks Patch
Parent merged the structural `StudentFileCorrectionPlans` collection and savepoint loop into `Pencil2DbContext` and `RuleRevisionPublisher`. The remaining hooks are provided in [.scratch/academic-policy/validation/29-guard-hooks.patch](file:///D:/Projects/dotnetschool/.scratch/academic-policy/validation/29-guard-hooks.patch):
1. `Pencil2.Application/Auth/AcademicWriteGuard.cs`:
   - Added `DocumentKey` to `AcademicWriteIntent`.
   - Added historical evaluation check allowing `StudentFileCorrection.Operation` with `Capability.StudentFilesWrite`.
2. `Pencil2.Infrastructure/Data/ClosedYearBackstop.cs`:
   - Added `StudentFileCorrection.Operation` to entry filter.
   - Added `StudentFileCorrectionPlan.IsConfirmed` delegation in `IsConfirmedEffect`.
3. `Pencil2.Infrastructure/Audit/AuditSaveChangesInterceptor.cs`:
   - Added `StudentFileCorrectionPlan.Current?.BindAuditStamp(context, now)` in `Capture`.
   - Added `StudentFileCorrectionPlan.Current?.BindAuditRow(context, file, audit)` in `AddAuditRows`.
4. `Pencil2.Infrastructure/Data/ServiceCollectionExtensions.cs`:
   - Registered `services.AddTransient<IStudentFileCorrectionStore, EfStudentFileCorrectionStore>()`.
5. `Pencil2.App/Services/AppHostFactory.cs`:
   - Added `services.AddStudentFileCorrections()`.

---

## 4. Verification Instructions for Parent Sol
Parent Sol may apply the patch and run:
```bash
git apply .scratch/academic-policy/validation/29-guard-hooks.patch
dotnet test dotnet/tests/Pencil2.Application.Tests --filter FullyQualifiedName~StudentFileCorrectionTests
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests --filter FullyQualifiedName~StudentFileCorrectionIntegrationTests
dotnet test dotnet/tests/Pencil2.App.Tests --filter FullyQualifiedName~StudentFilesCorrectionUiTests
```
