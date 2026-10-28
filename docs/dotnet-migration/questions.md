# P0.13 — Question list with recommended defaults (G0 batch)

Superset of plan §9.2 with discovery additions (D-prefix). Owner approves or
accepts defaults at G0.

## Plan §9.2 (defaults restated)

1. Numerals: **Western digits**. 2. UI kit: **WPF UI (Fluent)** (F3 spike decides).
3. Charts: **LiveCharts2**. 4. Installer: **Velopack**. 5. Keys: **integer IDs**.
6. Week: **Monday start, Gregorian only**. 7. Prototypes: **exclude**
   (except student-profile — see D1). 8. Messaging: **local in-app only**.
9. diagnostics/ownerTelemetry/updater/appAdmin: **drop** (diagnostics renderer-error
   report: drop too unless owner objects). 10. French UI: **Arabic-only v1**.
11. Primary cycle: **catalog + read-only preview**. 12. Parallel run: **1 term**.
13. Rounding: **replicate JS exactly**. 14. Rehash: **Argon2id**.
15. Licensing v1: **no**. 16. M14 Attadbir importer: **decide after P0.14–P0.17**.
17. Audit retention: **indefinite + yearly export; core tables only**.
18. Recovery-key custody: **principal sealed print + offline copy**.

## Discovery additions

- D1. Is `student-profile-prototype.html` the real profile UI? **Default: yes, port it.**
- D2. Keep `supportSessions` (6 ch) + `systemTags` (6 ch)? **Default: keep iff used by
  non-prototype pages (teachers-performance uses tags); else drop.**
- D3. Keep local PIN (`setupPin/verifyPin`) while dropping link requests?
  **Default: yes.**
- D4. `student_profile_data` vs `_v2`, `system_tags` vs `_v3` — which is live?
  **Default: v2/v3 win; slice verifies.**
- D5. Absence entry: does range expansion exist? **M2 spike answers; no default.**
- D6. Live `sqlite_master` dump (fold ALTERs, confirm triggers): run during F10.
  **Default: yes, owed by importer slice.**

## Absence import / daily tracking open owner questions (Group 2 review)

- **Q-ABS1:** Whether a full-day absence (1 day / 0 h) should add hours for readers that only sum hours. Example: "5 full days show 0 hours in stats, risk and letters".
