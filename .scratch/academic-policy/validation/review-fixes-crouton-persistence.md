# Review fixes — Crouton persistence lane (NOT RUN)

Date: 2026-11-06. Implementer: Crouton Alpha Free max fix dispatch. Parent Sol owns all builds/tests/acceptance. No dotnet/build/test/format was run by this lane; every test below is PROPOSED NOT RUN, never claimed green.

Scope: all three persistence findings from `validation/implementation-review-2026-11-06.md` (P1 contradictory Expected, P2 stale timeline, P1 profile annual-Student final commit). This lane owns only persistence leaves; App sources/App.Tests and shared guards/DbContext/UoW were not edited. No schema/migration/dependency/live-database change, no commit/push/PR, no weakening or skipping of existing assertions.

## Exact files changed

Source (4 files):

- `dotnet/src/Pencil2.Application/Students/StudentMovementCorrection.cs` — fingerprint fix (Finding 2).
- `dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentMovementCorrectionStore.cs` — Expected binding + trusted change decisions (Finding 1).
- `dotnet/src/Pencil2.Infrastructure/Data/StudentMovementCorrectionPlan.cs` — Expected binding + trusted change decisions at plan entry (Finding 1).
- `dotnet/src/Pencil2.Infrastructure/Data/ProfileCorrectionPlan.cs` — full linked annual `Student` baseline capture + verification at completion and final commit (Finding 3).

Not edited (deliberately):

- `dotnet/src/Pencil2.Infrastructure/Repositories/EfProfileCorrectionStore.cs` — no change needed. The store already loads the tracked annual student and validates `Code/Year/Cycle/StudentId` before entering the plan; the plan now independently re-reads that row by `request.StudentId` with `AsNoTracking + IgnoreQueryFilters`, so a store edit would duplicate the independent capture. Capture/verification live entirely in the plan.
- Shared `Pencil2DbContext`/`EfUnitOfWork`/`AcademicWriteGuard`, docs, issues, plan — untouched per dispatch. No shared-hook edit was required for these three findings.

Tests (3 files):

- `dotnet/tests/Pencil2.Infrastructure.Tests/Data/StudentMovementCorrectionIntegrationTests.cs` — descriptor theory, fingerprint extensions, deleted-target coverage.
- `dotnet/tests/Pencil2.Infrastructure.Tests/Data/ProfileCorrectionIntegrationTests.cs` — before-completion enrollment tamper.
- `dotnet/tests/Pencil2.Application.Tests/Students/StudentMovementCorrectionTests.cs` — pure fingerprint regressions (null-vs-empty, exact timestamps).

New report:

- `.scratch/academic-policy/validation/review-fixes-crouton-persistence.md` (this file).

## Finding 1 — Movement forged Expected fields

Root cause: `EfStudentMovementCorrectionStore.ApplyAsync` validated only the three state hashes plus optional timestamps, then drove writes with `HasMovementChanges(request)` / `HasStudentChanges(request)`, which compare `Proposed` against caller-supplied `Expected`. A caller could keep the genuine hashes (so hash checks passed) but forge scalar descriptors so the store skipped the student write or adopted a stale baseline. `StudentMovementCorrectionPlan.EnterAsync` had the same request-relative derivation, and completion/final verification (`VerifyFullScopeAsync`) therefore enforced a request-relative changed/unchanged split rather than the persisted paired state.

Fix:

- Store (`EfStudentMovementCorrectionStore.ApplyAsync`): after the movement-hash and movement-timestamp checks, bind every expected movement descriptor (`ExpectedMovementType`, `ExpectedFromSection`, `ExpectedToSection`, `ExpectedMovementDate`, `ExpectedNotes`) and expected enrollment (`ExpectedStudentSection`, `ExpectedStudentStatus`) to the independently read persisted `targetMovement`/`student` rows. Any mismatch throws `InvalidOperationException` before `RequireTrackedStateMatchesTrusted`, plan activation, or any effect write. Hash/timestamp checks, latest-live check, proposed-date ordering, canonical-section checks, tracked-state checks, and audit phases are unchanged.
- Store: write decisions (`movementChanged`, `studentChanged`) are now derived from trusted persisted rows (proposed vs. trusted movement; `studentChanged = sectionChanged || statusChanged`, both already trusted). For genuine callers this equals the request-relative helpers; forged baselines cannot suppress or fabricate writes.
- Plan (`StudentMovementCorrectionPlan.EnterAsync`): repeats the same Expected-vs-saved-baseline binding against `savedTargetMovementState`/`savedStudentState` before freezing plan state, and derives `movementChanged`/`studentChanged` from the saved baseline. The existing `VerifyFullScopeAsync` changed-vs-unchanged enforcement (full mapped scalars for changed and unchanged paired rows, sibling movements, latest-live identity, counts, audits) and `RequireFinalCommit` now therefore enforce the confirmed proposal against the true paired state, including unchanged rows, without relying on caller-supplied `Expected`.

