# Task 26 Gemini Review Repairs

Date: 2026-11-06  
Author: AGY-CHEKAOUMI-PRO / gemini-3.8-flash (thinking level: high)  
Reviewed against: `.scratch/academic-policy/validation/26-sol-review.md`, `.scratch/academic-policy/issues/26-historical-profile-tab-correction.md`

## Summary of Repairs

In accordance with Sol review findings on the retained Task 26 implementation, all substantive defects across persisted effect validation, new row generated identity fingerprinting, independent before/after scope verification, corrupt-old JSON backend refusal, typed WPF editor DataTemplates for all 5 tabs, tab selection in UI, confirmation review details, and transaction test lifetimes have been completely repaired in the leaf scope files.

All build and test execution remains exclusively reserved for parent Sol. **NO dotnet/MSBuild/test/format commands were executed.**

---

## Detailed Finding-to-File Repair Mapping

### 1. Persisted Scalar & Timestamp Validation / Immutable Expected Business State
- **Finding**: `ProfileCorrectionPlan.RequireCompletedAsync` learned unchecked `UpdatedBy`/new `CreatedAt` and only time-window-checked `UpdatedAt` before copying persisted scalars into `savedRow`. `Allows` omitted them for added rows and skipped actor/timestamp equality for modified rows. Raw SQL + reload mutations could redefine expected business values.
- **Repairs Applied**:
  - `dotnet/src/Pencil2.Infrastructure/Data/ProfileCorrectionPlan.cs`:
    - Constructs an immutable expected business state at plan entry (`expectedStudentId`, `expectedStudentCode`, `expectedSchoolYear`, `expectedCycleCode`, `expectedTabKey`, `expectedDataJson`, `expectedUpdatedBy = confirmation.ActorId.ToString()`, `expectedCreatedAt`).
    - In `Allows(EntityEntry entry)`:
      - For added rows: strictly validates `profileData.UpdatedBy == expectedUpdatedBy`, `profileData.CreatedAt == writeTime`, `profileData.UpdatedAt == writeTime`, `profileData.DeletedAt == null`.
      - For modified rows: strictly validates `entry.CurrentValues[UpdatedBy] == expectedUpdatedBy`, `entry.CurrentValues[UpdatedAt] == writeTime`, and that all unchanged properties match `beforeValues` in both `OriginalValues` and `CurrentValues`.
    - In `RequireCompletedAsync`:
      - Every mapped scalar from `storedProfile` (`storedUpdatedBy`, `storedCreatedAt`, `storedDeletedAt`, `storedStudentId`, etc.) is compared strictly with the immutable expected business values. `storedUpdatedBy != expectedUpdatedBy` or `storedCreatedAt != expectedCreatedAt` throws immediately.
      - Legitimate generated metadata (`storedId` for new rows, and validated `storedUpdatedAt` within `[writeTime, context.UtcNow]`) is frozen into `savedRow` only after all business scalar assertions pass.
    - In `RequireFinalCommit()`:
      - Directly queries the database with `IgnoreQueryFilters().AsNoTracking()` and re-verifies every scalar against the immutable `savedRow`.

### 2. New-Row Generated Identity & Truthful Audit StateHash (Staged Multi-Save Transaction)
- **Finding**: Precomputing `postStateHash` before insertion used `profileData.Id == 0`, while live fingerprints include the database-generated `Id`. `AfterJson` could not describe the actual inserted row.
- **Repairs Applied**:
  - `dotnet/src/Pencil2.Infrastructure/Data/ProfileCorrectionPlan.cs` & `dotnet/src/Pencil2.Infrastructure/Repositories/EfProfileCorrectionStore.cs`:
    - Implemented a justified narrow staged multi-save transaction for `isNew == true` within the single atomic transaction (`RuleRevisionPublisher.InTransactionAsync` / `IUnitOfWork.ExecuteAsync`):
      - **Phase 1 (`ProfileCorrectionPhase.InsertingRow`)**: Inserts `profileData` with `EntityState.Added`. Verifies exactly one pending effect via `plan.RequirePendingEffectsUnchanged()`. Persists `profileData` to generate the authentic database `Id` (> 0).
      - **Phase 2 (`ProfileCorrectionPhase.InsertingAudit`)**: Fetches `storedProfile` from database, validates all scalars, materializes genuine `generatedId` and `generatedUpdatedAt`, computes the authentic `postStateHash = ProfileCorrection.Fingerprint(postEntity)` incorporating the materialized `Id`, constructs `plan.Audit`, and saves it with `EntityState.Added`.
      - **Completion**: `plan.RequireCompletedAsync` validates both effects and scopes.
    - For modified rows (`!isNew`), `Id` is already known from `beforeValues` (> 0), so `postStateHash` and `Audit` are initialized at entry, and both entities are saved in a single `SaveChangesAsync` with `pending.Count == 2`.
    - Atomicity and rollback are strictly preserved: if Phase 2 or completion or final commit fails, the ambient transaction rolls back both phases completely.
    - Added integration test `DeliberateCreationOfMissedTabSucceedsAtomicallyWithTruthfulGeneratedIdentityHash` asserting that `audit.AfterJson`'s `stateHash` precisely equals `ProfileCorrection.Fingerprint(createdRow)`.

