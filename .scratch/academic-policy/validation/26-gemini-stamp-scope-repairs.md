# Gemini High Report: Historical Profile Tab Stamp and Scope Repairs

Date: 2026-11-06  
Issue: 26 - Confirm an exact historical single-tab profile correction  
Reference: `.scratch/academic-policy/validation/26-sol-stamp-scope-review.md`  
Status: ready-for-agent  
Tests: **ALL TESTS EXPLICITLY NOT RUN** (per instructions, no dotnet, MSBuild, test, or format commands were executed).

---

## 1. Overview and Problem Analysis

Parent review in `26-sol-stamp-scope-review.md` identified critical integrity boundaries in the profile tab correction implementation:
1. **Timestamp Stamping & Advancing Clock**:
   - `Pencil2DbContext.StampTimestamps` and `AuditSaveChangesInterceptor.Capture` stamp modified rows with `now` during `SaveChanges`.
   - In single-save updates, the audit's `AfterJson` and `stateHash` were previously calculated using the plan's initial `writeTime`, causing a state hash mismatch against the actually persisted row when the clock advances.
   - For missed-tab creation, the plan previously required `CreatedAt == initial writeTime`, whereas `StampTimestamps` overwrote it with later clock readings.
   - `MatchesAudit` previously deserialized `updatedAt` directly from the incoming `audit.AfterJson` being validated, self-authorizing its own expected value.
2. **Partial Scope and Audit Baseline**:
   - `OtherTabState` and `RiskState` baselines omitted critical mapped fields (`StudentId`, `CreatedAt`, `DeletedAt`, `Id`, etc.), leaving mutations to those columns undetected.
   - Baseline and completion queries omitted soft-deleted tabs, while final commit used `IgnoreQueryFilters()`, causing false failures on pre-existing deleted tabs.
   - Audit baseline was count-only, allowing prior audit replacement or mutation with preserved count to escape detection.
3. **Historical Scope Enforcement**:
   - Historical correction methods did not independently enforce that the data school year was strictly historical (prior to the current academic year) when accessed directly at the store or service boundary.

---

## 2. Technical Implementation

### A. Two-Phase Save Architecture for Updates and Creation

Both update and missed-tab creation now use explicit, narrow two-phase transactions:
- **Phase 1 (Row Staging & Persistence)**:
  - **Existing Row (`UpdatingRow`)**: Modifies only `DataJson` and `UpdatedBy` (confirmed actor ID). Change tracker strictly checks all protected scalars against `beforeValues`. `SaveChanges` is invoked; EF and DbContext stamping apply the authoritative `UpdatedAt` stamp.
  - **New Row (`InsertingRow`)**: Adds the new `StudentProfileData` row with request values, `UpdatedBy = actorId`. `SaveChanges` is invoked; database identity (`Id`) and timestamps (`CreatedAt`, `UpdatedAt`) are materialized.
- **Independent Validation of Materialized Metadata**:
  - `storedProfile` is read from the database and validated against frozen request, actor, and old state.
  - Permissible generated metadata (`Id > 0`, `CreatedAt`, `UpdatedAt`) is validated under strict constraints:
    - Must be UTC (`Kind == DateTimeKind.Utc`).
    - Truncated to millisecond (`Ticks % TimeSpan.TicksPerMillisecond == 0`).
    - Within range: `startTime <= stamp <= context.UtcNow`.
    - For new rows: `CreatedAt <= UpdatedAt`.
    - For existing rows: old `CreatedAt` is strictly preserved from `beforeValues`.
  - Once validated, generated metadata is frozen into `permittedGeneratedId`, `permittedGeneratedCreatedAt`, `permittedGeneratedUpdatedAt`.
- **Phase 2 (Truthful Evidence & Audit Persistence)**:
  - Post-state entity is constructed using the actual materialized identity and timestamps.
  - Truthful fingerprint is computed: `postStateHash = ProfileCorrection.Fingerprint(postEntity)`.
  - Expected `BeforeJson` and `AfterJson` payloads are pre-computed and frozen byte-for-byte.
  - Single `AuditLogEntry` is inserted into `context.AuditLog` with `UtcAt = permittedGeneratedUpdatedAt`, `ActorUserId = confirmation.ActorId`, and exact expected JSON.
  - Phase is set to `InsertingAudit`; `RequirePendingEffectsUnchanged` asserts exactly 1 pending entry (`_audit`).
  - `SaveChanges` is invoked to commit the audit row.
