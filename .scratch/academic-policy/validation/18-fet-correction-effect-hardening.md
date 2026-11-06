# Ticket 18 — Bind the real FET correction save to an exact effect plan

Date: 2026-11-05. Owner: OpenCode `opencode/crouton-alpha-free`, variant `max`. Status remains `ready-for-agent`; parent owns final review and acceptance.

## Source changes

### `dotnet/src/Pencil2.Application/ImportCenter/Fet/FetMappingCorrection.cs`
- Extended `FetTeacherMappingEntry` with frozen alias identity/value fields: `ExistingAliasName`, `ExistingAliasNormalized`, `ExistingAliasSource`, `ExistingAliasNormalizerVersion`, and `ExistingAliasDeleted`.
- Extended `FetSectionMappingEntry` with frozen mapping identity/value fields: `ExistingSectionCode`, `ExistingSchoolYear`, and `ExistingCycleCode`.
- Included the new fields in both deterministic operation digests (`ForTeacher` / `ForSection`).

### `dotnet/src/Pencil2.Application/ImportCenter/Fet/IFetMappingCorrectionPlanScope.cs`
- Extended `FetTeacherMappingPlanItem` and `FetSectionMappingPlanItem` with the same frozen old-state fields so the plan is derived from the confirmed request.
- `NullFetMappingCorrectionPlanScope` remains the non-EF test fallback; production composition uses `EfFetMappingCorrectionPlanScope`.

### `dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTeacherMappingService.cs`
- `CaptureCorrectionAsync` now snapshots the existing alias row into the pending mapping and into the request entry.
- `CorrectTeacherMappingsWithinUnitOfWorkAsync` compares the frozen request against freshly loaded persisted teachers/aliases before any write: source name, target teacher ID/name, previous teacher ID, existing alias ID/name/normalized/source/version/deleted flag, and school year.
- Plan construction uses the frozen request entries only; there is no execution-time fill-in of missing old ownership.
- Preserved the existing annual `TeacherAlias` scope (year-scoped, no `CycleCode`) while the correction still updates only the target cycle’s timetable.

### `dotnet/src/Pencil2.Application/ImportCenter/Fet/FetSectionMappingService.cs`
- `CaptureCorrectionAsync` now snapshots the existing mapping row (`Id`, `SectionCode`, `SchoolYear`, `CycleCode`) into the request entry.
- `CorrectSectionMappingsWithinUnitOfWorkAsync` compares frozen old mapping identity/scope and the document’s previous section code against persisted state before entering the plan.
- Plan construction uses only the frozen request entries plus the validated persisted existing-section cross-check.

### `dotnet/src/Pencil2.Infrastructure/Data/FetMappingCorrectionPlan.cs`
- Expected teacher/section entries now carry the frozen old-state fields.
- `EnterTeacherPlan` / `EnterSectionPlan` reject duplicate expected keys and canonicalize the frozen values.
- `IsConfirmed` now requires:
  - the exact ambient `ConfirmedCorrection` instance (not merely a matching operation value),
  - the same `DbContext` instance,
  - valid actor/session/role state via `RequireValid()`,
  - an uncompleted plan.
- Added (untouched) rules:
  - modified alias/mapping rows require the exact frozen existing ID; added rows require no frozen existing identity;
  - original `SchoolYear`, `CycleCode`, `SourceName`, `AliasNormalized`, `NormalizerVersion`, `DeletedAt`, and `SectionCode` are checked against frozen values;
  - ID tampering is rejected;
  - source/school-year/cycle tampering is rejected for added section mappings;
  - exactly one audit row is allowed;
  - audit `Reason` uses the exact trimmed correction reason and rejects empty before/after JSON.
- `RequireCompleted` now additionally requires the production `Pencil2DbContext` type and rejects pending unsaved changes before marking the plan completed.
- No no-plan fallback was reintroduced; absence of a bound plan still fails closed through the existing `ClosedYearBackstop`.

### `dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs` and `Pencil2.Infrastructure/Data/Pencil2DbContext.cs`
- No functional changes in this lane. The current backstop hook already delegates FET mapping effects to `FetMappingCorrectionPlan.IsConfirmed`, and `Pencil2DbContext.ConfirmedWrites` / `RequireValidCorrections()` are preserved.

### `dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.Fet.cs`
- No FET UI source changes were needed in this continuation. The existing teacher correction warning text already states the annual `TeacherAlias` scope, and section correction warning text already states the target cycle/year impact. Existing warning/reason/cancel tests were not modified.

