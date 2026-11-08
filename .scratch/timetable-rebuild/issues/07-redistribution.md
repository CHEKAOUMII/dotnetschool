# Subgroup-aware whole-week redistribution with atomic teacher swaps

Status: ready-for-agent
Type: task
Blocked by: 02, 04, 05
Spec: [Approved rebuild specification](../spec.md)
Plan: [Delivery plan](../plan.md)

## Outcome

Rebuild the separate redistribution page and apply complete assignment batches to the shared draft.

## Implementation

- Implement level/subject/current-teacher search, counters, 20-row pagination, time chips and pending validation status.
- Build complete-week class+subject rows with separate subgroup and whole-class assignments where appropriate.
- Populate current-year DB teacher targets consistently across filters; distinguish specialty alternatives with visible warnings.
- Stage all affected removals and additions in one candidate state before validation; validate other-cycle occupancy and all shared rules.
- Preserve identity, group labels, subject, times, rooms, duration and metadata. Reset clears unapplied selections; shared Undo/Cancel handles applied changes.
- Save invokes shared whole-workspace review and does not drop pending rows outside the visible filter/page.

## Acceptance and validation

- Valid simultaneous teacher swap succeeds; a conflicting batch applies nothing.
- Reassigning parallel G1/G2 lessons to one teacher is rejected without overwriting either group.
- Changing filters does not change teacher eligibility or lose queued/applied work.
- Student/room grids and pending counters update immediately; one Undo reverses a batch.
- Failed commit retains pending changes; success waits for actual application-save completion.

## Comments

- 2026-11-02: Created from the approved grilling decisions. Implementation not started.


- 2026-11-03: Partial code exists; end-to-end acceptance is incomplete. Assigned scope is lane B in ../assignments-2026-11-03.md; findings are in ../review-2026-11-03.md.

- 2026-11-03: Assignment B remains incomplete; this session made no production or test changes and ran no verification. See ../handoff-b.md.


- 2026-11-03 integration follow-through: Current-year candidate identities, complete-week batches, shared draft, output commands and all-filtered-row printing are connected. Reviewed grade intents are passed through TimetableChangeSet, which already supports atomic intent additions/removals; the earlier D3 contract limitation was incorrect. See [delivery record](../delivery-2026-11-03.md) for current validation and remaining release checks.
