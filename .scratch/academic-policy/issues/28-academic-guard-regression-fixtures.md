# Diagnose academic-guard regression fixtures without weakening write policy
Status: ready-for-agent
Delivery: Sol reviewed Gemini fixture edits, merged3 proven constructor-clock repairs and corrected consistent staff dates/default-guard coverage; normal Release Application Absence78pass and adjacent six-class64pass,0fail/skip (overlapping filters); see validation/28-sol-validation.md; full-solution integration remains separate
Owner: AGY-CHEKAOUMI-PRO / gemini-3.8-flash / thinking_level high; Sol review and all build/test execution
Related: 01, 06, 19, 22

2026-11-06 Sol read/cancelled the completed Gemini task. The proposed three constructor patches correctly forward each service's injected clock into its fallback AcademicWriteGuard; parent merged them, then removed explicit test guards from those three suites so fallback behavior stays exercised. Staff dates were still in2026 while year/clock had moved to2025; parent aligned Monday/Tuesday/Wednesday/Thursday/Sunday to2025-10-06/07/08/09/12 and fixed clock local zones to UTC. No policy or assertion was weakened. Parent normal Release runs with warnaserror passed78 Absence and64 adjacent six-class tests,0fail/skip; these filters overlap and counts are not added. TRX evidence retained. See validation/28-sol-validation.md. A small optional ProfileTabKey intent field was merged as structural26 plumbing only; no profile exception authorization was activated by that addition.

Latest owner selection is AGY-CHEKAOUMI-PRO Gemini High. The claudeAgent Gemini failure was ECONNREFUSED before agent tools or edits; parent read/cancelled it and confirmed the101-file checkpoint unchanged. Start a NEW bounded implementation under the exact named provider, preserving the original TRX and all intended policy assertions. No tests were run during the failed attempt.

The owner's latest explicit Gemini High choice supersedes the exhausted free-model assignment. Previous failed handle was read/cancelled and delivered no test edits. Preserve the actual TRX and intended assertions; no tests have been rerun or accepted from that attempt.

Normal parent Application filter FullyQualifiedName~Absence produced63pass/15fail/0skip out of78. Read validation/test-results/28-absence-regressions.trx for exact failures and stacks. The cases include AbsenceValidationTests, AbsenceServiceAuthorizationTests, AbsencesCommitterTests, GradeImportUndoServiceTests.AbsenceDriftAlsoRefusesTheUndo, StaffAttendanceServiceTests and CompensationServiceTests. Do not assume every failure has the same cause or is pre-existing.

Inspect the actual fixture intent and production constructor/guard boundary. Correct fixed-year fixtures with an explicit consistent clock and canonical YYYY/YYYY only where the test intends an ordinary current-year operation. For example, AbsenceValidationTests currently uses2025-2026 and a2025 clock to test future dates, foreign-cycle ownership and holidays; the malformed year prevents those intended checks. Preserve malformed/future/historical refusal tests where those are the actual subject. Never replace a real guard with an allow-all fake, change assertions/codes to an earlier unrelated failure, move authorization after data mutation, or weaken year/cycle/capability checks. No global year replacement.

Own only the affected Application test files and precise shared test-clock helpers if genuinely needed. Do not edit App DailyAbsencesViewModelTests: parent already repaired its clock and all29 selected App cases pass. Parent also fixed AbsenceService's fallback AcademicWriteGuard to use its injected _timeProvider; preserve that source. If a remaining failure is a production consistency bug, prove it and supply a narrow source patch for parent review instead of silently rewriting production or relabelling it a fixture.

Use actual source/TRX evidence, clean-code-guard/test-guard judgment and existing test helpers. No dependencies, schema, live DBs, skips/suppressions or assertion weakening. No dotnet build/test/format: parent owns shared output. Deliver actual test repairs plus validation/28-academic-guard-regression-fixtures.md with per-failure cause, exact files, production patches if needed and all test commands explicitly NOT RUN. Parent runs normal Application Absence and adjacent original class filters. Preserve imports/undo identities and current historical bulk refusal. Status stays ready-for-agent; update Delivery/Comments only.

## Comments

### Gemini High Delivery (2026-11-05)
- Diagnosed all 15 test failures from `.scratch/academic-policy/validation/test-results/28-absence-regressions.trx` without weakening academic write policies.
- Repaired malformed `"2025-2026"` school year formats to canonical `"2025/2026"` across `AbsenceValidationTests` and `AbsenceServiceAuthorizationTests`.
- Injected fixed clocks consistent with academic year `"2025/2026"` across `AbsencesCommitterTests`, `AbsenceServiceAuthorizationTests`, `GradeImportUndoServiceTests`, `StaffAttendanceServiceTests`, and `CompensationServiceTests`.
- Configured explicit `AcademicWriteGuard` instances in test factories to isolate test suites from uncontrolled machine system clock (which resolves to `2026/2027`) and to insulate against production constructors that currently omit the injected `clock` in their default guard creation.
- Documented 3 proven production constructor defects (`StaffAttendanceService.cs:68`, `CompensationService.cs:61`, `GradeImportUndoService.cs:64`) and supplied exact minimal patch artifacts in `.scratch/academic-policy/validation/28-gemini-guard-fixtures.md`.
- All test/build commands marked explicitly NOT RUN awaiting parent Sol review and verification. Canonical Status remains `ready-for-agent`.
