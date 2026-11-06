# Verification of `implementation-review-2026-11-06.md`

Historical verification of the pre-repair source and artifacts. Later changes
address these findings; current acceptance evidence is recorded in
[parent repair validation](review-fixes-parent-validation.md).
The subsequent repair pass is complete, with a passing final solution build and
all four full test suites. Source descriptions and failures below remain the
historical pre-repair verification.

Review of the claims made in `.scratch/academic-policy/validation/implementation-review-2026-11-06.md`
against the current source, the git working tree, the build log, and all six TRX artifacts
(`review-tests/*.trx`).

Run date: 2026-11-06.

## Verdict

The document is **substantially accurate and unusually honest** — every count and nearly
every source claim checked reproduces. One substantive error of omission: its UI reachability
finding (P1-4) is real but incomplete — the same defect class appears in two more toolbar
buttons that the review missed. A few claims can't be verified from artifacts but none are
contradicted.

## Claims verified against evidence (all accurate)

**P1 — Movement store contradictory expected fields.**
`EfStudentMovementCorrectionStore.cs:174–215` checks hashes/timestamps only; nothing binds
`ExpectedStudentStatus/Section` or expected movement scalars to the trusted rows; writes use
`HasMovementChanges/HasStudentChanges(request)` (caller-supplied) at lines 294–295.
`StudentMovementCorrection.cs:316–331` confirms both compare Proposed vs Expected from the
request. Reproduction is coherent (Departure commits, student stays Active). Other stores in
the same codebase *do* bind expected descriptors to trusted rows
(`EfGradeTeacherCorrectionStore.cs:190-193`, `EfProfileCorrectionStore.cs:229-230`,
`EfAssignmentCorrectionStore.cs:144`, `EfAbsenceCorrectionStore.cs:235-262`), so the finding
matches the codebase's own discipline — strong point for the report.

**P1 — Profile final commit omits the annual Student baseline.**
`ProfileCorrectionPlan.cs` contains **zero** references to `Student`; `RequireFinalCommit`
(lines 661–798) re-reads only the tab, audits, other tabs and risk snapshots. The test exists
(`ProfileCorrectionIntegrationTests.cs:421`), asserts rollback of tab + enrollment + audit,
and fails as TRX records.

**P2 — Timeline hash omits older-movement scalars.**
`ComputeTimelineHash` (357–376) excludes `CreatedAt`/`UpdatedAt` and `HashString` collapses
null/empty notes; the target row's hash doesn't cover older rows and also collapses
null/empty notes and sections; and
`StudentMovementCorrectionPlan` captures its entry baseline *after* any drift, so the
completion gate compares drifted-vs-drifted and passes. Correct analysis — and note this makes
the "commits rather than refuses" outcome mechanical, not incidental.

**P1 — StudentFiles toolbar button is dead.**
`StudentFilesViewModel.cs:86-88` uses `GuardedCommand<object?>`; `PageViewModel.cs:96` sets
CanExecute to `parameter is not null && …`; `StudentFilesView.xaml:72-77` binds the command
with no `CommandParameter`. Also confirmed: DI registers `IStudentFileCorrectionStore` etc.
(AppHostFactory.cs:168-171) so the VM's `_correctionSession` is non-null and the button would
otherwise be usable — purely a command-contract bug.

**P1 — Movements correction is never initialized in production.**
`StudentMovementsViewModel` ctor (lines 23-38) neither receives correction deps nor calls
`InitializeCorrection`; production-source search shows the declaration
(`StudentMovementsViewModel.Correction.cs:75`) has **zero callers** anywhere in `src/`; pages
are created via `ActivatorUtilities.CreateInstance` (PageViewModelFactory.cs:27), so
`_correctionSession` stays null and `CanCorrectHistoricalMovement` (line 57) is always false.
DI registration of the service (AppHostFactory.cs:171) is indeed useless without the ctor call.

