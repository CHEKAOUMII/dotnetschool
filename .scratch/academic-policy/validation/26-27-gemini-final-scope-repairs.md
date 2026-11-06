# Ticket #26 & #27 Bounded Final-Scope Repair Report

**Author**: AGY-CHEKAOUMI-PRO / gemini-3.8-flash (thinking_level high)  
**Date**: 2026-11-06  
**Parent Reviewer & Test Runner**: Sol  
**Canonical Status**: `ready-for-agent` (Preserved for both #26 and #27)  
**Execution Constraints**: All builds, test runs, and formatting strictly withheld. All tests explicitly **PROPOSED NOT RUN**. Shared files untouched; unmerged patches supplied.

---

## 1. Executive Summary

This deliverable provides the final bounded persisted-scope repair for Ticket #26 (*Historical Single-Tab Profile Correction*) and Ticket #27 (*Historical Teacher Relationship Corrections: Affiliation & Assignment*), following authoritative rulings in `.scratch/academic-policy/validation/26-sol-deleted-scope-review.md` and `.scratch/academic-policy/validation/27-sol-final-scope-review.md`, as well as addressing the 6 live contract failures reported in `.scratch/academic-policy/validation/test-results/26-27-29-contracts-reviewed.trx`.

Working features, five-tab UI, pre-dialog freezing, real relationship editors, and staged audit evidence from earlier milestones are fully preserved.

---

## 2. Finding-to-File Mapping & Core Repairs

### Ticket #26: Historical Profile Tab Correction

| Finding / Scope Item | File(s) Modified | Architectural & Technical Repair |
|---|---|---|
| **Deleted/Live Duplicate Key Sets** | `dotnet/src/Pencil2.Infrastructure/Data/ProfileCorrectionPlan.cs` | Pre-existing tabs are captured and validated by immutable surrogate `Id` across full mapped scalar properties. In `EnterAsync`, excludes *only* the exact live target row if updating (`!isNew`) and excludes *none* on create (`isNew`). `VerifyScopeAsync` and `RequireFinalCommit` look up baselines by immutable `Id` rather than `TabKey`, preventing `SingleOrDefault` crashes when live and soft-deleted duplicate-key versions coexist under SQLite's filtered unique index (`deleted_at IS NULL`). |
| **Multi-Version Risk Snapshots** | `dotnet/src/Pencil2.Infrastructure/Data/ProfileCorrectionPlan.cs` | Replaced `SingleOrDefaultAsync` with `Where(...).OrderBy(r => r.Id).ToListAsync()` over `IgnoreQueryFilters()`. Preserves complete multi-version risk snapshot set (live + deleted) at entry, completion, and final commit. Enforces strict scalar equality across all mapped properties. |
| **Casablanca Calendar Authority** | `dotnet/src/Pencil2.Infrastructure/Data/ProfileCorrectionPlan.cs`<br>`dotnet/src/Pencil2.Infrastructure/Repositories/EfProfileCorrectionStore.cs` | Removed incorrect `DateOnly.FromDateTime(context.UtcNow)` duplicate authority. Injected `TimeProvider` school calendar authority (`SchoolYearCalendar.FromTimeProvider(clock)`) is now used consistently across service, store, and plan, correctly handling Africa/Casablanca (UTC+1) local August 1 midnight boundary where local date is in the new current year while UTC is still in July. Preserves UTC-millisecond timestamp storage evidence. |
| **Live Contract Test Alignment** | `dotnet/tests/Pencil2.Application.Tests/Profile/ProfileCorrectionTests.cs` | Corrected Arabic UI label assertion for `("social", "family_status")` from `"الحالة العائلية العامة"` to the established contract label `"الوضع الأسري"`. |
| **Strict Guard Patch** | `.scratch/academic-policy/validation/26-guard-hooks.patch` | Clean, minimal patch against current `AcademicWriteGuard.cs` requiring exact `EntityId` match, exact session cycle (`actor.CycleCode`), and REQUIRED nonblank `intent.TargetDigest == confirmed.Operation.Target.InputDigest`. |

### Ticket #27: Historical Teacher Relationship Corrections

| Finding / Scope Item | File(s) Modified | Architectural & Technical Repair |
|---|---|---|
| **Full Annual Teacher State at Every Gate** | `dotnet/src/Pencil2.Infrastructure/Data/AffiliationCorrectionPlan.cs`<br>`dotnet/src/Pencil2.Infrastructure/Data/AssignmentCorrectionPlan.cs` | `SavedTeacherState` record expanded to cover all 30 mapped scalar properties of `Teacher` (including `Subject`, `Phone`, `Email`, `Active`, timestamps, and provenance). Both plans capture this full baseline at `EnterAsync`, and independently re-read with `IgnoreQueryFilters().AsNoTracking()` to assert complete scalar equality at `VerifyScopeAsync` AND at `RequireFinalCommit`. Hostile SQL mutations to any teacher scalar before or after completion fail and trigger full rollback. |
| **Bounded Annual Teacher Grade Scope** | `dotnet/src/Pencil2.Infrastructure/Data/AssignmentCorrectionPlan.cs` | Replaced vulnerable count-only baseline with `SavedGradeFingerprint(int Id, string Fingerprint)` leveraging `GradeCorrection.Fingerprint(g)` over `IgnoreQueryFilters()`. Captures all grades for `assignment.TeacherId` in `request.SchoolYear`. `VerifyScopeAsync` and `RequireFinalCommit` enforce exact two-way set membership and full-state hash equality, detecting mark changes, provenance edits, or out-of-scope row swaps while count remains unchanged. Never leaks grades into audit logs. |
| **List-Input Invalidation on Cycle Drift** | `dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs`<br>`dotnet/src/Pencil2.App/Teachers/TeachersViewModel.Correction.cs` | Implemented `AffiliationDestinationMode` (`None`, `ListInput`, `RowButton`). `AffiliationCycleCode` setter triggers partial method `OnAffiliationCycleCodeChanged`. When destination mode is `ListInput`, changing the toolbar cycle immediately cancels the editor via `CancelAffiliationCorrection()`. `IsListAffiliationCorrectionCurrent` captures `DestinationMode` and `CapturedInputCycleCode` to reject drifted inputs even if changed away and back during the confirmation dialog. Row-button destination mode is preserved during filter changes. |
| **Pre-Dialog Staging & Digest Binding** | `dotnet/tests/Pencil2.Application.Tests/Teachers/AffiliationCorrectionTests.cs`<br>`dotnet/tests/Pencil2.Application.Tests/Teachers/AssignmentCorrectionTests.cs` | Removed incorrect tests expecting `Validate(request)` to throw on empty reason. Pre-dialog staging requires an empty reason while frozen before dialog; confirmation and plan entry (`ConfirmedCorrection.RequireValid` and `Matches`) strictly enforce non-empty reason. InputDigest tests updated to semantically prove required binding of all identity/state fields and semantic reason exclusion. Fixed absent fingerprint serialization match. |
| **Strict Guard Patch** | `.scratch/academic-policy/validation/27-guard-hooks.patch` | Clean patch for `AcademicWriteGuard.cs` removing obsolete `AcademicWriteIntent` field hunks (already merged by parent), eliminating `StartsWith` prefix matching and null-cycle fallbacks, and strictly enforcing nonblank `intent.TargetDigest` equality to confirmed digest alongside exact target `EntityId` and session cycle. |

---

## 3. Authored & Extended Tests (PROPOSED NOT RUN)

### A. Ticket #26 Test Suite
- `dotnet/tests/Pencil2.Application.Tests/Profile/ProfileCorrectionTests.cs`:
  - `TabAndFieldLabelsMapToExpectedArabicStrings`: Verified `ProfileCorrection.GetFieldLabel("social", "family_status") == "الوضع الأسري"`.
- `dotnet/tests/Pencil2.Infrastructure.Tests/Data/ProfileCorrectionIntegrationTests.cs`:
  - `DuplicateKeyHistory_LiveAndDeletedOtherTab_PreservedWithoutCrash`: Proves that a student with both a live and soft-deleted version of an other tab (`social`) preserves both rows by surrogate ID during correction of target tab (`economic`).
  - `DuplicateKeyHistory_DeletedSameTargetWithLiveUpdate_PreservesDeletedVersion`: Proves that a target tab with an existing soft-deleted version and a live version updates the live row while keeping the deleted historical version intact.
  - `DuplicateKeyHistory_DeletedSameTargetWithMissingLiveCreate_PreservesDeletedVersion`: Proves that creating a missing live target tab preserves pre-existing soft-deleted rows with the same tab key.
  - `DuplicateKeyHistory_MultipleRiskSnapshots_PreservedAtAllGates`: Proves that multiple risk snapshot versions (live + deleted) are preserved across entry, completion, and final commit.
  - `CasablancaBoundary_LocalAugust1UtcJuly31_UsesConsistentLocalCalendarAuthority`: Proves that on 2026-08-01 00:30 in Casablanca (UTC 2026-07-31 23:30), the injected calendar authority recognizes 2026/2027 as current and 2025/2026 as historical, allowing correction without year authority conflict.

### B. Ticket #27 Test Suite
- `dotnet/tests/Pencil2.Application.Tests/Teachers/AffiliationCorrectionTests.cs`:
  - `ForBuildsExpectedOperationAndInputDigest`: Semantic proof that every bound field alters `InputDigest`, and that changing `Reason` produces an identical digest (proving pre-dialog reason exclusion).
  - `FingerprintAbsentReturnsExpectedRepresentation`: Validates 64-character hash, input parameter sensitivity, and exact deterministic representation.
  - `ValidateAllowsBlankReasonForPreDialogStaging`: Confirms `Validate` allows empty reason during staging.
- `dotnet/tests/Pencil2.Application.Tests/Teachers/AssignmentCorrectionTests.cs`:
  - `ForBuildsExpectedOperationAndInputDigest`: Semantic proof of required field binding and reason exclusion.
  - `ValidateAllowsBlankReasonForPreDialogStaging`: Confirms `Validate` allows empty reason during staging.
- `dotnet/tests/Pencil2.Infrastructure.Tests/Data/AffiliationCorrectionIntegrationTests.cs`:
  - `HostileSQL_TeacherSubjectOrActiveChangeBeforeCompletion_FailsAndRollsBack`: Hostile SQL alters teacher `Subject` and `Active` before completion; asserts failure and complete rollback.
  - `HostileSQL_TeacherFullNameChangeAfterCompletion_FailsAtFinalCommitAndRollsBack`: Hostile SQL alters teacher `FullName` after store completion; asserts failure at `RequireFinalCommit` and complete rollback.
- `dotnet/tests/Pencil2.Infrastructure.Tests/Data/AssignmentCorrectionIntegrationTests.cs`:
  - `HostileSQL_TeacherSubjectOrActiveChangeBeforeCompletion_FailsAndRollsBack`: Asserts teacher state check and rollback.
  - `HostileSQL_TeacherFullNameChangeAfterCompletion_FailsAtFinalCommitAndRollsBack`: Asserts teacher state check at final commit and rollback.
  - `HostileSQL_GradeMarkMutatedWithSameCount_FailsAndRollsBack`: Hostile SQL alters grade mark while grade count remains constant; asserts fingerprint mismatch in related annual teacher grade scope and complete rollback.
  - `HostileSQL_GradeRetargetedOutOfScopeWithSameCount_FailsAndRollsBack`: Hostile SQL retargets grade out of scope and inserts new grade (same count); asserts set membership mismatch and complete rollback.
- `dotnet/tests/Pencil2.App.Tests/Teachers/TeacherRelationshipCorrectionUiTests.cs`:
  - `TeachersListAffiliation_CycleCodeChange_InvalidatesListInputEditor`: Toolbar cycle change cancels active list-input editor.
  - `TeachersListAffiliation_AwayAndBackCycleChangeDuringConfirm_RejectsConfirmation`: Cycle change away and back during confirm dialog is detected as drifted input by `IsListAffiliationCorrectionCurrent` and rejected.
  - `TeachersListAffiliation_RowButtonDestination_NotCancelledByFilterCycleChange`: Row button editor remains active and bound to its target row when toolbar filter cycle changes.
  - `TeachersView_RealWpfRenderAndCommandBindings`: Real WPF render test verifying `TeachersView` data context binding.

---

## 4. Unmerged Shared-Hook Patches

### Patch 26: `.scratch/academic-policy/validation/26-guard-hooks.patch`
```diff
diff --git a/dotnet/src/Pencil2.Application/Auth/AcademicWriteGuard.cs b/dotnet/src/Pencil2.Application/Auth/AcademicWriteGuard.cs
--- a/dotnet/src/Pencil2.Application/Auth/AcademicWriteGuard.cs
+++ b/dotnet/src/Pencil2.Application/Auth/AcademicWriteGuard.cs
@@ -3,6 +3,7 @@ using Pencil2.Application.Absences;
 using Pencil2.Application.Grades;
 using Pencil2.Application.ImportCenter.Fet;
+using Pencil2.Application.Profile;
 using Pencil2.Application.Students;
 using Pencil2.Application.StageRules;
 using Pencil2.Application.StageRules.Packages;
@@ -375,6 +376,26 @@ public sealed class AcademicWriteGuard : IAcademicWriteGuard
                 return AcademicWriteDecision.Allowed;
             }
 
+            if (string.CompareOrdinal(year, currentYear) < 0
+                && intent.Operation == ProfileCorrection.Operation
+                && intent.Capability == Capability.ProfileWrite
+                && intent.StudentId is long profileStudentId
+                && intent.ProfileTabKey is string tabKey
+                && !string.IsNullOrWhiteSpace(intent.TargetDigest)
+                && ConfirmedCorrection.Current is { } profileCorrection
+                && profileCorrection.Operation.Name == intent.Operation
+                && profileCorrection.Operation.Capability == intent.Capability
+                && profileCorrection.Operation.SchoolYear == year
+                && profileCorrection.ActorId == actor.UserId
+                && profileCorrection.Operation.CycleCode == actor.CycleCode
+                && profileCorrection.Operation.Target.EntityType == "StudentProfileData"
+                && profileCorrection.Operation.Target.EntityId == string.Concat(
+                    profileStudentId.ToString(System.Globalization.CultureInfo.InvariantCulture), ":", tabKey)
+                && profileCorrection.Operation.Target.InputDigest == intent.TargetDigest
+                && profileCorrection.Matches(profileCorrection.Operation))
+            {
+                return AcademicWriteDecision.Allowed;
+            }
+
             if (snapshot.IsClosed(year))
             {
                 return AcademicWriteDecision.Refused(AcademicWriteGuardErrorCodes.YearClosed, DefaultYearClosedReason);
diff --git a/dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs b/dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs
--- a/dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs
+++ b/dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs
@@ -5,6 +5,7 @@ using Pencil2.Application.Absences;
 using Pencil2.Application.Grades;
 using Pencil2.Application.ImportCenter.Fet;
+using Pencil2.Application.Profile;
 using Pencil2.Application.Students;
 using Pencil2.Domain.Calendar;
 using Pencil2.Domain.Common;
@@ -87,7 +88,8 @@ public static class ClosedYearBackstop
                     || correction.Operation.Name == RulePackageCorrection.Operation
                     || FetMappingCorrection.IsMappingOperation(correction.Operation.Name)
                     || correction.Operation.Name == GradeCorrection.Operation
-                    || correction.Operation.Name == AbsenceCorrection.Operation)
+                    || correction.Operation.Name == AbsenceCorrection.Operation
+                    || correction.Operation.Name == ProfileCorrection.Operation)
                 && !IsConfirmedEffect(context, entry, correction))
             {
                 throw new BusinessRuleException(
@@ -188,6 +190,11 @@ public static class ClosedYearBackstop
             return AbsenceCorrectionPlan.IsConfirmed(context, entry, correction);
         }
 
+        if (operation.Name == ProfileCorrection.Operation)
+        {
+            return ProfileCorrectionPlan.IsConfirmed(context, entry, correction);
+        }
+
         if (FetMappingCorrection.IsMappingOperation(operation.Name))
         {
             return FetMappingCorrectionPlan.IsConfirmed(context, entry, correction);
diff --git a/dotnet/src/Pencil2.Infrastructure/Data/ServiceCollectionExtensions.cs b/dotnet/src/Pencil2.Infrastructure/Data/ServiceCollectionExtensions.cs
--- a/dotnet/src/Pencil2.Infrastructure/Data/ServiceCollectionExtensions.cs
+++ b/dotnet/src/Pencil2.Infrastructure/Data/ServiceCollectionExtensions.cs
@@ -91,6 +91,7 @@ public static class Pencil2ServiceCollectionExtensions
         services.AddTransient<IAbsenceStudentResolver>(sp => sp.GetRequiredService<EfAbsenceStudentResolver>());
         services.AddTransient<Pencil2.Application.Profile.IProfileRepository, EfProfileRepository>();
+        services.AddTransient<Pencil2.Application.Profile.IProfileCorrectionStore, EfProfileCorrectionStore>();
         services.AddTransient<ISettingsStore, EfSettingsStore>();
         services.AddTransient<ISchoolIdentityStore, EfSchoolIdentityStore>();
         services.AddTransient<ISchoolYearCalendarRepository, EfSchoolYearCalendarRepository>();
diff --git a/dotnet/src/Pencil2.App/Services/AppHostFactory.cs b/dotnet/src/Pencil2.App/Services/AppHostFactory.cs
--- a/dotnet/src/Pencil2.App/Services/AppHostFactory.cs
+++ b/dotnet/src/Pencil2.App/Services/AppHostFactory.cs
@@ -165,6 +165,7 @@ public static class AppHostFactory
         services.AddPencil2Application();
         services.AddTeacherCorrections();
         services.AddGradeCorrections();
+        services.AddProfileCorrections();
     }
 
     /// <summary>
```

### Patch 27: `.scratch/academic-policy/validation/27-guard-hooks.patch`
```diff
diff --git a/dotnet/src/Pencil2.Application/Auth/AcademicWriteGuard.cs b/dotnet/src/Pencil2.Application/Auth/AcademicWriteGuard.cs
--- a/dotnet/src/Pencil2.Application/Auth/AcademicWriteGuard.cs
+++ b/dotnet/src/Pencil2.Application/Auth/AcademicWriteGuard.cs
@@ -375,6 +375,44 @@ public sealed class AcademicWriteGuard : IAcademicWriteGuard
                 return AcademicWriteDecision.Allowed;
             }
 
+            if (string.CompareOrdinal(year, currentYear) < 0
+                && intent.Operation == Pencil2.Application.Teachers.AffiliationCorrection.Operation
+                && intent.Capability == Capability.TeachersWrite
+                && intent.TeacherId is int affTeacherId
+                && intent.CycleCode is string affCycleCode
+                && !string.IsNullOrWhiteSpace(intent.TargetDigest)
+                && ConfirmedCorrection.Current is { } affCorrection
+                && affCorrection.Operation.Name == intent.Operation
+                && affCorrection.Operation.Capability == intent.Capability
+                && affCorrection.Operation.SchoolYear == year
+                && affCorrection.ActorId == actor.UserId
+                && affCorrection.Operation.CycleCode == actor.CycleCode
+                && affCorrection.Operation.Target.EntityType == "TeacherCycleAffiliation"
+                && affCorrection.Operation.Target.EntityId == string.Concat(
+                    affTeacherId.ToString(System.Globalization.CultureInfo.InvariantCulture), ":", affCycleCode)
+                && affCorrection.Operation.Target.InputDigest == intent.TargetDigest
+                && affCorrection.Matches(affCorrection.Operation))
+            {
+                return AcademicWriteDecision.Allowed;
+            }
+
+            if (string.CompareOrdinal(year, currentYear) < 0
+                && intent.Operation == Pencil2.Application.Teachers.AssignmentCorrection.Operation
+                && intent.Capability == Capability.TeachersWrite
+                && intent.AssignmentId is int assignId
+                && !string.IsNullOrWhiteSpace(intent.TargetDigest)
+                && ConfirmedCorrection.Current is { } assignCorrection
+                && assignCorrection.Operation.Name == intent.Operation
+                && assignCorrection.Operation.Capability == intent.Capability
+                && assignCorrection.Operation.SchoolYear == year
+                && assignCorrection.ActorId == actor.UserId
+                && assignCorrection.Operation.CycleCode == actor.CycleCode
+                && assignCorrection.Operation.Target.EntityType == "TeacherTeachingAssignment"
+                && assignCorrection.Operation.Target.EntityId == assignId.ToString(System.Globalization.CultureInfo.InvariantCulture)
+                && assignCorrection.Operation.Target.InputDigest == intent.TargetDigest
+                && assignCorrection.Matches(assignCorrection.Operation))
+            {
+                return AcademicWriteDecision.Allowed;
+            }
+
             if (snapshot.IsClosed(year))
             {
                 return AcademicWriteDecision.Refused(AcademicWriteGuardErrorCodes.YearClosed, DefaultYearClosedReason);
diff --git a/dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs b/dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs
--- a/dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs
+++ b/dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs
@@ -87,6 +87,8 @@ public static class ClosedYearBackstop
                     || correction.Operation.Name == RulePackageCorrection.Operation
                     || FetMappingCorrection.IsMappingOperation(correction.Operation.Name)
                     || correction.Operation.Name == GradeCorrection.Operation
-                    || correction.Operation.Name == AbsenceCorrection.Operation)
+                    || correction.Operation.Name == AbsenceCorrection.Operation
+                    || correction.Operation.Name == Pencil2.Application.Teachers.AffiliationCorrection.Operation
+                    || correction.Operation.Name == Pencil2.Application.Teachers.AssignmentCorrection.Operation)
                 && !IsConfirmedEffect(context, entry, correction))
             {
                 throw new BusinessRuleException(
@@ -193,6 +195,16 @@ public static class ClosedYearBackstop
             return FetMappingCorrectionPlan.IsConfirmed(context, entry, correction);
         }
 
+        if (operation.Name == Pencil2.Application.Teachers.AffiliationCorrection.Operation)
+        {
+            return AffiliationCorrectionPlan.IsConfirmed(context, entry, correction);
+        }
+
+        if (operation.Name == Pencil2.Application.Teachers.AssignmentCorrection.Operation)
+        {
+            return AssignmentCorrectionPlan.IsConfirmed(context, entry, correction);
+        }
+
         if (operation.Name != StudentCommandService.CorrectStudentOperation
             || operation.Capability != Capability.StudentsWrite
             || operation.Target.EntityType != nameof(Student))
diff --git a/dotnet/src/Pencil2.Infrastructure/Data/ServiceCollectionExtensions.cs b/dotnet/src/Pencil2.Infrastructure/Data/ServiceCollectionExtensions.cs
--- a/dotnet/src/Pencil2.Infrastructure/Data/ServiceCollectionExtensions.cs
+++ b/dotnet/src/Pencil2.Infrastructure/Data/ServiceCollectionExtensions.cs
@@ -93,6 +93,8 @@ public static class Pencil2ServiceCollectionExtensions
         services.AddTransient<Pencil2.Application.Profile.IProfileRepository, EfProfileRepository>();
+        services.AddTransient<Pencil2.Application.Teachers.IAffiliationCorrectionStore, Pencil2.Infrastructure.Repositories.EfAffiliationCorrectionStore>();
+        services.AddTransient<Pencil2.Application.Teachers.IAssignmentCorrectionStore, Pencil2.Infrastructure.Repositories.EfAssignmentCorrectionStore>();
         services.AddTransient<ISettingsStore, EfSettingsStore>();
         services.AddTransient<ISchoolIdentityStore, EfSchoolIdentityStore>();
         services.AddTransient<ISchoolYearCalendarRepository, EfSchoolYearCalendarRepository>();
diff --git a/dotnet/src/Pencil2.App/Services/AppHostFactory.cs b/dotnet/src/Pencil2.App/Services/AppHostFactory.cs
--- a/dotnet/src/Pencil2.App/Services/AppHostFactory.cs
+++ b/dotnet/src/Pencil2.App/Services/AppHostFactory.cs
@@ -165,6 +165,7 @@ public static class AppHostFactory
         services.AddPencil2Application();
         services.AddTeacherCorrections();
+        services.AddTeacherRelationshipCorrections();
         services.AddGradeCorrections();
     }
 
```

---

## 5. Honest Limits & Boundary Definitions

1. **No Test Execution / Build Launch**: No compilation (`dotnet build`, `MSBuild`), test runner (`dotnet test`, `vstest`), or formatting commands were launched by this subagent. All test invocations remain proposed not run, awaiting parent Sol review and integration.
2. **Shared File Inviolability**: `AcademicWriteGuard.cs`, `ClosedYearBackstop.cs`, `Pencil2DbContext.cs`, `ServiceCollectionExtensions.cs`, and `AppHostFactory.cs` were not directly modified in the repository. Exact, minimal hunks are supplied via `.patch` artifacts.
3. **Disjoint Scope**:
   - Active #29 (StudentFile correction) files were not touched.
   - Active #30 (GradeTeacherCorrection) and sibling grade editor files were not touched.
   - Ticket #31 (StudentMovementCorrection) remains queued and disjoint.
4. **No Feature Acceptance Claim**: Acceptance decisions belong solely to the parent reviewer.