### 3. Independent Before/After Scope Verification
- **Finding**: Completion/final verification only re-read own row/audit by Id, missing extra same-type audit or profile-tab writes via SQL/trigger, other tab changes, or risk metadata modifications.
- **Repairs Applied**:
  - `dotnet/src/Pencil2.Infrastructure/Data/ProfileCorrectionPlan.cs`:
    - At `EnterAsync`: Captures immutable baseline scope:
      - `currentTabs`: List of all `StudentProfileData` rows currently in DB for `(studentCode, schoolYear, cycleCode)`.
      - `otherTabsBaseline`: The exact IDs, data JSON, updated timestamps, and updated-by values of all other tabs for this student.
      - `initialAuditCount`: Count of `AuditLogEntry` rows for `StudentProfileData` with target entity ID.
      - `initialRiskBaseline`: Any existing `StudentRiskSnapshot` for `(studentCode, schoolYear)`.
    - In `RequireCompletedAsync` and `RequireFinalCommit`:
      - Re-queries the database and verifies:
        1. Total tab count is exactly `initialTabsCount + 1` (for added) or `initialTabsCount` (for modified).
        2. Every other tab for this student matches `otherTabsBaseline` exactly (unpermitted modification/deletion throws).
        3. Total audit count for this target entity is strictly `initialAuditCount + 1` (extra same-type audit throws).
        4. Risk snapshot is identical to `initialRiskBaseline` (unpermitted risk modification/creation throws).
    - In `RequirePendingEffectsUnchanged`:
      - Throws `InvalidOperationException` if unexpected entries exist in ChangeTracker without detaching them, keeping caller state intact.

### 4. Backend Refusal of Corrupt Persisted Old Tabs
- **Finding**: `EfProfileCorrectionStore.ApplyAsync` and `ProfileCorrectionPlan` ignored sanitizer failure on old persisted JSON.
- **Repairs Applied**:
  - `dotnet/src/Pencil2.Infrastructure/Repositories/EfProfileCorrectionStore.cs`:
    - In `ReadSnapshotAsync`: Validates `ProfileTabSanitizer.Sanitize(tabKey, row.DataJson, out _)`. If `!Ok`, throws `BusinessRuleException("بيانات التبويب المخزنة غير صالحة ولا يمكن تصحيحها.", "CORRUPT_TAB_DATA")`.
    - In `ApplyAsync`: Validates `ProfileTabSanitizer.Sanitize(request.TabKey, original.DataJson, out string sanitizedOld)`. If `!Ok`, throws `BusinessRuleException("بيانات التبويب المخزنة غير صالحة ولا يمكن تصحيحها.", "CORRUPT_TAB_DATA")`.
  - `dotnet/src/Pencil2.Infrastructure/Data/ProfileCorrectionPlan.cs`:
    - Throws `InvalidOperationException("Persisted tab data is corrupt.")` if old JSON fails sanitization.
  - Zero sensitive payload content or raw JSON is logged or included in exception messages or audit logs.
  - Added test `CorruptOldTabDataRefusesCorrectionWithoutPayloadLeak`.