**Important findings.**
`26-31-current-solution-build.log` reports `0 Warning(s) / 22 Error(s)` / Build FAILED,
exactly the 22 unique errors in the four named files (8 StudentMovementsCorrectionUiTests,
7 TeacherRelationshipCorrectionUiTests, 6 StudentFilesCorrectionUiTests,
1 GradeTeacherCorrectionUiTests), matching the named categories (missing
`IUnitOfWork`/`ICommandErrorSink`, fake repos/messages not implementing current interfaces).
All failure counts match the TRX counters exactly: Domain 85/85; Application
1,954/26/1,980; contracts 69/69 (class counts sum to 69); Infrastructure 1,062/37/1,099; new
regressions 0/6; regressions+controls 5/6/11. The 37 Infrastructure + 26 Application failing
test names match the doc's characterization (import/undo, absence, student-command atomicity,
allowlist, authorization-architecture, stage-token, clock). All six new cases fail with
`Assert.Throws() Failure: No exception was thrown` — matching "fail at the refusal assertion".
Both test files are untracked and their tests use `ImportBatchTestDatabase.CreateAsync()` →
`MigrateAsync()` (real migrated DBs) with bound parameters and `ExecuteSqlRawAsync`
affected-row asserts. The new regressions are absent from the full-suite TRX — the "before
new cases" framing is internally consistent.

## Issues to report back to the author

1. **Incomplete UI finding (the real miss).** The same `GuardedCommand<object?>` +
   no-`CommandParameter` pattern kills two more correction toolbar buttons:
   `TeachersView.xaml:109-115` (`BeginAffiliationCorrectionCommand`,
   `TeachersViewModel.Correction.cs:89-91`) and `TeacherDetailView.xaml:371-378`
   (`TeacherDetailViewModel.Correction.cs:134-136`). In both, the optional-parameter handler
   was *designed* for null (falls back to `AffiliationCycleCode` ListInput mode at
   `TeachersViewModel.Correction.cs:174-197`), so the null-parameter CanExecute rejection
   defeats the intended toolbar entry — not just an awkward edge. Ticket 27 is named in the
   review's scope, so this is an in-scope omission. The same fix (parameterless command or a
   null-tolerant CanExecute) applies.

2. **Severity framing.** P1-1 is a genuine trust-boundary gap, but it is not reachable
   through the shipped UI: `BuildRequest` populates `Expected*` entirely from the reviewed
   snapshot (`StudentMovementCorrectionEditorViewModel.BuildRequest`). It is
   caller-crafted/defense-in-depth, consistent with this codebase's exact-confirmed-effects
   principle — P1 defensible, but a reader could infer user-reachability. Conversely, the P2
   timeline-hash defect (the one that silently validates a stale review) arguably warrants
   P1/high-P2. These are judgment calls, not errors.

3. **Unverifiable-from-artifacts claims** (not contradicted, just not checkable here):
   - The "240,000 ms timeout" on the full Infrastructure run — no log documents it, and the
     interim logs show only filtered runs (e.g. `26-30-infrastructure-reviewed.trx`: 106
     tests); the full-suite TRX is real and its counters match, which is what matters.
   - "Existing content preserved" in the two test files — both untracked, so no baseline
     exists to diff; the passing controls corroborate.
   - "Observed before this review's edits" for the App compile errors — plausible (all errors
     are in App.Tests, untouched by the review) but not demonstrable from artifacts.

4. **Minor precision nits.** Report locations are accurate to within a line or two throughout
   (e.g., `PageViewModel.cs:88–97` vs `…98`; `Correction.cs:53–98` vs `…99`); the doc's
   self-check claim "verified against current source or tool/TRX evidence" is justified
   overall. The TRX files contain the review host name and session paths under `.scratch/`,
   which are fine for evidence but worth knowing if the folder is ever published.

5. **Not a green delivery, and it doesn't claim to be.** Six regression tests are
   intentionally red; the build gate is blocked (22 current App-test compile errors;
   their pre-review origin is not established); broad suites are red (26 + 37 failures) and explicitly not classified as
   pre-existing/unrelated. The doc says plainly not to treat the App with `--no-build` as
   evidence. That framing is correct — do not accept the plan, and do not merge these red
   artifacts as if complete.

## Bottom line

Accept the review's findings 1–4 and the blocking-build claim — they are all source- and
TRX-verified. Before acting on it, extend P1-4 to the two teachers correction buttons it
missed; soften the user-reachability reading of P1-1 (or justify it in the doc); and treat
the ticket 27 paths as unverified rather than clean, since no deep findings exist for them
(though spot checks — GradeTeacher's store binding expected fields to trusted rows, and the
Grades/Teachers VMs calling `InitializeCorrection` in production — suggest no comparable
defect there).
