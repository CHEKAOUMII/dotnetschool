# Wave 2 — real SQLCipher import-batch pipeline and crash coverage

This is the implementer's handoff record. Parent corrections and executed gates
are recorded separately in [the integration review](wave2-parent-review.md).

Status: test authoring complete. **Not built or executed in-lane.** The parent owns
every build, test, and process gate in the shared dirty worktree. No build, test,
probe launch, or process termination was performed by this lane.

Scope: only the SQLCipher integration/crash assignment in
[wave2-contract.md](wave2-contract.md). No production code, pipeline code, old
test, solution file, migration, snapshot, dependency version, raw-retention
policy, or Pulse-owned history contract/service/reader/test was edited. Raw
retention stays inactive; ticket 05 is still needs-info.

## Delivered files

New:

- `dotnet/tests/Pencil2.Infrastructure.Tests/ImportCenter/ImportBatchTestDatabase.cs`
- `dotnet/tests/Pencil2.Infrastructure.Tests/ImportCenter/ImportBatchPipelineIntegrationTests.cs`
- `dotnet/tests/Pencil2.Infrastructure.Tests/ImportCenter/ImportBatchCrashTests.cs`
- `dotnet/tools/ImportBatchCrashProbe/ImportBatchCrashProbe.csproj`
- `dotnet/tools/ImportBatchCrashProbe/Program.cs`

Modified (one file, test-only integration):

- `dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj` —
  adds a `ProjectReference` to the probe with `ReferenceOutputAssembly="false"`
  and a `CopyImportBatchCrashProbe` target (`AfterTargets="Build"`) that copies
  the probe output into `$(OutDir)ImportBatchCrashProbe`. The probe is not added
  to the solution and is not referenced by any production project.

## Harness

`ImportBatchTestDatabase` creates, per test:

- a fresh temporary directory and a random 32-byte SQLCipher key;
- a real `Pencil2DbContextFactory` with `encryptionEnabled: true`;
- a real migration run (`Database.MigrateAsync`) over the encrypted file;
- the real `AmbientDbScope`, `EfUnitOfWork`, `EfImportBatchStore`, and
  `EfImportAuditSink`, sharing that factory/scope;
- cleanup that clears the SQLite pool for the exact path, deletes
  `school.db`, `-wal`, `-shm`, `-journal`, then best-effort deletes the
  directory.

Each test owns its database; there is no shared fixture and no in-memory
provider. A test can reopen the file after a rollback or after a terminated
child process.

## Integration scenarios

All tests use the real `ImportPipeline` with `RegisterStageForTesting` (the
existing view-model test hook), a test committer that writes a real `Student`
through the ambient unit, and the real batch/audit components. Only the
validator, the committer, the guard, and three deliberately failing I/O
decorators are test doubles. No counter-simulated rollback exists.

| Test | Failure point | Durable assertion after `CommitAsync` |
| --- | --- | --- |
| `SuccessfulCommitPersistsStudentAuditAndSucceededBatchTogether` | none | `Student` row with bound year/cycle; exactly one `Imported` audit (`ImportRun` / `MassarStudents`) whose JSON carries `importBatchId`, `committedRows: 1`, `saveState: "FullySaved"`; batch `Succeeded`, `student` count unit, counts 1/0/0, actor/kind/year/cycle/source/executor/raw marker populated |
| `AuditFailureAfterRealInsertRollsBackStudentAndAuditAndFinalizesFailed` | audit sink inserts the real event, then throws | `InvalidOperationException`; 0 students, 0 audit rows; batch `Failed` / `DATABASE_ERROR`, no committed count |
| `CompletionRefusalLeavesTheStartedBatchInPlaceAfterRollback` | store refuses every completion (including cleanup) | 0 students, 0 audit rows; batch remains `Started` with no finish time and no error code |
| `CompletionRefusalInsideTheUnitFinalizesFailedOutsideIt` | store refuses only while an ambient unit is active | 0 students, 0 audit rows; cleanup outside the rolled-back unit writes `Failed` / `DATABASE_ERROR` |
| `ThrowAfterRealCompletionRollsBackDataAndFinalizesFailed` | store performs the real completion inside the unit, then throws | 0 students, 0 audit rows; the unit rollback discards the success marker; cleanup writes `Failed` / `DATABASE_ERROR` |
| `CancellationAfterDataWriteRollsBackAndFinalizesCancelled` | committer cancels after its real `SaveChanges` | `OperationCanceledException`; 0 students, 0 audit rows; batch `Cancelled`, no error code, finish time set |
| `FreshValidationRefusalRejectsWithoutCommitting` | fresh validation returns `CanCommit: false` with a reject | failure code `FRESH_REFUSAL`; batch `Rejected`, committed 0, rejected 1 (one-row stage), no finish-less row, 0 students/audit |
| `GuardRefusalRejectsAndRetrySucceedsWithFreshBatch` | academic guard refuses the year | first batch `Rejected` / year-closed, 0 counts, no data/audit; retry after reopening the guard produces a **different** batch id and the full success state |
| `CommitterFailureAfterWriteRejectsAndRetrySucceeds` | committer writes a real `Student`, then throws `ImportCommitException` on attempt 1 | first batch `Rejected` / stable code, 0 students/audit; retry produces a new batch id and the full success state |
| `GradeAndGeneralIdsStaySeparateInAuditAndBatch` | none (grades kind) | committer ledger id 77 is distinct from the general `ImportBatchId`; batch stores `GradeBatchId = 77`, `grade_cell`; audit is `Grade` / `"77"` with JSON `batchId: 77` and a separate `importBatchId` |
| `AbsenceCommitWritesOneTypedSummaryAuditEvent` | none (absence summary) | one `Absence` / `Absences` audit event with typed JSON (`kind`, `layout`, `section`, `applied`, `cleared`, `skipped`, `committedRows`, `importBatchId`); no obsolete separate absence-sink method is called or required |

