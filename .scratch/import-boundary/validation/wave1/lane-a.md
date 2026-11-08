# Lane A — contracts and outcome classification (delivery)

Date: 2026-11-04. Scope: tickets 02–04, metadata only. Raw retention inactive (`RawCoverage` stays `not_captured`; no raw payload columns anywhere in this lane). No commits, resets, checkouts, dependency changes or edits to other lanes' files were made.

## Parent correction after handoff

The original delivery below is retained as the lane's self-report, not proof of
successful compilation. Parent review found that the proposed compact-constructor
syntax is not valid C#. It was replaced with a supported explicit constructor
using the same named parameters/order/defaults and read-only properties. This
also prevents invariant-breaking `with` assignments. Store validation now trusts
that validated immutable completion and separately checks the persisted start
timestamp. Infrastructure tests no longer duplicate invalid constructor tests;
they retain the cross-record timestamp test and real completion race.

CountUnit describes committed work; RejectedCount counts row/cell diagnostics.
Do not treat all result counters as one partition of source records. Final
build/test evidence belongs to the parent's integration record, not this report.

## Changed / created files (all new)

- `dotnet/src/Pencil2.Domain/Importing/ImportBatch.cs` — `ImportBatchStatus` enum + `ImportBatch` metadata entity.
- `dotnet/src/Pencil2.Application/ImportCenter/ImportBatchCompletion.cs` — sealed positional record `ImportBatchCompletion` with a validating compact constructor.
- `dotnet/src/Pencil2.Application/ImportCenter/IImportBatchStore.cs` — `IImportBatchStore` port (interface + XML contract).
- `dotnet/src/Pencil2.Application/ImportCenter/ImportBatchOutcomes.cs` — `ImportBatchOutcomes.FromResult(ImportCommitResult, DateTime)`.
- `dotnet/tests/Pencil2.Application.Tests/ImportCenter/ImportBatchOutcomesTests.cs` — focused behavior tests (new file, Pencil2.Application.Tests).
- `.scratch/import-boundary/validation/wave1/lane-a.md` — this note.

No pre-existing file was modified. The 212 pre-existing dirty-tree entries (incl. Lane B's in-flight `EfImportBatchStore`, EF configuration, migration `20261104090000_0020_ImportBatches`, Infrastructure tests, and Lane C's AppComposition edits) were left untouched.

## Concrete behavior delivered

### `ImportBatchStatus` (`Pencil2.Domain.Importing`)
`Started, Succeeded, Partial, Rejected, NoOp, Failed, Cancelled, Interrupted` — declared order, implicit values 0–7; `Started` (0) is the only non-terminal status.

### `ImportBatch` (`Pencil2.Domain.Importing`)
Plain sealed class (not `AuditableEntity`/`IAudited`), mutable EF-style properties in the frozen order: `long Id`, `long ActorUserId`, nullable `string? Kind/SchoolYear/CycleCode/SourceFileName/SourceSha256`, `string ExecutorInstanceId` (default `string.Empty`), non-nullable `DateTime StartedAtUtc` (no fake now-default; a persisted start is mandatory and Lane B enforces it), nullable `DateTime? FinishedAtUtc`, `Status = Started`, `CommittedCount/SkippedCount/RejectedCount = 0`, nullable `string? CountUnit/ErrorCode`, nullable `int? GradeBatchId` (legacy grade ledger identity), `RawCoverage = "not_captured"`. Verified compatible with Lane B's `ImportBatchEntityConfiguration` (column names, `Id` value-generated-on-add, `status` as string + concurrency token, `raw_coverage`/`executor_instance_id` required) and with `EfImportBatchStore` (mutates `StartedAtUtc`/`Status`/counters/`GradeBatchId`/`CountUnit`/`ErrorCode` on completion).

### `ImportBatchCompletion` (`Pencil2.Application.ImportCenter`)
Sealed record with exactly the frozen positional shape `(ImportBatchStatus Status, DateTime FinishedAtUtc, int CommittedCount = 0, int SkippedCount = 0, int RejectedCount = 0, string? ErrorCode = null, int? GradeBatchId = null, string? CountUnit = null)`. The compact constructor enforces a small real contract (fail fast before persistence):
- undefined status or `Started` → `ArgumentException`;
- `FinishedAtUtc == default` → `ArgumentOutOfRangeException` ("inconsistent timestamps" at completion level; the finish<start pair is refused at the store, which holds both values — see `IImportBatchStore`);
- any negative counter → `ArgumentOutOfRangeException`;
- `GradeBatchId <= 0` → `ArgumentOutOfRangeException` (the legacy ledger id is positive);
- status/counter contradictions mirroring the accepted outcome table: `Succeeded` requires ≥1 committed row and zero skipped/rejected reporting; `Partial` requires ≥1 committed row; `Rejected`/`Failed`/`Cancelled`/`Interrupted` require zero committed rows; `NoOp` requires zero committed and zero rejected (skipped/all-unchanged reporting is allowed). `NoOp` may carry a non-zero `SkippedCount`.

