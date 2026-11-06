# Ticket 11 partial validation

## Status

**Partial; not ready for parent integration or acceptance.** No historical
rule correction route, warning dialog, exact effect adapter, or guard hook patch
was implemented. Historical rule writes remain rejected by the existing guards.
Do not treat the current-year safeguards below as confirmation-bound historical
correction or as completion of ticket 11. Ticket 03 remains partial for
document issuance evidence and package metadata.

## Changes

- `dotnet\src\Pencil2.Infrastructure\Data\StageRules\EfReferenceDataService.cs`:
  the six existing upsert/reset methods compare the active header ID and revision
  inside the publication transaction to the header initially read by that
  method. A mismatch throws `BusinessRuleException` with
  `StageRuleErrorCodes.InvalidRuleVersion` before creating a draft. The three
  mutable upsert inputs capture numeric values before the first asynchronous
  operation; keys were already normalized before the first await. The ordinary
  current-year API signatures are unchanged.
- `dotnet\tests\Pencil2.Infrastructure.Tests\StageRules\ReferenceDataServiceTests.cs`:
  migrated, encrypted temporary SQLite tests use a transaction-start barrier to
  exercise six stale publication cases and three mutable-input cases.
- `.scratch\academic-policy\issues\11-historical-rule-corrections.md` and this
  report record the partial result.

## Verification

Before adding the new tests, the reference-data regression filter passed
**20/20** on the shared tree:

```powershell
dotnet test dotnet\tests\Pencil2.Infrastructure.Tests\Pencil2.Infrastructure.Tests.csproj -c Release --no-restore -m:1 --filter 'FullyQualifiedName~StageRules.ReferenceDataServiceTests' --logger 'console;verbosity=minimal'
```

After adding the new tests, this focused filter passed **9/9**:

```powershell
dotnet test dotnet\tests\Pencil2.Infrastructure.Tests\Pencil2.Infrastructure.Tests.csproj -c Release --no-restore -m:1 --filter 'FullyQualifiedName~ConcurrentPublicationRejectsStaleEditOrResetWithoutAnotherRevision|FullyQualifiedName~MutatingCallerEditDuringPublicationDoesNotChangeCapturedValues' --logger 'console;verbosity=minimal'
```

The full normal gate was not rerun. These tests do not exercise a historical
confirmation, guard hooks, the historical EF backstop, or the UI.

## Remaining work and integration

Implement an immutable, pre-dialog request that includes exact operation, key,
old/new values, memo and expected source ID/revision; a real service boundary
must recompute its digest and match `ConfirmedCorrection.Current` before calling
the six routes. Its in-transaction source check must compare against that
pre-dialog expectation, not merely the method's own initial read.

Implement the warning/reason confirmation for both save and reset in
`StageRulesViewModel` and wire it to real application and infrastructure
services. A rule-specific effect policy must bind the actual source and
successor, clone contents, reviewed row mutation, change log, and affected
assignment rebinds without permitting other changes. Apply narrowly scoped
`AcademicWriteGuard.cs` and `ClosedYearBackstop.cs` hooks only after the teacher
lane settles. `validation\11-guard-hooks.patch` is **not provided**: without a
completed, tested effect adapter an exact safe patch cannot be specified.
Preserve the current fail-closed behavior until those pieces and their
migrated-SQLite, session, UI, rollback, and audit tests are integrated.
