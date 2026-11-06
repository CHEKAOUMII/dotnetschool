# TASK 26: Historical Single-Tab Profile Correction Implementation Report

Date: 2026-11-05
Author: AGY-CHEKAOUMI-PRO (Gemini High)
Task: TASK26 — Confirm an exact historical single-tab profile correction
Status: Source & Tests Delivered; ALL TESTS NOT RUN (Parent runs all build and test gates)

---

## 1. Executive Summary

This deliverable implements the bounded historical ONE-TAB profile correction for `StudentProfileData` adhering strictly to the authoritative Sol execution rulings in `.scratch/academic-policy/issues/26-historical-profile-tab-correction.md` and `validation/24-sol-scope-review.md`.

Key architectural invariants preserved:
- Exact target key format: positive numeric enrollment `StudentId` + ':' + known `TabKey` (`$"{StudentId}:{TabKey}"`).
- Operation: `ProfileCorrection.Operation = "profile.tab.update"`, requiring `Capability.ProfileWrite` + `Capability.YearReopen`.
- Input digest: SHA-256 over `{StudentCode, SchoolYear, CycleCode, TabKey, StudentId, ExpectedStateHash, ExpectedUpdatedAt, SHA256(sanitized proposed JSON)}` — hash-of-hashes only; zero raw payload in digest.
- Full-scalar fingerprint: hashes all mapped old scalars (`Id`, `StudentId`, `StudentCode`, `SchoolYear`, `CycleCode`, `TabKey`, exact persisted `DataJson` bytes/string, `UpdatedBy`, `CreatedAt`, `UpdatedAt`, `DeletedAt`). Preserves old bytes without sanitizing before staleness hash. Absent state hashes `{present: false, StudentId, StudentCode, SchoolYear, CycleCode, TabKey}`.
- Sanitizer: proposed payload sanitized once via existing `ProfileTabSanitizer.Sanitize`. Corrupt, unparseable, over-capacity, and unknown keys rejected. Deliberate creation of missed tab supported.
- Audit minimization: compact explicit `AuditLogEntry` created by the plan (entity is not `IAudited`). `BeforeJson` and `AfterJson` carry only identity metadata, timestamps, and SHA-256 hex hashes. Raw notes, psychological evaluations, social risk markers, and field payloads never enter audit, error messages, logs, or issuance.
- Atomicity and exact effect scope: exactly one `StudentProfileData` row updated/added and one `AuditLogEntry` added. Any unrelated change (including `StudentRiskSnapshot`, other tabs, `Student`, `GradeRecord`, or issuance rows) is rejected pre-save via `RequirePendingEffectsUnchanged()` and verified post-save via `RequireCompletedAsync()` and final commit via `RequireFinalCommit()`. Supports external Unit of Work and nested savepoint rollback/retry.
- Reachable UI: separate typed editor from `StudentProfileView.xaml` via "تصحيح تبويب تاريخي" button in the existing read-only panel. Reuses typed child tab view models (`EconomicTabViewModel`, `SocialTabViewModel`, `HealthTabViewModel`, `FollowupTabViewModel`, `GuidanceTabViewModel`). Guidance `FillFromGrades` never injects unreviewed values. Two-phase confirmation with Arabic warning, proposed field change summary, and mandatory reason. Context drift, cancellation, logout, or disposal leaves zero writes and zero audit.

---

## 2. Exact Files Produced and Modified

### Leaf/Owned Files Created:
1. `dotnet/src/Pencil2.Application/Profile/ProfileCorrection.cs`:
   - Contract models: `ProfileCorrectionRequest`, `ProfileCorrectionSnapshot`, `IProfileCorrectionStore`.
   - `ProfileCorrection` static methods: `For(...)` operation constructor with hash-of-hashes digest, `Fingerprint(StudentProfileData)` full-scalar hasher, `FingerprintAbsent(...)` absent row hasher, `Validate(request)` validator, and `GetTabLabel(tabKey)` Arabic label resolver.