### `IImportBatchStore` (`Pencil2.Application.ImportCenter`)
Frozen signatures only: `CreateStartedAsync`, `CompleteAsync`, `FindAsync`. XML docs encode the frozen semantics: standalone Started creation (refuses inside an ambient data unit), Complete joins ambient unit/owns a short one, exactly-once Started→terminal transition via actual persistence concurrency protection (conditional update), `false` for missing/already-terminal, refusal of Started/negative/inconsistent-timestamp completions, `FindAsync` as an internal persistence port (not permission-free). Lanes B/C may not weaken these. Lane B implements them; this lane owns no persistence.

### `ImportBatchOutcomes.FromResult(ImportCommitResult, DateTime)` (`Pencil2.Application.ImportCenter`)
Returns `ImportBatchCompletion`; does not mutate the result. Mapping:
- `IsNoOp` with committed rows, rejected input or any non-`NoneSaved` save state → throws `ArgumentException` (contradictory no-op refused). A validated valid no-op classifies as `NoOp`.
- explicit valid `IsNoOp` (zeros + `NoneSaved`) → `NoOp`; may carry `SkippedRows` (all-unchanged work), preserved in `SkippedCount`.
- writes (`CommittedRows > 0`) with `SkippedRows > 0`, `Rejects.Count > 0` or `SaveState == PartiallySaved` → `Partial` (a FullySaved grade result with cell-scope rejects therefore lands Partial, not Succeeded).
- writes otherwise → `Succeeded`.
- zero writes without explicit unchanged proof → `Rejected` (never NoOp), regardless of `NoneSaved` — a zero-write rejection and an explicit valid no-op are distinguishable only via `IsNoOp`, exactly as the contract requires. If `Rejects` is non-empty, `ErrorCode` = first reject with a stable non-blank code (`FirstStableRejectCode`); otherwise null. `Succeeded`/`Partial`/`NoOp` carry `ErrorCode = null`.
- `RejectedCount` = `result.Rejects.Count` (row- and cell-scope rejects alike); `SkippedCount` = `result.SkippedRows`; counters are otherwise preserved 1:1, save states untouched.
- `GradeBatchId` = `result.BatchId` (legacy grade ledger linkage retained on every path, e.g. 42 → 42).
- `CountUnit` from counted work: `MassarStudents`/`StudentStatus` → `student`; `Grades` → `grade_cell`; `Absences` → `absence_record`; `PprTeachers` → `teacher`; `FetTimetable` → `timetable_session`. `Orientation` (out of scope, no committer) → throws `ArgumentOutOfRangeException` rather than guessing a unit.
- `ImportCommitResult.ImportBatchId` is NOT copied into the completion (the completion has no general-attempt-id field by the frozen contract); the orchestration passes it to the store. `result.BatchId` (grade-only) is the only ledger id retained, per the freeze.
- Negative `CommittedRows`/`SkippedRows` and a default `finishedAtUtc` → `ArgumentOutOfRangeException`; a null reject list → `ArgumentException`.

### Not produced by FromResult
`Failed`/`Cancelled`/`Interrupted` never originate from a commit result; the failure/cancellation paths (Lane C, inside/outside the ambient unit) build those completions directly with zero committed counts. This is documented on the classifier.

## Tests added (`ImportBatchOutcomesTests`, not run)
Scenarios, one reason each, real objects, no mocks; data-driven where variants share a shape:

- NoOp vs zero-write rejection: explicit valid no-op → NoOp (zeros + NoneSaved); zero writes without explicit proof → Rejected, first stable reject code skips blank codes; zero writes with heavy skips but no `IsNoOp` proof → Rejected (skips alone are not unchanged proof); explicit no-op with all-unchanged skips → NoOp with `SkippedCount` preserved.
- Partial despite FullySaved: grades result (9 committed, 2 rejects — one cell-scope `Field="CC1"`, one row-scope, `FullySaved`, `BatchId=42`) → Partial with `RejectedCount=2`, `GradeBatchId=42`, `CountUnit="grade_cell"`; writes + `PartiallySaved` with no rejects/skips → Partial; writes + skips with `FullySaved` → Partial.
- Clean writes → Succeeded, legacy `BatchId` linkage retained (`[InlineData(42)]`, `[InlineData(null)]`).
- Contradictory no-op refusal: `IsNoOp` + committed rows; `IsNoOp` + rejects; `IsNoOp` + `FullySaved`/`PartiallySaved` (Theory).
- Negative count invariants: negative `CommittedRows`/`SkippedRows` via the classifier; negative counters directly through the completion constructor; non-positive `GradeBatchId`; completion with `Started`/undefined (999) status; default finish time on both the classifier and the completion; the 10-case contradiction `Theory` (Succeeded×{0 commits, skips, rejects}, Partial×0 commits, Rejected/Failed/Cancelled/Interrupted/NoOp×commits, NoOp×rejects).
- Timestamp: default `finishedAtUtc` refused at the classifier boundary.
- Unit mapping `Theory` for all six wired kinds (`student`×2, `grade_cell`, `absence_record`, `teacher`, `timetable_session`).
- Orientation → refused (`ArgumentOutOfRangeException`), never guessed.

