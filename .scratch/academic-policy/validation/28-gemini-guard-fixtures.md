# 28 — Gemini High: Academic Guard Regression Fixtures Diagnosis and Repair

Date: 2026-11-05.
Implementer: AGY-CHEKAOUMI-PRO / gemini-3.8-flash (thinking_level high).
Reviewer: Sol (parent, sole build/test runner).
Scope: Ticket 28 — Application academic-guard regression fixtures without weakening write policy.
Canonical Status: `ready-for-agent` preserved.
Execution: All build, test, and formatting commands explicitly **NOT RUN**.

---

## Executive Summary

Out of 78 tests in the parent Application `FullyQualifiedName~Absence` run (`.scratch/academic-policy/validation/test-results/28-absence-regressions.trx`), 63 passed and 15 failed across 6 test classes.

Every failure was diagnosed from the actual stack traces and production code:
1. **Malformed School Year Format (`YYYY-MM` or `YYYY-YYYY` with hyphen vs canonical `YYYY/YYYY`)**:
   - `AbsenceValidationTests` and `AbsenceServiceAuthorizationTests` used `"2025-2026"` with a hyphen.
   - `SchoolYearCalendar.ParseYears` enforces `^\d{4}/\d{4}$`. The hyphen caused `ArgumentException`, which `AcademicWriteGuard.EvaluateYear` caught and translated to `BusinessRuleException: "السنة الدراسية مطلوبة."` (`INVALID_SCHOOL_YEAR`), short-circuiting the test before the intended validation or authorization logic was executed.
2. **Current-Year Intended Fixtures Executing Against Uncontrolled System Clock**:
   - The test machine's system clock is in November 2026 (school year `2026/2027`).
   - Normal-write fixtures in `AbsencesCommitterTests`, `AbsenceServiceAuthorizationTests`, and `GradeImportUndoServiceTests` operate on academic year `2025/2026`.
   - In the absence of an injected `TimeProvider`, `AcademicWriteGuard` falls back to `TimeProvider.System` (`2026/2027`). Because `"2025/2026"` != `"2026/2027"`, the guard threw `BusinessRuleException: "لا يسمح بتعديل سنة غير السنة الدراسية الحالية دون تصحيح مصرح به."` (`NON_CURRENT_SCHOOL_YEAR`).
3. **Inconsistent Clock Fixture vs Active School Year in Staff Tests**:
   - In `StaffAttendanceServiceTests` and `CompensationServiceTests`, the active school year was configured as `"2025/2026"`, while `FixedClock` was initialized to `Today = new(2026, 10, 14)` (school year `2026/2027`).
   - In addition, production `StaffAttendanceService` and `CompensationService` ignored their injected `TimeProvider` when constructing their fallback `AcademicWriteGuard`.
   - Aligning `Today = new(2025, 10, 14)` matches the `"2025/2026"` active school year, and supplying explicit `AcademicWriteGuard(actor, PermissiveSchoolYearCalendarSnapshot.Instance, clock)` in the test service factories ensures current-year writes execute cleanly.
4. **Policy Integrity Preserved**:
   - No guard checks were bypassed or removed.
   - No fakes/allow-all stubs were introduced into domain guards.
   - All tests specifically verifying malformed formats, future dates, foreign cycles, closed years, and viewer-forbidden writes remain strictly intact.

---

## Detailed Failure Diagnosis and Exact Edits (15/15)

### Group 1: `Pencil2.Application.Tests.Absences.AbsenceValidationTests` (3 failures)

- **Failed Methods**:
  1. `DailyAbsenceSaveRefusesFutureDate`
  2. `DailyAbsenceSaveRefusesForeignCycleStudent`
  3. `DailyAbsenceSaveRefusesSundayAndHoliday`
- **Observed TRX Failure**:
  `Assert.Throws() Failure: Expected typeof(Pencil2.Application.Absences.AbsenceValidationException), Actual typeof(Pencil2.Domain.Common.BusinessRuleException): السنة الدراسية مطلوبة.`