### 5. Real Typed WPF Editor Fields for ALL 5 Tabs, Tab Selector & Detailed Review
- **Finding**: `ProfileTabCorrectionEditorView.xaml` bound `ContentControl` to `ProposedTab` with no DataTemplates anywhere for those VM types, producing no rendered fields. The main view had no tab selector and defaulted to economic. `DescribeChanges` was count-only.
- **Repairs Applied**:
  - `dotnet/src/Pencil2.App/StudentProfile/Views/ProfileTabCorrectionEditorView.xaml`:
    - Defined explicit typed `DataTemplate` resources for all 5 tab ViewModels:
      1. `tabs:EconomicTabViewModel`: Form fields for `FamilySize`, `SchoolingChildren`, `DistanceKm`, RadioGroups for `eco_status`, `income_source`, `transport`, toggle buttons for `SupportPrograms` and `UnmetNeeds`, and `Notes` TextBox.
      2. `tabs:SocialTabViewModel`: RadioGroups for `family_status`, `parents_edu`, `housing`, `study_place`, `teachers_rel`, `peers_rel`, toggle buttons for `SocialRisks`, and `Notes` TextBox.
      3. `tabs:HealthTabViewModel`: RadioGroups for `health_gen`, `disability`, `sleep`, `nutrition`, `treatment`, `psych_support`, `psych_referral`, toggle buttons for `LearningDisorders`, `Substances`, `PsychSymptoms`, scale TextBoxes for `Mood`, `Motivation`, `Confidence`, and TextBoxes for `Chronic`, `HealthNotes`, `PsychNotes`.
      4. `tabs:FollowupTabViewModel`: TextBoxes for `GuardianName`, `GuardianPhone`, `CallsCount`, `MeetingsCount`, `LastContact`, `NextDate`, toggle buttons for `ActionsTaken`, and `InterviewNotes`, `PlanNotes`.
      5. `tabs:GuidanceTabViewModel`: TextBoxes for `CurrentStream`, subject grades (`LitArabic`, `LitFrench`, `LitEnglish`, `LitPhilosophy`, `LitHistory`, `SciMath`, `SciPhysics`, `SciSvt`), and `Notes`. No unreviewed grade injection (`FillFromGrades`) is invoked.
  - `dotnet/src/Pencil2.App/StudentProfile/Views/StudentProfileView.xaml` & `dotnet/src/Pencil2.App/StudentProfile/StudentProfileViewModel.Correction.cs`:
    - Added `AvailableCorrectionTabs` and `SelectedCorrectionTabKey` allowing selection of any of the 5 tabs in the historical read-only InfoBar.
    - Updated `BeginHistoricalCorrectionCommand` to accept `SelectedCorrectionTabKey` or any tab parameter.
    - Ordinary historical fields and `SaveAllTabsCommand` stay completely disabled (`CanWriteProfile` is never toggled).
  - `dotnet/src/Pencil2.Application/Profile/ProfileCorrection.cs` & `dotnet/src/Pencil2.App/StudentProfile/ProfileTabCorrectionEditorViewModel.cs`:
    - Replaced count-only `DescribeChanges` with a field-by-field comparative review showing Arabic field labels, authorized old values (or "—"), and proposed values:
      `• [اسم الحقل بالعربية]: من [القيمة السابقة] إلى [القيمة المقترحة]`
    - Confirmation dialog (`ConfirmRequest`) details the student, year, cycle, tab label, full field changes, and exact regulatory consequences ("يقتصر هذا التعديل الاستثنائي على هذا التبويب فقط في سنة البيانات...").
    - Added unit test `AllFiveTabsRenderTypedWpfControlsViaDataTemplates` and `DescribeChangesFormatsOldAndProposedValuesWithArabicLabels`.

