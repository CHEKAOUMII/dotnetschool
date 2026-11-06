# Annual correction and source identity integration
Status: ready-for-agent
Delivery: partial — student, teacher-editor and rule-editor corrections integrated; remaining module/import/mapping/timetable correction adapters and final integration incomplete
Blocked by: 01, 02, 03, 04
Owner: Copilot gpt-6.1-terra, reasoning_effort high (owner-authorized replacement after OpenCode quota exhaustion)

Connect completed contracts across import/mapping, timetable, students/teachers and rule UI. Verify warnings use actual affected-year scope, ordinary past-year controls stay read-only, and corrections are deliberately reachable and scoped. Keep document school year tied to data and preserve import preview invalidation, undo and timetable revision handling. Fix behavior gaps found in the entry-point inventory, rather than merely documenting them.

Completion requires end-to-end view-model tests for confirmation/cancellation, historical corrected save, context change and subsequent return to read-only, including teacher/section matching.

## Comments

2026-11-05 Copilot matching lane: ordinary historical mapping writes remain
refused; no mapping correction adapter or broad import/timetable unlock was
added. The exact-effect, confirmation, audit and end-to-end requirements still
needed are documented in `../validation/02-copilot-completion.md`.
