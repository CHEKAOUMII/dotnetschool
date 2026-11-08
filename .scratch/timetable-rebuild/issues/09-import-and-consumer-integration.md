# Integrate existing FET import, mappings and saved-data readers

Status: ready-for-agent
Type: task
Blocked by: 01, 02, 03, 04
Spec: [Approved rebuild specification](../spec.md)
Plan: [Delivery plan](../plan.md)

## Outcome

Reuse the supported Import Center while preserving edit metadata and protecting active drafts.

## Implementation

- Timetable Import action opens the existing FET flow through dirty-workspace handling; keep destination selection and current warnings/mapping UX.
- Integrate codec/activity identity retention and revised persistence into FET commit and teacher/subject mapping writers.
- Follow D5/D6: confirmed replacement affects only the selected year/cycle; obsolete teachers are not accidentally merged back.
- Reuse normalized slot/identity rules and expose class/group/room diagnostics in review without silently dropping extra rows; retain current teacher-collision review contract.
- Refresh workspace/caches after successful import or mapping; stale unsaved drafts remain protected.
- Verify staff attendance, daily reports, compensation and daily-absence reads; do not rewrite their historical records.

## Acceptance and validation

- Supported Teachers_Timetable XML, solved .fet and supported companion inputs retain current parser behavior and mapping/skip diagnostics.
- Year/cycle replacement isolation and explicit overwrite confirmation remain correct; repeat import retains existing idempotency semantics.
- Metadata survives import -> manual edit -> redistribution -> saved reader round-trip.
- Intervening import or mapping makes an old editor save stale; failed import leaves baseline/draft consistent.
- Existing FET and cycle migration/reader integration tests pass with new document/revision semantics.

## Comments

- 2026-11-02: Created from the approved grilling decisions. Implementation not started.


- 2026-11-03: Importer/mapping changes exist but currently fail compilation. Assigned scope is lane A in ../assignments-2026-11-03.md.

- 2026-11-03: A2 importer creates deterministic internal IDs, retains FET provenance and consecutive spans, and carries teacher identity. Five committer tests pass; broader integration remains open.


- 2026-11-03 integration follow-through: Importer IDs/provenance/spans, import navigation guard, clean snapshot reload and current JSON readers are integrated. Added an active-cycle class-reader regression to prevent foreign-cycle fallback. Full shell import-to-read manual verification remains ticket 12. See [delivery record](../delivery-2026-11-03.md) for current validation and remaining release checks.
