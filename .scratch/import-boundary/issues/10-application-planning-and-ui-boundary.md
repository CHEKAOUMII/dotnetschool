# 10 — Move import decisions and status decoding behind Application

Status: ready-for-agent
Type: task
Blocked by: 09
Spec: [Sections 1–3 and 7](../spec.md)
Plan: [Delivery plan](../plan.md)

## Outcome

ImportCenter UI displays typed results without interpreting source identities, row keys or stored JSON.

## Work

- Move NotesCC source timestamp extraction/identity interpretation to the source boundary and grouping/duplicate decisions to the application use case. Return canonical descriptors and decisions; keep localization, file selection and observable collections in the UI.
- Replace ViewModel reads of `TimetableDataRow.DataJson`, `agent_xml`, `class_cycle`, and schema-key counts with typed status/mapping/skip query results.
- Expose typed general history alongside legacy grade/audit history. Keep old grade undo identifiers valid; distinguish absent/purged raw provenance and terminal attempt outcomes without deserializing audit JSON in the ViewModel.
- Keep the top-bar session-year/cycle authority and pending-stage invalidation from the academic-context specification. Do not restore obsolete switch-and-resume controls from the older batch planner.
- Delete moved duplicate policy logic and obsolete imports/helpers after consumers migrate. Keep source labels/file filters and displayable student identifiers; they are legitimate UI content.

## Acceptance and verification

- App-level tests verify grouping/duplicate selection, card counts, skipped-cycle hints, confirmation, cancellation and history using typed service outputs, without needing a workbook/XML/persisted JSON fixture in the ViewModel.
- Application tests prove the moved real decisions with source fixtures at the proper boundary. Existing grade undo/history and FET mapping/draft refresh scenarios remain correct.
- Review source dependencies and add only a focused architecture check if the repository has an appropriate existing pattern. Do not write broad scans that ban all JSON, source names or Arabic text in UI code.
- No source-format aliases, XML node parsing, dictionary source keys or stored timetable JSON schema remain in ImportCenter UI logic. This closes milestone D.

## Comments

Application query abstractions live with their consumer contracts; concrete SQL/XML/JSON handling stays in Infrastructure or the existing appropriately owned codec. Avoid a new service that merely forwards the same serialized strings.
