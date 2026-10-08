# P0.10 — Imports / exports inventory

Sources: `js/import-center/*` (9 files), `js/pages/settings-imports.js` (265KB),
`exams-schedule.js`, `exams-proctors.js`, `students-status.js`, `js/shared/csv.js`,
dependency `xlsx@0.18.5`.

## Flows

| Flow | Entry | Parser | Target tables |
|---|---|---|---|
| Massar students import | settings-imports | `students-import-parser.js` + `normalize.js` | students (+sections) |
| PPR teachers import | settings-imports | shared readers | teachers, teacher_aliases |
| FET timetable import | timetable pages | `js/shared/fet-import.js` | timetable_data |
| Grades import | settings-imports | `grades-import-parser.js` | grades |
| Exam schedule import | exams-schedule (XLSX 10 refs) | inline | exams, exam_rooms |
| Proctor bulk import | exams-proctors (`bulkImport`) | inline | exam_proctors |
| Students status import | students-status (XLSX 7 refs) | inline | students.status |
| Orientation import | students-orientation | `import-context.js` | student_orientation |
| Staff import | staff pages | (`tests/staff-import-upsert.test.js`) | staff_attendance?/teachers |
| Support sessions import/export | supportSessions channels | - | support_sessions |
| CSV utils | `js/shared/csv.js` | `import-readers.js` (22 XLSX refs), `import-type-check.js` | all |

## Pipeline contracts (port as-is)

- `import-preflight-policy.js` + `tests/import-preflight-policy.test.js`,
  `import-context-preflight.test.js` — preflight gates.
- `import-result-contract.js`, `import-diagnostics-codes.js`,
  `import-error-presentation.test.js`, `import-boundaries.test.js` — error contract.
- `normalize.js` + `name-resolver.js` + alias tables (level/subject/teacher) —
  normalization; `*_UNMAPPABLE` logs → rejects report pattern for F10/M11.
- Error contracts in `js/shared/errors/` (orientation, stage-config, stage-rules,
  subject-coefficient, cycle-access) — port to error-code enums.

Column maps: per-slice work (extract exact columns from parser + fixtures in
`tests/import-center/`, 16 files, and `grades-import-fix-plan.md` at repo root).