- **Completion & Final Commit (`RequireCompletedAsync` & `RequireFinalCommit`)**:
  - `MatchesAudit` compares stored audit byte-for-byte against `expectedAfterJson` and `expectedBeforeJson` without any deserialization from the untrusted audit payload.
  - `RequireFinalCommit` re-reads persisted row and audit from the database and asserts full scalar equality against frozen `savedRow` and `savedAudit`.

### B. Full Scope Verification & Pre-Existing Soft-Deleted Row Preservation

- **Consistent Query Filters**:
  `EnterAsync`, `VerifyScopeAsync`, and `RequireFinalCommit` all query `StudentProfileData` and `StudentRiskSnapshots` with `.IgnoreQueryFilters().AsNoTracking()`.
  Pre-existing soft-deleted rows (`DeletedAt != null`) are captured in the baseline and verified across completion and final commit. They are preserved and do not cause false count or mismatch failures.
- **Complete Mapped Fields for Other Tabs (`OtherTabState`)**:
  Captures and compares all 11 mapped properties:
  `Id`, `StudentId`, `StudentCode`, `SchoolYear`, `CycleCode`, `TabKey`, `DataJson`, `UpdatedBy`, `CreatedAt`, `UpdatedAt`, `DeletedAt`.
- **Complete Mapped Fields for Risk Snapshot (`RiskState`)**:
  Captures and compares all 10 mapped properties:
  `Id`, `StudentId`, `StudentCode`, `SchoolYear`, `RiskScore`, `RiskLevel`, `UpdatedBy`, `CreatedAt`, `UpdatedAt`, `DeletedAt`.
- **Full Audit Baseline Verification (`AuditBaselineEntry`)**:
  Captures all existing audit log entries for the target entity (`EntityType == "StudentProfileData" && EntityId == targetEntityId`) in `initialAuditsBaseline`.
  Verifies that every baseline audit entry remains byte-for-byte identical (`Id`, `UtcAt`, `ActorUserId`, `Action`, `EntityType`, `EntityId`, `CycleCode`, `Reason`, `BeforeJson`, `AfterJson`).
  Verifies `currentAudits.Count == initialAuditsBaseline.Count + 1`, and the only new audit entry is our planned, validated audit.
  Detects and rejects audit replacement, mutation with preserved count, or extra backdated audit injection.

### C. Independent Historical School Year Enforcement

- **`ProfileTabService`**:
  `GetTabCorrectionSnapshotAsync` and `CorrectHistoricalTabAsync` validate that `schoolYear` is valid format via `SchoolYearCalendar.ValidateSchoolYear` and strictly historical (`string.CompareOrdinal(schoolYear, currentYear) < 0`) using the injected `TimeProvider`. Throws `BusinessRuleException` with code `AcademicWriteGuardErrorCodes.NonCurrentYear` if current or future.
- **`EfProfileCorrectionStore`**:
  `ReadSnapshotAsync` and `CorrectAsync` independently call `RequireHistoricalYear(schoolYear, _clock)`. Direct store callers cannot bypass historical constraints.
- **`ProfileCorrectionPlan`**:
  `EnterAsync` independently checks `SchoolYearCalendar.ValidateSchoolYear` and `string.CompareOrdinal(request.SchoolYear, currentYear) < 0` against `context.UtcNow`.
- **`ProfileCorrection.Validate`**:
  Overloaded with optional `TimeProvider? clock = null` to validate historical constraint during request validation.

---

## 3. Files Modified and Scope Boundaries

### Owned Source Files
1. `dotnet/src/Pencil2.Infrastructure/Data/ProfileCorrectionPlan.cs`
   - Added `ProfileCorrectionPhase` (`UpdatingRow`, `InsertingRow`, `InsertingAudit`).
   - Implemented `InitializeUpdateAudit` and `InitializeNewRowAudit` with UTC-ms and time-range validation.
   - Removed self-authorizing JSON parse in `MatchesAudit`; now compares against derived `expectedAfterJson` byte-for-byte.
   - Extended `OtherTabState` and `RiskState` to cover all mapped entity properties.
   - Implemented `AuditBaselineEntry` to track and preserve exact prior audit identities and metadata.
   - Switched tab and risk baseline/completion/final queries to `.IgnoreQueryFilters().AsNoTracking()`.
