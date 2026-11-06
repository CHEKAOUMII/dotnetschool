# Ticket 22 — repair of the eight Sol review findings

Date: 2026-11-05
Implementer: OpenCode `opencode/deepseek-v4.1-flash-free`, variant max (within the owner-authorized free set)
Review source: `validation/22-sol-review.md` (eight findings)
Status: **source/test return only; tests NOT RUN**. The parent/Sol owns the build and test launch.
Canonical issue Status remains `ready-for-agent`; no acceptance is claimed here.

## Constraints observed

- No `dotnet` command was launched from this lane.
- No commit, push, PR, reset, clean, stash, or checkout.
- No new dependency, migration, or live database.
- The large dirty baseline and the other lanes were preserved. Shared hooks received only
  absence-correction branches; no other lane's branch was rewritten.
- No warning suppression, skipped test, or weakened assertion was added.

## Repair matrix

### 1. P1 — the post-save pending gate rejected valid corrections

**Sol finding:** the old store saved normally and then required the number of pending
Added/Modified/Deleted entries to equal the registered effects. A successful save leaves
nothing pending, so a valid correction threw and rolled back.

**Repair:**
- The pending-effect gate now runs **before** the save:
  `EfAbsenceCorrectionStore.cs:149-154` calls `plan.RequirePendingEffectsUnchanged()`
  immediately before `context.SaveChangesAsync(ct)`.
- `AbsenceCorrectionPlan.RequirePendingEffectsUnchanged` (`AbsenceCorrectionPlan.cs:124-136`)
  requires exactly the registered effects to be pending and calls `Allows`, which records
  each validated entity.
- After the save, `RequireCompletedAsync` (`AbsenceCorrectionPlan.cs:138-186`) no longer
  looks for pending entries as proof of work. It checks:
  - every planned effect was validated (`effects.Count == validated.Count`, minimum daily +
    audit),
  - each persisted row matches the planned after-values,
  - generated keys are present for added rows,
  - no unsaved Added/Modified/Deleted entries remain,
  - the exact persisted day/aggregate scope and the planned audit primary key exist
    (`RequireExactPersistedScopeAsync`, lines 254-328),
  - the confirmation is still valid before and after persistence.
- `AbsenceCorrectionPlan.Register` (`AbsenceCorrectionPlan.cs:64-84`) now calls
  `entry.DetectChanges()` only for an `Unchanged` entry, so an ordinary in-place update
  becomes `Modified` without changing the explicit `Added` state.

**Evidence:**
- Positive add/update/clear: `JustificationAndSlotsMovePreservesImportedRemainderAndSessionStatus`
  (integration test line 41), `MissedDayCanBeAddedThenClearedWithoutLosingMonthlyImportRemainder`
  (line 80), `MissingAggregateKeepsOtherLiveDaysAndCreatesTheMonthTotal` (line 103),
  `ExistingAggregatesOfBothTypesKeepTheirOtherRemainders` (line 379).
- Post-save exact-audit and scope checks are exercised by the positive tests above and by
  `ReasonOnlyEditChangesAuditEvidenceWithoutMonthlyDelta` (line 351).

### 2. P1 — `DetachUnplanned` discarded caller work and detached monthly targets

**Sol finding:** the old workaround detached every absence/audit object that had not yet been
registered, including unrelated pending changes and initially unchanged monthly rows. A later
monthly mutation could then be lost.

**Repair:**
- `DetachUnplanned` is removed (no occurrence remains in the lane).
- `EfAbsenceCorrectionStore.RequireNoPendingChanges` (`EfAbsenceCorrectionStore.cs:111` and
  `162-170`) refuses the correction before any mutation when any unit of work already has
  Added/Modified/Deleted entries.
- `RequireTrackedStateMatchesSnapshot` (`EfAbsenceCorrectionStore.cs:177-223`) compares both
  `CurrentValues` and `OriginalValues` of every tracked day/month row in the correction scope
  with the independent no-tracking snapshot. A forged attachment or extra scoped row is
  refused.
- The day and month targets stay tracked and are mutated in place
  (`ApplyDaily`/`ApplyMonthly`, lines 264 and 309); the pre-save gate rejects any additional
  pending work.
- The nested savepoint in `RuleRevisionPublisher.InTransactionAsync` restores the tracker and
  the confirmed-write set if a caller catches the refusal; the outer caller's pending work
  survives.

**Evidence:**
- `UnplannedPendingWriteIsRefusedAndOuterWorkSurvivesRollback` (integration line 203) leaves
  an unrelated modified day in the tracker, catches the refusal, and asserts the day remains
  modified and nothing was persisted.
