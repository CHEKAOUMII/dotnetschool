# Claims check: implementation-review-2026-11-06

**Verdict: claims vouch.** I opened the cited source, read the new tests, parsed every TRX counter, and re-ran the two gates that decide the review — App.Tests build + the 11-test regression/control filter. Everything material reproduces exactly as written. Do not mark the plan accepted.

## Critical findings — all confirmed

| Review claim | My check | Result |
|---|---|---|
| **P1 contradictory expected fields commit movement without student state** (`EfStudentMovementCorrectionStore.cs:174–215,294–315`) | Hash checks at 174–216 only cover student/movement/timeline hashes; `movementChanged/studentChanged` at 294–295 come from `HasMovementChanges/HasStudentChanges` which compare caller-supplied expected/proposed only (`StudentMovementCorrection.cs:316–331`). Test at `StudentMovementCorrectionIntegrationTests.cs:762–784` keeps genuine hashes, flips `ExpectedStudentStatus`+`ProposedStudentStatus`→`Inactive`, proposes `Departure`. `Validate` accepts it (Departure requires Inactive). Re-run: **no exception thrown** at line 778 — commits. Seed premises hold (Active student, Arrival movement, Notes `"Arrival raw note"`). | Confirmed |
| **P1 profile final commit permits unconfirmed enrollment change** (`ProfileCorrectionPlan.cs:661–797`) | `RequireFinalCommit` (actual 661–800, invoked via `Pencil2DbContext.RequireValidCorrections()`→`EfUnitOfWork`) re-reads saved tab/audit/other tabs/risks (661–798) but never reads `Student`. Test at `ProfileCorrectionIntegrationTests.cs:421–455` mutates `students.status`/`deleted_at` after correction completes, then `ReloadAsync` → tracker `Unchanged` (443). Re-run: **no exception** (432), so both variants commit. | Confirmed |
| **P2 stale timeline survives older-scalar drift** (`StudentMovementCorrection.cs:357–375` → store 212–215) | `ComputeTimelineHash` (357–376) omits `CreatedAt`/`UpdatedAt` and normalises null/empty via `HashString` (333–342). Target hash is single-row. `StudentMovementCorrectionPlan.VerifyFullScopeAsync` only snapshots baseline *at entry*, so pre-entry drift is invisible. Test 786–828 adds older movement (null Notes, 2024-09-01), captures snapshot, then raw-SQL drifts `created_at`/`updated_at`/`notes→""`. Re-run: all three **no exception** (822). | Confirmed |
| **P1 file-correction button disabled in rendered route** (VM 86–88, XAML 72–77, `PageViewModel.cs:88–97`) | VM assigns `GuardedCommand<object?>` (86–88) whose `CanExecute` is `parameter is not null && …` (96). XAML button (72–77) has no `CommandParameter` → `CanExecute(null)=false` → disabled. `BeginHistoricalCorrectionAsync` direct call bypasses this, so review's "directly invoking `ExecuteAsync` bypasses the UI gate" is accurate. | Confirmed (source-only, as labelled) |
| **P1 movement correction never initialised in production** (VM 23–38, Correction 53–98, composition 9–13) | `StudentMovementsViewModel` ctor takes only queries/commands/prompts/errors/years/clock (23–38) and never calls `InitializeCorrection`; `_correctionSession` stays null → `CanCorrectHistoricalMovement` false (57). `StudentMovementCorrectionComposition` (9–14) only registers store+service. `PageViewModelFactory.Create` uses `ActivatorUtilities.CreateInstance` — no cycle/extra wiring for this type. Repo-wide grep: only `StudentMovementsCorrectionUiTests` calls `InitializeCorrection`. Contrast `StudentFilesViewModel` ctor does call it (59). | Confirmed (source-only, as labelled) |

## Validation evidence — all match

- TRX counters parsed directly: Domain 85/0/0, Application 1,954/26/1,980, Contracts 69/0/0, Infrastructure 1,062/37/1,099, New 0/6/6, Controls 5/6/11 — **exact match** to the table.
- New-case failures in TRX and in my re-run are all `Assert.Throws() Failure: No exception was thrown` (refusal assertion), not seed/setup errors — no false positives.
- Controls (5 passed): `CorrectUpdatesLatest...`, `OpenAndClosedYear...`×2, `FinalCommitReReads...`, `CorrectRefusesTimeline...` — matches "What's good" + filter list; new cases absent from full-Infrastructure TRX (1099) as claimed.
- I independently built `Pencil2.App.Tests` Release warn-as-error: **exactly 22 errors** in the four named files (`IUnitOfWork`/`ICommandErrorSink`/`AlertRequest` CS0246 + `IMessageService`/`IStudentRepository`/`ITeacherRepository` CS0535) — production `Pencil2.App` itself built fine. Claim that old binaries with `--no-build` are not evidence is correct.
- My filtered re-run (`-m:1 -warnaserror`, 11 tests): **5 passed, 6 failed** — identical to `review-regressions-and-controls.trx`.
- Broad-failure taxonomy checks out against failed-test names (Application: auth-architecture/student-command/teacher-clock/import-stage-token; Infrastructure: import-undo/absence/student-command/lease-allowlist etc.).

## Small corrections / gaps (do not change verdict)

- Line ranges are off by 1–3 lines in places (e.g. `ProfileCorrectionPlan` final commit is 661–800 not 661–797; timeline hash 357–376 not 357–375). Trivial.
- P1 location omits `StudentMovementCorrectionPlan.cs:258–259` (`movementChanged/studentChanged` derived from `request` again) and `Allows()`/`Expected*Property` (Proposed-based). A fix patching only the Store would still leave the Plan validating against Proposed. Include Plan in the fix surface.
- "Both test files were already untracked / content preserved" and "no DB/schema changed" can't be diff-verified — the whole correction feature is untracked vs HEAD, so provenance is unverifiable from the tree. No counter-evidence: controls still pass with original assertions (no weakening visible) and defects still reproduce (no prod fix landed).
- Severity ordering (P2 among P1s) is subjective; stale-timeline is the same silent-commit class as the contradictory P1s. Factual claims unaffected.
- Not fully re-run by me: full Domain/Application/Infrastructure suites (counts trusted via TRX), and runtime UI clicks (blocked by the verified compile break, as the review states).

## Recommendation

Uphold the review — keep the six tests red, fix the Store+Plan baseline binding, the timeline fingerprint, the profile Student baseline, the `GuardedCommand` overload, and production `InitializeCorrection` wiring, plus the 22 App.Tests compile errors before any acceptance.