Tests added/retained (all NOT RUN):

- Retained: `ContradictoryExpectedStatusRefusesCorrectionWithoutMovementOrAuditEffects` (existing status case: `ExpectedStudentStatus=Inactive` + `ProposedStudentStatus=Inactive` + `Departure`, genuine hashes, refusal with unchanged DB/audit). Not rewritten; still must pass.
- Added: `ContradictoryExpectedDescriptorRefusesCorrectionWithoutEffects` theory with 6 cases (`MovementType`, `FromSection`, `ToSection`, `MovementDate`, `Notes`, `StudentSection`). Each keeps genuine reviewed hashes and proposes only a real `ProposedNotes` change, so a store that trusts caller `Expected` would commit. Movement descriptors forge `Expected` alone (proposed stays trusted); `StudentSection` forges both `Expected` and `Proposed` to `1BAC-2` (the commit-shaped hole analogous to the status case — a `Proposed==trusted` student forgery would already refuse via pending-count mismatch and is therefore not given a redundant regression). Each case asserts `InvalidOperationException` plus unchanged movement type/notes, student section/status, and empty audit for the request reason.
- Existing positive controls (`CorrectUpdatesLatestMovementAndStudentWithSingleCompactAudit`, unchanged-row, canonical-section, non-latest, date-crossing, tracker-forgery, savepoint, final-commit tamper, before-completion audit) were not altered. The trusted derivation must keep them passing: for genuine snapshots `Expected==trusted`, so trusted change flags equal the old helpers.

## Finding 2 — Fingerprints (timeline + target)

Root cause: `ComputeTimelineHash` omitted `StudentId`, `CreatedAt`, `UpdatedAt`, and exact `DeletedAt` (it stored only `DeletedAt.HasValue`), and collapsed null/empty via `FromSection ?? ""` / `ToSection ?? ""` / `HashString` returning `""` for both. `ComputeMovementStateHash` already included the timestamps but had the same null/empty collapse for `FromSection`/`ToSection`/`Notes`. The store checked `ExpectedTimelineHash` before entering the plan, but pre-entry older-row drift that left the timeline hash unchanged was then captured as the new plan baseline (drift-vs-drift), so stale reviews committed.

Authoritative scope (ticket 31, `issues/31-historical-student-movement-correction.md`): one latest live movement plus explicitly reviewed annual `Section`/`Status`, no replay/inversion; ordered timeline + full current student state bound; every mapped old scalar in the digest; older rows unchanged. Chronological ordering (timeline `MovementDate` asc, `Id` asc; latest-live `MovementDate` desc, `Id` desc) must not change. This fix preserves both orderings.

Fix (`StudentMovementCorrection.cs` only):

- `HashString` now returns `string?`: `null → null` (JSON `null`), otherwise the SHA-256 hex of the UTF-8 bytes (empty hashes normally). Null, empty, and non-empty free text therefore never collide; raw notes never appear in fingerprints (privacy preserved — notes stay hashed). `ExpectedNotesHash`/`ProposedNotesHash` digests, timeline/movement `NotesHash`, and audit `NotesSha256` all share this exact semantics.
- `ComputeTimelineHash`: freezes complete ordered mapped states per movement — `Id`, `StudentId`, `MovementType`, `MovementDate`, raw `FromSection`/`ToSection` (`null` vs `""` distinct in JSON), `NotesHash`, `SchoolYear`, `CycleCode`, exact `CreatedAt`, exact `UpdatedAt`, exact `DeletedAt`. Order (`MovementDate` asc, `Id` asc) unchanged.
- `ComputeMovementStateHash`: same exact semantics for the target row — raw `FromSection`/`ToSection` (no `?? ""`), `NotesHash` with null-vs-empty distinction, all mapped scalars including exact timestamps. The store’s pre-plan movement-hash/timeline-hash checks now reject any older-row drift before `StudentMovementCorrectionPlan.EnterAsync` captures the new baseline.
- `StudentMovementCorrection.For` digest already includes raw `ExpectedFromSection`/`ExpectedToSection`/enrollment scalars; with the `HashString` change, note null/empty are also distinct in the confirmation digest. `ComputeStudentStateHash` already serializes raw nullable strings (JSON `null` vs `""` distinct) and was not changed.

