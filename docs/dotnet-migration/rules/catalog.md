# P0.5 — Rule catalog (engines located)

All sources below are pure, UMD/Node-requireable modules → golden fixtures feasible
(F13). Paths relative to `D:/Projects/gestionScholaire3`.

| Engine | Source (file[:line]) | Inputs → Outputs | Quirks/notes |
|---|---|---|---|
| Stage-rule resolver (4-step, custom>official) | `specs/029-stage-rules-management/contracts/resolver.md`, `js/cc-rules.js` (`findBestStageRule`, `lookupStageRule`, `stageRuleDimsMatch`), `main/repos/stage-rules.js` | (cycle, level, stream, subject) × rule sets → rule + reason | MISSING_RULE / RULES_UNAVAILABLE fail-closed; wildcard/shadowing semantics |
| Coefficients / weighted general average | `js/cc-rules.js` (`computeWeightedGeneralAverage[Result]`, `getSubjectCoefficient`, `resolveSubjectCoefficient`, `buildCoefficientContext`) | per-stage score sets + coefs → avg + metadata | `createIncompleteCoefficientMetadata` (phantom-zero guards: `tests/incomplete-grades-*`); 0-coef edge |
| Subject weights (basis points) | `js/cc-rules.js` (`getSubjectWeights`, `resolveSubjectWeights`), subject_weight_rules | weights → normalized shares | totals = 10000 invariant; provisional branch coefs (`resolveProvisionalBranchCoefficient`) |
| Stage thresholds / mentions / comments | `js/shared/education/stage-thresholds.js` (8KB) | mark in [0,20] × stage → mention + comment | partition property; two wordings kept; unseeded/unknown stage fail-closed |
| Exam-count defaults/resolution | `js/cc-rules.js` (`getExamCount`, `resolveExamCount`), `main/db/exam-count-defaults.js`, appDefaults | cycle → counts | primary `null/missing` case (`tests/appdefaults-exam-counts-cycle.test.js`) |
| Dropout risk (two-layer "worst wins" + composite) | `js/student-risk.js` (weights A:0.30 B:0.30 C:0.15 D:0.15 E:0.10; Layer-2 index = 0.30A+0.30B+0.15C+0.15D+0.10E), `.kiro/مؤشر_الخطر_دليل_الحساب.md` | axes A–E + scheduledHours? + disciplinePenalties(=0) → level + gauge | scheduledHours absent → estimate flag in `axes.B.detail`; absence 0.6/discipline 0.4 sub-weights |
| BM scoring | `js/bm-scoring.js`, `tests/bm-scoring.test.js` | eco_status/income tables → score | tables ported as data |
| Student averages | `js/student-averages.js` (308 LOC) | scores → averages | rounding policy per §9.2-13 |
| Timetable merge/slots/move | `js/utils.js`, `js/shared/timetable-{utils,view,cycles,move-logic}.js`, `js/shared/fet-import.js` | slots → merged `{time, section}` rows | H1–H4 morning vs afternoon maps; move logic (`timetable-move-logic.test.js`) |
| Teacher affiliation visibility | `main/repos/teacher-affiliations.js`, `js/shared/education/ministry-function-codes.js`, `tests/teacher-cycle-affiliations.test.js` | ministry code → cycle/function | classification table ported as data |
| Level inference | `js/shared/education/cycles.js` (PRIMARY='primary', COLLEGIAL='secondary_collegial', QUALIFIANT='secondary_qualifiant'), `collegial-levels.js`, `qualifiant-levels.js` | section/level/school codes → cycle | `1APIC` vs `1AP`, `1API/1APX → null`, Massar `00/10→primary, 2A→collegial`; `tests/collegial-level-normalize.test.js` |
| Name/alias normalization | `js/name-resolver.js`, `js/import-center/normalize.js`, alias tables | raw names → normalized | Arabic diacritics/alef/yaa variants; `tests/staff-aliases-seeding.test.js` |
| Roles/page access | `main/auth/permissions.js` (PAGE_PERMISSIONS) | role × page → allow/deny | matrix in `inventory/auth.md`; `page-access-enforcement.test.js` |

Deferred to `rules/absence.md` (P0.6): absence ranges, aggregation, analytics buckets,
attendance, compensation — see that file for located vs unlocated status.
