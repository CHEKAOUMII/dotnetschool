# Ticket 11: historical rule correction backend

The six coefficient, exam-count and weight edit/reset routes are connected to the
parent's captured request and warning dialog. Production registration resolves one
`EfReferenceDataService` as both `IReferenceDataService` and
`IRuleCorrectionService`, and resolves `HistoricalRuleEditor`.

The service checks the confirmed operation, actor, capabilities, cycle and reason,
then verifies the captured active rule-set ID and revision inside the ambient unit
of work before dispatch. A rule-specific scope validates the source close, successor
header, unchanged clones, exact reviewed target, assignment rebindings, change log
and its audit entry. The existing published-row guard stays enabled. The enclosing
savepoint restores the tracker and rolls back an incomplete publication even when
the caller already owns a unit of work. No-op edits do not create a successor.

The change log and generic audit entry contain the confirmed reason and memo in the
same transaction as the publication. Other-cycle rows are cloned unchanged; captured
assignments for the shared source move to the successor. Historical preview does not
provision rules. This is the bounded rule-editor path, not authorization for unrelated
historical operations or the rest of ticket 03.

## Files changed in this implementation

- `dotnet\src\Pencil2.Infrastructure\Data\StageRules\EfReferenceDataService.Correction.cs`
- `dotnet\src\Pencil2.Infrastructure\Data\StageRules\RuleCorrectionPlan.cs`
- `dotnet\src\Pencil2.Infrastructure\Data\StageRules\EfReferenceDataService.cs`
- `dotnet\src\Pencil2.Infrastructure\Data\StageRules\RuleRevisionPublisher.cs`
- `dotnet\src\Pencil2.Application\Auth\AcademicWriteGuard.cs`
- `dotnet\src\Pencil2.Infrastructure\Data\ClosedYearBackstop.cs`
- `dotnet\src\Pencil2.Infrastructure\Audit\AuditSaveChangesInterceptor.cs`
- `dotnet\src\Pencil2.App\Services\ReferenceDataComposition.cs`
- `dotnet\tests\Pencil2.Infrastructure.Tests\StageRules\HistoricalRuleCorrectionTests.cs`
- `dotnet\tests\Pencil2.App.Tests\StageRules\HistoricalRuleCorrectionUiTests.cs`
- `.scratch\academic-policy\issues\11-historical-rule-corrections.md`

The parent's `RuleCorrection.cs`, `HistoricalRuleEditor.cs`, and StageRules
view-model/view changes are dependencies of this implementation. The shared
worktree includes changes from other lanes and earlier tickets; the list above
does not imply ownership of their entire diffs.

## Validation

Normal Release commands, without source substitutions or skipped tests:

```text
dotnet test .\dotnet\tests\Pencil2.Infrastructure.Tests\Pencil2.Infrastructure.Tests.csproj -c Release --no-restore -m:1 --filter 'FullyQualifiedName~HistoricalRuleCorrectionTests' --logger 'console;verbosity=minimal'
24 passed, 0 failed, 0 skipped

dotnet test .\dotnet\tests\Pencil2.Infrastructure.Tests\Pencil2.Infrastructure.Tests.csproj -c Release --no-restore --no-build -m:1 --filter 'FullyQualifiedName~StageRules|FullyQualifiedName~HistoricalCorrectionTests|FullyQualifiedName~ElectronImportEndToEndTests|FullyQualifiedName~LegacyEdgeCaseImportTests|FullyQualifiedName~TeacherCorrectionTests|FullyQualifiedName~TeacherPersistenceTests' --logger 'console;verbosity=minimal'
144 passed, 0 failed, 0 skipped

dotnet test .\dotnet\tests\Pencil2.App.Tests\Pencil2.App.Tests.csproj -c Release --no-restore -m:1 --filter 'FullyQualifiedName~HistoricalRuleCorrectionUiTests|FullyQualifiedName~StageRules|FullyQualifiedName~TeacherCorrectionUiTests|FullyQualifiedName~TeacherDetailEditTests|FullyQualifiedName~StudentCorrectionUiTests' --logger 'console;verbosity=minimal'
63 passed, 0 failed, 0 skipped

dotnet test .\dotnet\tests\Pencil2.Application.Tests\Pencil2.Application.Tests.csproj -c Release --no-restore --no-build -m:1 --filter 'FullyQualifiedName~AcademicWriteGuardTests|FullyQualifiedName~CurrentYearWritePolicyTests|FullyQualifiedName~TeacherServiceClosedYearTests|FullyQualifiedName~StudentCommandServiceClosedYearTests' --logger 'console;verbosity=minimal'
35 passed, 0 failed, 0 skipped

dotnet test .\dotnet\tests\Pencil2.Infrastructure.Tests\Pencil2.Infrastructure.Tests.csproj -c Release --no-restore --no-build -m:1 --filter 'FullyQualifiedName~AuditIdentityTests|FullyQualifiedName~GradeAuditAndUniquenessTests|FullyQualifiedName~IdentityAuditTests' --logger 'console;verbosity=minimal'
15 passed, 0 failed, 0 skipped
```

The infrastructure tests use migrated temporary SQLite databases and fixed clocks.
They cover all six operations, original rows and cross-cycle clones, assignment
rebinding, exact old/new change-log values and audit, ordinary-write refusal, stale
or changed requests, one-shot scopes, invalidated sessions, cancellation,
unrelated effects, rollback and same-context retry. The App tests use the real
production registrations, migrated temporary persistence and a dialog test double
for confirmation, cancellation, blank reason, destination change, stale review,
captured values, reset and read-only preview.

One overlapping build hit `MSB3027`/`MSB3021` because the infrastructure test's
`testhost` held its output; the focused test was rerun successfully after it released
the files.

When a caller supplies an outer unit of work, it must keep the confirmed execution
scope active through that unit's commit if it needs the final session-validity
check at commit. Session changes are not locked against a race after the final check.
The parent owns final whole-solution gates and integration with concurrent lanes.

## Parent review follow-up

The parent reviewed the service, exact publication plan, DI registration and actual UI, and reran the normal Release App filter in this report: **63 passed, 0 failed/skipped**.

The outer-transaction caveat above was then enforced in code rather than left to caller discipline. Pencil2DbContext now retains the confirmation objects associated with successful saves; EfUnitOfWork and owned rule-publication transactions revalidate them before commit even after the ambient confirmation has ended. A rule savepoint rollback restores both the change tracker and the prior confirmation set. Thus a caller that ends a successful confirmation before an external unit commits gets a refusal and rollback, not a silent save without the final check. The nested retry regression keeps its one-shot confirmation around the full transaction and still proves tracker/savepoint recovery.

Parent added the real regression `OuterCommitRejectsCorrectionWhoseConfirmationAlreadyEnded` and ran the normal Release Infrastructure selection HistoricalRuleCorrectionTests|HistoricalCorrectionTests|TeacherCorrectionTests|FailedSeedSuccessorRollsBackAndSameContextCanRetry: **77 passed, 0 failed/skipped**. No source substitutions, analyzer suppression or weakened authorization assertions were used. This does not claim a lock preventing session mutation after the commit validity check has completed.
