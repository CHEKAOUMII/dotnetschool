# Teacher timetable XML and CSV/JSON change-report exports

Status: ready-for-agent
Type: task
Blocked by: 01, 04, 06, 07
Spec: [Approved rebuild specification](../spec.md)
Plan: [Delivery plan](../plan.md)

## Outcome

Implement all approved exports without presenting reports as replayable backups.

## Implementation

- Export Teachers_Timetable XML for every teacher in the active-cycle draft, using valid day/half-day/slot syntax and proper XML escaping.
- Preserve known source activity IDs/tags; keep internal manual IDs distinct and document representational limits.
- Export pending and this-session committed changes as UTF-8 CSV and schema-versioned JSON with operation/destination/state details.
- Handle CSV quoting, Arabic text and formula-injection prefixes; use canonical display labels.
- Warn when output includes unsaved changes; expose cancellation/write failure and retain working draft. Do not expose JSON replay.

## Acceptance and validation

- XML can be re-read by the supported importer with equivalent supported scheduling semantics, including group labels and multi-period placement.
- Tests cover XML-special characters, Arabic names, empty values, source IDs present/absent and unresolved metadata.
- CSV safely represents separators/newlines/formula-looking labels; JSON parses and distinguishes pending/committed entries.
- Export failure/cancel does not alter baseline, pending operations or Undo state.

## Comments

- 2026-11-02: Created from the approved grilling decisions. Implementation not started.


- 2026-11-03: Output acceptance remains incomplete; exporter byte correctness and native integration need work. Assigned scope is lane C in ../assignments-2026-11-03.md.

- 2026-11-03: Partial C work: XML serialization now emits a UTF-8 declaration matching its bytes; added an Arabic byte-stream regression. Test execution is blocked by three compilation errors in A-owned FetTimetableCommitter.cs. Output adapters, report metadata and remaining acceptance are unfinished; see ../handoff-c.md.

- 2026-11-03: Focused XML/CSV exporter fixes pass 18 Application tests and 2 XML parser integration tests. Release solution build passes. Output integration and complete report acceptance remain open; see ../handoff-c2.md.


- 2026-11-03 integration follow-through: XML UTF-8 declaration/bytes, group elements, CSV BOM/formula protection and canonical teacher labels are repaired. Native file adapters and JSON/CSV context are connected; output cancellation/failure retains the working draft. See [delivery record](../delivery-2026-11-03.md) for current validation and remaining release checks.
