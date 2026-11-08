# A4 landscape Arabic timetable and all-filtered redistribution printing

Status: ready-for-agent
Type: task
Blocked by: 05, 07
Spec: [Approved rebuild specification](../spec.md)
Plan: [Delivery plan](../plan.md)

## Outcome

Provide dedicated timetable print/preview adapters independent of the unavailable general renderer.

## Implementation

- Print selected teacher, selected student class and selected room with the active year/cycle/resource heading.
- Print every filtered redistribution result from data, not the current paginated WPF visual tree.
- Use A4 landscape, RTL, repeated headings, readable density, split subgroup cells and complete pagination.
- Capture a consistent live-draft snapshot; label unsaved output and keep Ctrl+P aligned with active tab.
- Follow existing dedicated WPF print-service patterns and installed print-to-PDF flow.

## Acceptance and validation

- Actual print previews show correct Arabic text, long names, subgroup splits and dynamic year/cycle in light/dark application use.
- More than 20 filtered assignments print completely across pages with repeated headings.
- Teacher/class/room selection and active-tab Ctrl+P produce the correct document.
- Cancellation or print errors do not mark work saved or clear the draft.

## Comments

- 2026-11-02: Created from the approved grilling decisions. Implementation not started.


- 2026-11-03: Output acceptance remains incomplete; exporter byte correctness and native integration need work. Assigned scope is lane C in ../assignments-2026-11-03.md.

- 2026-11-03: Native printing and preview remain unimplemented in C; see ../handoff-c.md. No visual verification was performed.

- 2026-11-03: C3 started the print request and service port in `App/Timetable/Output/TimetablePrintRequest.cs`. The implementation, preview, pagination and tests remain outstanding; no build or visual verification was performed.

- 2026-11-03: C4 implemented the native FlowDocument builder and focused STA tests; see ../handoff-c4.md. Dialog/preview integration and visual pagination verification remain outstanding.


- 2026-11-03 integration follow-through: Real WPF preview and A4 landscape printing are registered and invoked. Weekly resource grids and all filtered redistribution rows render; a paginator repeats context on physical overflow. Native printer/modal interaction remains ticket 12. See [delivery record](../delivery-2026-11-03.md) for current validation and remaining release checks.