Test-guard review: no mocks, no internals asserted, behavior only; variants merged into data-driven theories; every test names a distinct classifier/contract bug class. Clean-code-guard review applied (function sizes, naming, no swallowed errors, no speculative API — the only "framework" surface is the frozen one). The refusal of Orientation is a deliberate refusal, documented above and in XML docs.

## Commands actually run
Read-only inspection only: `git status --porcelain` (several), `Select-String`/`grep`/glob searches, `Get-Content`/`Read` of repo files, `ls`/`Get-ChildItem` directory listings. **No build, no test run, no test host, no app process was started or stopped** (parallel wave; the parent owns integration gates). The new tests are therefore written but unverified to compile/pass; see Limitations.

## Cross-lane dependencies (not edit conflicts)
- Application compile requires **Lane C's** `ImportCommitResult.IsNoOp` (`get; init;`, default false) and `ImportCommitResult.ImportBatchId`/`ImportFailure.ImportBatchId` (`long?`), both set in Lane C's files (`ImportPipeline.cs`/`ImportErrorCodes.cs`). **Status: Lane C landed these mid-wave** (`ImportCommitResult` now carries `ImportBatchId` and `IsNoOp`; `GradesCommitter` sets `IsNoOp` from its write-result check). The `Result(...)` test helper and the classifier compile against that shape.
- Lane B's untracked `EfImportBatchStore` + EF configuration + migration `20261104090000_0020_ImportBatches` already reference `Pencil2.Domain.Importing` and this API; the property names/types they map were verified to match exactly (`import_batches` table, concurrency token on `Status`).
- Lane B's migration sits after the actual latest existing migration (`20261104090000_0020`); this lane neither generated nor inspected migration internals.

## Design decisions taken where the contract left room (all documented, none change frozen signatures)
1. Completion constructor (not only the store) rejects Started/undefined status, negative counters, default finish time and status/counter contradictions — so every producer (pipeline, committers, tests) fails fast, and the invariants are unit-testable from Application without Infrastructure.
2. `NoOp` allows non-zero `SkippedCount` (all-unchanged work stays visible); it forbids committed and rejected counts.
3. `Rejected` completions may carry the first stable reject code in `ErrorCode` (blank codes skipped); `Succeeded`/`Partial`/`NoOp` never do. Guard refusals flow through `ImportFailure` codes (Lane C), not results.
4. Zero writes + skips but no `IsNoOp` → `Rejected` (skips are not unchanged proof). Zero writes + `PartiallySaved` → `Rejected` (a partial-save claim with zero commits is not persisted as Partial; contradiction, refused into the honest zero-write bucket). `PartiallySaved` normally arrives with writes and then classifies Partial via the writes branch.
5. `Orientation` throws `ArgumentOutOfRangeException`; a future supported kind must register its counted-work unit explicitly (edit this file or the freeze), never default silently.
6. `FinishedAtUtc < StartedAtUtc` is enforced by the store (holds both values; Lane B confirmed the check exists in `ValidateCompletion`/`CompleteAsync`); the completion enforces only `default`, since it cannot see the start.

## Limitations / unresolved
- **Nothing here is compiled or executed yet**; per wave discipline this agent ran no build/tests. Integration (build, and focused suites incl. `ImportBatchOutcomesTests`) is the parent's to run; any compile error attributable to this lane to be reported to the parent with exact diagnostics. Lane C's result/failure shape landed mid-wave, so no lane ordering block remains for compilation.
- First-terminal-wins, the ambient-unit refusal of `CreateStartedAsync`, the finish<start refusal and transactional join behavior are implemented and tested by **Lane B** (Infrastructure), not by this lane; this note asserts only the contract and documents where enforcement lives.
- `Failed`/`Cancelled`/`Interrupted` producers (recovery, cancellation, failure finalize after ambient-unit unwind) are Lane C's; this lane supplies only the completion type and its invariants.
- No raw evidence retention: `import_batches` (Lane B) carries no payload; `RawCoverage = not_captured` is the only marker. Privacy gate (ticket 05) untouched.
- Historical grade batches are not backfilled/linked; old ledger ids remain valid and `GradeBatchId` is populated from `result.BatchId` only when a real grade commit produced one (never manufactured).
- `ImportCommitResult.ImportBatchId` never reaches this classifier; if the parent wants it surfaced in the ledger for success-path attempts, that stays an orchestration concern (Lane C passes the id to `CompleteAsync`, the row owns it).
- Unverified analyzer behavior: code follows AnalysisMode=Recommended conventions used in the baseline; exact CI output is pending the parent's gate.

## Verdict
Lane A scope delivered completely: the new `Domain.Importing` metadata entity and status enum, the exact frozen `IImportBatchStore`/`ImportBatchCompletion` contracts, `ImportBatchOutcomes.FromResult` classification, and a new, focused Application outcomes test suite. Existing pipeline/result files, Infrastructure, App, migrations, snapshot and all unowned tests were not modified. Existing policy and later tickets (05–11) remain honestly incomplete; raw retention stays inactive.
