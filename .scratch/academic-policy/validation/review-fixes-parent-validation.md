# Parent validation of review repairs — 2026-11-06

Status: **review repairs complete; required build and test gates pass**. All
delegated source returns are reviewed and frozen. Final solution Release
warn-as-error build passes with zero warnings/errors. Full App acceptance is
**1,096/1,096**, alongside Domain 85, Application 1,987 and Infrastructure 1,116;
all have zero failures/skips. Earlier pending/red checkpoints below are history.

## Final acceptance

The review's persistence, stale-review fingerprint, toolbar reachability,
production movement composition and build findings are repaired. The additional
blocking regression failures uncovered during validation are also repaired:
fixed-clock fixtures use the real academic-year guard; command and error
presentation follow the existing shared policy; WPF lifecycle and XAML resource
bindings are covered by rendered tests. No production authorization rule or
existing refusal/rollback assertion was weakened.

| Gate | Accepted result | Evidence |
| --- | --- | --- |
| Full solution Release `-m:1 -warnaserror` | 0 warnings, 0 errors | [Build log](review-fixes-final-solution-build.log) |
| Full Domain | 85 passed, 0 failed/skipped | [TRX](review-fixes-tests/review-fixes-domain.trx) |
| Full Application | 1,987 passed, 0 failed/skipped | [TRX](review-fixes-tests/review-fixes-application.trx) |
| Full Infrastructure | 1,116 passed, 0 failed/skipped | [TRX](review-fixes-tests/review-fixes-infrastructure-scoped-pools.trx) |
| Final focused App | 357 passed, 0 failed/skipped | [TRX](review-fixes-tests/review-fixes-final-focused-app.trx) |
| Full App | 1,096 passed, 0 failed/skipped | [TRX](review-fixes-tests/review-fixes-app-final.trx), [log](review-fixes-app-final.log) |

Full App completed in 4 minutes 52 seconds. Its final TRX was read independently
and confirms all 1,096 tests executed. All 17 failures in the earlier full App
baseline now pass in this full run. The six original migrated-database refusal
regressions also pass within the accepted Infrastructure scope.

The final App run uses the fresh solution build. Domain, Application and
Infrastructure source scopes have not changed since their accepted runs; those
results are retained rather than represented as newly rerun after App-only edits.
No source changed after final compilation and focused/full App tests. This
accepts remediation of this review and its blocking gates, and does not expand
the original review into exhaustive source certification of every earlier plan
ticket. No commit, push, live-database change, schema or dependency change was
made by this repair pass.

## Historical repair sequence

Provider decision: user explicitly chose **Continue with Crouton Free max**
after both remaining Gemini tasks hit quota. The authorized OpenCode
`opencode/crouton-alpha-free`, `variant: max` continuations have now returned.
Parent retains review/build/test ownership. Earlier provider-choice waits and
in-progress dispatch descriptions below are history.

User requested implementation through OpenCode `opencode/crouton-alpha-free`
with `variant: max` and AGY-CHEKAOUMI-PRO `gemini-3.8-flash` with
`thinking_level: high`. Parent owns source review, shared integration and all
build/test execution. Before-source checkpoint:
`checkpoints/review-fixes-start-20261106-154800`.

## Persistence return and review

Reviewed Crouton's four production-file changes against the checkpoint:
`StudentMovementCorrection.cs`, `EfStudentMovementCorrectionStore.cs`,
`StudentMovementCorrectionPlan.cs`, and `ProfileCorrectionPlan.cs`.

- Expected movement/enrollment descriptors are checked against trusted persisted
  rows before plan activation; write decisions use trusted old values.
- Target/timeline fingerprints distinguish null and empty text and include all
  mapped movement scalars, including exact timestamps and deletion state.
- The profile plan captures the complete linked annual Student state independently
  and compares it at completion and final commit. Existing tab/risk/audit and
  savepoint/lifetime checks remain active.
- Storage tests use migrated temporary databases and real confirmed services.
  Existing refusal/rollback assertions were retained. Parent removed one vacuous
  new Application assertion comparing a timeline hash to a movement hash; the
  meaningful same-function null/empty assertions remain.

Fresh normal Release compilation with warnings treated as errors succeeded for
the focused Infrastructure invocation. All **77 tests passed, 0 failed, 0 skipped**:
ProfileCorrectionIntegrationTests **28**, StudentMovementCorrectionIntegrationTests
**49**. This includes all six original red cases plus the added forged-field,
null/empty, exact-deletion-timestamp and before-completion enrollment cases.

