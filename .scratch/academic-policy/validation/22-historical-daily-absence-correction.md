# 22 historical daily absence correction — implementation report

Date: 2026-11-05. Implementer: Crouton Alpha Free (max), for Sol review/validation. Canonical issue Status stays `ready-for-agent`. Tests state: NOT RUN — lane20 owns shared-output dotnet builds/tests this wave; Sol validates after return.

## CA1716 blocker repair (done first)

`IAbsenceCorrectionStore.ReadSnapshotAsync` interface parameter renamed `date` → `absenceDate` in `Application/Absences/AbsenceCorrection.cs`. Matching implementation and private overload in `Infrastructure/Repositories/EfAbsenceCorrectionStore.cs`, the caller in `Application/Absences/AbsenceService.cs` (now named `absenceDate:`), and the fake in `tests/Pencil2.App.Tests/Absences/DailyAbsenceCorrectionUiTests.cs` updated. No suppression.

## Production implementation (retained Luna work, continued and tightened)

- `Application/Absences/AbsenceCorrection.cs`: request/snapshot/fingerprint/impact/validation contract. Full persisted-state fingerprint (no UpdatedAt on AbsenceDay), exact monthly impact buckets, operation digest via `CorrectionOperation` (AbsencesWrite, year/cycle/section/date/student). Legacy hours preserved; 0-hours full-day convention and canonical slots preserved.
- `Infrastructure/Repositories/EfAbsenceCorrectionStore.cs`: trusted store. Snapshot read with soft-delete-aware identity/uniqueness checks; ApplyAsync re-reads independent DB state, compares hash/impact/confirmation, checks tracked state and exact ownership/cycle, then applies daily + monthly effects only. Daily insert preserves `Source="manual"` for new rows and never overwrites stored `Source`/`CreatedAt` on existing rows. Monthly update preserves imported remainder (delta on stored totals, or daily totals when no monthly row). `ClassSessionStatus` untouched. Extra-effect check after SaveChanges. Nested savepoint via `RuleRevisionPublisher.InTransactionAsync`; final session (`confirmation.RequireValid()`) recheck before return. Tightened: DetachUnplanned now detaches from the same tracked context set and the store verifies no extra pending state after save (keeps unrelated outer work intact).
- `Infrastructure/Data/AbsenceCorrectionPlan.cs`: per-instance Ambient binding (context/confirmation/request), per-effect original/current capture, audit entity-ID now uses the operation target (`studentId:yyyy-MM-dd`), `Allows` made internal so the store can detach unplanned rows, exact-effect/persisted-audit verification with final `confirmation.RequireValid()`. Guard/backstop require every pending effect to be planned before completion.
- `Application/Absences/AbsenceService.cs`: `GetHistoricalCorrectionSnapshotAsync`/`CorrectHistoricalDayAsync` enforce actual capability (AbsencesWrite + YearReopen), session year/cycle, prior-year scope (Aug1–Jul31), future-date refusal, ownership, and confirmation match before delegating to the store. Ordinary historical saves/monthly import unchanged and still refused by the guard.
- `App/Absences/DailyAbsencesViewModel.Correction.cs` + `Views/DailyAbsencesView.xaml`: separate selected-student editor (Arabic old/new, monthly impact warning, reason dialog). Captures actor/roles/full stamp/year/cycle/date/section/student at editor open and re-checks across awaits; cancel/blank/context-away/disposal writes nothing.
- Surgical absence hooks only, preserved: `Application/Auth/AcademicWriteGuard.cs` absence-operation allowance, `Infrastructure/Data/ClosedYearBackstop.cs` IsConfirmedEffect branch, `Infrastructure/Audit/AuditSaveChangesInterceptor.cs` managed-effect duplicate-audit exclusion, DI registration. Grade/FET/issuance untouched.

## Tests written (NOT RUN)

- `tests/Pencil2.Infrastructure.Tests/Data/AbsenceHistoricalCorrectionIntegrationTests.cs` (real migrated encrypted SQLite, real guard/backstop/unit/audit): justification+slots move preserving imported remainder/session status/source/CreatedAt and exact audit; missed-day add then soft-clear preserving remainder; stale monthly refuses without audit; forged hash refuses without audit; missing confirmation and changed session stamp refused; destination/date/year/cycle/stale-day checks. New helpers: SetSessionStamp, GetActiveDayAsync, ChangeDayHoursOutsideGuardAsync.
- `tests/Pencil2.App.Tests/Absences/DailyAbsenceCorrectionUiTests.cs`: success with monthly warning + destination assertions; cancel/blank/session-change no-write; date-change closes editor without writing.

## Remaining gaps / for Sol validation

- Build/tests not run in this lane (20 owns outputs). Sol to build and run the two suites; expect possible compile residuals from concurrent lanes18/20. State: NOT RUN, not passed.
- Nested savepoint rollback covered structurally via RuleRevisionPublisher; Sol may add a hostile audit-failure rollback case if desired.
- AbsenceCorrectionPlan `DetachUnplanned` detaches non-planned absence/audit entries pointed at this context; Confirm no interference with other lanes' plans on the same context (single Ambient, one confirmed correction at a time by design).

## Self-check (clean-code-guard / test-guard)

Names reflect intent; no boolean flags, no swallowed errors, no hardcoded success; tests assert behavior via real DB/store, no internal mocks beyond test doubles at the service boundary; one scenario per test with the data-driven theory retained where variants existed.
