# Ticket 08 validation

## Status

The six existing custom upsert/reset paths, official seed successor, and EF
published-row protection are implemented. The final normal combined-tree test
run is blocked by a concurrent test compile error; rerun it after that lane
settles. Ticket 03 remains partial: historical correction adapters, issuance,
and output evidence are not delivered here.

## Touched files

- `dotnet\src\Pencil2.Infrastructure\Data\StageRules\RuleRevisionPublisher.cs`
  and `PublishedRuleRowGuard.cs` (new).
- `dotnet\src\Pencil2.Infrastructure\Data\StageRules\EfReferenceDataService.cs`
  and `RuleProvisioner.cs`.
- `dotnet\src\Pencil2.Infrastructure\Data\Pencil2DbContext.cs`.
- `dotnet\tests\Pencil2.Infrastructure.Tests\StageRules\ReferenceDataServiceTests.cs`,
  `RuleProvisionerTests.cs`, `ReferenceDataEndToEndTests.cs`, and
  `EfStageRuleSetStoreTests.cs`.
- `dotnet\tests\Pencil2.Infrastructure.Tests\Data\HistoricalCorrectionTests.cs`:
  fixture headers are populated as drafts, preserving the existing backstop tests.
- `.scratch\academic-policy\issues\08-atomic-rule-successors.md` and this report.

## Publisher and guard contract

The publisher allocates the next revision including soft-deleted headers, writes
a draft, copies all three rule tables including tombstones and original row
timestamps, and publishes by closing the previous header and rebinding its
year-cycle assignments in the same transaction. An existing transaction uses a
savepoint. Failure rolls back and restores the change tracker, including pending
temporary keys. First seed creation uses the same draft-to-active sequence.
Seed changes preserve custom rows, explicitly tombstone retired official rows,
and continue to skip unmanaged imported sets.

Editors validate and authorize before cloning, change only the draft, and
record exact-key old/new row values and source, reason, and memo against the
successor. Identical edits and missing resets do not publish. The EF guard
rejects changes, deletions, or additions to persisted active/closed rule rows,
including reassignment from a published owner, and prevents reopening a
published header as draft. New aggregate construction and persisted drafts are
allowed; year and capability guards remain enabled. The existing explicit
legacy importer uses its separate ADO.NET boundary.

No schema, migration, snapshot, UI, or by-ID store API was added; the latter has
no current caller in the bounded task. A later historical evidence consumer
still needs its own revision read.

## Verification

Normal combined-tree command:

```powershell
dotnet test dotnet\tests\Pencil2.Infrastructure.Tests\Pencil2.Infrastructure.Tests.csproj -c Release --no-restore -m:1 --filter 'FullyQualifiedName~StageRules|FullyQualifiedName~HistoricalCorrectionTests|FullyQualifiedName~ElectronImportEndToEndTests|FullyQualifiedName~LegacyEdgeCaseImportTests' --logger 'console;verbosity=minimal'
```

It passed **85/85** before the final savepoint-cleanup and `SaveChanges(bool)`
guard-overload changes. The fixed-clock migrated-SQLite tests cover successor
edits, resets and seed bumps; unchanged prior rows and custom values; audit,
no-op, tombstone, rollback, retry, and direct published-row protection; plus
legacy importer and year backstop regressions.

The focused retry test passed **2/2** after adding pending tracked additions
and restoring their temporary keys:

```powershell
dotnet test dotnet\tests\Pencil2.Infrastructure.Tests\Pencil2.Infrastructure.Tests.csproj -c Release --no-restore -m:1 --filter 'FullyQualifiedName~FailedSeedSuccessorRollsBackAndSameContextCanRetry' --logger 'console;verbosity=minimal'
```

Two later combined-tree attempts failed before tests ran: CS1729 in
`dotnet\src\Pencil2.Application\ImportCenter\Fet\FetSectionMappingService.cs`
line 490, `FetSectionItem` has no constructor taking 10 arguments. A subsequent
attempt progressed past that error but failed on CA1822 in the concurrently
added `dotnet\tests\Pencil2.Infrastructure.Tests\Data\TeacherCorrectionTests.cs`
line 238 (`Fields` can be static). Both are outside this task. The savepoint-release change and added
explicit `SaveChanges(bool)`/`SaveChangesAsync(bool, ...)` coverage therefore
still require the final normal test rerun. No source override was used.

`git diff --check` on the tracked owned files reported no whitespace errors.