Evidence: [log](review-fixes-persistence.log),
[TRX](review-fixes-tests/review-fixes-persistence.trx).

```powershell
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj -c Release -m:1 -warnaserror --filter "FullyQualifiedName~ProfileCorrectionIntegrationTests|FullyQualifiedName~StudentMovementCorrectionIntegrationTests" --logger "trx;LogFileName=review-fixes-persistence.trx" --results-directory .scratch/academic-policy/validation/review-fixes-tests
```

## Full Application checkpoint before regression repair

Fresh normal Release compilation succeeded. **1,956 passed, 26 failed, 0 skipped;
1,982 total**. Movement contracts, including the new fingerprint cases, passed.
The remaining failures reproduce the earlier ordinary student commands/status,
teacher-clock, import-stage-token and authorization-architecture failures.
They are assigned to a new Crouton max repair task; they are not waived or
classified as unrelated/pre-existing without evidence.

Evidence: [log](review-fixes-application-before-regression-repair.log),
[TRX](review-fixes-tests/review-fixes-application-before-regression-repair.trx).

```powershell
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj -c Release -m:1 -warnaserror --logger "trx;LogFileName=review-fixes-application-before-regression-repair.trx" --results-directory .scratch/academic-policy/validation/review-fixes-tests
```

## Full Application repair accepted

Parent reviewed all six Application test-file changes, including fixed-clock
injection into the real guards and shared preview/stage clocks. Existing
token/source/authorization/atomicity assertions were preserved, with added
non-current-year refusals. Narrow scanner exceptions are justified by the actual
authorization-token/null-plan definitions and existing private guard bodies.

Parent replaced the proposed global `ReadSnapshotAsync` method-name exemption
with the existing `[ReadOnlyOperation]` attribute on the actual pure movement
snapshot method, and restricted delegated capability recognition to
`operation.Capability`, `Operation.Capability` and `intent.Capability` rather
than arbitrary `.Capability` text. Negative scanner cases reject arbitrary
receivers and member-name suffixes. No runtime authorization rule was weakened.

Fresh normal Release warn-as-error full Application test run passes **1,987/1,987**,
**0 failed, 0 skipped**, after those parent refinements. Evidence:
[log](review-fixes-application.log),
[TRX](review-fixes-tests/review-fixes-application.trx).

```powershell
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj -c Release -m:1 -warnaserror --logger "trx;LogFileName=review-fixes-application.trx" --results-directory .scratch/academic-policy/validation/review-fixes-tests
```

## Reviewed UI runtime repairs

After the successful build, the first focused UI runtime run was **60 passed / 9
failed**. Parent traced those failures to actual undefined converter resources in
the correction XAML, missing teacher command invalidation/no-change gating, and
incorrect year/cycle/STA/template fixture assumptions. No failing assertion was
disabled or skipped.

- Correction views now use the existing `Ui.BoolToVisibility`,
  `Ui.NullOrEmptyToVisibility`, and `Ui.InverseBoolean` resource keys. The assignment
  radio choices have a local two-way confidence converter; unchecked choices do
  not overwrite the selected decision. A rendered radio-choice regression checks
  confirmed/rejected/review-required values and the resulting active state.
- Teacher correction eligibility and toolbar commands notify on selected teacher,
  data year and busy-state changes. Affiliation/assignment editor confirmations
  use `HasChanges` for CanExecute and notify after proposal changes.
- Student-file fixtures now use a clock in their declared current year and test
  foreign-cycle refusal by changing the actor cycle against a retained student
  cycle. All prior six permission/year/cycle theory cases remain. Profile template
  loading runs on the STA harness and recognizes actual FormField-wrapped inputs.

Fresh normal Release warn-as-error focused App correction run now passes
**69/69, 0 failed, 0 skipped** across profile, student files, movements, teacher
relationships and grade-teacher identity. This includes actual rendered toolbar
CanExecute/IsEnabled and production movement-page composition without manual
initialization. Evidence: `review-fixes-correction-ui.log` and
`review-fixes-tests/review-fixes-correction-ui.trx`.

Full App suite is now running from these freshly compiled binaries. Infrastructure
takeover is still pending; no whole-plan acceptance.

The full App run has exposed additional failures outside the 69-case correction
filter: absence/correspondence and teacher-list workflows, profile property
notifications, XAML design rules and MVVM command/error/event-handler rules.
`review-fixes-app.log` is the live evidence; it is not yet a completed-suite count.
A new disjoint Crouton max task owns those App-only regressions, with no permission
to weaken guards, privacy rules or blanket architecture allowlists. The running
parent test process keeps its compiled binaries; child edits do not count as
validated until a fresh subsequent build/run.

