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
| D11 | Stable master key survives password/recovery rotation; an old `keys.json` plus its old secret can unwrap later DB keys | M | H | Backup sidecars exclude the password slot; since D-RF3 they carry the confirmed recovery slot, so an old recovery key plus a pre-rotation backup can still unwrap the master. Treat copied `keys.json` as a permanent credential; full new-master/ECDH recovery-slot design pending (D-HP1) |
| D12 | Plain `dotnet test` includes the scale-1 lookup benchmark and WPF STA tests, so a slow run can look hung | M | L | benchmark scale fixed at 1; WPF UI tests share a non-parallel collection; use filtered runs while measuring |

## Port plan confirmation (§5 order stands)

M0 → M1 → M2 → (M3 →) M4 core-first confirmed by dependency scan:
students (12 ch) precedes absences/grades/profile; stage-rules precedes grades
(coef/resolver coupling in cc-rules.js); import-center parsers shared with
M1/M6/M7 but UI last (M11). No reordering proposed.

## Hardening pass (2026-10-21)

Retired: the exit backup no longer runs synchronously in `OnExit` (a hang there
blocked shutdown with no UI). `ShutdownCoordinator` (Task 18, D-HP15) awaits it
off the UI thread behind a busy overlay while the shell stays visible; `OnExit`
keeps only the no-window fallback, and a backup failure is logged but never
blocks the close.

## Error-handling pass (2026-10-24)

- Unexpected failures now hide exception text from users; support relies on reference IDs in `<DataDir>\logs` (for example `X:\a\logs\pencil2-.log`). Mitigated by including the 8-character uppercase hex reference ID in both the user-facing message and the Serilog Error log event.

