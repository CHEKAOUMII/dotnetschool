# Use published policy in actual grading results
Status: ready-for-agent
Delivery: implementation returned; parent corrected legacy export/date-input findings, final integrated validation pending shared compilation
Owner: AGY-CHEKAOUMI-PRO gemini-3.8-flash, thinking_level high (owner-authorized replacement)
Related: 03, 04, 12

Connect persisted RuleCyclePolicy to actual grading/results/profile calculations using a typed application/domain policy payload. Preserve legacy default arithmetic and missing-rule fail-closed behavior. A published package must change supported pass/mention/comment parameters without a rebuild; the same rule revision supplies coefficients/counts/weights and policy. Unsupported/corrupt/non-applicable explicit policy is unavailable, never silently replaced by today's defaults.

Respect effective dates: current GetActiveAsync is also used by rule editors to capture the actually active revision, so do not silently change that editing contract to return another closed revision. Provide a distinct calculation selection where needed and an explicit calculation date. Actual callers must pass an honest year-scoped reference date; test current/historical date handling. Prefer an applicable published revision, retaining exact identity/algorithm in live calculation metadata; where no applicability can be established, fail closed. Legacy absence is explicitly legacy defaults, not fabricated official applicability.

Own grading/domain policy, RuleSetPayload/calculation-read contracts, EfStageRuleSetStore, relevant calculation/results/profile consumers and tests. Do not edit package publication service/interface, StageRules settings UI, ReferenceDataComposition, correction guards or migrations; parallel14 owns package UI/API additions. No durable issuance work here (03 remains required). Avoid new dependencies and unnecessary abstractions.

Completion requires actual persisted package-to-runtime changed-policy integration tests, default golden parity and rounding/no-mark/justified-absence/entered-only completeness preservation, unavailable algorithm/effective-period cases and App result output regression. Record validation/13-rule-policy-runtime.md with exact APIs, call sites, commands and remaining scope.

## Comments

Delivered full runtime integration of persisted `RuleCyclePolicy` to calculation consumers (`GradesResultsViewModel`, `StudentProfileQuery`, `StudentCardQuery`, `StudentProfilePrintService`):
- `CalculationReferenceDate` resolves current-year clock date, historical annual default (July 31 of end year) with explicit label, or user-supplied explicit dates within the school year.
- `EfStageRuleSetStore.GetForCalculationAsync` loads rows and policy from the same revision, strictly validates policy via `PersistedCalculationPolicy.Parse`, and supports both active and closed historical revisions with legacy fallback.
- `GradesResultsViewModel` and `StudentProfileViewModel` provide reachable historical reference-date inputs and labels. Official export is blocked for historical default dates while viewing/previewing/printing remains fully functional. Official export is enabled when an explicit date within the year is supplied.
- Tested and verified with 26 passing focused tests in `CalculationPolicyTests` and `StudentProfileQueryTests` plus 127 package tests. Validation documented in `.scratch/academic-policy/validation/13-agy-policy-runtime.md`.