- `UnplannedAuditInsertIsRefusedWithoutPersistingAnyCorrection` (line 225).
- `CorrectionRefusedPreservesOuterWorkAsync` (line 629) is the reusable arrangement.
- Monthly targets are covered by `ExistingAggregatesOfBothTypesKeepTheirOtherRemainders`
  (line 379) and `DuplicateActiveMonthlyRowsOfTheSameTypeAreRefused` (line 400).

### 3. P1 — an absent monthly aggregate lost the other days in the month

**Sol finding:** with no stored aggregate, the impact used only the selected day's new hours.
Other live days in the same month were dropped; the selected date's snapshot did not contain
the month's other days.

**Repair:**
- `ReadSnapshotAsync` (`EfAbsenceCorrectionStore.cs:63-83`) loads:
  - selected-day rows (all identities, including soft-deleted),
  - all live/deleted day rows in the month,
  - all monthly rows for the year/month, including soft-deleted.
- `AbsenceCorrection.Fingerprint` (`AbsenceCorrection.cs:53-69`) binds
  `Day`, `DayRows`, `MonthDayRows`, and `MonthlyRows` into the SHA-256 state hash, so a
  contributing day changed after preview refuses the correction.
- `AbsenceCorrection.CalculateImpact` (`AbsenceCorrection.cs:136-184`):
  - an existing aggregate keeps its stored totals and applies the selected-day delta
    (lines 157-161),
  - a missing aggregate sums the other live month days and replaces/adds the selected day
    (lines 162-176).
- The same idea is revalidated transactionally: `ExpectedImpact` is compared with a fresh
  read (`EfAbsenceCorrectionStore.cs:113-121`), and the persisted post-save month rows are
  checked against the planned totals (`AbsenceCorrectionPlan.cs:292-318`).

**Evidence:**
- `MissingAggregateKeepsOtherLiveDaysAndCreatesTheMonthTotal` (integration line 103): a
  3-hour other day plus a 2→1 correction yields a persisted 4-hour monthly total.
- `ContributingDayChangedAfterPreviewRefusesCorrection` (line 130): the other day changes
  after the snapshot; the correction is refused and no aggregate is written.

### 4. P1 — the editor-open context was not retained

**Sol finding:** the opening actor/roles/stamp were locals used only while loading the
snapshot. Confirm recaptured the current context, and the VM did not subscribe to real
session changes, so login/context changes could revive the old editor under a new
confirmation.

**Repair:**
- `DailyAbsencesViewModel.Correction.cs:143` keeps `_correctionContext`; it is assigned only
  after the loaded snapshot is proven current (`lines 241-243`).
- `CorrectionContext` (`lines 199-201`) stores the selected student, year, cycle, section,
  date, actor id, role set, full correction stamp, and editor generation.
- `IsCorrectionCurrent` (`lines 203-215`) compares destination, generation, actor id, the
  complete role set, and the full `CorrectionSessionStamp` (session generation, context
  generation, selected year).
- `ConfirmAbsenceCorrectionAsync` (`lines 264-278`) uses the retained context and refuses
  before preparing a confirmation if it is no longer current; the confirmation and the
  final session are also rechecked around the dialog/write.
- `AppSession` implements both `ICorrectionSession` and `ICorrectionSessionEvents`
  (`Session.cs:23`); `CorrectionStamp` includes the login generation, the context generation,
  and the selected year (`Session.cs:46-47`); `NotifyContextChanged` increments the generation
  and raises `ContextChanged` (`Session.cs:147-152`).
- The VM subscribes/unsubscribes to `ContextChanged` and invalidates the editor
  (`DailyAbsencesViewModel.cs:359`, `691`, `697`).
- Production composition registers `ICorrectionSession` from the singleton `AppSession`
  (`AppComposition.cs:72`) and `CorrectionExecution` (`AppComposition.cs:89`).

**Evidence:**
- `ContextAwayAndBackBeforeConfirmInvalidatesTheOpeningEditor` (UI test line 213).
- `SameIdLoginOrRoleChangeBeforeConfirmInvalidatesTheOpeningEditor` (line 228).
- `SessionChangeDuringDialogInvalidatesBeforeWriting` (line 246).
- `ChangedDateSectionOrSelectedStudentClosesEditorWithoutWriting` (line 260) now changes
  date, section, and selected student.
- `ReloadOrDisposeInvalidatesTheOpenEditorWithoutWriting` (line 290).
- `CancelBlankReasonOrChangedSessionDoesNotWrite` (line 187) covers cancel, blank reason, and
  a context change during the dialog.

### 5. P1 — retained compile/setup errors

**Sol finding:** missing `ChangeTracking`/`Audit` usings; `await using` on an `IDisposable`
harness.

