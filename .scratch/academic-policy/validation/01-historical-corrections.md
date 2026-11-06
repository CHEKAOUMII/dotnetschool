# Historical corrections lane report

## Delivery

Partial, not ready to ship. Ordinary date-derived year checks and one student-row correction route are implemented, but ticket 01 is not complete. The last shared-checkout build failed in the concurrent lane's `FetSectionResolver.cs`; the latest edits and tests could not be verified in that state. Triage `Status` remains unchanged.

## Files changed by this lane

- `dotnet\src\Pencil2.Application\Auth\AcademicWriteGuard.cs`
- `dotnet\src\Pencil2.Application\Auth\StudentCorrectionScope.cs` (new)
- `dotnet\src\Pencil2.Application\Students\StudentCommands.cs`
- `dotnet\src\Pencil2.Application\Teachers\AffiliationService.cs`
- `dotnet\src\Pencil2.Application\Teachers\AssignmentReview.cs`
- `dotnet\src\Pencil2.Infrastructure\Data\ClosedYearBackstop.cs`
- `dotnet\src\Pencil2.Infrastructure\Data\Pencil2DbContext.cs`
- `dotnet\src\Pencil2.Infrastructure\Audit\AuditSaveChangesInterceptor.cs`
- `dotnet\src\Pencil2.Infrastructure\Data\StageRules\EfReferenceDataService.cs`
- `dotnet\src\Pencil2.App\Services\ReferenceDataComposition.cs`
- `dotnet\src\Pencil2.App\Students\StudentEditorViewModel.cs`
- `dotnet\src\Pencil2.App\Students\Views\StudentEditorView.xaml`
- `dotnet\tests\Pencil2.Application.Tests\Auth\CurrentYearWritePolicyTests.cs` (new)
- `dotnet\tests\Pencil2.Infrastructure.Tests\Data\HistoricalCorrectionTests.cs` (new)
- `.scratch\academic-policy\issues\01-historical-corrections.md` and this report.

These are not a list of all dirty files: earlier edits and concurrent work remain present. The baseline was used for comparison only.

## Current contract and entry-point inventory

- `AcademicWriteGuard` validates the year and derives the current year from the injected local-date clock, rather than the selected school year. An ordinary previous/future-year write is refused even when the persisted reopen window is open. Closed years retain `YEAR_CLOSED`; other non-current years return `NON_CURRENT_SCHOOL_YEAR`.
- Existing service consumers include student commands, teacher commands, grades, absences and correspondence, timetable save/reassignment, import pipeline and FET mapping, profile/orientation, and staff attendance/compensation. `StudentCommandService.UpdateStatusBulkAsync` now resolves and checks each existing student's year. Manual/ministry teacher affiliation, assignment review, and grade-teacher resolution now call a year guard. Those new service checks were not tested after editing.
- `ClosedYearBackstop` checks tracked rows with a `SchoolYear`, plus `CoefficientRule`, `ExamCountRule`, and `SubjectWeightRule` through the current and original `RuleSetId`. It does not cover SQL that bypasses EF or contexts deliberately constructed without an installed snapshot accessor.
- `EfReferenceDataService` calls the rule-edit guard for its write/reset operations, checks an explicit cycle against the actor, and fails closed if no guard is injected. Its label catalogs are global rather than annual; this change does not implement historical rule versioning or isolate global label changes.
- The student editor presents a historical-correction button with a warning and mandatory reason. The service and backstop require `YearReopen` plus `StudentsWrite`; bind the ambient scope to actor, cycle, year and student ID; and invalidate it on disposal/cancellation. The save interceptor records the reason, year, actor, cycle, before and after in its transactional audit. A reopened calendar row alone does not grant this scope. Student and teacher records are annual rows, not assumed global person identities.
- `StudentStatusValidator` and `ImportCenterViewModel` directly call `IStudentRepository.UpdateStatusBulkAsync`; EF still supplies a backstop, but these paths bypass the new service-level per-row checks. `SqliteImportTarget`/`ElectronDbImporter` use raw ADO.NET and bypass this EF backstop entirely. No claim is made that their authorization is complete.

## Exact remaining acceptance gaps and risks

