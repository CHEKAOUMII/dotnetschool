# Parity — Stage rules + grades (M3, M4)

Source pages: `settings-defaults.html` («قواعد المرحلة»), `grades-sheets.html`,
`grades-results.html`, `results-hub.html`, `reports-semester.html`, `analytics.html`.
Rule sources: `js/cc-rules.js`, `js/student-averages.js`,
`js/shared/education/stage-thresholds.js`, `js/shared/education/collegial-levels.js`,
`main/repos/stage-rules.js`, `main/repos/grades.js`,
`main/db/exam-count-defaults.js`, `specs/029-stage-rules-management/contracts/*`.

## Behavior ported

- [x] Coefficient 4-step precedence (exact → stream `*` → level `*` → both `*`); custom beats official.
- [x] Cycle `*` fallback NOT ported (deleted in Slice 2 — cross-cycle reads fail closed).
- [x] Missing cycle / rule set → `RULES_UNAVAILABLE`; no row → `MISSING_RULE`; never a qualifiant default.
- [x] Weights: exact `(cycle, subject)` match; bps/10000; unseeded subject → `MISSING_RULE`.
- [x] Exam counts: exact level → level `*`; defaults seeded per `DEFAULT_EXAM_COUNTS`.
- [x] Subject average: entered-only grades, exam/activity split, one-sided degradation.
- [x] Term average: dedup `subject||semester`, group by base subject, `round2`.
- [x] Student averages: term partition (1/2 only), general rule, [0,20] null-out.
- [x] Mentions (5-band) + class-report comments (6-band), two spellings kept; other stages fail closed.
- [x] Pass mark 10 system-wide; `formatAverage` placeholder `—` with no color; `gradeHex` tiers.
- [x] Export gate: incomplete ⇒ `officialExportBlocked: true`.
- [x] Edit guards: coef 1–20, exam count 1–12, weights sum 10000 bps, reason required, active-only writes.
- [x] Branch detection (2BAC/1BAC/TC, Latin + Arabic) and collegial level matching.

## Preserved quirks

- Class-report wording `حسن جداً` (hamza) vs dashboard `حسن جدا` (no hamza) — intentionally not unified.
- Legacy provisional weights (`CC_SUBJECT_WEIGHTS`) kept as non-authoritative display fallback only.
- `Number(semester) === 1/2` partition: `0`, `null`, `3`, `"x"` excluded from both terms.

## Proposed fixes (need owner approval)

- None yet.

## Attadbir comparison (P0.16 scenarios)

- [ ] Pending: compare weighted averages against black-box scenario outputs when `legacy-behavior/` lands.

## Golden tests (package auth-import-tools provides the harness)

- Engines to cover: resolver, averages, weights, thresholds, exam-counts (§6).
- Fixture inputs: (cycle, level, stream, subject) grid incl. wildcards/shadowing; boundary averages 0/8/10/12/14/16/20.

## Module DoD status

- [x] Domain + Application engines implemented (pure, golden-testable).
- [x] ViewModels: async-only, cancellation, busy states, dirty tracking.
- [ ] XAML views (deferred to shell-foundation F3/F5 conventions).
- [ ] EF configuration + migration (data-security-core).
- [ ] `dotnet build -warnaserror` + `dotnet test` green (no SDK on this machine).
