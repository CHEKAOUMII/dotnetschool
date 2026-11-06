# Code review: academic-policy implementation

Historical pre-repair snapshot. The findings and test counts below describe the
source reviewed before the subsequent fixes. For current repair status and fresh
build/runtime evidence, see [parent repair validation](review-fixes-parent-validation.md).
The review-remediation pass is complete: the final solution build and all four
full test suites pass. The original findings and red artifacts below are
preserved as the pre-repair record.

## Summary

**Needs work; do not mark the plan accepted.** Review of the current historical-correction paths found three persistence defects reproduced by six new migrated-database test cases, plus two source-confirmed UI reachability defects. Production code was not changed: this delivery adds regression tests and evidence, not implementation fixes.

Scope: current source for the latest correction adapters, particularly tickets 26/27/29/30/31, plus the plan's broad build/test gates. This is not exhaustive source certification of every earlier package, calculation, or FET ticket. Prior validation reports and the plan's historical passing counts were not treated as current acceptance evidence.

Paths below are repository-relative. No user database, schema, dependencies, triage state, or existing assertion was changed.

## Critical findings

### P1 — Contradictory expected fields can commit a movement without its confirmed student state

- Location: `dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentMovementCorrectionStore.cs:174–215,294–315`.
- Evidence: trusted hashes and optional timestamps are checked, but expected student status/section and expected movement fields are not compared with their trusted rows. The eventual write decisions use `HasMovementChanges(request)` and `HasStudentChanges(request)`, which compare caller-supplied expected/proposed fields.
- Reproduction: capture an Active student's genuine hashes, change ExpectedStudentStatus and ProposedStudentStatus to Inactive, and propose Departure. The operation commits instead of refusing the contradictory baseline; the unchanged expected/proposed status makes the store skip the student update.
- Principle violated: exact confirmed effects and trusted-baseline validation; correctness is not established by a hash check if later decisions use different unchecked inputs.
- Regression: `StudentMovementCorrectionIntegrationTests.ContradictoryExpectedStatusRefusesCorrectionWithoutMovementOrAuditEffects`.
- Suggested fix: bind every expected descriptor to trusted persisted values before activating the plan, and derive change decisions from those trusted values. Require the persisted paired state to match the proposed state at completion/final commit.

### P1 — Profile final commit permits unconfirmed enrollment changes

- Location: `dotnet/src/Pencil2.Infrastructure/Data/ProfileCorrectionPlan.cs:661–797`.
- Evidence: the final gate checks the saved tab, audits, other tabs and risk snapshots, but does not independently re-read and compare the annual Student baseline.
- Reproduction: complete a profile-tab correction inside an outer unit; update that student's status or deletion timestamp through the ambient transaction and reload the tracked entity. Both variants commit. Reload leaves the tracker Unchanged, so the pending-entry gate cannot detect the extra persisted effect.
- Principle violated: one-tab-only effect scope and final persisted-state verification.
- Regression: `ProfileCorrectionIntegrationTests.EnrollmentMutationAfterProfileCorrectionRefusesFinalCommitAndRollsBack`, two cases: status and deleted_at.
- Suggested fix: capture the complete annual Student baseline using trusted reads, and compare it independently at completion and final commit. A refusal must roll back the tab, enrollment mutation and successful-correction audit together.

### P2 — Stale timeline reviews survive changes to older movement scalars

- Location: `dotnet/src/Pencil2.Application/Students/StudentMovementCorrection.cs:357–375`; consumed at `dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentMovementCorrectionStore.cs:212–215`.
- Evidence: the reviewed timeline hash omits CreatedAt and UpdatedAt and collapses null/empty notes. Changes to older movements can therefore leave the reviewed hash unchanged; the target movement's separate full-state hash does not cover those older rows.
- Reproduction: capture a valid latest-movement review, then independently change only an older movement's created_at, updated_at, or Notes from null to empty. Each stale request commits rather than refusing.
- Principle violated: complete concurrency fingerprinting; distinct persisted states must not be treated as the same reviewed state.
- Regression: `StudentMovementCorrectionIntegrationTests.OlderMovementScalarDriftRefusesStaleReviewWithoutCorrectionEffects`, three cases.
- Suggested fix: fingerprint complete ordered mapped movement states without collapsing distinct stored null/empty values. Reject drift before adopting a new transaction baseline or writing correction evidence.

