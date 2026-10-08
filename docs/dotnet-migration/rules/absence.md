# P0.6 — Unlocated-rule hunt: absences, attendance, compensation

## 1. Medical-certificate date-range expansion — NOT FOUND as a routine (open)

- `main/repos/absences.js`: per-day rows (`absence_date`, upsert L54-104), no ranges.
- `main/ipc/absences.js`: no expansion logic.
- "medical|certificate" grep over `js/pages/*.js` + `*.html` hits only
  `reports-certificates.js` (14), `staff-attendance.js` (9, teacher-side reason
  `MEDICAL_CERTIFICATE_REASON` = 'شهادة طبية', L27/238-244/846/903/1023),
  `reports-certificates.html` (2). **No hits in absence-students/weekly/analytics.**
- `absence-students.html` has no page JS (inline summary script only); absence CRUD UI
  entry point itself needs locating during M2 (possibly inside absence-weekly or a
  modal fragment).
- Candidates for date iteration: `js/pages/absence-weekly.js:362`,
  `js/pages/staff-attendance.js` (L36-249, 415, 814, 953).
- **Recommendation**: M2 must (a) find the absence entry UI, (b) decide whether range
  expansion exists at all (maybe manual per-day entry) and record either the algorithm
  or "no expansion — per-day entry" in `parity/absences.md`.

## 2. Absence aggregation — LOCATED (inline + SQL)

- `absence-students.html` inline script: groups by student, sums
  justified/unjustified hours, sorts by class/name (Arabic locale).
- `main/repos/absences.js:192-193`: `SUM(CASE WHEN absence_type=…)` aggregates.
- `absences:getStats/getSummaryByStudent/getBySection` channels.

## 3. Analytics buckets (`max-0.01` quirk) — CANDIDATE

- `js/pages/absence-analytics.js` (73KB) + `analytics.js` (46KB) are the bucket code;
  the literal `max-0.01` pattern was not confirmed by grep (pattern may differ, e.g.
  `max - 0.01` with spaces or computed). M2 must confirm and preserve.

## 4. Attendance (staff) — LOCATED

- `js/pages/staff-attendance.js` (53KB) + `main/repos/staff-attendance.js` +
  `staffAttendance:*` channels; partial unique indexes
  `uidx_staff_attendance_absence/late` (schema.js L401-410).

## 5. Compensation — LOCATED

- `js/pages/compensation-tracking.js` (40KB) + `main/repos/compensation.js` +
  `compensation:*` channels (getAll/getByDate/getPending/saveBatch/toggleCompensated)
  over `compensation_tracking`.