1. The exceptional correction route supports only updating one existing student row. There are no equivalent confirmed routes for teacher/affiliation, grade, absence, timetable, rule, import or mapping changes. Student corrections needing creation/restoration of a section or level are rejected because the scope intentionally refuses any other tracked change.
2. The public student correction API takes a reason but no service-verifiable one-shot confirmation proof. The UI confirms before calling it, but a different in-process caller can invoke it directly. The ambient binding is not a robust one-time confirmation/session-generation token and can be inherited by a child execution context while active. Logout and re-login as the same actor, switching away and back, and races during destination activation are not completely invalidated. Build a scoped confirmation object bound to the exact operation, actor/session generation, cycle, year, target and permitted fields, revalidate immediately before commit, consume once, and invalidate on all session/destination changes.
3. Rollover is currently at risk: `StageTransitionService.Apply` checks both `FromYear` and `ToYear`, so a legitimate previous-to-current transition is refused by the new guard. Inspect `IStageTransitionRepository` side effects and design a narrowly scoped, explicitly authorized rollover (including backstop and audit) rather than globally exempting historical source rows.
4. Teacher affiliation and assignment review originally have institution-wide/cross-cycle behavior. The new guard validates actor capability and year but does not independently validate each source and destination cycle; determine and enforce the intended dual-cycle authorization without breaking legitimate cross-cycle moves. New guardless manual constructions now fail closed; existing tests and any non-DI production callers must supply the actual guard.
5. Test explicit confirmation/cancellation, wrong actor/cycle/year, capability changes, session/destination changes, stale/reused scopes, concurrent sessions, audit-failure rollback, unchanged historical/current rows, section side effects, normal current-year writes, historical browse/print, every affected service, and direct bulk/raw SQL paths. Test all three indirect rule types and both sides of ownership changes. The extra wrong-actor/year/reason and date-boundary tests added after the last successful runs remain unexecuted.
6. Historical activation can invoke `RuleProvisioner` and be refused by the backstop. Ticket 03 must implement immutable historical rules/no historical reseeding and coordinate its reference-data changes with this narrow guard.
7. Error-code compatibility and deterministic test clocks need a full pass. The previous closed-year tests failed before `YEAR_CLOSED` was restored for closed historical rows; that adjustment and subsequent edits have not been retested. Test suites hardcoding another date, or constructing newly guarded services without a guard, will require explicit fixed clocks and real policy fixtures rather than permissive test bypasses.

## Cross-lane integration instructions

- Keep all FET/timetable matching, teacher identity, and import matching semantics owned by AGY. `ImportPipeline` already checks `ImportWrite` against the effective year; mapping and timetable write boundaries must additionally use their actual capability and exact target-year/cycle before persistence, and revalidate a future operation-scoped correction proof at commit. A persisted reopen is not that proof. Do not pass `StudentCorrectionScope` to other operations.
- At the two direct student-status call sites (`StudentStatusValidator` and `ImportCenterViewModel`), inject and call `StudentCommandService.UpdateStatusBulkAsync(items, ct)` rather than invoking the repository bulk update directly, and ensure the import's cycle equals the active actor cycle. Preserve existing import transaction, skip/error, and audit behavior; update composition and test coverage in the owning lane.
- For the Electron database import, inspect its restore/migration authorization and write boundaries. Enforce an explicit privileged, audited import/restore policy at `ElectronDbImporter`/`SqliteImportTarget`, including source/destination years and rollback; do not assume the EF interceptor sees raw ADO.NET.
- Use the existing date clock and calendar snapshot in production DI; do not add a second global year selector or a permissive fallback. Calendar lifecycle, normal rollover, and read/print paths need explicit integration tests.

## Validation and guard passes

- Before the last UI and teacher-service edits, `dotnet build .\dotnet\src\Pencil2.App\Pencil2.App.csproj --no-restore -m:1 -v:q` passed, 0 warnings/errors.
- Before subsequent edits, `dotnet test .\dotnet\tests\Pencil2.Infrastructure.Tests\Pencil2.Infrastructure.Tests.csproj --no-restore -m:1 --filter FullyQualifiedName~HistoricalCorrectionTests -v:q` passed 3/3, and `dotnet test .\dotnet\tests\Pencil2.Application.Tests\Pencil2.Application.Tests.csproj --no-restore -m:1 --filter FullyQualifiedName~CurrentYearWritePolicyTests -v:q` passed 4/4.
- `dotnet test .\dotnet\tests\Pencil2.Application.Tests\Pencil2.Application.Tests.csproj --no-restore -m:1 --filter 'FullyQualifiedName~AcademicWriteGuardTests|FullyQualifiedName~StudentCommandServiceClosedYearTests' -v:q` had 10 failures and 12 passes. It ran before the subsequent compatibility adjustment to return `YEAR_CLOSED` for closed non-current years; no claim that this fixes every failure.
- Latest `dotnet build .\dotnet\src\Pencil2.App\Pencil2.App.csproj --no-restore -m:1 -v:q` failed with 13 syntax errors at line 1 of `dotnet\src\Pencil2.Application\ImportCenter\Fet\FetSectionResolver.cs`, whose contents were observed with literal `\n` and escaped quotes. This is the concurrent lane's file; it was not edited here. The orchestrator must rerun the build and targeted suites after that lane settles.
- Applied clean-code-guard and test-guard review to owned changes: tests exercise actual behavior with migrated temporary SQLite and clock boundaries, not framework call counts. Remaining material review findings are the incomplete authority/session contract, rollover and integration gaps above; do not treat this partial implementation as production-ready. No user database, baseline file, package, commit or Git destructive operation was changed by this lane.
