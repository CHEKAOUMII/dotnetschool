# Opt-in reviewed grade teacher reassignment in the timetable transaction

Status: ready-for-agent
Type: task
Blocked by: 03, 07
Spec: [Approved rebuild specification](../spec.md)
Plan: [Delivery plan](../plan.md)

## Outcome

Add optional grade teacher synchronization without broad or partial historical updates.

## Implementation

- Default synchronization off; require explicit semesters and review of old/new teacher, exact records, counts and exclusions.
- Require existing grade write/term permissions in addition to timetable/redistribution authorization; expose timetable-only workflow when grade access is absent.
- Add a narrowly scoped teacher-identity update port in the grade persistence layer; do not send stale complete grade records through generic mark saving.
- Resolve class/subject and exact old assignment; for subgroup/multi-teacher changes require proven attribution, otherwise disable sync for that row.
- Re-check previewed row identities/expected teacher fields in the commit transaction, then update teacher identity/resolution metadata and audit with timetable.
- Preserve grade values/absence fields, students, other semesters/cycles/years, historical attendance and compensation.

## Acceptance and validation

- Checked explicit semesters change only matching teacher metadata; unselected records and marks remain byte/semantically unchanged as appropriate.
- Ambiguous subgroup scope cannot trigger a whole-class update; an affected-record change since preview requires renewed review.
- Injected grade failure or audit failure rolls back timetable, grade identities and revision together.
- Unauthorized/locked-term synchronization fails before any write while timetable-only redistribution remains available where authorized.
- Undo before Save also reverses pending sync intent; Save establishes a checkpoint without hidden reversal of committed grades.

## Comments

- 2026-11-02: Created from the approved grilling decisions. Implementation not started.


- 2026-11-03: Partial code exists; end-to-end acceptance is incomplete. Assigned scope is lane B in ../assignments-2026-11-03.md; findings are in ../review-2026-11-03.md.

- 2026-11-03: Assignment B remains incomplete; this session made no production or test changes and ran no verification. See ../handoff-b.md.


- 2026-11-03 integration follow-through: Opt-in semester review and exclusions are connected. Apply is one Undo unit including intents. Save rejects stale/unreviewed scopes; real SQLite tests verify actual teacher persistence, audit rollback and unchanged marks/absence/unselected semester. Fixed no-tracking false success and legacy zero-ID mismatch. See [delivery record](../delivery-2026-11-03.md) for current validation and remaining release checks.
