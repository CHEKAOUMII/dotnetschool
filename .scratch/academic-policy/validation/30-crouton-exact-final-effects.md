# 30 — Crouton exact final-effects repair of historical grade teacher identity correction

Date: 2026-11-06. Substantive repair of the Gemini return, per `validation/30-sol-review.md`.
ALL TESTS NOT RUN (implementer runs no dotnet/build/test/format; parent Sol runs normal
Release `-warnaserror` gates after activating the hooks below). No acceptance claim;
issue `Status:` unchanged (`ready-for-agent`).

## What was repaired (leaf files only)

`GradeTeacherCorrectionPlan.cs` (rewritten as exact final-effects plan):

- ALL 22 mapped grade scalars are compared at completion AND final commit. The
  legitimate `UpdatedAt` is the framework stamp (`Pencil2DbContext`
  `StampPropertyNamedTimestamps` on Modify — `GradeRecord` is `IAudited` but not
  `AuditableEntity`, and the managed interceptor skips it), validated once for
  UTC kind, ms alignment and the `[startUtc, UtcNow]` window, then frozen into
  `SavedGradeState`. Final commit requires exact `SavedGradeState` equality, not
  a moving clock range. Pending tracker work is rejected at completion and final.
- Audit: `MatchesAudit` now requires `UtcAt == Audit.UtcAt` (frozen write time);
  completion freezes the persisted audit identity/timestamp after validation;
  `VerifyAuditSetAsync` re-checks the FULL set (all prior identities/content +
  exactly one correction audit) at completion and final commit.
- Bounded relevant identity/full-state sets (all `IgnoreQueryFilters` so deleted
  visibility is consistent): sibling grades (same student/year/cycle), annual
  student rows (present-or-absent set), target teacher (full 31 mapped fields),
  target affiliation (full 8), relevant teaching assignments (proposed + expected
  teacher, same year/cycle, full 15). Count + per-Id full equality rejects
  missing/extra/replaced/retargeted same-count rows. No database-wide engine.
- Target eligibility: full-row equality at every gate plus a real-directory
  re-read (annual `Active` teacher x `Active` affiliation for the grade cycle),
  `DeletedAt == null`. No subject restriction invented; no new statuses.
- Actor/role/cycle/YearReopen/GradesWrite/TeachersWrite/manager/genuine-past
  destination are re-validated at entry, completion and final commit via the
  plan-held `IActorProvider` + injected `TimeProvider` (same authority the store
  uses). Uncompleted plans unregister from `GradeTeacherCorrectionPlans` on
  `Dispose` so a savepoint rollback cannot trip the outer final gate; completed
  plans stay registered through outer commit.

`EfGradeTeacherCorrectionStore.cs`: `CorrectAsync` enforces genuine-past from its
own injected `_clock` (direct-store boundary, mirrors `EfStudentFileCorrectionStore`);
`ApplyAsync` refuses dirty CURRENT target values as well as forged originals before
any overwrite (caller work preserved); passes actor/clock into the plan.

`GradesSheetsViewModel.TeacherCorrection.cs`: freezes the full
`EligibleTeacherOption` record (identity + year/cycle/affiliation) before the dialog
and requires full-record equality plus reviewed-target consistency after the dialog —
a same-Id renamed/retargeted option no longer passes. Selected-row, actor, roles,
stamp, logout and disposal invalidation preserved (existing `IsCurrentTeacherCorrection`
+ `InvalidateCorrectionContext` wiring untouched).

No changes to `GradeTeacherCorrection.cs` semantics (22-property fingerprint,
`HasCellValue` excluded, exact operation digest binding verified by new contract
tests), `GradeStore.cs` parent hunks (exact `CycleCode`/`TargetDigest` intent),
typed plan list/final loop/savepoint plumbing, or any shared file.

## Tests (NOT RUN)

- Application: +2 facts (digest binds section/expected teacher/updated-at/cycle;
  nonblank hash; reason excluded from digest).
- Infrastructure (guarded migrated SQLCipher, seed now includes annual student,
  sibling grade, target assignment and one prior audit):
  - post-completion target-grade mutations across every protected family
    (mark/absence/student/section/subject/assessment/semester/subject-code/massar/
    source file/hash/batch/created/deleted/updated) failing at final commit with
    rollback;
  - sibling same-count mutations; audit prior tamper, time mutation, extra audit;
  - affiliation identity retarget (TeacherId move, stays active); target-teacher,
    student and assignment mutations; dirty-current refusal; direct-store
    current/malformed year refusal; unconfirmed plan; final role drift; outer-unit
    rollback discarding the correction and retry with a fresh confirmation;
  - nested-savepoint failure preserving outer caller work with retry succeeding.
  Hostile actions run via `ExecuteSqlRawAsync` on the ambient lease inside the
  outer unit (actual ambient transaction, schema-valid data), assert
  `hostileReached` and full rollback. `HostileReached`-style intended-phase
  failures require parent hook activation (see patch); pre-activation the real
  guard/backstop fail closed earlier.
- App UI: +3 facts (full-proposal drift with same Id, logout mid-dialog, disposal).
  Existing selected-row selector, warning/mark-preservation, cancel/blank/context
  and production composition tests preserved.

## Parent hooks patch (not applied)

`validation/30-guard-hooks.patch` refreshed to ONLY the unmerged hooks against
current shared source: strict `AcademicWriteGuard` binding (exact grade, actor,
cycle, exact `intent.Section` equality with no null wildcard, nonblank
`TargetDigest` with full `CorrectionOperation` `Matches`), `ClosedYearBackstop`
operation routing, managed-plan interceptor skip, `ServiceCollectionExtensions`
registration, `AppHostFactory` `AddGradeTeacherCorrections`. DbContext plan
list/final loop and publisher restoration hunks omitted (already parent-merged).

## For parent Sol

Apply patch, then run normal Release `-warnaserror` gates for the three suites.
The three allowed-role application contract cases remain expected failures
(`NON_CURRENT_SCHOOL_YEAR`) until activation; do not fake authorization.