**Repair:**
- `EfAbsenceCorrectionStore.cs:3` imports `Microsoft.EntityFrameworkCore.ChangeTracking`.
- The integration test imports `Pencil2.Infrastructure.Audit` (`test line 9`) for
  `AuditLogEntry`.
- All harness uses are `using Harness harness = new();` (e.g. UI test lines 165, 189, 215,
  230, 248, 262, 292, 311); no `await using Harness` remains.
- No suppression or project-file workaround was used.

**Status:** source inspection only. The parent's compiler/analyzer run is the authority for
this finding; it has not been run in this lane.

### 6. Test and audit boundaries

**Sol finding:** several tests did not exercise what their names claimed.

**Repair:**
- `ForgedOriginalValuesAreRefusedBeforeAnyWrite` (integration line 152) disables EF automatic
  change detection, attaches a full row for the real key, forges
  `OriginalValue` of `Hours` to `99`, and expects a refusal with the persisted day (2 hours),
  month (10 hours), and audit count unchanged.
- `UnplannedPendingWriteIsRefusedAndOuterWorkSurvivesRollback` (line 203) leaves a real
  unrelated modified row pending and proves both the refusal and the survival of the outer
  modification after a caught rollback.
- `UnplannedAuditInsertIsRefusedWithoutPersistingAnyCorrection` (line 225) adds an extra audit
  row before the correction and proves nothing persisted.
- Audit failure paths: `AuditInsertFailureRollsBackDailyAndMonthlyEffects` (line 256),
  `TamperedAuditEvidenceRollsBackTheCorrection` (line 279), and
  `MissingAuditEvidenceRollsBackDailyAndMonthlyEffects` (line 304).
- Final-commit session: `SessionChangeAfterTheCorrectionCallFailsTheOuterCommitAndRollsBack`
  (line 329).
- The stale confirmation is captured and confirmed **before** the stamp changes:
  `MissingConfirmationStaleStampAndNoPlanAreRefusedWithoutWrites` (line 420) also uses a
  non-empty correction reason, so validation reaches the confirmation boundary; it separately
  covers missing confirmation, changed stamp after prepare, and no plan.
- The stale-month test now asserts the seeded day (2 hours) and month (10 hours) rather than
  an invented 10-hour day: `DuplicateActiveMonthlyRowsOfTheSameTypeAreRefused` (line 400).
- Scope refusals: `HistoricalYearCycleDateSectionAndStudentChecksAreEnforced` (line 451).
- Production composition: `ProductionCompositionReachesTheAbsenceCorrectionEditor`
  (UI test line 365) resolves `IAbsenceCorrectionStore`, `ICorrectionSession`,
  `CorrectionExecution`, and the real `DailyAbsencesViewModel` from `TestHost` via
  `PageViewModelFactory`.
- No assertion was weakened to accommodate a production defect.

**Status:** these are test sources, **not executed**. “NOT RUN” is not a pass claim.

### 7. P2 — compact audit lacked old/new day attributes

**Sol finding:** the audit summary recorded only present/absent and monthly totals, so a
reason-only edit could have identical before/after summaries.

**Repair:**
- `AbsenceCorrectionPlan.AuditSummary` (`AbsenceCorrectionPlan.cs:330-367`) now includes:
  - operation, year, cycle, date, student,
  - `reasonChanged` (false in `BeforeJson`, computed for `AfterJson`),
  - bounded old/new day values: `IsFullDay`, `Slots`, `Hours`, `Type`,
  - monthly `Type`, `Hours`, `Days` for every expected impact.
- The free-text day reason is not serialized. The separate correction reason remains in
  `AuditLogEntry.Reason` (`AbsenceCorrectionPlan.cs:41`), not in the JSON.
- `MatchesAudit` (`lines 369-377`) compares the persisted before/after JSON exactly, so a
  tampered audit fails the post-save check.

**Evidence:** `ReasonOnlyEditChangesAuditEvidenceWithoutMonthlyDelta` (integration line 351)
asserts `reasonChanged` is false before and true after, that the monthly array is empty for a
reason-only edit, that the after-day has the expected hours, and that neither the new nor the
old day reason appears in the JSON.

### 8. Actual WPF read-only behavior

**Sol finding:** `DataGrid.IsReadOnly` alone did not stop in-cell `ComboBox`/`CheckBox`
controls whose enabled state was independent of historical read-only state.

**Repair:**
- `DailySlotCell.IsEntryEnabled` (`DailyAbsencesViewModel.cs:75-85`) participates in the
  computed `IsEnabled` (`lines 111-114`).
- `DailyAbsenceStudentRow.IsEditable` (`DailyAbsencesViewModel.cs:151-165`) propagates to
  every slot; rows added to the collection receive the current state (`lines 372-382`).