That full App run has now completed: **1,073 passed, 17 failed, 0 skipped; 1,090
total**, in 5 minutes 56 seconds. Final artifact:
`review-fixes-tests/review-fixes-app.trx`. The active App-only Crouton task received
the completed failure list as an implementation evidence update, including five
ImportCenter workflow fixtures and two cross-thread view-smoke disposal failures
that appeared after its initial dispatch. No new review task or provider change
was started for that evidence update.

Crouton UI takeover returned five correction-test file repairs, read/frozen and
reviewed against the quota-return checkpoint. Production command/constructor
repairs were preserved. Test DI uses production registration before boundary
overrides and supplies the actual school-year provider. Parent corrected twelve
exact-type assertions against `IAsyncRelayCommand` to assignability assertions,
and made the StudentFiles rendered test await loading on the WPF dispatcher.

Normal solution Release `-m:1 -warnaserror` now **builds successfully, 0 warnings,
0 errors**. Evidence: `review-fixes-ui-reviewed-build.log`. Focused correction UI
runtime tests are now running from those freshly compiled binaries; no UI runtime
acceptance is inferred from compilation alone. The earlier failed 47-error and
12-analyzer-error logs are retained as history.

Both remaining Gemini tasks failed at the AGY quota limit (reported reset: four
days, two hours), were read and cancelled. The failed UI continuation made no
reviewed source changes; the Infrastructure continuation only changed the
AbsenceServiceAtomicityTests year to canonical slash form and added a fixed-clock
class, without completing clock injection or delivering its report. Those partial
edits are preserved, not accepted as a regression repair. Quota-return checkpoint:
`checkpoints/review-fixes-quota-return-20261106-162707`.

Fresh normal solution compilation after the quota return still fails **47 errors,
0 warnings**, recorded in `review-fixes-quota-return-build.log`. A provider-choice
question is pending before moving those tasks to Crouton; there is no automatic
provider/model fallback or native takeover of the remaining implementation.

Fresh normal Release warn-as-error Domain execution also passes **85/85**, **0
failed, 0 skipped**. Evidence: `review-fixes-domain.log` and
`review-fixes-tests/review-fixes-domain.trx`.

UI return was read/frozen and reviewed against the source checkpoint. Student-file
uses the parameterless guarded command; teacher toolbars use separate parameterless
commands while retaining row commands. Movement production construction now injects
and initializes correction services. Parent added a missing Auth namespace import
and changed the new async WPF test entry points to await dispatcher tasks.

The normal solution build then reached App.Tests compilation and exposed **47
compile/analyzer errors**, including hidden existing fixture API mismatches and
new-test mistakes. `review-fixes-solution-build.log` records this failed attempt.
New production-composition tests also register their fake store before production
composition (which overwrites it), and omit the school-year provider required by
the selected constructor. These are substantive unfinished UI/test repairs; a new
Gemini High task owns them. No App runtime pass or solution acceptance is claimed.

UI/build return, broad Infrastructure regression repair, normal full solution
build and all four full test suites remain required. Original `review-tests/`
artifacts and counts describe the pre-repair review snapshot, not current
acceptance. Original reports now include the teacher-toolbar omission and no
longer claim the App compile errors' historical origin is established.

No schema/dependency changes, live user database operations, assertion weakening,
new skips, commits or publication were performed by the parent.

## Infrastructure return under full validation

Crouton's 12-file Infrastructure fixture return was read/frozen and reviewed.
Changes inject deterministic clocks into real service/guard/pipeline/undo/audit
dependencies, retain failure-injection and rollback assertions, and explicitly
provide an open test calendar where the constructor otherwise fails closed.
The wildcard CHECK test now uses a draft rule revision rather than modifying a
published one. The context-factory allowlist adds only the package service, whose
five independent context usages were inspected (reads plus owned publication
transactions); no glob or guard was broadened. No production source was changed
by that lane.

Fresh normal Release warn-as-error **full Infrastructure** suite is now running,
including all prior 77 profile/movement cases. Evidence will be
`review-fixes-infrastructure.log` and
`review-fixes-tests/review-fixes-infrastructure.trx`. No full-suite pass is claimed
until the process finishes and counters/failures are checked.

