# Pencil2 clean-code remediation plan

**Reviewed 12 December 2026 · Implemented locally · Release checks pending**

The changes protect attendance totals, student movement history, and import results across desktop sessions. The implementation covers findings 1–9 and the three cleanup items. Unchecked items below identify remaining verification or rollout work.

Use the [domain glossary](../../GLOSSARY.md), [import boundary](../adr/0001-import-boundary-and-raw-row-provenance.md), [import lifecycle addendum](../adr/0002-import-attempt-lifecycle-and-raw-retention.md), and [PostgreSQL architecture](../adr/0003-postgresql-and-central-server.md) as references.

## Delivery order

| Phase | Review findings | Completion criterion |
| --- | --- | --- |
| 1. Protect academic records | 1, 4 | Concurrent saves preserve untouched totals. Older movements preserve later roster changes. |
| 2. Make import recovery reliable | 3, 2, 5 | Only the current executor can commit. Retrying the same operation recovers its original outcome. |
| 3. Correct import reports | 7 | On-screen, copied, and exported results agree with the commit. |
| 4. Simplify ownership | 9, 6, 8 | Existing workflow tests pass after each extraction. |
| 5. Finish minor cleanup | Three nits | Comments, localized messages, and teacher labels match actual behavior. |

Keep each fix and its regression tests together. Submit behavior-preserving refactors separately. Phases 1 and 2 can proceed independently. Verify both before releasing the affected workflows. Phase 3 can use simulated commit responses while phase 2 is underway.

## Phase 1 — Protect academic records

### 1. Prevent lost updates during monthly absence imports

Start in [AbsencesCommitter](../../dotnet/src/Pencil2.Application/ImportCenter/Absences/AbsencesCommitter.cs), [AbsenceService](../../dotnet/src/Pencil2.Application/Absences/AbsenceService.cs), and [EfAbsenceRepository](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfAbsenceRepository.cs).

- [x] Reproduce the race with two PostgreSQL sessions and a synchronization barrier. Start with four hours. Import a changed day count with blank hours while another session adds two hours.
- [x] Derive the affected student, data school year, and canonical month keys from the staged input. Acquire the same ordered transaction locks used by daily saves before reading totals for final validation and blank-cell resolution. Keep preview reads independent.
- [x] Resolve omitted values from the locked rows. Preserve the distinction between an explicit zero, one blank cell, and a fully blank entry. Keep validation and persistence in the same transaction.
- [x] Test both writer orders, overlapping batches in reverse input order, and rollback. Assert that the final total is six hours, the imported day count survives, and unrelated months remain unchanged.

### 4. Apply student movements in chronological order

Compare [StudentCommands](../../dotnet/src/Pencil2.Application/Students/StudentCommands.cs), [transfer linking](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentTransferStore.cs), and [movement corrections](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentMovementCorrectionStore.cs).

- [x] Record a November arrival followed by an October departure. Verify that both events remain in history and that the student stays active. Repeat with two internal section moves entered out of order.
- [x] Define one ordering rule for manual entry, transfer linking, and corrections. For movements on the same date, the higher movement ID wins, matching the correction workflow. Both arrival and departure orders are covered.
- [x] Serialize competing writes for the same student record. Evaluate status and section effects separately so an unrelated later event cannot suppress a valid change. Keep the movement and its roster effects atomic.
- [x] Cover first movement, older entry, same-day tie, newer entry, concurrent entry, and rollback. Verify isolation by data school year and education cycle.

## Phase 2 — Make import recovery reliable

### 3. Enforce lease ownership through commit

Work in [ServerImportCenterService](../../dotnet/src/Pencil2.Server/Imports/ServerImportCenterService.cs) and [ImportLeaseManager](../../dotnet/src/Pencil2.Server/Imports/ImportLeaseManager.cs).

- [x] Reproduce expiry with a controlled clock. Pause a worker before completion, let recovery fence its lease, and resume the original worker.
- [x] Renew the server-owned lease during active work. Stop renewal on every exit. Coordinate renewal and finalization so they cannot wait on each other.
- [x] Use `VerifyAndLockFencingTokenInTransactionAsync` on the active data connection and transaction before terminal success. Hold the fence lock through commit. Preserve the separate cleanup path after a confirmed rollback.
- [x] Prove that a long-running healthy import succeeds, a fenced worker cannot commit, and recovery cannot replace committed success with `Interrupted`. Leave ambiguous outcomes unresolved until durable evidence is available.