2. `dotnet/src/Pencil2.Infrastructure/Repositories/EfProfileCorrectionStore.cs`
   - Implemented two-phase saves for existing row updates as well as missed-tab creation.
   - Injected optional `TimeProvider? clock = null`.
   - Added independent historical school year validation in `ReadSnapshotAsync` and `CorrectAsync`.
   - Maintained corrupt-old tab refusal and `NO_CHANGES` validation.
3. `dotnet/src/Pencil2.Application/Profile/ProfileService.cs`
   - Added independent historical year validation (`SchoolYearCalendar.ValidateSchoolYear` + comparison with `SchoolYearCalendar.FromTimeProvider(_clock)`) in `GetTabCorrectionSnapshotAsync` and `CorrectHistoricalTabAsync`.
   - Preserved ordinary `SaveTabAsync` and `SaveRiskSnapshotAsync` untouched.
4. `dotnet/src/Pencil2.Application/Profile/ProfileCorrection.cs`
   - Added `TimeProvider? clock = null` overload to `Validate` for historical year checks.
   - Verified `Fingerprint` and `FingerprintAbsent` cover all mapped scalars.

### Owned Test Files
5. `dotnet/tests/Pencil2.Infrastructure.Tests/Data/ProfileCorrectionIntegrationTests.cs`
   - Implemented `AdvancingClock` stepping 15ms-25ms on every `GetUtcNow()`.
   - Added tests for advancing clock on both update and create, asserting live persisted row equality and `AfterJson.stateHash == ProfileCorrection.Fingerprint(actualRow)`.
   - Added `PreExistingDeletedTabPreservedConsistentlyWithoutFalseFailure`.
   - Added `AuditPayloadUpdatedAtTamperRejectsAtFinalCommit`.
   - Added `OtherTabTamperOfScalarOwnerKeyOrDeletionRejectsAtFinalCommit`.
   - Added `RiskSnapshotCreationOrTamperRejectsAtFinalCommit`.
   - Added `PriorAuditReplacementWithSameCountRejectsAtFinalCommit`.
   - Added `BackdatedExtraAuditRejectsAtFinalCommit`.
   - Added `GenuineHistoricalScopeRefusesCurrentFutureAndMalformedYears` (covering both service and direct store).
   - Preserved `FinalCommitReReadsAndRejectsDatabaseTamper`, `PersistedActorAndStampTamperRejectsAtFinalCommit`, and `NestedSavepointRollbackRestoresStateAndAllowsRetry`.
6. `dotnet/tests/Pencil2.Application.Tests/Profile/ProfileCorrectionTests.cs`
   - Added scalar mutation tests for `Fingerprint` covering `Id`, `StudentId`, `StudentCode`, `SchoolYear`, `CycleCode`, `TabKey`, `DataJson`, `UpdatedBy`, `CreatedAt`, `UpdatedAt`, `DeletedAt`.
   - Added `ValidateWithClockRefusesCurrentAndFutureYears`.
   - Added Arabic label tests for all 5 tabs and field options.

### Unmerged Shared Hooks Patch
7. `.scratch/academic-policy/validation/26-guard-hooks.patch`
   - Preserved exact unmerged authorization and DI hooks for `AcademicWriteGuard.cs`, `ClosedYearBackstop.cs`, `ServiceCollectionExtensions.cs`, and `AppHostFactory.cs`.
   - Excludes merged structural hooks (`ProfileTabKey`, `ProfileCorrectionPlans` tracking in `Pencil2DbContext`, and savepoint restoration).

### Issue Tracker
8. `.scratch/academic-policy/issues/26-historical-profile-tab-correction.md`
   - `Status:` preserved as `ready-for-agent`.
   - `Delivery:` updated to describe backend stamp and scope continuation.
   - `## Comments`: appended implementation report.

---

## 4. Test Execution Status

**ALL TESTS EXPLICITLY NOT RUN.**  
Per instructions, parent Sol is the sole build-test-format runner. No `dotnet build`, `dotnet test`, `msbuild`, or formatting commands were launched. Full build, package integration, and test execution remain parent-owned.