The running full Infrastructure checkpoint exposed two residual PPR fixture
failures after the year/calendar repairs: multi-cycle positive scenarios used a
Supervisor actor, which `CycleAccess.RequireActorCycle` correctly refuses outside
its active cycle. Parent changed only those two scenarios to an Admin actor
(an existing full-cycle role); the helper defaults to Supervisor for all other
cases. Authorization production code and all import/affiliation assertions are
unchanged. These source edits occurred after that test process compiled, so they
require a fresh run before acceptance.

Completed full Infrastructure checkpoint: **1,114 passed, 2 failed, 0 skipped;
1,116 total**, in 10 minutes 33 seconds. The only failures were the two PPR
multi-cycle actor fixtures above; all other cases, including the original
profile/movement regressions, passed. Evidence:
`review-fixes-infrastructure.log` and
`review-fixes-tests/review-fixes-infrastructure.trx`.

Fresh normal Release warn-as-error **full Infrastructure** rerun with both actor
fixtures corrected is now running. Its separate artifacts are
`review-fixes-infrastructure-final.log` and
`review-fixes-tests/review-fixes-infrastructure-final.trx`. The prior failed
checkpoint is retained; no final green result is presumed.

That rerun completed **1,115 passed / 1 failed / 0 skipped (1,116 total)**.
Both PPR fixtures passed. The only failure was a disposed SQLite native handle
while reopening during GradeAssessmentMigrationTests' downgrade migration. That
migration passes in an isolated recheck (`review-fixes-migration-recheck.*`).

Source inspection found the last process-wide `ClearAllPools()` call in
TimetableRepositoryRaceTests cleanup, while the existing TestDb helper explicitly
documents the parallel-test hazard. Parent replaced it with cleanup of only that
fixture's factory and pinned connection pools. This addresses a concrete global
cleanup hazard consistent with the observed failure; it does not change provider
dependencies, production pooling or migration assertions. Fresh compiled
migration-plus-timetable tests are running before another full Infrastructure
gate. Artifacts: `review-fixes-pool-isolation.log` and
`review-fixes-tests/review-fixes-pool-isolation.trx`.

Migration plus timetable-race classes now pass **5/5, 0 failed/skipped**, after
fresh normal Release warn-as-error compilation. No executable process-wide pool
clear remains in Infrastructure.Tests (only comments). Full Infrastructure is
running again with separate `review-fixes-infrastructure-scoped-pools.log` and
`review-fixes-tests/review-fixes-infrastructure-scoped-pools.trx` artifacts.

## Full Infrastructure accepted

Fresh normal Release warn-as-error full Infrastructure run completed successfully:
**1,116 passed, 0 failed, 0 skipped**, in 9 minutes 49 seconds. All original review
regressions, the broader fixture repairs, PPR actor corrections and scoped pool
cleanup are included in this one compiled run. Evidence:
[log](review-fixes-infrastructure-scoped-pools.log),
[TRX](review-fixes-tests/review-fixes-infrastructure-scoped-pools.trx).

No further Infrastructure rerun is required unless source changes or new evidence
justify it. Remaining work is the active full-App Crouton repair, parent review,
fresh solution build and App runtime gates.

## App response-failure recovery

The full-App Crouton task failed with “The model failed to generate a response”
and no report. Its task (including an automatically queued second turn) was read
and cancelled. Partial source was saved to
`checkpoints/review-fixes-app-failed-return-20261106-191921`.

Only ten App/test files differed from its start checkpoint; the activity tail
showed repeated reads rather than a completed repair. Partial changes include
fixed-clock fixtures, a protected ErrorSink accessor and several guarded cancel
commands, plus unfinished editor imports and disposal changes requiring review.
Parent restored missing imports and separated a malformed field declaration.
No Application/Infrastructure/Domain production change was found after that task's
start, so their accepted gates remain valid. Remaining App work will be split
into smaller disjoint Crouton max tasks rather than treating the failed return
as delivered.

After restoring imports, the partial absence/correspondence and teacher-list
fixture changes pass a fresh Release warn-as-error **46/46** targeted run:
`review-fixes-app-partial-fixtures.log` and matching TRX. The remaining work is
split into guarded editor commands, print-error presentation, and App fixture/XAML
lifecycle repairs. Parent added the exact issuance-history DataContextChanged
handler to the existing WPF event-handler set (same convention as StudentCard);
its awaited LoadCommand still must be made guarded in the command lane. No
blanket async-void exemption was added.

## Print error privacy return reviewed; runtime pending