### 2. Persist the replay response atomically for every import kind

Follow the [grade rollback test](../../dotnet/tests/Pencil2.Server.Tests/ImportCenterEndpointsTests.cs) and the transaction callback in [ImportPipeline](../../dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs).

- [x] Exercise both commit routes in [ImportCenterEndpoints](../../dotnet/src/Pencil2.Server/Endpoints/ImportCenterEndpoints.cs). Verify how each route claims the operation and supplies the outcome writer.
- [x] Extend transactional outcome recording beyond grades. Capture the full response, including departed-student decisions for roster imports, from the same transaction as domain writes, audit, and terminal attempt status.
- [x] Keep staged-file cleanup after commit. A cleanup failure must leave the recorded response available. Preserve the operation ID and the same started attempt across confirmed PostgreSQL transaction retries.
- [x] Inject an outcome-store failure before commit and a lost response after commit. The first must roll back the data. The second must return the original response on retry with one mutation and one committed audit event. Cover every supported kind, partial results, and no-op results where supported.

### 5. Preserve desktop retry identity

Update [ImportCenterViewModel](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs) and [PilotMassarRosterPreviewViewModel](../../dotnet/src/Pencil2.App/ImportCenter/PilotMassarRosterPreviewViewModel.cs). Reuse the classification rules in [PilotIdempotentOperationRunner](../../dotnet/src/Pencil2.App/Services/PilotIdempotentOperationRunner.cs).

- [x] Simulate a timeout, then HTTP 409 with `OPERATION_IN_FLIGHT`, then a successful replay. Assert the same operation ID, upload ID, stage token, confirmation flags, and destination on each request.
- [x] Retain pending state for an unchanged retryable request. Distinguish an in-flight operation from a payload mismatch. Clear pending state on a definitive outcome or explicit abandonment. Never reuse the ID for changed input or another session.
- [x] Show an unresolved state while the server outcome is unknown. Verify that neither desktop entry point starts a second import automatically.

## Phase 3 — Correct import reports

### 7. Report the actual committed result

- [x] In [StudentsCommitter](../../dotnet/src/Pencil2.Application/ImportCenter/StudentsCommitter.cs), identify a persistence-time rejection that can follow a clean preview. Use it as a fixture for [ImportDialogTests](../../dotnet/tests/Pencil2.App.Tests/ImportCenter/ImportDialogTests.cs).
- [x] Make the final result authoritative for committed counts, skipped counts, and rejections. Retain applicable preview warnings separately. Avoid counting preview rejections twice.
- [x] Use the same report data for the dialog, clipboard, CSV, and command availability. Verify a clean preview followed by partial success, zero saved rows, full success, and reset to a new file.

## Phase 4 — Simplify ownership

Capture current behavior before extraction. Keep public commands, bindings, HTTP contracts, and transaction boundaries stable.

- [x] **9. Server orchestration.** Separate staged-input preparation, transactional execution, and post-commit cleanup in `ServerImportCenterService.CommitAsync`. Give each resource one owner. Rerun the failure and replay tests after each extraction.
- [x] **6. Desktop orchestration.** Extract report generation first, then remote commit coordination and access-code handoff from `ImportCenterViewModel`. Move dependencies with their consumers. Preserve cancellation, screen disposal, and single-use handoff behavior.
- [x] **8. Import availability.** Share the supported-page, allowed-page, and import-write decision across the affected headers. Refresh visibility and command availability together on session changes. Preserve the roster-preview fallback and the separate page-only rule for local access-code loading.

## Phase 5 — Minor cleanup

- [x] Update the SQLite-specific locking comment in `AbsenceService` to explain the PostgreSQL lock ordering verified in phase 1.
- [x] Move new import completion messages from [the dialog view model](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.RosterPreview.cs) into the existing Arabic and French resources. Check placeholders and counts in both languages.
- [x] Simplify [teacher label selection](../../dotnet/src/Pencil2.App/Teachers/TeacherDirectoryConverters.cs). Test teaching and administrative roles with either, both, or neither label populated.

## Implementation review

The review used an isolated PostgreSQL 19 instance with synthetic data and required mode enabled. Desktop server mode stayed enabled. No production requests or deployments were made.

