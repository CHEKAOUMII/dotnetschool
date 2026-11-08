# Metadata milestone follow-through

Date: 2026-11-04. The first-wave implementations are present, with parent corrections.

## Verified so far

- Baseline: source-scope snapshot, Release build, 631 relevant tests.
- Parent corrected unsupported compact-constructor syntax, made completion
  properties read-only, removed duplicate store invariant checks, fixed test
  analyzer errors and a wrong-kind retry fixture.
- Parent removed the unused unguarded FindBatchAsync pipeline passthrough and
  its delegation-only test; unexpected execution exceptions propagate after
  best-effort failure finalization again.
- Parent required the real batch store in production composition and removed
  the unused absence-audit constructor parameter and obsolete separate audit
  method. Typed absence results now go through the one compact audit entry point.
- Reviewed Release solution build passes with zero warnings/errors; 85 Domain
  tests and 452 relevant Application tests pass. First integrated Infrastructure
  run passed 137 relevant tests, including the new ledger migration/persistence
  tests. Current validation logs are the authority for precise executions.

## Two disjoint follow-through assignments

### Metadata history / Pulse

Own only new application history query contracts/service/DTOs, a new
Infrastructure history reader, new history tests, one registration in
Infrastructure/Data/ServiceCollectionExtensions.cs and application-service
registration in App/Services/AppComposition.cs. Existing writer IImportBatchStore,
ImportBatchCompletion, ImportPipeline, schema/migrations and existing tests are
not yours to change. Resolve actor/year/cycle through current application ports;
call authorization before history data access. Return typed metadata, not domain
entities or audit JSON. Use a separate reader port if necessary; do not grow the
writer interface and break other lanes' test doubles.

Initial scope is own authorized attempts in the active session's data year and
cycle. Unknown-context records must never become globally visible; exact-id
lookup may return only the caller's minimal unknown-context attempt. No raw read
or export is introduced. Do not modify the existing WPF recent-audit history yet;
the query boundary is ticket 04's prerequisite for the later UI migration.

### Real SQLCipher orchestration / DeepSeek

Own only new Infrastructure integration/crash tests, a narrowly scoped new
console crash probe if necessary, and its build reference/copy configuration in
Infrastructure.Tests.csproj. No production edits or existing test rewrites.
Use current real EfUnitOfWork, EfImportBatchStore and EfImportAuditSink with a
real encrypted SQLite file. Test doubles are allowed for deliberate I/O faults;
do not replace transactions with counters and call it rollback evidence.

Verify success, audit/finalization failure, cancellation, retry, absence audit
shape/count and process termination before/after transaction boundaries. Reopen
the database to assert academic rows, audit and terminal batch outcome together.
Actual crash tests must terminate a child process, not the test runner. Keep the
probe deterministic, bounded and invisible to the desktop user; use synthetic
keys/data, no UI or actual application data file. Do not add a no-op worker test
that pretends to pass in the normal suite or weaken an existing assertion.

## Pending parent work and constraints

The parent owns ImportPipeline guard/cleanup review and any small production
fixes revealed by actual integration. No running lane edits those files. Shared
tree: preserve pre-existing changes, no commits/checkouts/dependency changes,
no further delegates, no builds/tests or process termination by implementers.
The parent executes gates once the source wave is settled. Use valid C# and
existing framework versions. Apply clean-code-guard/test-guard, report actual
edits and unrun tests honestly. Raw retention stays inactive pending ticket 05.
