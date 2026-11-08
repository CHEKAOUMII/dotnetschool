# Code review: staff attendance repair

## Summary

The review compares the implementation with baseline/ captured before delegation, rather than
attributing existing uncommitted edits to the implementers. Backend and persistence review found
integration defects not exercised by the delegates' original tests; the parent corrected them
and added regressions using real services and migrated SQLCipher databases. UI review and final
validation are complete. The repair is ready as local changes; two unchanged baseline failures
outside this scope remain explicitly documented.

## Critical findings

Corrected by the parent:

- **Original attendance scope changed during EF tracking** — `EfStaffAttendanceRepository.FindByIdAsync`.
  Evidence: it returned a tracked entity, then UpdateAsync mutated that same instance inside the
  ambient context. The service could no longer identify the original date/teacher/type to reconcile.
  Fix: return a detached snapshot with AsNoTracking; service-level integration tests cover moving
  the date, changing the teacher, changing absence to late, and rollback with completed compensation.

- **Other-cycle compensation was included in reconciliation** — `StaffAttendanceService.ReconcileTeacherDateCompensationAsync`.
  Evidence: the read port scopes by year/teacher/date, not cycle. Reconciliation previously treated
  sessions for every cycle as candidates for deletion.
  Fix: exclude explicitly different cycle values and guard ambiguous legacy name-only ownership.
  A real database regression verifies other-cycle rows survive deleting the current-cycle absence.

- **Morning H1 and afternoon H1 collided** — compensation seeding, daily-report deduplication,
  and reconciliation compared raw slot keys without their half-day.
  Fix: reuse TimetableSlotNormalizer through StaffSessionIdentity to map persisted/comparison keys
  to h1..h8, including legacy saved rows whose PeriodTime identifies the afternoon. Tests use the
  same section and local H1 in both periods; both sessions survive and reseeding is idempotent.

- **Audit claims lacked an audit marker** — `StaffAttendanceRecord` and `CompensationSession`.
  Evidence: AuditableEntity alone does not implement IAudited, and AuditSaveChangesInterceptor
  skips such entities when creating audit rows.
  Fix: implement IAudited on both entities. A real service deletion test verifies audit rows for
  both the attendance soft-delete and the compensation soft-delete.

- **Edit bypassed timetable validation** — `StaffAttendanceService.UpdateAsync`.
  Evidence: create required timetable matching/manual acknowledgement, while edit did neither.
  Fix: share validation between create and edit, reject unschedulable edited dates, and reject
  unknown attendance types. Reconciliation refuses to infer an empty schedule when remaining
  absences still need compensation but the teacher's timetable cannot be resolved.

## Important findings

- **Manual late registration had no acknowledgement control.** Backend validation requires the
  acknowledgement for absence and late records; the UI exposed it only for absences. The parent
  made it available for both, added a parameterized regression, and updated both localized labels.
- **Refresh cancelled preview without restarting it.** The parent reloads after activation and
  refresh, clears obsolete impact data immediately on context change, rejects invalid preview
  ranges, invalidates in-flight queries when filters change, and clears state on disposal.
  The stale-result regression now awaits the original asynchronous operation before asserting.
- **Preview could push the registry beyond the viewport.** Page content is now vertically scrollable
  with a bounded registry; acknowledgement and preview text wrap. The holiday-source limitation is
  visible in the form instead of appearing only in technical documentation.

- The original rollback integration test manually assembled repository calls; it proved the unit
  of work but could not catch a broken service orchestration. Additional regressions call the
  actual StaffAttendanceService with both real repositories and the real EfUnitOfWork.
- Delete timestamps use UtcDateTime to avoid interpreting an unspecified UTC value as local time.
- Comments about corrected option defaults and detached snapshot ownership were updated to match
  the implementation. The obsolete daily-report dedupe helper was removed.

## Nits

No style-only changes are required for acceptance. Existing broad style/architecture patterns
outside the affected behavior remain outside this repair.

## What's good

- Persistence uses existing ambient transactions, encrypted database fixtures, soft-delete paths,
  and real migrations rather than replacing database behavior with mocks.
- Completed compensation is retained when valid and causes an atomic rejection when invalidated.
- Correct half-day accounting and duplicate-session suppression are now the defaults, with
  explicit legacy modes retained for compatibility checks.

## Verification checkpoint

- Focused Application Staff tests: 203 passed, zero failed/skipped.
- Focused Infrastructure attendance/compensation tests: 19 passed, zero failed/skipped.
- Full Application suite: 2022 passed, one failure in GoldenManifestTests.ManifestPinsEveryFixtureBySha256.
  The failure is a student-averages.json SHA-256 mismatch. Both that fixture and manifest are
  unchanged in git, and no attendance-repair edits touched the golden fixture data.
- Full Infrastructure suite: 1133 passed, zero failed/skipped (10 minutes 14 seconds).
- Focused App Staff tests after parent corrections: 88 passed, zero failed/skipped.
- Full App suite: 1210 passed, one unrelated XAML design-rule failure for
  TimetableView.xaml (four spacing values and one local keyed style). That file and the design-rule
  test are byte-for-byte unchanged from the pre-delegation baseline.
- Two solution build attempts collided with running testhosts holding output DLLs
  (MSB3021/MSB3027). After both test runs ended, the final solution build passed with zero
  warnings and zero errors.

## Limits

- No automatic holiday exclusion is claimed without an authoritative holiday source.
- Ambiguous imported name-only compensation ownership is preserved instead of bulk deleting it.
- No live user database or historical bulk repair has been performed.

## Self-check coverage

- [x] Walked Section A (naming & functions).
- [x] Walked Section B (comments & formatting).
- [x] Walked Section C (SOLID).
- [x] Walked Section D (DRY/KISS/YAGNI).
- [x] Walked Section E (AI failure modes).
- [x] Reviewed new tests for behavior, real database boundaries, and meaningful failure assertions.
- [x] Completed UI review.
- [x] Completed integrated verification; recorded unrelated baseline failures without suppressing them.
