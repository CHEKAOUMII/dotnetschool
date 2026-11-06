# Sol validation of historical daily absence corrections

Date: 2026-11-05. Parent read the complete DeepSeek return/report and cancelled its finished handle. No implementation was inferred from its coordination message. Existing guards and the new narrow package hooks were preserved.

## Reviewed behavior

The store refuses unrelated pending changes before mutation without detaching caller work, fresh-reads the month-wide day/aggregate state, compares tracked current/original values against that independent state, and saves exactly the daily correction, required monthly delta and compact audit. Missing aggregates derive their baseline from other live days; existing aggregates retain their stored remainder. Completion independently checks stored values, scope and audit identity. The UI captures editor-opening actor/roles/year/cycle/date/selection/session stamp and invalidates on context drift; the actual rendered grid stays read-only while selection and the dedicated correction action remain usable. Free-text absence reasons are excluded from audit payloads; the audit records bounded attributes and reasonChanged.

## Parent review repairs

The forged-original fixture originally set EF OriginalValue to99 while CurrentValue remained2, which itself marked the entry Modified. It failed at the earlier pending-write gate and never exercised independent state comparison. Parent now attaches matching forged current/original values with an explicit Unchanged assertion. The original expected BusinessRuleException and persisted2/10/audit-no-change assertions stay intact; the intended independent snapshot check now executes.

The rendered test window now stays offscreen without activation. The local user label now says only that the day record will be cleared, without the implementation term soft delete. Broader current-year VM tests used fixed2025/2026 data with the system clock. Parent gave that fixture a clock after its configured November holiday, and corrected AbsenceService's default AcademicWriteGuard to use the already injected _timeProvider. A separate clock for the guard was a real consistency defect; production authority is still date-derived, and no guard was removed.

## Executed checks

Normal Release solution build with --no-restore -m:1 -warnaserror passed0warnings/errors during package hook integration. Normal-built commands:

```powershell
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj -c Release --no-restore -m:1 -warnaserror --filter 'FullyQualifiedName~AbsenceHistoricalCorrectionIntegrationTests' --logger 'console;verbosity=normal' -v:q
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj -c Release --no-restore -m:1 -warnaserror --filter 'FullyQualifiedName~DailyAbsenceCorrectionUiTests|FullyQualifiedName~DailyAbsencesViewModelTests' -v:q
```

Final dedicated Infrastructure class: **16 passed, 0 failed, 0 skipped**, 12 seconds. It initially had15pass/1 wrong-phase fixture failure, corrected as above. Final App correction/current-grid selection: **29 passed, 0 failed, 0 skipped**, 4 seconds. Earlier broader App attempts failed4 stale-clock saves, then1 holiday/future-date fixture; no failed run is relabelled a pass.

The wider Application filter FullyQualifiedName~Absence still has **63 passed, 15 failed, 0 skipped**, 78 total. Full errors are in test-results/28-absence-regressions.trx. They span validation/authorization, import/undo and staff/compensation fixtures, so they are not claimed unrelated or all proven clock-only. For example, validation fixtures use2025-2026 while SchoolYearCalendar requires2025/2026; other cases need independent diagnosis. Ticket28 owns that bounded regression work. No correction/whole-feature acceptance is claimed from focused counts while these gates remain open.

No live DB, skip, assertion weakening, analyzer suppression, dependency/schema change, commit/push/PR or compile substitution.
