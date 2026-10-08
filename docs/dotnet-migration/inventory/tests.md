# P0.12 — Test mining (389 files under tests/)

Runner: `node tests/run-all.js` (`npm test`); smoke `tests/smoke.js`; e2e via
Playwright/Electron (`tests/e2e/`, 7 files). Subdirs: fixtures=55, proctor-v3=28,
import-center=16, integration=9, e2e=7, collegial=6, qualifiant=6, orientation=4,
__snapshots__=3, helpers=1 (+ ~250 files at tests/ root).

## Behavior-spec tests worth porting as xUnit (priority order)

| Area | Tests | .NET target |
|---|---|---|
| Stage rules | stage-rules-resolver/repo/migration/upgrade/error-mapping, stage-thresholds, stage-config(+channel), cc-rules-*-golden/weights-provisional/stage-cache | golden fixtures (§6) + resolver tests |
| Proctor v2/v3 | proctor-v2-* (~60 files), proctor-v3/* (28), ed-matrix-property-* (20+) | golden + property (FsCheck) |
| Cycles/stages | cycle-*, s0/s1/s5-s7, stage-isolation-*, multi-stage-management-integration, migration-065/077 | repo/integration tests |
| Import center | import-*, tests/import-center/* (16), staff-import-upsert | importer golden + contract tests |
| Auth | auth-lockout/session-policy, cycle-access-*, page-access-enforcement, role-session-guard-unit, shared-auth-session-filter-manager | auth + guard tests |
| Orientation/transition | orientation-contract/clear-capture, stage-transition, support-sessions-section-cycle | contract tests |
| Timetable | timetable-* (cycles/move-logic/repo/resolver/view/sync), fet-import-unit | golden (move/merge) + repo |
| Reports/safety | reports-html-escape-unit, tafwij-xss-regression, csv-escape-unit, date-utils/format-number/escape-html/debounce/log-file-io units | port 1:1 as unit tests |
| Grades/absences | grades-delete-semester, grades-teacher-alias-capture, incomplete-grades-*, absence-weekly-page, inv-* (display aggregation, cross-page consistency) | golden + regression |
| Institution | institution-registration, exam-center-independence-guard, exam-papers-froud-ssot, exam-sections-dom/pages | slice tests |
| Staff | staff-aliases-seeding, staff-attendance-report-backup, teacher-* (affiliations/identity/assignments) | slice tests |

## Drop with the feature

`sync-*` (~30 files), `firestore-*` (4), `integration-firebase.js`,
`auth-firebase-flow.js`, `sync-legacy-bulk-pilot` — Firestore/sync has no .NET
counterpart. Keep the *contract style* (error-contract + property tests) as the model.