The success path asserts exactly **one `Imported` event**, not one total audit
row: the real `AuditSaveChangesInterceptor` also writes a `Created` audit for the
test `Student`. Filtering by `AuditAction.Imported` is deliberate.

## Crash scenarios

The hidden probe (`dotnet/tools/ImportBatchCrashProbe`) runs the real pipeline,
real unit of work, real batch store, real audit sink, and a real `Student`
committer against the test's encrypted file. It writes a marker
`scenario|batchId|detail`, then calls `Environment.Exit(17)`. The test launches it
with `CreateNoWindow`, redirected streams, a 30-second wait, and a kill-on-timeout
fallback; it asserts the exit code, parses the marker, then reopens the database.

| Scenario | Termination point | Reopened state |
| --- | --- | --- |
| `after-started` | immediately after `CreateStartedAsync` returned (the Started row is independently committed) | only a `Started` batch: no finish time, no counts, no count unit, no error, 0 students, 0 audit |
| `before-data-commit` | inside the outer unit, after the inner `Student.SaveChanges` **and** after `CompleteAsync` returned true, before the outer commit | `Started` batch only; the uncommitted terminal status, student, and audit are gone |
| `after-data-commit` | after `ImportPipeline.CommitAsync` returned, i.e. the outer unit committed | `Succeeded` batch with 1/0/0, `student` unit, no grade link; the `CRASH-PROBE` student; one `Imported` audit whose JSON `importBatchId` matches the marker |

The probe is never referenced by the test assembly, is only launched by
`ImportBatchCrashTests`, uses synthetic key material and a temporary test path,
and is cleaned up with the database directory. The test runner is never
terminated.

## Static pipeline findings (recorded, not edited)

1. **Cleanup refusal is silent.** `ImportPipeline.FinalizeOutcomeAsync`
   (`ImportPipeline.cs:1171-1187`) ignores the `bool` returned by
   `CompleteAsync` and swallows every cleanup exception into `_logFailure`.
   A refused cleanup leaves a `Started` row with no terminal outcome. The
   `CompletionRefusalLeavesTheStartedBatchInPlaceAfterRollback` test documents
   this current behavior; it is not a desired contract.
2. **Rejected counts overstate.** The `failure is not null` path
   (`ImportPipeline.cs:968-978`) and the `ImportCommitException` path
   (`996-1004`) finalize with `RejectedCount: stage.Rows.Count` rather than the
   number of rejected/invalid rows. A five-row stage with two fresh rejects
   records five rejected. The one-row tests cannot expose the overcount.
3. **Started-creation failure has no failure contract.**
   `ImportPipeline.cs:828-836` rethrows a `CreateStartedAsync` failure raw:
   the caller gets an exception rather than an `ImportFailure`, and no attempt
   row exists to explain the failed start.
4. **Completion refusal becomes a generic database error.**
   `ImportPipeline.cs:1156-1165` throws `InvalidOperationException` when
   `CompleteAsync` returns false inside the unit; the generic catch
   (`1029-1040`) reports `DATABASE_ERROR` and rethrows, losing the specific
   refusal cause.
5. **`NoneSaved` with committed rows skips the audit.** The audit is gated on
   `result.SaveState != NoneSaved` (`ImportPipeline.cs:1151-1154`), while
   `ImportBatchOutcomes.Classify` (`ImportBatchOutcomes.cs:111-121`) classifies
   any `CommittedRows > 0` result with no skips/rejects as `Succeeded` even if
   the committer claims `NoneSaved`. A contradictory committer result can
   therefore persist rows and a `Succeeded` batch with no audit event. Only
   `IsNoOp` contradictions are rejected (`ImportPipeline.cs:1145-1149`).