- The view keeps `DataGrid.IsReadOnly` and row selection, disables the in-cell type
  `ComboBox` with `IsEnabled="{Binding IsEditable}"` (`DailyAbsencesView.xaml:200`, `213`),
  and binds slot checkboxes to `Slots[n].IsEnabled` (`lines 224-324`), which now includes
  `IsEntryEnabled`. The separate correction action remains bound to `CanCorrectAbsence`
  (`DailyAbsencesView.xaml:16`).
- The rendered-WPF test (`DailyAbsenceCorrectionUiTests.cs:307-362`) shows the real view,
  asserts `grid.IsReadOnly`, keeps a selected row and its `SelectedCorrectionStudent`, and
  asserts that both students' type controls, full-day controls, and `8-9` slot controls are
  disabled while the correction button is enabled.

## Files in this return

New lane files:

- `dotnet/src/Pencil2.Application/Absences/AbsenceCorrection.cs`
- `dotnet/src/Pencil2.Infrastructure/Data/AbsenceCorrectionPlan.cs`
- `dotnet/src/Pencil2.Infrastructure/Repositories/EfAbsenceCorrectionStore.cs`
- `dotnet/src/Pencil2.App/Absences/DailyAbsencesViewModel.Correction.cs`
- `dotnet/tests/Pencil2.Infrastructure.Tests/Data/AbsenceHistoricalCorrectionIntegrationTests.cs`
- `dotnet/tests/Pencil2.App.Tests/Absences/DailyAbsenceCorrectionUiTests.cs`

Surgically modified lane files:

- `dotnet/src/Pencil2.Application/Absences/AbsenceService.cs` — snapshot/correction entry
  points and guard/confirmation binding.
- `dotnet/src/Pencil2.Application/Auth/AcademicWriteGuard.cs` — absence-only historical
  correction allowance branch (`lines 339-358`).
- `dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs` — absence effect acceptance
  only through `AbsenceCorrectionPlan.IsConfirmed` (`lines 83-89`, `180`).
- `dotnet/src/Pencil2.Infrastructure/Audit/AuditSaveChangesInterceptor.cs` — skip managed
  absence day/month effects for this exact operation (`lines 229-234`).
- `dotnet/src/Pencil2.Infrastructure/Data/ServiceCollectionExtensions.cs` — register
  `IAbsenceCorrectionStore` (`line 87`).
- `dotnet/src/Pencil2.App/Services/Session.cs` — `ICorrectionSession`/
  `ICorrectionSessionEvents`, generation-based stamp.
- `dotnet/src/Pencil2.App/Services/AppComposition.cs` — correction session/execution and
  page composition (`lines 72`, `89`, `235`).
- `dotnet/src/Pencil2.App/Absences/DailyAbsencesViewModel.cs` — editor state, read-only
  propagation, session subscription/disposal.
- `dotnet/src/Pencil2.App/Absences/Views/DailyAbsencesView.xaml` — in-cell read-only controls
  and correction action.

The other dirty files in the worktree belong to parallel lanes and were not rewritten.
Several modified shared files also contain pre-existing parallel-lane edits; only the
absence/session hooks listed above are this lane's changes.

## Shared guard/backstop coordination (2026-11-05)

Package 23 is complete and the parent has read it; Sol is applying only its narrow
`AcademicWriteGuard`/`ClosedYearBackstop`/`RulePolicyWriteGuard` hook hunks for the normal
test pass. This lane has stopped editing those shared files. The absence hooks are additive
and operation-scoped (`AbsenceCorrection.Operation` only); they do not remove or rewrite any
package/FET/grade/rule/student/teacher/issuance branch. The parent remains the sole `dotnet`
launcher. Any later integration of this lane must preserve the package-23 hunks in those
three files.

## Explicitly not done

- No `dotnet build`, `dotnet test`, analyzer, or formatter run. Tests are **NOT RUN**.
- No claim that the eight findings are accepted; Sol remains the reviewer.
- No claim of full ticket-22 acceptance. The 23 guard integration and final checks remain
  outstanding.
- No edit to the parent `plan.md`/`progress.md`.
- No commit, push, or pull request.

## Parent verification checklist

1. Build the solution with the parent-owned process.
2. Run the dedicated integration suite:
   `Pencil2.Infrastructure.Tests/Data/AbsenceHistoricalCorrectionIntegrationTests`.
3. Run the dedicated UI suite:
   `Pencil2.App.Tests/Absences/DailyAbsenceCorrectionUiTests` (WPF collection).
4. Treat any compile/analyzer or runtime failure as the next concrete repair input; this
   report does not pre-empt the build result.
5. Keep issue 22 at `Status: ready-for-agent` and record the actual result separately.
