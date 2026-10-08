# Attadbir → new concept mapping (P0.17) — DRAFT

Status: **DRAFT** — concept level only. Attadbir's French identifiers are
**not** reused in our schema. Plan refs: §3 P0.17, §7 (M14), §9.2 Q16.

| Attadbir concept (FR name) | Target entity (our name) | Notes / gaps |
|---|---|---|
| `eleves` (pupils) | Student | identity fields TBD in P0.15 |
| `scolarite` (schooling/enrollment) | StudentCycle / Movement | cycle ownership model differs; see M1/M9 |
| `controle_mat` (continuous assessment) | Grade / Assessment | aggregation rule via P0.16 scenario 5 |
| `emploi_prof` (teacher schedule) | TimetableEntry (teacher view) | compare in M7 |
| `emploi_classe` (class schedule) | TimetableEntry (class view) | compare in M7 |
| `feuil_irsal` (dispatch slips) | Correspondence (outgoing) | compare in M2 |
| `feuil_warid` (incoming mail) | Correspondence (incoming) | compare in M2 |

## Gaps vs Electron features (to confirm in P0.15–P0.16)

- Electron modules with no known Attadbir counterpart: stage-rules engine
  (M3), dropout-risk/BM scoring (M5), exams proctoring (M8), orientation
  pipeline (M9) — confirm during schema/scenario work.
- Attadbir concepts with no Electron counterpart: TBD.