6. **Refusal attempts lack context metadata.** The stage-claim refusal and
   actor-mismatch paths (`ImportPipeline.cs:732-760`, `773-802`) create terminal
   `Rejected` rows without `Kind`, `SchoolYear`, `CycleCode`, or
   `SourceFileName`. They are excluded from the year/cycle history list and
   surface only as minimal exact-id summaries. Both paths also ignore the
   `CompleteAsync` boolean.
7. **General audit identity is the kind string.** `EfImportAuditSink`
   (`EfImportAuditSink.cs:108-123`) writes `EntityType = "ImportRun"` and
   `EntityId = result.Kind.ToString()` for general imports; per-attempt
   addressability relies on the JSON `importBatchId`, not the audit entity id.
   Grades use `EntityType = "Grade"` / `EntityId = legacy batch id`, which the
   separation test proves stays distinct.

## Commands actually run

- Read `AGENTS.md`, `docs/agents/domain.md`, `GLOSSARY.md`,
  `docs/agents/issue-tracker.md`, the spec, `wave2-contract.md`, the relevant
  issue files, and the existing wave reports.
- Read-only inspection of `ImportPipeline`, `ImportStageStore`,
  `ImportBatchCompletion`, `ImportBatchOutcomes`, `ImportErrorCodes`,
  `IImportBatchStore`, `EfImportBatchStore`, `EfImportAuditSink`,
  `AmbientDbScope`, `EfUnitOfWork`, `Pencil2DbContextFactory`, `Student`,
  `AuditSaveChangesInterceptor`, `TestDb`, and the existing import tests.
- `git status`, `git diff`, and scoped `git status --porcelain` to confirm only
  the intended files changed.
- Line-ending normalization of the five new files to CRLF; the existing test
  csproj keeps its existing line endings.
- **No `dotnet build`, no `dotnet test`, no probe run, no process stop, no
  commit/reset/checkout, and no dependency change.**

## Self-checks applied

- `clean-code-guard` (live mode) and `test-guard`, before and after writing.
  Fixed before delivery: replaced a six-parameter helper with the `PipelineSetup`
  record; made `ToggleGuard.Require` honor the interface contract; made
  `MutableValidator` report `ValidRows` consistent with refusal; extracted the
  repeated retry assertions; split database cleanup and probe launch into small
  helpers; removed unused `ProbeResult` fields; asserted the marker detail; made
  the probe crash only when the completion actually returned true.
- Test-guard mapping: every fact asserts durable state for a contract clause
  (success atomicity, rollback, cancellation, refusal, retry, id separation,
  typed audit, crash recovery). No default-property tests, no framework
  guarantees, no domain-object mocks, no counter-only rollback proof.
- The new files follow the surrounding xUnit style and use `Assert.Single` /
  `Assert.ThrowsAsync` rather than custom assertion frameworks.

## Unverified limits / parent gate

1. **Nothing was compiled or executed.** The net10 analyzer set
   (`TreatWarningsAsErrors`, `AnalysisMode=Recommended`,
   `EnforceCodeStyleInBuild`) may still surface findings; the parent must build
   and run both new classes before calling this delivered.
2. The probe copy target hardcodes
   `bin\$(Configuration)\net10.0-windows\**`. It matches the probe TFM today and
   relies on the project-reference build ordering; a TFM change would make the
   copy silently empty, and the test fails loudly with its `File.Exists` hint.
3. The crash tests use a 30-second child timeout and Windows file locking. A
   leaked probe or a locked database fails the test rather than hanging the
   suite, but repeated runs should be checked for temp-directory leakage.
4. The harness selects the keyed SQLCipher factory. This lane did not execute a
   missing-key refusal, assert the file header, or scan for plaintext at rest;
   those behaviors must not be inferred from test authoring alone.
5. The static findings above are recorded for the parent; none was fixed in
   production. Findings 1, 2, and 4 are deliberately exercised as current
   behavior by narrow tests, not asserted as desired behavior.
6. Raw retention remains inactive and `RawCoverage` stays `not_captured`; no raw
   evidence is read or asserted.
7. The probe is a console `Exe` but is hidden from normal use: not in the
   solution, not referenced by production, copied under the test output
   subdirectory, launched with `CreateNoWindow`, and terminated only in the
   child.

## Suggested parent gate

```
dotnet build dotnet/Pencil2.sln -c Release
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj -c Release \
  --filter "FullyQualifiedName~ImportBatchPipelineIntegrationTests|FullyQualifiedName~ImportBatchCrashTests"
```

Then run the full Infrastructure suite to confirm the new temp databases and
the probe do not interfere with parallel tests, and confirm
`$(OutDir)ImportBatchCrashProbe/ImportBatchCrashProbe.exe` exists in both Debug
and Release.