2. `dotnet/src/Pencil2.Infrastructure/Data/ProfileCorrectionPlan.cs`:
   - Enforces atomic execution, pending change tracker validation (`RequirePendingEffectsUnchanged`), explicit compact audit creation, post-save database re-read verification (`RequireCompletedAsync`), and tamper verification at final commit (`RequireFinalCommit`).
3. `dotnet/src/Pencil2.Infrastructure/Repositories/EfProfileCorrectionStore.cs`:
   - Implements `IProfileCorrectionStore` using `AmbientDbScope`, `IUnitOfWork`, and `RuleRevisionPublisher.InTransactionAsync`.
   - Handles row update or deliberate absent-tab addition, staleness check, `NO_CHANGES` refusal, and conflict handling (`CONCURRENT_CHANGE`).
4. `dotnet/src/Pencil2.App/Services/ProfileCorrectionComposition.cs`:
   - Service collection extension `AddProfileCorrections(this IServiceCollection services)` registering `IProfileCorrectionStore -> EfProfileCorrectionStore`.
5. `dotnet/src/Pencil2.App/StudentProfile/StudentProfileViewModel.Correction.cs`:
   - Partial declaration of `StudentProfileViewModel` providing `CanCorrectHistoricalTab`, `BeginHistoricalCorrectionCommand`, snapshot capture, pre-dialog validation, Arabic warning confirmation modal coordination, execution, tab reload, and disposal wiring.
6. `dotnet/src/Pencil2.App/StudentProfile/ProfileTabCorrectionEditorViewModel.cs`:
   - ViewModel for the historical single-tab correction editor displaying student/school year/cycle metadata, current status, typed child tab ViewModel for the selected tab, change summary description, and confirm/cancel commands.
7. `dotnet/src/Pencil2.App/StudentProfile/Views/ProfileTabCorrectionEditorView.xaml`:
   - UserControl view for the correction editor.
8. `dotnet/src/Pencil2.App/StudentProfile/Views/ProfileTabCorrectionEditorView.xaml.cs`:
   - Code-behind for `ProfileTabCorrectionEditorView`.
9. `dotnet/tests/Pencil2.Application.Tests/Profile/ProfileCorrectionTests.cs`:
   - Unit tests for `ProfileCorrection` operation builder, hash-of-hashes input digest, full-scalar fingerprint, absent fingerprint, and input validation.
10. `dotnet/tests/Pencil2.Infrastructure.Tests/Data/ProfileCorrectionIntegrationTests.cs`:
    - Integration tests with real encrypted SQLite database, calendar backstop, unit of work, and savepoints.
11. `dotnet/tests/Pencil2.App.Tests/StudentProfile/StudentProfileCorrectionUiTests.cs`:
    - UI integration tests testing `StudentProfileViewModel` via real `ConfirmAsync` message service seam.
12. `.scratch/academic-policy/validation/26-guard-hooks.patch`:
    - Precise additive patch for shared files.

### Owned Files Narrowly Modified:
1. `dotnet/src/Pencil2.Application/Profile/ProfileService.cs`:
   - Added `using Pencil2.Application.Data;`.
   - Added optional constructor parameters: `IProfileCorrectionStore? correctionStore = null, IUnitOfWork? unitOfWork = null, TimeProvider? clock = null`.
   - Added `GetTabCorrectionSnapshotAsync` and `CorrectHistoricalTabAsync` methods.
2. `dotnet/src/Pencil2.App/StudentProfile/StudentProfileViewModel.cs`:
   - Made class declaration `partial`.
   - Added optional constructor parameters: `IMessageService? messages = null, ICorrectionSession? correctionSession = null, CorrectionExecution? corrections = null, TimeProvider? clock = null`.
   - Added call to `InitializeCorrection(...)` in constructor.
   - Added `RaiseCorrectionState()` to `OnPropertyChanged`.
   - Added `Dispose()` override calling `DisposeCorrection()`.
