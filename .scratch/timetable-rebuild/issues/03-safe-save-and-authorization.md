# Revision-aware transactional save and timetable authorization

Status: ready-for-agent
Type: task
Blocked by: 01, 02
Spec: [Approved rebuild specification](../spec.md)
Plan: [Delivery plan](../plan.md)

## Outcome

Add the application save boundary, concurrency migration and audit so every reported success represents a committed valid document.

## Implementation

- Add an integer revision and non-reused document generation identity through an additive EF migration; compare both so delete/recreate cannot revive stale drafts. Preserve unique school-year/cycle storage. Persist authoritative year/cycle rule policy with its concurrency participation.
- Extend timetable persistence with expected-state writes; inventory all import/mapping/replacement/deletion writers and make them participate.
- Inside the existing unit of work, bind actor/cycle, guard academic year, reload current revision/policy/other-cycle occupancy, validate final state, write and audit.
- Add timetable write capability to the central role matrix, preserving legacy non-viewer main-page writers, admin/developer behavior and current redistribution page restrictions.
- Design the save transaction to accept the later reviewed grade reassignment participant without committing timetable first.
- Return stale/validation/authorization/write failures distinctly; retain working draft and do not offer silent force overwrite.

## Acceptance and validation

- Migration upgrades existing rows without data loss and expected-revision updates reject stale snapshots, including competing create/delete paths.
- Two-cycle competing saves cannot commit a new shared-resource double booking; transaction/SQLite busy handling revalidates rather than blindly retries.
- Audit failure rolls back the document and revision; read-only actors/closed years/cross-cycle writes fail at application boundary.
- Current import/mapping writers cannot bypass revision advancement; a future optional grade write can join the same ambient transaction.

## Comments

- 2026-11-02: Created from the approved grilling decisions. Implementation not started.
- 2026-11-02: Completed Ticket 03 implementation:
  - Migration & Schema: Added `Revision` (int, default 1), `GenerationId` (string, unique GUID, preserved across normal edits), and `PolicyJson` (string?, nullable) to `TimetableDataRow` via EF Core migration `20261102000000_0019_TimetableRevisionAndConcurrency`. Validated lossless backfill and downgrade in `TimetableRevisionAndConcurrencyMigrationTests`.
  - Concurrency in Persistence & Writers: Updated `ITimetableDataStore` and `EfTimetableDataStore` to enforce expected revision and generation ID, advance revisions on commit, and support generation ID tracking. Updated `FetTimetableCommitter`, `FetTeacherMappingService`, and `FetSubjectMappingService` to participate in concurrency checks and revision advancement.
  - Authorization & Write Guards: Added `Capability.TimetableWrite` to the central role matrix (granted to `NonViewerStaff`, preserving Admin/Developer bypass). Preserved `timetable-redistribution` page capability check. Added `IAcademicWriteGuard.EnsureWritableAsync` to block writes against closed academic years.
  - Application Save Service & Transaction Boundary: Implemented `TimetableSaveService` (`ITimetableSaveService`) orchestrating cycle binding, academic year checks, in-transaction re-validation against latest other-cycle occupancy, atomic timetable updates, optional participant hook (`ITimetableSaveParticipant`), and audit logging (`EfTimetableAuditSink`). All 7 statuses (`Saved`, `StaleRevision`, `ValidationFailed`, `Unauthorized`, `ClosedYear`, `ConcurrencyConflict`, `AuditFailed`) are returned distinctly.
  - Verified with 14 unit tests in `TimetableSaveServiceTests` and 6 end-to-end integration tests in `TimetableSaveServiceIntegrationTests` covering competing cross-cycle saves, transaction rollback on audit failure, and writer concurrency. Solution-wide timetable test suite passed with 202 tests.


- 2026-11-03: Review reopened acceptance: substantial implementation exists, but foundation findings remain. See ../review-2026-11-03.md and assignment A in ../assignments-2026-11-03.md. Prior passing-test counts are historical; current source fails Release compilation in FET integration.

- 2026-11-03 (A4): Configured revision and generation as EF concurrency tokens, translated timetable update/delete conflicts and SQLite unique-key creation conflicts, and enforced expected revision 0 as absence. Independent-context SQLite test demonstrates stale EF update/delete rejection. Focused integration/migration tests passed (9) before the final explicit-zero edge adjustment; application save tests passed (15). Repository-level controlled race and competing-creation translation tests remain to be added; R4 acceptance is not yet complete.
- Final current-source focused infrastructure rerun after the explicit-zero adjustment: 9 passed.

## Comments

2026-11-03 R3 investigation: save-side occupancy repair remains outstanding; see ../handoff-a5.md. No tests run.


- 2026-11-03 integration follow-through: Authoritative actor/cycle/calendar/policy checks, expected-absence create, EF revision/generation concurrency and transactional grade/audit work are integrated. Repository races and real SQLite grade rollback are covered. See [delivery record](../delivery-2026-11-03.md) for current validation and remaining release checks.