| Finding | Evidence from the working tree |
| --- | --- |
| 1 · Attendance | `DailySaveFirstThenImportResolvesBlankHoursFromLockedTotals` and `ImportFirstThenDailySaveKeepsImportedDaysAndBothHours` passed on PostgreSQL, as did reverse-order locking and rollback. The pipeline takes locks before fresh validation. Direct commits also lock before reading omitted values. |
| 4 · Movements | `ConcurrentOlderDepartureAndNewerArrivalBothRecordAndKeepStudentActiveOnPostgreSql` passed. Same-day tests cover both directions. Transfer linking locks the matching IDs in order before loading the roster in one query. |
| 3 · Leases | `ImportFenceStaysLockedUntilCommitAndRejectsAnExpiredWorker` verified the lock from a second PostgreSQL connection. `LeasedBatchStoreRenewsLeaseDuringLongExecutionAndCompletesInTransaction` and `ACommittedSuccessIsNotOverwrittenWhenInterruptionLoses` passed. |
| 2 · Replay | `ReplayWriterReceivesEachOutcomeAndItsFailureAbortsCommit` exercised all eight kinds with full, partial and unchanged results at the pipeline boundary. HTTP tests covered both commit routes and all eight kinds. Grades and Massar students used workbooks. `StagedImportRollsBackOnOutcomeFailureAndReplaysExactlyOnce` used synthetic staged rows for the other six kinds and checked the database before failure, after rollback and after replay. |
| 5 · Retries | `PilotMassarRosterPreviewReusesOperationIdAcrossTimeoutInFlightAndReplay` and `ImportCenterPilotCommitReusesOperationIdAcrossTimeoutInFlightAndReportsActualRejects` passed. Both screens display a localized warning until the outcome is known. |
| 7 · Reports | `CleanPreviewFollowedByCommitReject_ExportAndRejectListUseActualResult` and `CommitDropsPreviewRejectionsThatNoLongerApply` passed. Final counts and rejections come from the committed result. Preview warnings stay separate. |
| 6, 8, 9 · Ownership | Report generation, pending operation identity and single-use handoff state have separate owners. The server prepares, commits and cleans up in separate steps. `ImportHeaderRefreshesCommandsUntilPageDisposal` checks session changes and disposal. |

### Automated checks

The Debug solution built with warnings treated as errors. The complete domain (292), application (2,703), server (148) and migrator (30) suites passed. The PostgreSQL infrastructure selection passed 74 tests. The focused desktop run passed 271 tests, including both server versions in the navigation test. Its expected page order now matches the existing sidebar. The canonical Debug desktop was rebuilt with server mode enabled. The full desktop and infrastructure suites and a live desktop smoke test remain release checks.

## Verification and rollout

Run the relevant tests after each change and the full suite before release. Use the [PostgreSQL 19 acceptance fixture](../../dotnet/tests/Pencil2.Server.Tests/Phase2PostgreSqlAcceptanceTests.cs) with synthetic data on an isolated test instance. It creates and drops disposable databases. Supply `PENCIL2_TEST_POSTGRES19_CS` and `PENCIL2_TEST_POSTGRES_CS` through the test environment. Keep production credentials out of the test process.

From the repository root in a dedicated PowerShell session, run each command only after the previous one succeeds.

```powershell
Set-Location dotnet
$env:PENCIL2_REQUIRE_POSTGRES_TESTS = '1'
dotnet build Pencil2.sln -c Debug -warnaserror
dotnet test Pencil2.sln -c Debug --no-build
dotnet build src/Pencil2.App/Pencil2.App.csproj -c Debug
```

- [x] Record the regression test names and results for findings 1–5 and 7. Confirm the PostgreSQL scenarios ran. SQLite-only test results cannot establish multi-session correctness.
- [x] Keep `ServerPilot.Enabled = true` and rebuild the canonical Debug app used by the desktop shortcut.
- [ ] Run the full solution test suite. Smoke-test both import entry points and a session school year switch against an isolated server.
- [ ] For backend or shared-project changes, rebuild and redeploy `Pencil2.Server` at `https://nibras.flashhub.net/` during the approved rollout. Verify server compatibility before distributing the desktop changes.
- [ ] If verification fails, pause rollout and retain the last compatible builds. Reconcile any uncertain import against its durable operation outcome before considering another attempt.