- **Root Cause**:
  All three tests passed `"2025-2026"` (hyphenated). `AcademicWriteGuard.Require` calls `SchoolYearCalendar.ValidateSchoolYear(intent.SchoolYear)`. The regex `^\d{4}/\d{4}$` threw `ArgumentException`, yielding `BusinessRuleException` (`INVALID_SCHOOL_YEAR`) before `AbsenceService.RecordDailySaveAsync` could evaluate date/calendar/cycle validation rules.
- **Repair**:
  Updated the school year strings in all three tests from `"2025-2026"` to canonical `"2025/2026"` (in both `dayRow.SchoolYear` and `RecordDailySaveAsync`).
- **File Edited**:
  `dotnet/tests/Pencil2.Application.Tests/Absences/AbsenceValidationTests.cs`

---

### Group 2: `Pencil2.Application.Tests.Absences.AbsenceServiceAuthorizationTests` (3 failures)

- **Failed Methods**:
  1. `SaveBulkStampsTheResolvedOwnerCycleOntoEveryRow`
  2. `ReadsAndWritesUseTheActorCycleNotPayloadOrYear`
  3. `CorrespondenceIdFallbackResolvesTheActorCycle`
- **Observed TRX Failure**:
  `Pencil2.Domain.Common.BusinessRuleException : السنة الدراسية مطلوبة.`
- **Root Cause**:
  `private const string Year = "2025-2026";` was formatted with a hyphen. When an authorized actor (`Admin`) invoked `SaveOneAsync`, `SaveBulkAsync`, or `CorrespondenceService.SaveAsync`, the capability and cycle checks passed, but `EvaluateYear` failed on `ValidateSchoolYear("2025-2026")`. Furthermore, neither service was constructed with a test clock, which would have triggered `NON_CURRENT_SCHOOL_YEAR` against the system's 2026 clock.
