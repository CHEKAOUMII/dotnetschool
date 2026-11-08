# Shared final-state validator and configurable school rules

Status: ready-for-agent
Type: task
Blocked by: 01
Spec: [Approved rebuild specification](../spec.md)
Plan: [Delivery plan](../plan.md)

## Outcome

Create the single validation path for manual edits, moves, redistribution and final save.

## Implementation

- Consume candidate final document, saved-baseline violations, other-cycle occupancy and authoritative policy.
- Block teacher/student overlap, whole-class/subgroup overlap, duration overflow and invalid positions; exempt only proven same-activity duplication.
- Rooms warn by default and block in strict mode; default class/group workload maximum is seven unique occupied periods/day; internal half-day gaps warn.
- Make daily maximum and gap severity configurable, with year/cycle scope and rule-edit authorization enforced by persistence/application boundary.
- Compare affected source and destination periods using candidate state; allow non-worsening baseline violations and repairs.
- Return structured conflicts and incomplete-check diagnostics; never rely on partial teacher-name matches as proof of availability.

## Acceptance and validation

- Manual edit, move and redistribution yield identical results for equivalent candidate state.
- Tests cover same-teacher occupied destination, whole-class/G1 overlap, G1/G2 parallel allowance, shared cross-cycle teacher/room and unrelated same-label classes.
- Tests cover unchanged edit at seven periods, moving/deleting a period, internal-gap warning/strict policy and no midday crossing.
- A rejected candidate has no mutations; existing conflict repair succeeds; stale/new conflicts are not grandfathered.

## Comments

- 2026-11-02: Created from the approved grilling decisions. Implementation not started.
- 2026-11-02: Completed Ticket 02 implementation.
  - Implemented validation models and services in `dotnet/src/Pencil2.Application/Timetable/`:
    - `ViolationSeverity`: Enum (`Info`, `Warning`, `Blocking`, `Ignore`).
    - `TimetableValidationPolicy`: Configurable rules with `MaxDailyPeriodsPerClass` (default 7), `InternalGapSeverity` (`Warning` by default, configurable to `Blocking` or `Ignore`), `StrictRooms` / `RoomOverlapSeverity` (`Warning` by default, `Blocking` in strict mode), and `DuplicateSubjectSeverity` (`Info` / `Warning`).
    - `TimetableViolationKind`: Enum categorizing all rule violations (`TeacherOverlap`, `StudentGroupOverlap`, `RoomOverlap`, `DurationOverflow`, `MiddayCrossing`, `MaxDailyWorkloadExceeded`, `InternalGap`, `DuplicateSubject`, `MissingRequiredValue`, `UnresolvedIdentity`, `InvalidPosition`).
    - `TimetableViolation`: Rich structured violation record with cycle code, teacher ID/key, class/subgroup, room, activity identifiers, target/conflicting descriptions, `IsBaseline`, `IsWorsened`, and deterministic fingerprinting for baseline lineage comparison.
    - `TimetableValidationDiagnostic`: Structured diagnostic notices for incomplete checks and cycle availability warnings.
    - `OtherCycleOccupancy`: Cross-cycle occupancy representation for teachers (by canonical `TeacherId` or confirmed key) and rooms across active cycles, tracking incomplete checks when other-cycle schedules are missing, unreadable, or unresolved.
    - `TimetableValidationResult`: Aggregated validation result with `IsValid` (returns true if no new or worsened blocking violations exist), counts, baseline vs new separation, and incomplete check indicators.
    - `ITimetableValidator` & `TimetableValidator`: Pure application service with zero WPF dependencies implementing all validation rules, candidate state purity, proven joint activity exemptions, and baseline repair correlation.
    - `TimetableSpan`: Added `TryCreate` and `CreateUnchecked` for lenient / unchecked candidate creation and validation testing without throwing exceptions.
  - Test evidence:
    - Added `TimetableValidatorTests.cs` (26 test cases) covering all acceptance criteria:
      1. Manual edit, move, and redistribution equivalent states yielding identical results.
      2. Same-teacher occupied destination blocking without mutation (candidate and baseline remain unmodified).
      3. Whole-class vs subgroup blocking, and G1 vs G2 parallel lessons allowed without conflict.
      4. Proven joint activity exemptions for teachers and rooms sharing external activity IDs.
      5. Cross-cycle collisions: teacher blocks, room warns by default and blocks in strict mode.
      6. Unrelated same-label classes in different cycles do not conflict.
      7. Max 7 daily periods per class: 7 is valid, adding 8th is blocked, deleting reduces back to valid.
      8. Internal half-day gaps: warning by default, blocking in strict mode, leading/trailing free periods and midday break allowed.
      9. Duplicate subject sessions emit info notices without hard blocking.
      10. Duration overflow past H4 and midday crossings rejected.
      11. Baseline conflict repair succeeds, non-worsening baseline violations do not block saving, and newly introduced conflicts are not grandfathered.
      12. Incomplete check diagnostics recorded for missing/unreadable other cycles or unresolved shared teachers.
      13. Complete candidate state purity: zero mutations occur during validation.
    - All 180 Timetable test cases pass cleanly across the solution (`dotnet test dotnet/Pencil2.sln --filter "FullyQualifiedName~Timetable"`).


- 2026-11-03: Review reopened acceptance: substantial implementation exists, but foundation findings remain. See ../review-2026-11-03.md and assignment A in ../assignments-2026-11-03.md. Prior passing-test counts are historical; current source fails Release compilation in FET integration.

## Comments

2026-11-03 R3 investigation: implementation remains outstanding; see ../handoff-a5.md for identified validation and occupancy defects. No tests run.


- 2026-11-03 integration follow-through: Distinct baseline/current external occupancy, malformed-data diagnostics, scoped availability proof, consistent final-state conflicts and configurable school/room policy are wired. See [delivery record](../delivery-2026-11-03.md) for current validation and remaining release checks.
