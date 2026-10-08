# P0.1 — Page catalog (51 HTML pages)

Source: `D:/Projects/gestionScholaire3/*.html` + `js/pages/*` (read-only, 2026-10-08).
Roles column: from `main/auth/permissions.js` `PAGE_PERMISSIONS` (10 stored roles + `developer`, never stored).
Cycle scope: `collegial` / `qualifiant` / `both` / `-` (from sidebar/stage usage; confirm per page during slice).

Legend — Status: **real** = production screen; **proto** = prototype (default EXCLUDE per §9.2-7);
**frag** = HTML fragment, not a page; **shell** = non-module page (login/setup/admin).

| # | Page | JS file(s) | Tables touched (main) | Roles | Cycle | Status |
|---|------|-----------|----------------------|-------|-------|--------|
| 1 | index.html (dashboard) | `dashboard-init.js`, `analytics.js` | students, grades, absences, teachers | ALL_STAFF | both | real |
| 2 | login.html | `login.js` | users, login_attempts | public | - | shell |
| 3 | setup.html | `setup.js` | users, institution_config, school_identity | first-run | - | shell |
| 4 | students-list.html | `students-list.js` (35KB) | students | ALL_STAFF | both | real |
| 5 | students-register.html | inline + shared | students | principal, supervisor, ext-guardian, admin-assistant | both | real |
| 6 | students-status.html | `students-status.js` + XLSX | students | principal, supervisor, ext-guardian, admin-assistant | both | real |
| 7 | students-movement.html | inline + shared | student_movements | principal, supervisor, ext-guardian, admin-assistant | both | real |
| 8 | students-files.html | inline + shared | student_files | ALL_STAFF | both | real |
| 9 | students-orientation.html | `students-orientation.js` (88KB) | student_orientation | +educational-specialist, viewer | both | real |
| 10 | student-support.html | inline + shared | student_profile_data, student_risk_snapshot | +internal-guardian, social-specialist, viewer | both | real |
| 11 | student-profile-prototype.html | `student-profile.js` (216KB) | student_profile_data(_v2), student_risk_snapshot | ALL_STAFF | both | **proto** (in use? confirm) |
| 12 | absence-students.html | **inline script only** (9KB file, no page JS) | absences | ALL_STAFF | both | real |
| 13 | absence-weekly.html | `absence-weekly.js` | absences | ALL_STAFF | both | real |
| 14 | absence-analytics.html | `absence-analytics.js` (73KB) | absences | ALL_STAFF | both | real |
| 15 | absence-correspondence.html | inline + shared | correspondence | principal, supervisor, guardians, admin-assistant | both | real |
| 16 | grades-sheets.html | `grades-sheets.js` | grades, subject_coefficients | principal, supervisor, ext-guardian, edu-specialist, teacher, viewer | both | real |
| 17 | grades-results.html | inline + shared | grades | same as grades-sheets | both | real |
| 18 | results-hub.html | `results-hub.js` (57KB) | grades | same as grades-sheets | both | real |
| 19 | reports-semester.html | inline + shared | grades | same as grades-sheets | both | real |
| 20 | analytics.html | `analytics.js` (46KB) | grades, absences | ALL_STAFF | both | real |
| 21 | teachers-list.html | `teachers-list.js` (54KB) | teachers, teacher_aliases, affiliations | ALL_STAFF | both | real |
| 22 | teachers-absence.html | inline + shared | teacher_absences | ALL_STAFF | both | real |
| 23 | teachers-performance.html | `teachers-performance.js` (73KB) | teachers, system_tags | ALL_STAFF | both | real |
| 24 | tracking-teachers-performance.html | `tracking-teachers-performance.js` (76KB) | teachers, system_tags | ALL_STAFF | both | real |
| 25 | teachers-schedule.html | inline + shared | timetable_data | ALL_STAFF | both | real |
| 26 | staff-attendance.html | `staff-attendance.js` (53KB) | staff_attendance | ALL_STAFF | both | real |
| 27 | staff-daily-report.html | `staff-daily-report.js` (58KB) | staff_attendance, daily aggregates | ALL_STAFF | both | real |
| 28 | compensation-tracking.html | `compensation-tracking.js` (40KB) | compensation_tracking | ALL_STAFF | both | real |
| 29 | timetable.html | `timetable.js` (161KB) | timetable_data (+localStorage) | ALL_STAFF | both | real |
| 30 | timetable-rooms.html | `timetable-rooms.js` | timetable_data | ALL_STAFF | both | real |
| 31 | timetable-students.html | `timetable-students.js` | timetable_data | ALL_STAFF | both | real |
| 32 | timetable-teachers.html | inline + shared | timetable_data | ALL_STAFF | both | real |
| 33 | timetable-redistribution.html | `timetable-redistribution.js` (35KB) | timetable_data | ALL_STAFF | both | real |
| 34 | timetable_body.html | - | - (fragment/include) | - | - | **frag** |
| 35 | exams-schedule.html | `exams-schedule.js` (91KB) + XLSX | exams, exam_rooms | ALL_STAFF | both | real |
| 36 | exams-rooms.html | `exams-rooms.js` (90KB) | exam_rooms | ALL_STAFF | both | real |
| 37 | exams-proctors.html | `exams-proctors.js` (**381KB**) + `exams-proctors/{periods-panel,step-labels}.js` + XLSX | exam_proctors, exam_attendance, exam_invitations | ALL_STAFF | both | real (split!) |
| 38 | exams-tests.html | inline + shared | tests, exam_config_data | ALL_STAFF | both | real |
| 39 | exam-papers.html | `exam-papers.js` | exam_config_data | admin+developer only | both | real |
| 40 | inspectors.html | `inspectors.js` | inspectors | ALL_STAFF | both | real |
| 41 | settings-defaults.html | `settings-defaults.js` (75KB) + guard | settings, stage_rule_sets, exam_count_rules | admin (+guard) | both | real |
| 42 | settings-imports.html | `settings-imports.js` (**265KB**) + XLSX | students, teachers, grades, import audit | admin | both | real (split!) |
| 43 | settings-license.html | `settings-license.js` + guard | licenses, license_* | admin | - | shell (DROP in v1) |
| 44 | settings-logs.html | `settings-logs.js` | system_logs | admin | - | real |
| 45 | settings-school.html | `settings-school.js` | school_identity, institution_* | admin | - | real |
| 46 | settings-sync.html | `settings-sync.js` (61KB) | sync_* | admin | - | shell (DROP in v1) |
| 47 | settings-users.html | `settings-users.js` (43KB) + guard | users, page_role_access, user_cycle_access | admin | - | real |
| 48 | app-admin.html | `app-admin.js` + guard | institution change requests | developer/admin | - | shell (DROP? confirm) |
| 49 | communication-center-prototype.html | `support-sessions.js` (33KB)? | support_sessions, notifications | ALL_STAFF | - | **proto** |
| 50 | reports-forms.html | `reports-forms.js` | reports engine + identity | ALL_STAFF | both | real |
| 51 | reports-certificates.html | `reports-certificates.js` | reports engine + identity | ALL_STAFF | both | real |

## Key findings

- **16 pages have no dedicated `js/pages/<page>.js`** (inline `<script>` or shared-only):
  absence-correspondence, absence-students, communication-center-prototype, exams-tests,
  grades-results, index, reports-semester, student-profile-prototype, student-support,
  students-files, students-movement, students-register, teachers-absence, teachers-schedule,
  timetable-teachers, timetable_body. Each slice must grep the HTML for inline logic.
- **Giants to split**: exams-proctors (381KB), settings-imports (265KB),
  student-profile.js (216KB, serves a *-prototype* page — confirm it is the real profile UI),
  timetable.js (161KB).
- **Prototype status unclear**: `student-profile-prototype.html` is served by the largest profile
  script; likely the real UI despite the name. `communication-center-prototype.html` looks
  genuinely prototypical. Recommend: keep profile, exclude communication-center (default §9.2-7).
- `timetable_body.html` is a fragment, not a page. Real page count ≈ 47 + login/setup + 2 DROP
  (license, sync) + 1 confirm (app-admin).
