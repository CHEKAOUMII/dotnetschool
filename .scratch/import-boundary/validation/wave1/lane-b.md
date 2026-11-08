# Lane B — general import-batch persistence (ticket 03)

Status: implementation and test authoring complete. Not built or executed in-lane;
the parent owns integration gates in the shared dirty worktree.

## Delivered

### Production

- `dotnet/src/Pencil2.Infrastructure/Data/ImportBatchEntityConfiguration.cs`
  - Maps `Pencil2.Domain.Importing.ImportBatch` to `import_batches`.
  - Metadata-only columns (`actor_user_id`, `kind`, `school_year`, `cycle_code`,
    `source_file_name`, `source_sha256`, `executor_instance_id`, `started_at_utc`,
    `finished_at_utc`, `status`, explicit counters, `count_unit`, `error_code`,
    `grade_batch_id`, `raw_coverage`). No raw payload/locator columns.
  - `status` is an EF concurrency token and is stored as text.
  - Lookup index: `(school_year, cycle_code, started_at_utc)`.
  - No FK to `grade_import_batches`; the existing grade ledger keeps its own
    identity and undo/change links.
- `dotnet/src/Pencil2.Infrastructure/Repositories/EfImportBatchStore.cs`
  - Implements the frozen `IImportBatchStore` contract.
  - `CreateStartedAsync` validates a new Started batch, normalizes the start
    timestamp to the UTC-text millisecond precision, refuses an active ambient
    data unit, and commits through a short `IUnitOfWork` operation.
  - `CompleteAsync` validates a terminal completion (including positive
    `batchId`), loads the tracked row, returns `false` for missing/already-
    terminal rows, and applies the terminal fields only while the stored status
    is still `Started`. The `status` concurrency token makes the save a
    conditional update; a lost race returns `false` and detaches the losing row
    so an ambient unit is not poisoned.
  - Completion joins an active ambient unit; outside one it owns a short
    transaction. A failed completion cannot leave a success marker behind.
  - `FindAsync` is a no-tracking persistence read; no public history API was
    added.
- `dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.Modules.cs`
  - Adds the `ImportBatches` set and registers the configuration.
- `dotnet/src/Pencil2.Infrastructure/Data/ServiceCollectionExtensions.cs`
  - Registers `IImportBatchStore` → `EfImportBatchStore`.
- `dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs`
  - Narrow allowlist entry for `ImportBatch`, documented in the class remarks.
    The attempt row may record a closed year (including a refused attempt) but
    carries no academic data; any academic entity in the same save is still
    checked and refused.
- `dotnet/src/Pencil2.Infrastructure/Migrations/20261104090000_0020_ImportBatches.cs`
  - Additive create-table/index migration; `Down` drops only `import_batches`.
- `dotnet/src/Pencil2.Infrastructure/Migrations/20261104090000_0020_ImportBatches.Designer.cs`
  - Target model for the migration; differs from the snapshot only by the
    generated migration header/class.
- `dotnet/src/Pencil2.Infrastructure/Migrations/Pencil2DbContextModelSnapshot.cs`
  - Added the `ImportBatch` entity block with the concurrency token. Existing
    timetable snapshot changes were preserved.

### Tests

- `dotnet/tests/Pencil2.Infrastructure.Tests/Data/ImportBatchPersistenceTests.cs`
  - Real SQLCipher database created by applying migrations.
  - Started metadata survives context disposal and reopening with the key.
  - Terminal completion persists counters/grade link once; a later completion
    cannot overwrite the first outcome.
  - Missing batch and non-positive ids are refused as specified.
  - Malformed completions (Started/undefined status, default finish, negative
    count, finish before start) leave the row untouched.
  - Malformed Started payloads are refused before persistence.
  - `CreateStartedAsync` refuses an active ambient unit.
  - `CompleteAsync` joins an ambient unit and rolls back with it.
  - A stale writer is rejected by the `status` concurrency token.
  - The closed-year allowlist permits batch metadata while a real academic
    write in the same database is still refused with `YEAR_CLOSED`.
- `dotnet/tests/Pencil2.Infrastructure.Tests/Data/ImportBatchesMigrationTests.cs`
  - Migrates a SQLCipher database to `0019`, seeds a grade batch/change/grade
    and audit row, then upgrades to `0020`.
  - Verifies the exact metadata-only column set and index columns.
  - Verifies old grade ids, counts, undo timestamp, change links, grade link and
    audit readability are unchanged.
  - Rolls back to `0019` and verifies the new table is gone while the grade
    ledger, change, grade and manual audit rows remain.

## Contract notes

- Frozen API used as-is: `Pencil2.Domain.Importing.ImportBatch` /
  `ImportBatchStatus`, `Pencil2.Application.ImportCenter.ImportBatchCompletion`
  and `IImportBatchStore`.
- Lane A contracts landed while this lane was in progress. The tests were
  reconciled with the now-present `ImportBatchCompletion` invariants: the
  persistence helper uses a valid `Partial` completion (committed + skipped),
  and malformed-completion cases assert through the record constructor.
- Pre-existing Lane C and user changes in the shared worktree were preserved.
  No Lane A or Lane C files were edited.

## Commands actually run

- Read `AGENTS.md`, domain/issue-tracker guidance, `GLOSSARY.md`, relevant ADRs,
  the spec/plan, `implementation-contract.md`, tickets 02–04, and existing
  repository/migration/test patterns.
- `rg`/`git status`/`Get-ChildItem` searches to verify ownership, migration
  ordering, and pre-existing changes.
- `Compare-Object` between the new designer and the model snapshot; the only
  differences are the generated migration header/class lines.
- Clean-code and test-guard review passes. Fixed findings: missing migration
  model concurrency token, wrong expected index-column order, duplicated test
  cleanup, and reconciliation with Lane A's completion-record invariants.
- Line-ending normalization of the new files to the repository's CRLF policy
  (`.editorconfig`).
- **No `dotnet build` and no `dotnet test` were run.** The lane was explicitly
  asked not to run integration gates, and the shared worktree contains
  concurrent lane changes. Compilation/test execution is deferred to the
  parent.

## Limitations / follow-ups

- The original lane tests covered a stale tracked writer and sequential
  duplicate completion. Parent review subsequently added
  `ConcurrentStoresCanFinalizeAnAttemptOnlyOnce` using two real store instances
  and concurrent tasks; its runtime result is still pending the parent gate.
- The migration and target model were hand-written (no EF scaffold run because
  the worktree was not build-clean). They should be confirmed by the parent's
  migration/build gate.
- No raw-evidence table, retention policy, or UI history surface is introduced;
  those remain out of scope for this ticket/wave.

## Parent review follow-up

- Read the completed delegated report and inspected store, mapping, migration,
  snapshot and SQLCipher test source. No delegated test-pass claim was accepted.
- Tightened Started validation: counters must be zero and executor identity must
  contain non-whitespace text. Added those scenarios to the existing persistence
  invariant test and added the independent-store completion race above.
- Scoped whitespace verification passed. Compilation, model parity, migration
  execution, actual race outcome and regression gates remain pending the
  shared-wave integration. Preserve the distinction between authored tests and
  executed verification.