### `dotnet/tests/Pencil2.Infrastructure.Tests/ImportCenter/FetMappingCorrectionIntegrationTests.cs`
- Existing positive/adversarial tests already use the guarded factory, real snapshot accessor, fixed clock, `EfUnitOfWork`, `EfImportAuditSink`, `AcademicWriteGuard`, and `EfFetMappingCorrectionPlanScope`.
- Strengthened `ConfirmationWithoutBoundEffectPlanRejectsArbitraryTimetableJson` to also add an extra same-type alias alongside tampered timetable content.
- Added `TeacherRetargetCorrectionAppliesPreciseExistingAliasAndRejectsTamperedReplay`.
- Added `TamperedFrozenOldTeacherStateFailsBeforeAnyWrite`.
- Added `SectionRetargetCorrectionAppliesPreciseExistingMapping`.
- Guarded production-path tests now cover precise retargets, tampered old-state rejection, and replay closure.

## Exact commands and results

Run from `D:\Projects\dotnetschool`:

```powershell
dotnet build dotnet/src/Pencil2.Application/Pencil2.Application.csproj -c Release --no-restore -m:1 -warnaserror
# Passed, 0 warnings/errors.

dotnet build dotnet/src/Pencil2.Infrastructure/Pencil2.Infrastructure.csproj -c Release --no-restore -m:1 -warnaserror
# Passed, 0 warnings/errors.

dotnet build dotnet/src/Pencil2.App/Pencil2.App.csproj -c Release --no-restore -m:1 -warnaserror
# Passed, 0 warnings/errors.

dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj -c Release --no-restore -m:1 --filter 'FullyQualifiedName~Fet' -v:q
# Passed! Failed: 0, Passed: 126, Skipped: 0, Total: 126.

dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj -c Release --no-restore -m:1 --filter 'FullyQualifiedName~FetMappingCorrectionIntegrationTests' -v:q
# After adding the section retarget test and fixing one assertion (PreviousSectionCode is null for a mapping that exists only in fet_section_mappings, while ExistingSectionCode carries CANONICAL):
# Passed! Failed: 0, Passed: 10, Skipped: 0, Total: 10, Duration: 54s (for the 10-test run before the later extra-alias strengthening).
```

Important coordination note: after the 10-test Infrastructure pass, the file was edited once more to strengthen `ConfirmationWithoutBoundEffectPlanRejectsArbitraryTimetableJson` with an extra same-type alias. The next whole-class run was aborted by a crashed test host (`The active test run was aborted. Reason: Test host process crashed`) with 6 passes, then a more-verbose single-test rerun showed the first positive teacher test passing normally. No further shared-output builds/test runs were launched after parent coordination required pausing them for the grade lane. Therefore the post-strengthening whole-class result is **not** claimed as completed; parent must rerun it.

Normal solution and App test results previously obtained:

```powershell
dotnet build dotnet/Pencil2.sln -c Release --no-restore -m:1 -warnaserror
# Failed before FET lane validation because of an unrelated concurrent App compile.
```

```powershell
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj -c Release --no-restore -m:1 --filter 'FullyQualifiedName~ImportCenterFetMappingTests' -v:q
# Blocked by concurrent App test errors in StudentProfile test doubles that do not implement newer ICalculationIssuanceStore members.
```

Parent coordination at the end of this continuation required stopping shared-output builds/test runs because concurrently launched test hosts locked `xunit.abstractions.dll`. No test hosts were killed and no grade/issuance files were edited by this lane.

## Remaining gaps after this continuation

1. Parent must rerun the full FET Infrastructure class after the final extra-alias strengthening:
   - `FetMappingCorrectionIntegrationTests` (expect 10 passes, 0 failures/skips).
2. Parent must rerun the normal solution build and App FET mapper tests once the concurrent lane compiles cleanly:
   - `dotnet build dotnet/Pencil2.sln -c Release --no-restore -m:1 -warnaserror`
   - `dotnet test ...Pencil2.App.Tests... --filter 'FullyQualifiedName~ImportCenterFetMappingTests'`
3. Ticket 18 is not accepting completion from focused passes alone. Parent still owns final diff review, clean-code-guard/test-guard verification, and full normal gates.
4. No schema changes were made in this lane, and no grade/issuance/other-lane files were edited.
