# Teacher edit dialog, safe moves, multi-select Clear and shortcuts

Status: ready-for-agent
Type: task
Blocked by: 02, 04, 05
Spec: [Approved rebuild specification](../spec.md)
Plan: [Delivery plan](../plan.md)

## Outcome

Implement the complete legacy teacher editing workflow using shared validated change sets.

## Implementation

- Add/edit subject, class/group, room and deletion; selectors preserve imported unresolved labels and support a validated new room label.
- Implement click-to-move and drag/drop with full-duration source/target preview; provide a keyboard/click equivalent.
- Implement multi-cell selection and actual Clear deletion; include complete indivisible activities and confirm affected lessons.
- Wire Save, Cancel, Undo, Redo, pending diffs/history and explicit editing mode transitions.
- Add active-tab Ctrl+P, safe Ctrl+E, Ctrl+Z/Y, search shortcuts, Escape and help without hijacking text-field editing.

## Acceptance and validation

- Moving into the teacher's occupied slot is blocked without overwriting; durations never truncate or cross half-days.
- Editing after teacher selection changes only the selected teacher's lesson.
- Clear deletes selected lessons across the right spans and one Undo restores every deleted lesson.
- Manual add/edit/delete uses the shared collision/workload/gap rules; room checks respect current mode.
- Edit-mode exit, save failure and text-field shortcuts cannot silently discard or misdirect work.

## Comments

- 2026-11-02: Created from the approved grilling decisions. Implementation not started.


- 2026-11-03: Partial code exists; end-to-end acceptance is incomplete. Assigned scope is lane B in ../assignments-2026-11-03.md; findings are in ../review-2026-11-03.md.

- 2026-11-03: Assignment B remains incomplete; this session made no production or test changes and ran no verification. See ../handoff-b.md.

- 2026-11-03: B1 partial: synchronized editor teacher identity with display selector by canonical key. Editing UI and lifecycle remain incomplete; see ../handoff-b1.md.


- 2026-11-03 integration follow-through: Teacher editing toolbar/cells, permission checks, full-span Clear, click/drag move preview plus explicit confirm/cancel, shortcuts, history and diagnostics are connected. Imported overlapping cells expose individual lessons for repair. See [delivery record](../delivery-2026-11-03.md) for current validation and remaining release checks.