Tests added/retained (all NOT RUN):

- Retained 3 older-drift cases in `OlderMovementScalarDriftRefusesStaleReviewWithoutCorrectionEffects`: `created_at`, `updated_at`, `notes→""`. All must now pass (each drifts one older row after snapshot, then expects refusal with unchanged target/student/audit).
- Added to that theory: `from_section→""` and `to_section→""` (older row has null sections; both previously collapsed).
- Added: `OlderDeletedMovementExactTimestampDriftRefusesStaleReviewWithoutCorrectionEffects` — seeds an older soft-deleted row (`DeletedAt` 2025-01-01), drifts only `deleted_at` to 2025-02-02 (flag stays true). Only the exact-timestamp fingerprint rejects it.
- Added: `TargetMovementNullToEmptySectionDriftRefusesStaleReviewWithoutCorrectionEffects` — target `FromSection` is genuinely `null`; drives `null→""` after snapshot and expects refusal. The target row is part of the timeline ordering, so this also guards the target-hash null-collapse.
- Added pure regressions in `StudentMovementCorrectionTests`: `ComputeTimelineHashDistinguishesNullVsEmptyAndExactTimestamps` (notes/from/to null-vs-empty, `CreatedAt`/`UpdatedAt`/exact `DeletedAt` drift, plus one movement-hash notes check) and `ComputeMovementStateHashDistinguishesNullVsEmptySectionsAndNotes` (notes/from/to null-vs-empty, plus a stability `Equal` assert for the unmutated copy). These isolate the fingerprint functions without DB noise.
- Retained: `ComputeTimelineHashDetectsReorderOrDeletion`, `ComputeMovementStateHashCoversAllMappedScalars`, `ComputeStudentStateHashCoversAllMappedScalars`, paired-evidence and audit-privacy tests. They assert dynamic hashes (`NotEqual`/`Equal` via the same functions), so the changed hash values do not break them; audit JSON tests assert substring/absence, not exact hash values.

## Finding 3 — Profile final commit missing annual Student baseline

Root cause: `ProfileCorrectionPlan` baselined other tabs, audits, and risk snapshots, but had zero references to the linked annual `Student` row. `VerifyScopeAsync` (completion) and `RequireFinalCommit` re-read only tab/audit/other-tab/risk. SQL mutation of `students.status`/`deleted_at` followed by `ReloadAsync` leaves the tracker `Unchanged`, so pending-entry gates passed and both mutations committed. The tampered enrollment was an unconfirmed effect outside the one-tab scope.

Fix (`ProfileCorrectionPlan.cs` only; store unchanged):

- New immutable `AnnualStudentState` record freezing every mapped `Student` scalar (`Id`, `Code`, `FullName`, `FamilyName`, `NormalizedFullName`, `NormalizerVersion`, `BirthDate`, `BirthPlace`, `Gender`, `Section`, `Level`, `SchoolName`, `SchoolYear`, `Status`, `RegistrationType`, `CycleCode`, `CreatedAt`, `UpdatedAt`, `DeletedAt`).
- `EnterAsync` captures the baseline from an independent `AsNoTracking + IgnoreQueryFilters` read of `Students` by `request.StudentId` (never the mutable tracked entity or post-tamper `GetDatabaseValues`), and refuses if that row is missing or its `Code/Year/Cycle` do not match the request. This runs for both `isNew` and update paths, before any phase save. The baseline rides in the plan’s immutable constructor and, like other baselines, survives nested savepoint rollback/retry (failed plans are removed by `Dispose`/`RuleRevisionPublisher` restore; completed plans are retained in `DbContext.ProfileCorrectionPlans` through the outer commit for final validation).
- `VerifyScopeAsync` (completion gate) adds step 5: fresh `AsNoTracking + IgnoreQueryFilters` re-read by baseline `Id` + full-field `MatchesAnnualStudent` comparison. Any missing row or scalar drift (including SQL+`Reload` bypasses, since tracker state is ignored) throws.
- `RequireFinalCommit` adds the same independent sync re-read/comparison before `confirmation.RequireValid()`. Existing saved-tab/audit/other-tab/risk re-verification is fully preserved.

Tests added/retained (all NOT RUN):

