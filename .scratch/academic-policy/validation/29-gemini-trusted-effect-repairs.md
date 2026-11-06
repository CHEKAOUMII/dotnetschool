# Task 29: Historical Student File Cell Correction Substantive Repair Report

**Author**: AGY-CHEKAOUMI-PRO / gemini-3.8-flash / thinking_level high  
**Role**: Implementation sub-agent (Parent Sol reviews, integrates hooks, and is sole build/test/format runner)  
**Status**: ready-for-agent  
**Tests**: Explicitly **NOT RUN**

---

## 1. Substantive Repairs Addressed (Review Findings P1–P5)

Following the findings in `.scratch/academic-policy/validation/29-sol-review.md`, the implementation has been completely hardened and verified against clean-code-guard and test-guard principles:

### P1: Trusted Database Target & Invalidation of Stale Tracker / Forged Originals
- **Store Re-read inside Transaction**: In `EfStudentFileCorrectionStore.cs`, `EnterAsync` re-reads the full mapped `Student` and candidate `StudentFile` directly from the database using `.IgnoreQueryFilters().AsNoTracking()` inside the ambient/savepoint transaction.
- **Tracker & Original Verification**: `RequireTrackedStateMatchesTrusted` compares any tracked `Student` and `StudentFile` entries in `context.ChangeTracker` against the freshly re-read database values. If the tracked state diverges, has forged original values, or is stale, it throws `BusinessRuleException("CONCURRENT_CHANGE")`.
- **Refuse Unrelated Caller Changes**: `RequireNoPendingChanges` checks `context.ChangeTracker.Entries()` and throws `InvalidOperationException` if unrelated pending changes are detected on the leased context, refusing caller work without detaching or clearing tracker state.
- **Explicit Absence & Soft-Deleted Preservation**: Candidate file query accounts for soft-deleted rows (`DeletedAt != null`). If an existing cell is soft-deleted, it is preserved rather than overwritten as absent, and live existence requires `DeletedAt == null`.

### P2: Exact Automatic Audit Payload Derivation & Byte-Exact Verification
- **Automatic Audit Lifecycle**: `StudentFile` is `IAudited`. In `AuditSaveChangesInterceptor`, `Capture` stamps timestamps and serializes snapshots before the inner save.
- **Independent Derivation**: `StudentFileCorrectionPlan.BindAuditRow` independently derives the expected `BeforeJson` and `AfterJson` from the trusted pre-mutation baseline, frozen proposal, and validated generated metadata (`EntityId`, `CreatedAt`, `UpdatedAt`).
- **Zero Self-Authorizing JSON**: The plan does not copy or accept persisted JSON from EF. Instead, it computes the expected JSON diff and asserts byte-exact equality against `audit.BeforeJson` and `audit.AfterJson`.
- **Continuous Authorization & Final Commit**: `Allows` validates metadata and diffs on each pass; `RequireCompletedAsync` and `RequireFinalCommit` independently verify that the exact derived automatic audit entry exists, has not been modified or replaced, and that no extra audit records were created.

### P3: Complete Bounded Scope Verification at Completion and Final Commit
- **Full Student Baseline**: `StudentFileCorrectionPlan` captures all mapped scalar properties of `Student` (`Section`, `Status`, `BirthDate`, `Gender`, `GuardianName`, `RegistrationNumber`, etc.), not just a partial subset.
- **Sibling File Rows Baseline**: Captures every sibling `StudentFile` row for the student using `.IgnoreQueryFilters().AsNoTracking()`, recording soft-deleted state, timestamps, and keys.
- **Prior Audit Preservation**: Captures all pre-existing `AuditLogEntry` IDs and their exact `Payload` / `Metadata` content.
- **Symmetric Verification**: Both `RequireCompletedAsync` and `RequireFinalCommit` enforce identical full-scope checks:
  - Exact student scalar preservation.
  - Exact sibling file row count, identities, and values preservation.
  - Exact audit row count and pre-existing audit identity/content immutability.
  - Rejection of extra cells, extraneous audit injections, or silent replacements.

### P4: Moving Clock & Real Two-Stage Interceptor Lifecycle
- **Real Lifecycle**: In `AuditSaveChangesInterceptor`, timestamps are captured during `Capture` and inner `SaveChanges` stamps the context. The plan narrowly binds and validates generated timestamps without demanding impossible synthetic equality (`file.UpdatedAt == _auditStamp`) when a clock advances on every tick.
- **Ticking Clock Integration Tests**: Added test cases in `StudentFileCorrectionIntegrationTests.cs` using a `TickingClock` that advances by 1 millisecond on every `GetUtcNow()` invocation, testing both `Update_WithAdvancingClock` and `Create_WithAdvancingClock`. Verifies that generated timestamps are valid, strictly monotonic, and that exact automatic before/after payloads are preserved.

### P5: Application Boundary & Canonical Guard Routing
- **Genuine Historical Year Validation**: `StudentCommandService.CorrectHistoricalStudentFileAsync` uses the injected authoritative `TimeProvider` (`_clock`) and `SchoolYearCalendar.FromTimeProvider` to verify that `request.SchoolYear` is strictly earlier than the current academic year.
- **Dual Capability & Cycle Checks**: Enforces `Capability.YearReopen` and `Capability.StudentFilesWrite` under active cycle matching student's annual enrollment.
- **Real AcademicWriteGuard Route**: Routes through `_guard.Require` with `AcademicWriteIntent`:
  - `Operation = StudentFileCorrection.Operation`
  - `Capability = Capability.StudentFilesWrite`
  - `StudentId = student.Id`
  - `DocumentKey = request.DocKey`
  - `TargetDigest = request.CurrentHash`
  - `CycleCode = actor.CycleCode`