### P1 — Student-file correction button is disabled in the rendered route

- Location: `dotnet/src/Pencil2.App/Students/StudentFilesViewModel.cs:86–88`; `dotnet/src/Pencil2.App/Students/Views/StudentFilesView.xaml:72–77`; `dotnet/src/Pencil2.App/Common/Mvvm/PageViewModel.cs:88–97`.
- Evidence: a parameterless UI action uses `GuardedCommand<object?>`, whose CanExecute explicitly rejects null. The rendered button supplies no CommandParameter, so it cannot execute even when `CanCorrectHistoricalFile` is true.
- Principle violated: real caller/command contract mismatch; directly invoking ExecuteAsync bypasses the UI gate.
- Suggested fix: use the non-generic parameterless command overload. Add a rendered-button test checking `CanExecute(button.CommandParameter)` and IsEnabled, not just command identity.
- Validation: source-confirmed, not runtime-tested here because the App test project fails compilation.

Verification addendum: the same null-parameter command mismatch also disables the
affiliation correction toolbar buttons in `TeachersView.xaml:109–115` and
`TeacherDetailView.xaml:371–378`. Both bind `BeginAffiliationCorrectionCommand`
without a parameter. Their row-level entry points supply a row parameter and must
remain available when repairing the toolbar routes.

### P1 — Movement correction dependencies are never initialized in production

- Location: `dotnet/src/Pencil2.App/Students/StudentMovementsViewModel.cs:23–38`; `dotnet/src/Pencil2.App/Students/StudentMovementsViewModel.Correction.cs:53–98`; `dotnet/src/Pencil2.App/Services/StudentMovementCorrectionComposition.cs:9–13`.
- Evidence: the VM constructor does not inject the correction dependencies or call InitializeCorrection. Production-source search finds the movement initializer declaration but no caller. Service registration alone does not initialize the VM; `_correctionSession` remains null, and CanCorrectHistoricalMovement returns false.
- Principle violated: incomplete production integration concealed by test-only initialization.
- Suggested fix: wire correction dependencies through production VM construction. Test construction through production page composition without manually calling InitializeCorrection.
- Validation: source-confirmed, not runtime-tested here because the App test project fails compilation.

## Important findings

- **The solution gate is blocked by correction UI test compilation.** The normal Release warn-as-error build reported 22 errors in GradeTeacherCorrectionUiTests, StudentMovementsCorrectionUiTests, StudentFilesCorrectionUiTests and TeacherRelationshipCorrectionUiTests. Examples include missing IUnitOfWork/ICommandErrorSink imports and fake repositories/message services that do not implement current interfaces. The artifacts do not establish that these errors predate the review's edits. Do not use old App binaries with --no-build as evidence for current source.
- **Broad regression gates are not green.** Full Application results include authorization-architecture, student-command, teacher-clock and import-stage-token failures. Full Infrastructure results include import/undo, absence, student-command atomicity, repository and context-lease-allowlist failures. Root causes were not exhaustively diagnosed in this review; they are not all classified as unrelated or pre-existing against the feature baseline.

## Nits

None raised; correctness, reachability and acceptance evidence take priority.

## What's good

- Existing positive controls persist legitimate open/closed-year profile corrections and paired movement/student corrections successfully.
- Existing refusal controls detect target profile tampering before final commit and insertion of another movement after review.
- Focused Application correction/year-policy contracts pass 69 cases with no skips.
- Regression tests reuse real migrated temporary databases, actual services, real correction confirmations and the configured EF backstop. They do not mock persistence or weaken existing assertions.

## Tests added

Only the following existing test files were edited; both were already untracked in the user's working tree, and their existing content was preserved:

- `dotnet/tests/Pencil2.Infrastructure.Tests/Data/StudentMovementCorrectionIntegrationTests.cs`: one contradictory-descriptor test and a three-case stale-timeline theory.
- `dotnet/tests/Pencil2.Infrastructure.Tests/Data/ProfileCorrectionIntegrationTests.cs`: a two-case enrollment final-commit theory.

All six cases assert refusal and unchanged correction data/audit after rollback. They currently fail at the refusal assertion because no exception is thrown. They remain red intentionally as defect reproductions, not as a green delivery claim. SQL mutation templates are fixed test inputs, values are bound parameters, and affected-row counts verify that each mutation reached its intended record.

