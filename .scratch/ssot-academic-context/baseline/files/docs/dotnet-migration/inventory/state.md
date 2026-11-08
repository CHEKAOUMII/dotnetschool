# P0.8 — Data-flow oddities: localStorage, settings, timetable truth

Sources: `localStorage` grep over `js/**` (28 files), `main/db/schema.js` (settings,
timetable_data), `js/pages/timetable*.js`.

## localStorage keys (observed)

| Key | Users | .NET mapping |
|---|---|---|
| `gsl_auth_session_v1` | auth-session.js + pages (10 refs) | in-memory session; no localStorage |
| `app-theme` | theme-boot.js, ux | persisted app setting (F3) |
| `timetableData` | timetable.js:898,933,3394-3401 | **migrate to DB** (`timetable_data` is SSOT) |
| `timetableActiveTab` | timetable views | view state, keep in-memory |
| `selectedSchoolYear` / `currentSchoolYear` | pages | session/school-year service |
| `schoolName` | header display | from school_identity |
| `debugAuth`, `debugGrades` | dev flags | drop (use config) |

28 files reference localStorage; most are the session key + theme. Full key audit per
slice (dynamic key construction possible).

## Settings keys (DB `settings` table + `app_meta`)

`settings:get/set/setSchoolYear` channels; `appDefaults:*` for page-access map, levels,
exam counts. Known keys include school-year, page-access map, exam-count overrides,
`subjectCoefficientMappings:v1` (**rollback-only — ignore on import**, plan §7).
Complete key enumeration deferred to M0/M13 slice (grep `settings:get` call sites).

## Timetable truth problem (risk, plan §10)

`timetable_data` table exists AND `timetableData` localStorage key is read/written by
`timetable.js` (6 refs incl. lines ~898/933/3394+). Decision (plan R-principle):
**DB is SSOT**; importer reads `timetable_data` and reports localStorage mismatches
(localStorage is per-machine and not importable anyway — note in UAT).