The dedicated print lane returned and was read/frozen. Parent reviewed the
coordinator and preview changes against the failed-return checkpoint. Full
exceptions are passed to the existing ICommandErrorSink.Describe classifier/log;
only the mapped message/reference reaches user feedback and stored failure
reasons. Preparation cancellation retains its cancellation copy. Native-dialog,
spool and post-submit database failures retain distinct pre-spool failure versus
truthful submitted-but-uncertain outcomes; no post-spool rollback was added.

Parent integrated the preview constructor hook in StudentProfilePrintService,
using the DI sink when present and an actual CommandErrorSink for existing
unwired callers. The fallback shares one real ResxLocalizer with its real message
service; it is not a no-op. Coordinator DI already resolves ICommandErrorSink.

Tests use a real CommandErrorSink/localizer and collecting Serilog boundary to
assert safe text/reference, full native diagnostics and unchanged issuance
states/atomicity. These changes are source-reviewed only. Build/print/runtime
gates await stable source from the two remaining App lanes; no green claim from
the child report is accepted.

## Fixture/XAML return reviewed; runtime pending

The dedicated fixture/XAML lane returned and was read/frozen. Parent inspected
the real calendar/stage/VM clock wiring, exact property-notification assertions,
view detachment before disposal on the STA dispatcher, and daily-absence teardown.
Daily disposal now cancels/disposes its correction token, clears context/editor
state silently and rejects further corrections; the incomplete prior removal of
cleanup was not retained. View-smoke tests still instantiate every registered
page and exercise actual production composition; none were skipped.

XAML changes use the existing spacing scale and `Pencil.Danger` brush verified in
both theme dictionaries. Existing converter keys, local assignment radio
selection conversion and toolbar/row command bindings are preserved. No XAML
allowlist expansion was added. The optional profile-disposal proposal was not
applied while that source remains owned by the command lane; existing dispatcher
detach and disposed-state logic will be checked by the full runtime gate.

The guarded-command lane is the only remaining source delivery. Final fresh
solution compilation, print/correction/fixture tests and full App acceptance are
still required; these two child reports are not runtime evidence.

## Guarded-command return integrated; final build accepted

The final Crouton return was read and frozen. Parent reviewed the command changes
and corresponding constructor-only test edits. Correction editors and issuance
history now use the existing PageViewModel guarded factories with the actual
parent error sink. Confirmation eligibility notifications and parent-owned
frozen proposals, context checks and cancellation lifetimes are preserved.
Teacher business-rule and issuance-history failures use the existing classifier
instead of raw exception text. The four direct toolkit construction sites remain
confined to PageViewModel; no command-construction allowlist was expanded.

Parent applied the one-line preview-history sink hook and removed a stray closing
brace in the returned history VM. Fresh compilation then exposed two analyzer
errors: the preview fallback helper needed a concrete CommandErrorSink return
type (CA1859), and a test helper needed CancellationToken last (CA1068). Both
were fixed without suppressions; named call sites and assertions were retained.
One trailing empty line in a touched test was removed.

Final normal solution build **passes, 0 warnings, 0 errors**. The two earlier
failed attempts are preserved as `review-fixes-final-solution-build-attempt1.log`
and `review-fixes-final-solution-build-attempt2.log`; current evidence is
[review-fixes-final-solution-build.log](review-fixes-final-solution-build.log).

```powershell
dotnet build dotnet/Pencil2.sln -c Release -m:1 -warnaserror
```

Focused App correction, printing/privacy, history, year-fixture, WPF smoke and
architecture tests are running against these freshly built binaries. No App
runtime acceptance is claimed yet. Domain85/Application1987/Infrastructure1116
accepted TRX counters were independently re-read; their source scopes have not
changed since those accepted runs.

## Final focused App acceptance

Freshly compiled App binaries pass **357/357 tests, 0 failed, 0 skipped** in the
final focused run (3 minutes 44 seconds). This covers correction UI, print
coordinator/preview/privacy and issuance integration/history, profile/import
fixtures, daily absences, rendered page smoke and architecture checks.

Evidence: [log](review-fixes-final-focused-app.log),
[TRX](review-fixes-tests/review-fixes-final-focused-app.trx).

The 17 failures from the original full App baseline were matched by exact TRX
test name against this focused pass and the earlier 46-case partial-fixture
pass: **17/17 have passing results**. This is regression evidence; the full App
run remains necessary and is now running from the same fresh solution build.

App source/test whitespace checks pass with the repository's CRLF handling;
evidence is `review-fixes-app-diff-check.log`. No source changed after the final
build and focused run.

```powershell
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj -c Release --no-build --logger "trx;LogFileName=review-fixes-app-final.trx" --results-directory .scratch/academic-policy/validation/review-fixes-tests
```
