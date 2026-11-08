# Import boundary delivery status

Date: 2026-11-04. Shared working tree; no implementation commit created.

## Implemented metadata scope

- A general `ImportBatch` ledger with a distinct identity, additive migration
  0020, conditional Started-to-terminal completion, and no raw-payload columns.
- `ImportPipeline` owns attempt creation/finalization and compact import audit.
  The terminal outcome joins the data transaction; rollback/cancellation cleanup
  runs after that transaction with a separate bounded token. Cleanup failure
  can leave Started unresolved and does not replace the original error.
- Explicit unchanged grade results can become NoOp. Equal source hashes and
  zero writes alone do not prove NoOp. Existing grade IDs and undo links retain
  their meaning; old history is not backfilled from filename/time/hash guesses.
- Typed metadata history through `ImportBatchHistoryService`, authorized with
  ImportWrite before ledger access. Lists show the caller's own attempts in
  the session school year/cycle, newest first, capped at 100. Own unknown-context
  attempts expose only minimal exact-id results. Raw access/export is absent.

## Verification completed so far

The baseline source snapshot contains a manifest and verified hashes; it is not
a capture of school databases, credentials or every runtime input. See
[baseline inventory](baseline/source-inventory.md).

| Gate | Observed result | Evidence |
| --- | --- | --- |
| Baseline relevant tests | 631 passed | [log](baseline/import-tests.log) |
| Final Release solution build | 0 warnings, 0 errors | [log](wave2-build.log) |
| Debug solution build and probe copy | 0 warnings, 0 errors; probe copied in Debug and Release | [log](wave2-debug-build.log) |
| Full Domain suite | 85 passed | [log](wave2-full-tests.log) |
| Full Application suite | 1,721 passed | [log](wave2-full-tests.log) |
| Ledger/migration/audit SQLCipher subset | 14 passed before wave-2 additions | [log](wave1/ledger-tests-reviewed.log) |
| Infrastructure production build including history reader | 0 warnings, 0 errors | [log](wave2-production-build.log) |
| Full App suite | 870 passed | [log](wave2-full-tests.log) |
| Corrected full Infrastructure suite | 723 passed, 0 failed, 0 skipped | [log](wave2-infrastructure-full-tests.log) |
| Focused new SQLCipher pipeline/crash/history checks | 26 passed before the fourth crash point/collection correction | [log](wave2-infrastructure-focused.log) |

The first full Infrastructure run passed 722/723 with one process-probe timeout
under parallel load. After isolating the crash test collection, the full
Infrastructure rerun passed all 723, including all four process-termination
points. Domain/Application/App were not rerun after this test-only correction:
their full suites already passed. Across these final project runs, 3,399 tests
passed with no remaining failure. See the [integration review](wave2-parent-review.md)
for the initial failure and correction. Fake-unit Application tests establish
orchestration only; the SQLCipher tests establish actual persistence/rollback.

The latest Application run includes a parent correction for authorization
refusals inside both fresh validation and the committer: the ledger records
Rejected with the stable authorization reason while preserving the legacy
returned ImportRollback failure contract. Missing-cycle errors before the data
unit still propagate under their existing contract.

## Verified metadata boundary and remaining acceptance scope

- Four abrupt child-process termination points now pass: before Started commit,
  after Started commit, before data commit after status SaveChanges, and after
  data commit. Reopened SQLCipher state matches the required atomic outcomes.
  The real history scope/order/cap tests also pass in the full Infrastructure run.
- Supported kinds use the common pipeline lifecycle and counted-work mapping.
  The narrow orchestration tests use a synthetic Student-writing committer;
  they do not replace the existing real per-kind suites or prove a GUI end-to-end
  import for every format. Existing suites passed in the full project checks.
- Recovery limit remains explicit:
  no proof of cross-process executor exclusion means Started stays unresolved.
  No automatic interruption marking or replay is implemented.
- Ticket 01's detailed preview/commit/memory/database-size benchmark is still
  outstanding; test-runner duration is not such a benchmark.

## Later milestones and policy

[Ticket 05](../issues/05-raw-data-policy.md) remains needs-info. No retention
duration or raw-read/export role has been selected. Raw capture, persistence,
access, expiry and purge are not implemented or enabled. Typed per-kind input
migration and the NotesCC/FET UI boundary work are also pending. The new metadata
query boundary is registered but has not replaced WPF's legacy recent-audit UI.

Milestone A and the full import-boundary project are not yet declared complete.

Metadata implementation and its executed gates are reviewable. The full
milestone also retains the open benchmark/remaining acceptance scope above.
See the [final source manifest](verified-source-final-manifest.json) for the
hash-verified 1,049-entry source archive used to fix the reviewed source scope.
