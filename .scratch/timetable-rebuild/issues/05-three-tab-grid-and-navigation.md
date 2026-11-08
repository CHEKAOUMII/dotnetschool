# Build the three-tab Arabic WPF timetable and real navigation

Status: ready-for-agent
Type: task
Blocked by: 04
Spec: [Approved rebuild specification](../spec.md)
Plan: [Delivery plan](../plan.md)

## Outcome

Replace the current placeholder with the requested three-tab timetable and wire the separate redistribution destination.

## Implementation

- Use existing scaffold, states, fonts, themes and localization; implement a reusable RTL Monday–Saturday weekly grid with H1–H4 in each half-day.
- Tabs are جدول الأساتذة, جدول التلاميذ, جدول القاعات. Teacher subject filter/selector; student level/class selectors; room selector.
- Render canonical labels, explicit/safe merged spans, split subgroup cells and stacked room conflicts. Long values remain accessible.
- Add search and quick navigation; class search selects its exact class. Summary periods/utilization use unique slots, separately labeling parallel lesson counts.
- Register real factories/views/ports, remove unavailable timetable composition, and show two sidebar destinations. Resolve existing tab-route links through aliases without independent drafts.
- Preserve/migrate the daily-absence ITimetableQuery caller; saved-data consumers do not observe this UI's uncommitted draft.

## Acceptance and validation

- All named tabs render the same fixture with correct Arabic day/period placement and live workspace updates.
- Room utilization is unique occupied periods / 48 for the complete week and cannot exceed 100% because of duplicate bookings.
- Teacher names never fall back to storage keys when mapped metadata exists; class search selects both tab and resource.
- Empty/loading/error/unresolved/conflict states, read-only roles and separate redistribution route work through actual composition.
- Manual verification covers light/dark, long Arabic text, display scaling, keyboard focus and scroll behavior.

## Comments

- 2026-11-02: Created from the approved grilling decisions. Implementation not started.


- 2026-11-03: Partial code exists; end-to-end acceptance is incomplete. Assigned scope is lane B in ../assignments-2026-11-03.md; findings are in ../review-2026-11-03.md.

- 2026-11-03: Assignment B remains incomplete; this session made no production or test changes and ran no verification. See ../handoff-b.md.

- 2026-11-03: B1 partial: synchronized editor teacher identity with display selector by canonical key. Editing UI and lifecycle remain incomplete; see ../handoff-b1.md.


- 2026-11-03 integration follow-through: Three live tabs and the separate redistribution destination are registered and visible. Internal navigation shares the draft; external/year/cycle/close use Save/Discard/Stay. Synthetic WPF renders exist; live interaction remains ticket 12. See [delivery record](../delivery-2026-11-03.md) for current validation and remaining release checks.