## Validation evidence

Run date: 2026-11-06. TRX files are under [review-tests/](review-tests/).

| Gate | Result | Artifact |
| --- | --- | --- |
| Normal solution Release build, warn-as-error | Failed: 22 current App test compile errors | Terminal build output |
| Full Domain | 85 passed, 0 failed, 0 skipped | review-domain.trx |
| Full Application | 1,954 passed, 26 failed, 0 skipped; 1,980 total | review-application.trx |
| Focused Application correction/year-policy contracts | 69 passed, 0 failed, 0 skipped; overlaps full Application | review-correction-contracts.trx |
| Full Infrastructure before new cases | Recorded TRX: 1,062 passed, 37 failed, 0 skipped; 1,099 total | review-infrastructure.trx |
| Six added regressions | 0 passed, 6 failed, 0 skipped | review-new-regressions.trx |
| Added regressions plus existing controls | 5 passed, 6 failed, 0 skipped; 11 total | review-regressions-and-controls.trx |
| App suite | Not run: current source cannot compile | Build errors above |

The full Infrastructure terminal invocation hit its 240,000 ms timeout. A completed TRX subsequently appeared with all 1,099 tests executed and the counters above; this is recorded artifact evidence, not a claim that the bounded terminal invocation returned normally. The newly added cases are not part of that earlier full-suite count.

Commands run from repository root:

```powershell
dotnet build dotnet/Pencil2.sln -c Release -m:1 -warnaserror
dotnet test dotnet/tests/Pencil2.Domain.Tests/Pencil2.Domain.Tests.csproj -c Release --no-build --logger "trx;LogFileName=review-domain.trx" --results-directory .scratch/academic-policy/validation/review-tests
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj -c Release --no-build --logger "trx;LogFileName=review-application.trx" --results-directory .scratch/academic-policy/validation/review-tests
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj -c Release --no-build --logger "trx;LogFileName=review-infrastructure.trx" --results-directory .scratch/academic-policy/validation/review-tests
```

Focused Application filter (same test invocation/logger pattern):

```text
FullyQualifiedName~CurrentYearWritePolicyTests|FullyQualifiedName~StudentMovementCorrectionTests|FullyQualifiedName~ProfileCorrectionTests|FullyQualifiedName~AffiliationCorrectionTests|FullyQualifiedName~AssignmentCorrectionTests|FullyQualifiedName~StudentFileCorrectionTests|FullyQualifiedName~GradeTeacherCorrectionTests
```

Reproduce all six new cases with compilation and warnings treated as errors:

```powershell
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj -c Release -m:1 -warnaserror --filter "FullyQualifiedName~ContradictoryExpectedStatusRefusesCorrection|FullyQualifiedName~OlderMovementScalarDriftRefusesStaleReview|FullyQualifiedName~EnrollmentMutationAfterProfileCorrection" --logger "trx;LogFileName=review-new-regressions.trx" --results-directory .scratch/academic-policy/validation/review-tests
```

The control run adds these filters to the new-case filter. It first ran with --no-build; the final rerun compiled the edited sources with -m:1 -warnaserror and produced the same 5-pass/6-failure result. Compilation succeeded with warnings treated as errors; the command failed on the six reproduced test defects:

```text
FullyQualifiedName~CorrectUpdatesLatestMovementAndStudentWithSingleCompactAudit|FullyQualifiedName~OpenAndClosedYearCorrectionPersistsExactRowAndAudit|FullyQualifiedName~FinalCommitReReadsAndRejectsDatabaseTamper|FullyQualifiedName~CorrectRefusesTimelineDriftWithAddedMovement
```

## Self-check coverage

- [x] Section A: names/functions inspected in the reviewed paths; no cosmetic rewrite.
- [x] Section B: tests follow existing xUnit/fixture conventions; comments explain adversarial setup.
- [x] Section C: checked service/store/guard/composition boundaries relevant to these findings.
- [x] Section D: reused existing harnesses; data-driven variants avoid duplicate test bodies.
- [x] Section E: checked trusted-state, exact effects, stale-review and incomplete-wiring failure modes.
- [x] Test guard: real state objects, real persistence, observable behavior and no assertion weakening/skips.
- [x] Documentation guard: reported locations, symbols, commands and counts verified against current source or tool/TRX evidence.

These checks apply to the stated review scope, not every file changed since the original baseline.