- Retained: `EnrollmentMutationAfterProfileCorrectionRefusesFinalCommitAndRollsBack`, 2 cases (`students.status = 'inactive'`, `students.deleted_at = ...`), executed after `Service.CorrectHistoricalTabAsync` inside an outer `Unit`, with `ReloadAsync` asserting `Unchanged`. Must now pass and must prove tab+enrollment+audit rollback (already asserts original `DataJson`, restored student `Active`/`DeletedAt null`, empty audit).
- Added: `EnrollmentMutationBeforeCompletionRefusesWithoutProfileOrAuditEffects` — installs a SQLite trigger (`tamper_student_status`, `BEFORE UPDATE ON student_profile_data` → `UPDATE students SET status='inactive'`) so the enrollment mutation fires during the Phase 1 profile save, before the completion gate. Expects `InvalidOperationException` containing `student` (completion gate, not final commit) and full rollback of tab/enrollment/audit. This proves the completion-time baseline independently of the final-commit gate.
- Existing controls (`OpenAndClosedYearCorrectionPersistsExactRowAndAudit`, tab-create truthful fingerprint, advancing-clock proofs, other-tab/risk/audit final-commit tampers, savepoint retry, duplicate-key/risk preservation, Casablanca) were not altered.

## Self-review (clean-code-guard / test-guard)

- Clean-code: names (`annualStudentBaseline`, `MatchesAnnualStudent`, `contradictory Expected`) state intent; new code follows neighboring patterns (payload construction, baseline capture, `IgnoreQueryFilters` scope checks, exception types/messages); comments explain why (forged-Expected trust boundary, independent re-read vs. tracker, null-vs-hash privacy) not what; no broad catch-all, no hardcoded success return, no swallowed errors, no blanket allowance or guard weakening. The `ProfileCorrectionPlan` constructor grows from 10 to 11 parameters — a pre-existing multi-baseline pattern (all baselines are required at construction); no new abstraction, interface, flag, or config was introduced. `HasMovementChanges`/`HasStudentChanges` remain public for `Validate`/callers; store/plan ownership now uses trusted derivation.
- Test-guard: all new storage tests use the existing `ImportBatchTestDatabase` migrated temp databases, real services/stores, real confirmations, and raw-SQL/hostile-trigger boundaries (no persistence mocks, no skipped/weakened assertions). Descriptor and older-drift variants are data-driven theories; each case isolates a distinct previously-committed hole (status case retained separately). Fingerprint unit tests assert observable hash inequality/stability of the public functions. Each new test answers “what bug does no other test catch?” (descriptor binding per field, exact `DeletedAt`, target null/empty, before-completion enrollment gate).

## Risks / unresolved facts (for parent)

- NOT RUN: parent must run fresh Release `-m:1 -warnaserror` compile plus focused entire `ProfileCorrectionIntegrationTests` + `StudentMovementCorrectionIntegrationTests` + Application movement contracts, then full gates. No green claim is made here. Proven red baseline was 5 pass / 6 fail (`Assert.Throws` no exception); these fixes are intended to flip those 6 plus the added cases, but runtime proof is parent-owned.
- `HashString` signature changed `string → string?` (null maps to JSON `null`). In-repo callers are only the six anonymous-payload sites in `StudentMovementCorrection.cs`; no App/DI caller uses it. Digest/audit values for null-notes requests therefore change vs. old code. No persisted-hash migration exists; all comparisons are recomputed dynamically, and existing tests do not hardcode hash values (verified by inspection). Parent should confirm the Application movement contracts still pass with the new digest.
- Profile `Student` baseline key is `request.StudentId` (PK) with `Code/Year/Cycle` equality re-checked. Profile has no `ExpectedStudentHash`, so a student drift occurring strictly before `EnterAsync` (between snapshot and `Correct` entry) is adopted as the baseline by design; the gates prove immutability after trusted entry (completion + final commit). A pre-entry drift would need a new student hash in the profile snapshot contract (out of scope, no schema change). This is the correct reading of “trusted entry” for this lane but is stated explicitly.
- Movement `Expected*UpdatedAt` checks remain optional (`HasValue`) because the full-state hashes already cover `UpdatedAt`; omitting them does not open a hole beyond the hash.
- The new profile before-completion test uses an `UPDATE` trigger (update path). The `isNew` (create-tab) path shares the same baseline/verification code but has no dedicated before-completion trigger case; final-commit behavior there is covered by code path inspection, not a new test. Parent may add `INSERT` trigger coverage if isNew before-completion proof is required.
- No shared-hook patch was needed. If parent integration finds `App` editor flows that construct `Edit` descriptors in ways strict `Expected==persisted` would reject, the correct action is to fix the editor to copy reviewed snapshots (as `StudentMovementCorrectionEditorViewModel.BuildRequest` already does for the shipped UI) — not to relax the store/plan guards.
