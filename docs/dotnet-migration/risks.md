# P0.13 — Risk register + port plan confirmation (discovery side)

Extends plan §10 with measured findings. L = likelihood, I = impact (H/M/L).

| # | Risk (measured) | L | I | Mitigation |
|---|---|---|---|---|
| D1 | 16/51 pages have no page JS (inline `<script>` logic) | H | H | slice checklist: dump inline scripts first; grep `<script>` per page |
| D2 | Absence entry UI + range expansion not located (P0.6) | H | M | M2 spike first; record algorithm or "per-day entry" |
| D3 | `student-profile-prototype.html` may be the real UI (216KB script) | M | M | owner confirms at G0; default: port it |
| D4 | Giants: exams-proctors 381KB, settings-imports 265KB, timetable 161KB | H | M | split by tab/feature; algorithms to Application first |
| D5 | Timetable DB/localStorage dual truth | M | H | DB = SSOT; importer reports mismatches |
| D6 | Few explicit FKs — integrity app-enforced, easy to miss | M | H | F7 encodes relationships + repo tests on real SQLite |
| D7 | `max-0.01` analytics quirk not confirmed by grep | M | M | M2 confirms in absence-analytics.js/analytics.js |
| D8 | Test count drift: 389 files vs plan's 312 | L | L | mining table in tests.md is authoritative |
| D9 | PIN/link-request auth subset may be licensing-adjacent | M | L | G0: keep local PIN, drop link requests (default) |
| D10 | supportSessions/systemTags/appAdmin/diagnostics scope unclear | M | M | G0 confirmations (see questions.md) |

## Port plan confirmation (§5 order stands)

M0 → M1 → M2 → (M3 →) M4 core-first confirmed by dependency scan:
students (12 ch) precedes absences/grades/profile; stage-rules precedes grades
(coef/resolver coupling in cc-rules.js); import-center parsers shared with
M1/M6/M7 but UI last (M11). No reordering proposed.
