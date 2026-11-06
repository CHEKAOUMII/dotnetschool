# Year-aware writes and exceptional corrections
Status: ready-for-agent
Delivery: partial; blocked by remaining correction coverage and shared build failure (see validation\01-historical-corrections.md)
Owner: Copilot gpt-6.1-terra, reasoning_effort high

Implement spec sections 1 and relevant acceptance scenarios 1–4. Inventory all year-scoped service writes, reuse calendar/capability/audit infrastructure, implement an actor/cycle/year/operation-bound correction route with an actual warning/reason/confirmation UI. Cover students, teachers/affiliations, grades, absences, timetable and rule writes, without creating another global year selector. Enforce both services and backstop, including indirect rule ownership. A historical browse/print never needs permission. Keep original calendar lifecycle protections and rollover semantics. Record cross-lane API needs explicitly.

Completion requires a touched-entry-point inventory, behavior tests for allowed/refused/cancelled/failed corrections and cleanup, actual reachable UI wiring, and evidence that existing normal writes and read-only historical output still work. Do not change grading formulas or matching semantics in this ticket.

## Comments