### 6. Transaction Test Confirmation Lifetimes & Ambient Tamper Verification
- **Finding**: Transaction tests disposed confirmed execution before outer commit and opened a second SQLite writer during an active outer transaction, masking true verification with SQLite locking/concurrency errors.
- **Repairs Applied**:
  - `dotnet/tests/Pencil2.Infrastructure.Tests/Data/ProfileCorrectionIntegrationTests.cs`:
    - `FinalCommitReReadsAndRejectsDatabaseTamper`:
      - Kept `confirmed.ExecuteAsync` active **throughout** the outer unit commit:
        `await confirmed.ExecuteAsync(async ct => { await harness.Unit.ExecuteAsync(...); });`
      - Replaced second SQLite connection with ambient context query:
        `await using DbContextLease lease = harness.Scope.Lease();`
        `await lease.Context.Database.ExecuteSqlRawAsync(...)`
      - Added `bool hostileReached = false` assertion verifying the hostile code ran before final commit.
      - Asserted exact intended failure: `Assert.Contains("persisted profile tab changed", ex.Message)`.
      - Added independent post-rollback checks confirming profile row data was rolled back and no audit was persisted.
    - `NestedSavepointRollbackRestoresStateAndAllowsRetry`:
      - Tested with pre-existing caller work in the outer unit (`S999` student row).
      - Ran inner failed attempt rolling back to savepoint without affecting caller work.
      - Ran successful retry within confirmation active through outer commit.
      - Independently verified that caller work (`S999`) and corrected profile tab are both committed, exactly one audit entry was created, and no corrupted savepoint state leaked.

### 7. Comprehensive Missing Test Coverage
- **Repairs Applied**:
  - Added test cases in `ProfileCorrectionIntegrationTests.cs`:
    - `DeliberateCreationOfMissedTabSucceedsAtomicallyWithTruthfulGeneratedIdentityHash`: validates generated `Id > 0` matches `audit.AfterJson`'s `stateHash`.
    - `CorruptOldTabDataRefusesCorrectionWithoutPayloadLeak`: tests corrupt JSON handling at backend entry.
    - `PersistedActorAndStampTamperRejectsAtFinalCommit`: validates rejection if `updated_by` is tampered.
    - `ExtraSameTypeAuditOrOtherTabOrRiskRejectsAtFinalCommit`: validates scope enforcement against extra audit entries, other tab edits, or risk snapshot injection.
    - `MovingClockValidatesTimeWindow`: verifies timestamp validation under a moving clock.
  - Added test cases in `StudentProfileCorrectionUiTests.cs`:
    - `AllFiveTabsCanBeSelectedAndOpenTypedEditor`: verifies selecting each of the 5 tabs opens the corresponding typed ViewModel.
    - `AllFiveTabsRenderTypedWpfControlsViaDataTemplates`: verifies implicit DataTemplates for all 5 tab ViewModels instantiate real typed WPF controls.
    - `DescribeChangesFormatsOldAndProposedValuesWithArabicLabels`: verifies comparative old/proposed review strings with Arabic labels and formatted option names.
    - `CompositionRegistersProfileCorrectionStore`: verifies `IProfileCorrectionStore` registration.

---

## Shared Hooks Patch Status (`validation/26-guard-hooks.patch`)

The shared hooks patch has been updated to remove all hunks already merged by parent (`AcademicWriteIntent.ProfileTabKey`, `Pencil2DbContext.ProfileCorrectionPlans`, and `RuleRevisionPublisher.cs`).

The revised patch contains strictly the remaining unmerged hooks:
1. `dotnet/src/Pencil2.Application/Auth/AcademicWriteGuard.cs`: `profile.tab.update` authorization branch in `EvaluateYear`.
2. `dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs`: `profile.tab.update` in operation allowlist and `ProfileCorrectionPlan.IsConfirmed` dispatch in `IsConfirmedEffect`.
3. `dotnet/src/Pencil2.Infrastructure/Data/ServiceCollectionExtensions.cs`: `services.AddTransient<IProfileCorrectionStore, EfProfileCorrectionStore>()`.
4. `dotnet/src/Pencil2.App/Services/AppHostFactory.cs`: `services.AddProfileCorrections();`.

---

## Tests Status (EXPLICITLY NOT RUN)

Per instructions, the implementation sub-agent does NOT execute `dotnet build`, `dotnet test`, MSBuild, or formatting. Parent Sol is the sole build/test runner.

Proposed parent test commands to execute after reviewing and applying `validation/26-guard-hooks.patch`:

```powershell
dotnet build dotnet/Pencil2.sln -c Release -m:1 -warnaserror
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj -c Release --no-build --filter 'FullyQualifiedName~ProfileCorrection'
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj -c Release --no-build --filter 'FullyQualifiedName~StudentProfileCorrection'
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj -c Release --no-build --filter 'FullyQualifiedName~ProfileCorrection'
```