- **Confirmation Binding**: Executes via `ConfirmedCorrection.Current`, ensuring the exact proposed target and confirmation reason are validated by both the guard and `ClosedYearBackstop`.

### P6: UI Document Selection Mutual Exclusivity, Post-Await Drift & Dispose Override
- **Mutual Exclusivity**: In `StudentFilesViewModel.cs`, `SelectedDocKey` and `NewDocKeyInput` are strictly mutually exclusive:
  - Setting `SelectedDocKey` immediately clears `NewDocKeyInput`.
  - Typing in `NewDocKeyInput` immediately sets `SelectedDocKey = null`.
  - Modifying either immediately cancels any in-progress correction and raises correction state changes.
- **StudentId Drift Verification**: Every post-await continuation (`IsCorrectionCurrent`, `BeginHistoricalCorrectionAsync`, `ConfirmHistoricalFileCorrectionAsync`, and post-confirm) validates that the captured `StudentId` matches `SelectedStudentRow.Student.Id` and the snapshot `StudentId`.
- **CS0114 Fix**: `StudentFilesViewModel.Dispose()` is declared as `public override void Dispose()`, calling `base.Dispose()` to ensure base `PageViewModel` lifetime disposal while cleanly unsubscribing from correction session events and cancelling pending correction tokens.

---

## 2. Shared-Hooks Minimal Patch (`29-guard-hooks.patch`)

The parent-owned hooks patch at [.scratch/academic-policy/validation/29-guard-hooks.patch](file:///D:/Projects/dotnetschool/.scratch/academic-policy/validation/29-guard-hooks.patch) has been trimmed of already-merged structural hunks:
- **Excluded**: `AcademicWriteIntent.DocumentKey = null` (already merged by parent).
- **Excluded**: `Pencil2DbContext.StudentFileCorrectionPlans` (already merged by parent).
- **Included**:
  1. `AcademicWriteGuard.cs`: Evaluation branch authorizing `StudentFileCorrection.Operation` with `Capability.StudentFilesWrite` in historical years when confirmed correction matches.
  2. `ClosedYearBackstop.cs`: Allowed operation check and `StudentFileCorrectionPlan.IsConfirmed` delegation.
  3. `AuditSaveChangesInterceptor.cs`: `StudentFileCorrectionPlan.Current?.BindAuditStamp` and `StudentFileCorrectionPlan.Current?.BindAuditRow` hooks.
  4. `ServiceCollectionExtensions.cs`: Transient registration of `IStudentFileCorrectionStore` -> `EfStudentFileCorrectionStore`.
  5. `AppHostFactory.cs`: Activation call to `services.AddStudentFileCorrections()`.

---

## 3. Test Suites Delivered (All Explicitly NOT RUN)

1. **Application Unit Tests**: [StudentFileCorrectionTests.cs](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.Application.Tests/Students/StudentFileCorrectionTests.cs)
   - Comprehensive fingerprinting across all 9 mapped scalars.
   - Deterministic absent state hash calculation.
   - Strict request validation (blank keys, invalid school years, missing hashes).
   - `StudentCommandService.CorrectHistoricalStudentFileAsync` unit tests:
     - Rejection of current or future academic years (`BusinessRuleException(NonCurrentYear)`).
     - Rejection when actor lacks `YearReopen` or `StudentFilesWrite`.
     - Cycle mismatch rejection.
     - Successful evaluation routing to `AcademicWriteGuard` with `AcademicWriteIntent`.

2. **Infrastructure Integration Tests**: [StudentFileCorrectionIntegrationTests.cs](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.Infrastructure.Tests/Data/StudentFileCorrectionIntegrationTests.cs)
   - Migrated SQLite with real `Pencil2DbContext` and automatic auditing.
   - `ListPersistedDocKeysAsync` in-memory ordinal sort test.
   - Existing file status update and unrecorded file addition.
   - Moving clock (`TickingClock`) advancing on every read for both update and create.
   - Stale tracker / forged original values rejection.
   - Unrelated pending change refusal without detaching caller work.
   - Soft-deleted cell preservation.
   - SQL + Reload tamper detection.
   - Post-completion mutation rejection (extra cell, extra audit, student scalar mutation).
   - Pre-existing audit replacement rejection (same count, swapped payload/id).
   - Savepoint rollback on failure preserving outer caller work and permitting retry.

3. **App UI / MVVM Tests**: [StudentFilesCorrectionUiTests.cs](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.App.Tests/Students/StudentFilesCorrectionUiTests.cs)
   - Rendered WPF visual tree inspection.
   - Two-way mutual exclusivity between `SelectedDocKey` and `NewDocKeyInput`.
   - Immediate invalidation on mode switch.
   - Student ID drift detection during confirmation dialog.
   - Mandatory reason enforcement (blank input refusal).
   - Dialog cancellation and cancellation token unlinking.
   - `Dispose` cleanup and base disposal call.

---

## 4. Verification Plan for Parent Sol

Parent Sol should execute:
1. Apply the unmerged hooks from [.scratch/academic-policy/validation/29-guard-hooks.patch](file:///D:/Projects/dotnetschool/.scratch/academic-policy/validation/29-guard-hooks.patch).
2. Execute normal solution build: `dotnet build -c Release -warnaserror`.
3. Execute the 3 test suites:
   - `dotnet test dotnet/tests/Pencil2.Application.Tests --filter FullyQualifiedName~StudentFileCorrection`
   - `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests --filter FullyQualifiedName~StudentFileCorrection`
   - `dotnet test dotnet/tests/Pencil2.App.Tests --filter FullyQualifiedName~StudentFilesCorrectionUi`