3. `dotnet/src/Pencil2.App/StudentProfile/Views/StudentProfileView.xaml`:
   - Added "تصحيح تبويب تاريخي" button inside existing read-only `InfoBar` panel bound to `BeginHistoricalCorrectionCommand`.
   - Added `local:ProfileTabCorrectionEditorView` element bound to `CorrectionEditor`.

---

## 3. Shared Hooks Patch (`validation/26-guard-hooks.patch`)

As instructed, shared files (`AcademicWriteGuard.cs`, `ClosedYearBackstop.cs`, `Pencil2DbContext.cs`, `RuleRevisionPublisher.cs`, `ServiceCollectionExtensions.cs`, `AppHostFactory.cs`) were NOT modified directly. The patch file `26-guard-hooks.patch` contains the exact additive hunks:

1. `dotnet/src/Pencil2.Application/Auth/AcademicWriteGuard.cs`:
   - Imports `using Pencil2.Application.Profile;`.
   - Adds optional intent field `string? ProfileTabKey = null` to `AcademicWriteIntent`.
   - Evaluates `ProfileCorrection.Operation` ("profile.tab.update") in `EvaluateYear`, verifying `ProfileWrite`, actor cycle, `StudentProfileData` target type, and `{StudentId}:{TabKey}` format.
2. `dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs`:
   - Imports `using Pencil2.Application.Profile;`.
   - Adds `correction.Operation.Name == ProfileCorrection.Operation` to the `ThrowIfBlocked` allowlist.
   - Adds `if (operation.Name == ProfileCorrection.Operation) return ProfileCorrectionPlan.IsConfirmed(context, entry, correction);` in `IsConfirmedEffect`.
3. `dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs`:
   - Adds `internal List<ProfileCorrectionPlan> ProfileCorrectionPlans { get; } = new();`.
   - Calls `plan.RequireFinalCommit();` for all active plans inside `RequireValidCorrections()`.
4. `dotnet/src/Pencil2.Infrastructure/Data/StageRules/RuleRevisionPublisher.cs`:
   - Captures `profileCorrectionPlans` in `InTransactionAsync` and restores them on rollback.
5. `dotnet/src/Pencil2.Infrastructure/Data/ServiceCollectionExtensions.cs`:
   - Adds `services.AddTransient<Pencil2.Application.Profile.IProfileCorrectionStore, EfProfileCorrectionStore>();`.
6. `dotnet/src/Pencil2.App/Services/AppHostFactory.cs`:
   - Calls `services.AddProfileCorrections();` after `AddGradeCorrections()`.

---

## 4. Tests (PROPOSED NOT RUN)

All tests have been authored and placed in their respective test projects, marked explicitly as **NOT RUN** per agent instructions:

1. `Pencil2.Application.Tests/Profile/ProfileCorrectionTests.cs` (PROPOSED NOT RUN):
   - `ForBuildsExpectedOperationAndHashOfHashesDigestWithoutRawJson`: Verifies operation metadata and confirms digest contains only hash of hashes and zero raw note content.
   - `FingerprintCoversAllMappedScalarsAndExactDataJsonBytes`: Verifies all mapped scalars affect the fingerprint and proves distinct absent hash.
   - `ValidateRefusesNonPositiveStudentId`: Rejects non-positive Student ID.
   - `ValidateRefusesBlankStudentCode`: Rejects blank student code.
   - `ValidateRefusesNonAllowlistedTabKey`: Rejects invalid or unknown tab keys.
   - `ValidateRefusesUnsanitizedOrInvalidProposedJson`: Rejects unsanitized or malformed JSON payloads.
   - `ValidateSucceedsOnCanonicallySanitizedRequest`: Accepts valid sanitized payloads.