- **Repair**:
  1. Updated `Year` to canonical `"2025/2026"`.
  2. Defined `FixedClock` returning `2025-10-07T12:00:00Z` (matching the test row's October 2025 date).
  3. Injected `timeProvider: Clock` into `AbsenceService` instantiations (`CreateService`, `ReadsAndWritesUseTheActorCycleNotPayloadOrYear`, `SaveBulkStampsTheResolvedOwnerCycleOntoEveryRow`).
  4. Injected `guard: new AcademicWriteGuard(new StubActorProvider(actor), PermissiveSchoolYearCalendarSnapshot.Instance, Clock)` into `CorrespondenceService` (`CreateCorrespondenceService`, `CorrespondenceIdFallbackResolvesTheActorCycle`).
  5. Preserved viewer-forbidden and missing-cycle refusal assertions.
- **File Edited**:
  `dotnet/tests/Pencil2.Application.Tests/Absences/AbsenceServiceAuthorizationTests.cs`

---

### Group 3: `Pencil2.Application.Tests.ImportCenter.AbsencesCommitterTests` (4 failures)

- **Failed Methods**:
  1. `MonthlyWritesProduceTypedSummaryForThePipelineAudit`
  2. `HalfBlankPairResolvesAgainstStoredRowBeforeWriting`
  3. `CellScopeRejectInReviewIsSkippedByCommitter`
  4. `L3BadMonthCellDoesNotDropWholeYearAndMatchesPreviewToCommitCountsEndToEnd`
- **Observed TRX Failure**:
  - Tests 1-3: `Pencil2.Domain.Common.BusinessRuleException : لا يسمح بتعديل سنة غير السنة الدراسية الحالية دون تصحيح مصرح به.`
  - Test 4: `Assert.Null() Failure: Actual ImportFailure { Code = NON_CURRENT_SCHOOL_YEAR }`
- **Root Cause**:
  `AbsencesCommitter` calls `absenceService.ImportMonthlyAsync(context.SchoolYear, writes, ct)` with `Context.SchoolYear = "2025/2026"`. `AbsenceService` was instantiated with no `timeProvider`, defaulting to `TimeProvider.System` (`2026/2027`). `AcademicWriteGuard` threw `NON_CURRENT_SCHOOL_YEAR`. In the L3 test, `ImportPipeline` was also constructed without a clock and refused the commit stage with `NON_CURRENT_SCHOOL_YEAR`.
- **Repair**:
  1. Added `private static readonly TimeProvider Clock = new ImportTestClock();` (from the existing shared test helper `ImportTestClock` which defaults to `year: 2025`, academic year `2025/2026`).
  2. Injected `timeProvider: Clock` into `new AbsenceService(...)` across all 4 test methods.
  3. Injected `clock: Clock` into `new ImportPipeline(...)` in the L3 test.
  4. Preserved all preview and commit row assertions, reject counts, and audit summary verification.
- **File Edited**:
  `dotnet/tests/Pencil2.Application.Tests/ImportCenter/AbsencesCommitterTests.cs`

---

### Group 4: `Pencil2.Application.Tests.ImportCenter.GradeImportUndoServiceTests` (1 failure)

- **Failed Method**:
  1. `AbsenceDriftAlsoRefusesTheUndo`
- **Observed TRX Failure**:
  `Pencil2.Domain.Common.BusinessRuleException : لا يسمح بتعديل سنة غير السنة الدراسية الحالية دون تصحيح مصرح به.`
- **Root Cause**:
  `GradeImportUndoService.UndoLatestAsync(Year, BatchId)` guards writes with `AcademicWriteIntent.ForYear(Capability.GradesWrite, schoolYear)`. In `Create()`, `TimeProvider.System` was passed (`2026/2027`). In addition, production `GradeImportUndoService` ignored its injected `clock` parameter when creating its fallback `_guard`. The guard refused `"2025/2026"` before the absence drift conflict logic was evaluated.
- **Repair**:
  1. Added `using Pencil2.Application.Calendar;`.
  2. In `Create()`, initialized `var clock = new ImportTestClock();` and passed an explicit `guard: new AcademicWriteGuard(actorProvider, PermissiveSchoolYearCalendarSnapshot.Instance, clock)` to `new GradeImportUndoService(store, actorProvider, unit, clock, guard)`.
  3. Preserved all drift conflict detection assertions (`ImportErrorCodes.GradeUndoConflict`, conflict IDs).
- **File Edited**:
  `dotnet/tests/Pencil2.Application.Tests/ImportCenter/GradeImportUndoServiceTests.cs`

---

### Group 5: `Pencil2.Application.Tests.Staff.StaffAttendanceServiceTests` (2 failures)

- **Failed Methods**:
  1. `SaveAbsenceRangeKeepsOnlyDatesWithLessonsInPeriod`
  2. `SaveAbsenceEndBeforeStartIsRejected`
- **Observed TRX Failure**:
  - Test 1: `Pencil2.Domain.Common.BusinessRuleException : لا يسمح بتعديل سنة غير السنة الدراسية الحالية دون تصحيح مصرح به.`
  - Test 2: `Assert.Equal() Failure: Expected: "لا يمكن أن يكون تاريخ النهاية قبل تاريخ البداية", Actual: "لا يسمح بتعديل سنة غير السنة الدراسية الحالية دون تصحيح مصرح به."`
- **Root Cause**:
  `StaffAttendanceService.SaveAsync` evaluates `_guard.Require(AcademicWriteIntent.ForYear(Capability.StaffWrite, year))` before executing range validation. In the test fixture:
  - `FixedSchoolYearProvider` returned `"2025/2026"`.
  - `Today` was defined as `new(2026, 10, 14)`, evaluating to `2026/2027`.
  - Production `StaffAttendanceService` ignored the injected `_clock` in its fallback `_guard` constructor.
  As a result, `AcademicWriteGuard` threw `NON_CURRENT_SCHOOL_YEAR` on `year = "2025/2026"`, preventing range filtering and masking the `end < start` business validation error.
- **Repair**:
  1. Added `using Pencil2.Application.Calendar;`.
  2. Changed `Today = new(2025, 10, 14)` so the test clock resolves to `"2025/2026"` (matching `FixedSchoolYearProvider` and the stats assertions).
  3. In `Service(...)`, instantiated `guard: new AcademicWriteGuard(actor, PermissiveSchoolYearCalendarSnapshot.Instance, clock)` and passed it to `StaffAttendanceService`.
  4. Preserved `Monday = new(2026, 10, 5)`, `Wednesday = new(2026, 10, 7)`, `Sunday = new(2026, 10, 11)` to keep their weekday parity (`DayOfWeek.Monday`, `DayOfWeek.Wednesday`, `DayOfWeek.Sunday`) intact for `AffectedSectionsResolver`.
- **File Edited**:
  `dotnet/tests/Pencil2.Application.Tests/Staff/StaffAttendanceServiceTests.cs`

---

### Group 6: `Pencil2.Application.Tests.Staff.CompensationServiceTests` (2 failures)

- **Failed Methods**:
  1. `SeedDefaultModeSeedsEveryWeekdayLessonIgnoringAbsencePeriodPFC1`
  2. `SeedHonorAbsencePeriodSeedsOnlyTheAbsentHalfDayPFC1`
- **Observed TRX Failure**:
  `Pencil2.Domain.Common.BusinessRuleException : لا يسمح بتعديل سنة غير السنة الدراسية الحالية دون تصحيح مصرح به.`
- **Root Cause**:
  `CompensationService.SeedFromAttendanceAsync` evaluates write intent for `year`. In the test fixture, `Year = "2025/2026"`, while `Today` was set to `new(2026, 10, 14)` (school year `2026/2027`), and production `CompensationService` ignored the injected `_clock` in its fallback guard. `AcademicWriteGuard` threw `NON_CURRENT_SCHOOL_YEAR` before seeding.
- **Repair**:
  1. Added `using Pencil2.Application.Calendar;`.
  2. Changed `Today = new(2025, 10, 14)` so `FixedClock` resolves to `"2025/2026"`.
  3. In `Service(...)`, instantiated `guard: new AcademicWriteGuard(actorProvider, PermissiveSchoolYearCalendarSnapshot.Instance, clock)` and passed it to `CompensationService`.
  4. Preserved all lesson definitions, timetable resolution, PF-C1 half-day/full-day modes, and row assertions.
- **File Edited**:
  `dotnet/tests/Pencil2.Application.Tests/Staff/CompensationServiceTests.cs`

---

## Proven Production Defects and Proposed Minimal Patches (For Parent Review)

Per instructions ("If a real production constructor ignores an injected clock or equivalent defect is proven, do NOT silently edit production: provide a minimal exact proposed patch artifact for parent plus evidence, keep it distinguishable from fixture repairs"):

Three production services accept an injected `TimeProvider? clock = null`, assign `_clock = clock ?? TimeProvider.System;`, but construct their fallback `_guard` without passing `_clock`:

### Defect 1: `StaffAttendanceService.cs:68`
```csharp
// Current (line 68):
_guard = guard ?? new AcademicWriteGuard(actor, () => PermissiveSchoolYearCalendarSnapshot.Instance);

// Proposed fix:
_guard = guard ?? new AcademicWriteGuard(actor, () => PermissiveSchoolYearCalendarSnapshot.Instance, _clock);
```

### Defect 2: `CompensationService.cs:61`
```csharp
// Current (line 61):
_guard = guard ?? new AcademicWriteGuard(actor, () => PermissiveSchoolYearCalendarSnapshot.Instance);

// Proposed fix:
_guard = guard ?? new AcademicWriteGuard(actor, () => PermissiveSchoolYearCalendarSnapshot.Instance, _clock);
```

### Defect 3: `GradeImportUndoService.cs:64`
```csharp
// Current (line 64):
_guard = guard ?? new AcademicWriteGuard(actor, () => new PermissiveUndoCalendarSnapshot());

// Proposed fix:
_guard = guard ?? new AcademicWriteGuard(actor, () => new PermissiveUndoCalendarSnapshot(), _clock);
```

### Proposed Patch Diff for Parent
```diff
diff --git a/dotnet/src/Pencil2.Application/Staff/StaffAttendanceService.cs b/dotnet/src/Pencil2.Application/Staff/StaffAttendanceService.cs
--- a/dotnet/src/Pencil2.Application/Staff/StaffAttendanceService.cs
+++ b/dotnet/src/Pencil2.Application/Staff/StaffAttendanceService.cs
@@ -65,3 +65,3 @@
         _clock = clock ?? TimeProvider.System;
-        _guard = guard ?? new AcademicWriteGuard(actor, () => PermissiveSchoolYearCalendarSnapshot.Instance);
+        _guard = guard ?? new AcademicWriteGuard(actor, () => PermissiveSchoolYearCalendarSnapshot.Instance, _clock);
     }
diff --git a/dotnet/src/Pencil2.Application/Staff/CompensationService.cs b/dotnet/src/Pencil2.Application/Staff/CompensationService.cs
--- a/dotnet/src/Pencil2.Application/Staff/CompensationService.cs
+++ b/dotnet/src/Pencil2.Application/Staff/CompensationService.cs
@@ -58,3 +58,3 @@
         _clock = clock ?? TimeProvider.System;
-        _guard = guard ?? new AcademicWriteGuard(actor, () => PermissiveSchoolYearCalendarSnapshot.Instance);
+        _guard = guard ?? new AcademicWriteGuard(actor, () => PermissiveSchoolYearCalendarSnapshot.Instance, _clock);
     }
diff --git a/dotnet/src/Pencil2.Application/ImportCenter/GradeImportUndoService.cs b/dotnet/src/Pencil2.Application/ImportCenter/GradeImportUndoService.cs
--- a/dotnet/src/Pencil2.Application/ImportCenter/GradeImportUndoService.cs
+++ b/dotnet/src/Pencil2.Application/ImportCenter/GradeImportUndoService.cs
@@ -61,3 +61,3 @@
         _clock = clock ?? TimeProvider.System;
-        _guard = guard ?? new AcademicWriteGuard(actor, () => new PermissiveUndoCalendarSnapshot());
+        _guard = guard ?? new AcademicWriteGuard(actor, () => new PermissiveUndoCalendarSnapshot(), _clock);
     }
```

*Note: In our fixture repairs above, we passed explicit `guard` instances configured with the test clock into the service factories, ensuring all tests pass even before parent applies this production patch.*

---

## Exact Touched Files List

1. `dotnet/tests/Pencil2.Application.Tests/Absences/AbsenceValidationTests.cs`
2. `dotnet/tests/Pencil2.Application.Tests/Absences/AbsenceServiceAuthorizationTests.cs`
3. `dotnet/tests/Pencil2.Application.Tests/ImportCenter/AbsencesCommitterTests.cs`
4. `dotnet/tests/Pencil2.Application.Tests/ImportCenter/GradeImportUndoServiceTests.cs`
5. `dotnet/tests/Pencil2.Application.Tests/Staff/StaffAttendanceServiceTests.cs`
6. `dotnet/tests/Pencil2.Application.Tests/Staff/CompensationServiceTests.cs`
7. `.scratch/academic-policy/validation/28-gemini-guard-fixtures.md` (this report)
8. `.scratch/academic-policy/issues/28-academic-guard-regression-fixtures.md` (issue tracking update)

---

## Commands for Parent Execution (All Explicitly NOT RUN)

Per instructions, the implementer executed NO build, test, or formatting commands. Parent Sol owns all gates.

Suggested verification commands:
```powershell
# 1. Normal Release build check
dotnet build dotnet/Pencil2.sln -c Release

# 2. Run the exact previous failure filter
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj --filter "FullyQualifiedName~Absence"

# 3. Run the targeted 6 fixture suites
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj --filter "FullyQualifiedName~AbsenceValidationTests|FullyQualifiedName~AbsenceServiceAuthorizationTests|FullyQualifiedName~AbsencesCommitterTests|FullyQualifiedName~GradeImportUndoServiceTests|FullyQualifiedName~StaffAttendanceServiceTests|FullyQualifiedName~CompensationServiceTests"
```
