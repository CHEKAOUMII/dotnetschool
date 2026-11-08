# Black-box scenarios (P0.16) — PLACEHOLDERS

Status: **UNRUN** — run Attadbir on synthetic data and record each scenario
per `scenarios/_template.md`. Plan ref: §3 P0.16. Module DoD compares these
outputs where a scenario exists (students, absences, grades, timetable,
correspondence, continuous assessment).

| # | Scenario file | Covers | Compared by |
|---|---|---|---|
| 1 | `scenarios/averages.md` | weighted averages, mentions | M4 (`parity/grades.md`) |
| 2 | `scenarios/absence-totals.md` | absence counts/totals | M2 (`parity/absences.md`) |
| 3 | `scenarios/correspondence.md` | letters in/out (`feuil_irsal`/`warid`) | M2 |
| 4 | `scenarios/timetable.md` | teacher/class weekly schedules | M7 |
| 5 | `scenarios/continuous-assessment.md` | `controle_mat` aggregation | M4 |
| 6 | `scenarios/enrollment.md` | `eleves`/`scolarite` registration fields | M1 |