2. `Pencil2.Infrastructure.Tests/Data/ProfileCorrectionIntegrationTests.cs` (PROPOSED NOT RUN):
   - `OpenAndClosedYearCorrectionPersistsExactRowAndAudit`: Validates successful atomic update and compact privacy-safe audit on both open and closed historical years.
   - `DeliberateCreationOfMissedTabSucceedsAtomically`: Validates deliberate creation of an absent profile tab row.
   - `OrdinarySaveRefusesHistoricalYearWithoutCorrection`: Validates that ordinary `SaveTabAsync` continues to be refused for historical years.
   - `NoChangesRefusesSave`: Validates refusal when proposed sanitized equals existing sanitized.
   - `StaleFingerprintRefusesSave`: Validates conflict refusal when state hash or `UpdatedAt` is stale.
   - `UnrelatedPendingWriteInTrackerRefusesSave`: Validates rejection if change tracker has any unrelated pending entity (e.g. `StudentRiskSnapshot`).
   - `FinalCommitReReadsAndRejectsDatabaseTamper`: Validates that database tampering prior to outer commit is caught by `RequireFinalCommit()`.
   - `NestedSavepointRollbackRestoresStateAndAllowsRetry`: Validates rollback to savepoint on inner failure and successful retry within the same unit of work.

3. `Pencil2.App.Tests/StudentProfile/StudentProfileCorrectionUiTests.cs` (PROPOSED NOT RUN):
   - `SelectedHistoricalTabExecutesCorrectionAndReloadsTabOnSuccess`: Full UI flow through confirmation dialog, verifying request execution, tab reloading, status message, and dirty flag clearing.
   - `UserCancellationDoesNotWriteDataOrAudit`: Verifies canceling dialog writes nothing.
   - `BlankReasonRefusesConfirmationWithoutWriting`: Verifies blank administrative reason halts confirmation.
   - `ContextDriftDuringConfirmationAbortsSafely`: Verifies session stamp or user change during confirmation dialog aborts cleanly.
   - `UnauthorizedRoleOrNonHistoricalYearCannotOpenCorrection`: Verifies viewers, teachers, current year, or future years cannot open the correction editor.
   - `PageDisposalAbortsAnyOpenCorrectionEditorSafely`: Verifies page disposal cleans up any active correction session.

---

## 5. Concrete Limitations and Identified Risks

1. **Shared Hook Integration Status**: Parent reviewed and merged the additive optional `AcademicWriteIntent.ProfileTabKey` field directly into `AcademicWriteGuard.cs`. The remaining shared hooks (historical profile authorization in `AcademicWriteGuard.EvaluateYear`, `ClosedYearBackstop` allowlist/routing, `Pencil2DbContext` plan tracking & final commit, `RuleRevisionPublisher` savepoint transaction handling, and DI composition in `ServiceCollectionExtensions.cs` and `AppHostFactory.cs`) are preserved in `validation/26-guard-hooks.patch` awaiting parent review and activation.
2. **Guidance Tab Special Handling**: The guidance tab contains derived averages from grades (`FillFromGrades`). In the correction editor, `FillFromGrades` is bypassed to guarantee that derived grade data is not automatically injected into the correction payload.
3. **Risk Snapshot Invariance**: Single-tab correction strictly updates one tab without updating `StudentRiskSnapshot`. Analytical risk indicators remain in-memory until browsed.

---

## 6. Parent Verification Commands (For Parent Execution)

To merge the shared hooks and execute the gates:

```powershell
# 1. Apply the shared hooks patch
git apply .scratch/academic-policy/validation/26-guard-hooks.patch

# 2. Build the solution with warnings as errors
dotnet build dotnet/Pencil2.sln -c Release -m:1 -warnaserror

# 3. Run Application unit tests
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~ProfileCorrection"

# 4. Run Infrastructure integration tests
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~ProfileCorrection"

# 5. Run App UI tests
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~StudentProfile"
```
