# First implementation wave — shared contract and file ownership

Date: 2026-11-04. Scope: tickets 02–04, metadata only. Raw retention remains inactive; ticket 05 is still needs-info.

The owner authorized implementation of the plan and named three OpenCode models at variant max, with AGY-CHEKAOUMI-PRO/Gemini/high as fallback on failure. This document freezes the common API so parallel implementers do not change each other's files. It is a first-wave contract, not a claim that the feature is complete.

## Baseline

The parent captured and verified 1,016 source/config/test entries in `validation/baseline/source-snapshot.zip`, with per-file SHA-256 manifest and tracked patch. It is a source-scope snapshot; fonts, runtime configuration and fixtures are deliberately excluded, so it is not a complete runtime/build reproduction. Base commit is `ddf2aeb5bfe51cf059e39d77c1cd25dffdd6ceb7`. Baseline Release build with warnings as errors passed. Import/architecture tests are recorded separately in the baseline log; do not claim the suite passed until the process has actually finished.

## Common production API to implement

Lane A owns these files and declarations. Other lanes consume this contract; they do not add their own duplicates or edit Lane A's files.

`Pencil2.Domain.Importing.ImportBatchStatus`: Started, Succeeded, Partial, Rejected, NoOp, Failed, Cancelled, Interrupted.

`Pencil2.Domain.Importing.ImportBatch`: a metadata entity, not AuditableEntity/IAudited (generic audit serialization must not copy future evidence). Mutable EF-style properties:

- `long Id`
- `long ActorUserId`
- `string? Kind`, `SchoolYear`, `CycleCode`, `SourceFileName`, `SourceSha256`
- `string ExecutorInstanceId` (default empty; pipeline supplies one process-instance identity)
- `DateTime StartedAtUtc`, `DateTime? FinishedAtUtc`
- `ImportBatchStatus Status` (Started)
- `int CommittedCount`, `SkippedCount`, `RejectedCount`
- `string? CountUnit`, `ErrorCode`
- `int? GradeBatchId` (the existing grade ledger identity, never the general ID)
- `string RawCoverage` (initial literal `not_captured`; no raw payload columns in this wave)

`Pencil2.Application.ImportCenter.ImportBatchCompletion` is a sealed record with constructor parameters in this order and read-only validated properties:

`(ImportBatchStatus Status, DateTime FinishedAtUtc, int CommittedCount = 0, int SkippedCount = 0, int RejectedCount = 0, string? ErrorCode = null, int? GradeBatchId = null, string? CountUnit = null)`.

`Pencil2.Application.ImportCenter.IImportBatchStore`:

- `Task<long> CreateStartedAsync(ImportBatch batch, CancellationToken ct = default)`
- `Task<bool> CompleteAsync(long batchId, ImportBatchCompletion completion, CancellationToken ct = default)`
- `Task<ImportBatch?> FindAsync(long batchId, CancellationToken ct = default)`

CreateStarted is a short standalone metadata operation and refuses being called inside an already-active ambient data unit. Complete joins the ambient unit when present; outside it owns a short context/operation. It conditionally changes Started to a terminal status exactly once and returns false for missing/already-terminal records. Reject completion with Started, negative counts or inconsistent timestamps; use actual EF concurrency/transaction protection, not a read-then-write race. Find is an internal persistence port, not a permission-free application history endpoint.

Lane A also supplies `ImportBatchOutcomes.FromResult(ImportCommitResult result, DateTime finishedAtUtc)`, returning ImportBatchCompletion. Lane C adds the two result properties used by that classifier:

- `long? ImportBatchId { get; init; }` on ImportCommitResult and ImportFailure. Preserve the existing grade-only `int? BatchId`.
- `bool IsNoOp { get; init; }` on ImportCommitResult, default false. It is an explicit validated unchanged outcome, not inferred from identical hash or NoneSaved. Reject contradictory IsNoOp with writes/rejects. Real committers set it only where existing write results establish valid unchanged input; do not guess from a zero count.

Outcome mapping: writes plus skipped/rejected work or PartiallySaved -> Partial; otherwise writes -> Succeeded; explicit valid IsNoOp -> NoOp; zero writes without explicit unchanged proof -> Rejected. Preserve existing result counters/save states; CountUnit distinguishes student, grade_cell, absence_record, teacher and timetable_session (inspect actual counted work before assigning a unit). Retain grade BatchId in GradeBatchId.

Parent integration clarification: CountUnit describes committed work. RejectedCount counts diagnostics at row or cell scope; skipped counts retain each existing result's semantics. These counts are not a partition of source records. The completion now uses a supported explicit C# constructor and read-only properties so record copies cannot bypass invariants; constructor names, order and defaults remain unchanged.

## Persistence and orchestration decisions

- A new `import_batches` table uses additive migrations after the actual latest existing migration. No legacy batch IDs/tables are repurposed; no historical provenance backfill is attempted.
- Narrowly allow this metadata entity through ClosedYearBackstop with a documented reason, while testing that real closed-year academic writes remain refused. Do not broadly exempt import writes.
- Authorize before any batch access. Preserve stage claim, context revision, actor/cycle checks, hash guard and year protection. The implementation may claim first to obtain trusted stage metadata before creating Started, provided claim failures still create a minimal authorized attempt and any claim is released if Started creation fails. This refines the mechanical ordering in the draft spec without changing its no-data-write guarantee.
- Never copy another actor's stage metadata into the current actor's attempt. Unknown/expired tokens receive minimal known metadata and a stable refusal code; no raw token, full file path or exception details are stored.
- When the store is configured, require IUnitOfWork just as the existing audit path does. Production composition must register the real store; an optional constructor parameter exists only to preserve existing isolated test construction, not as a production no-op implementation.
- Fresh validation, data writes, compact audit and successful terminal batch completion share one ambient unit. Keep all early guard/refusal paths and cancellation behavior. Finalize failures only after that unit has unwound, with conditional update and bounded cleanup independent of the cancelled request token. Do not swallow the original exception or claim a failed cleanup persisted.
- Absence-specific summary data moves into a typed result detail; the common pipeline emits the audit once and the sink translates the summary. Do not keep two audit owners or expose layout fields to UI. Preserve grade audit EntityId for undo, adding a separately named general ID to summary JSON if appropriate.
- Do not automatically mark old Started records Failed/Interrupted: no verified cross-process exclusivity proof has yet been established. Leave unresolved, with no automatic replay. Recovery/history UI and real process-termination evidence remain explicit follow-up work if not completed by this wave.

## Exclusive lane ownership

### Lane A — Pulse: contracts and outcome classification

Create Domain/Importing/ImportBatch.cs and new Application/ImportCenter/IImportBatchStore.cs, ImportBatchCompletion.cs and ImportBatchOutcomes.cs (or equivalent new files keeping these exact public names). Add focused behavior tests in a new Application.Tests/ImportCenter/ImportBatchOutcomesTests.cs. No existing pipeline/result, Infrastructure, composition, or migration edits. Update only your own delivery note in validation/wave1/lane-a.md.

### Lane B — DeepSeek, authorized AGY fallback: persistence

Own the new EF repository/configuration, additive migration + designer/snapshot, Pencil2DbContext.Modules.cs, Infrastructure Data/ServiceCollectionExtensions.cs, ClosedYearBackstop's narrow metadata exemption, and new Infrastructure tests for SQLCipher persistence/concurrency/migration/rollback. Do not edit the pipeline, App composition, audit sink, Lane A contracts or unrelated migrations. Update validation/wave1/lane-b.md.

### Lane C — AGY fallback after incomplete Crouton run: pipeline and audit integration

Own ImportPipeline.cs, ImportErrorCodes.cs, AbsencesCommitter.cs, ImportAudit.cs, EfImportAuditSink.cs, App/Services/AppComposition.cs, and necessary result-producing committers when an explicit no-op is demonstrable. Own relevant pipeline/absence tests and new Application pipeline batch tests; do not modify Lane B's new infrastructure tests. No Lane A contract/migration/snapshot/data-registration edits. Update validation/wave1/lane-c.md. Preserve all pre-existing user changes.

The initial Crouton run completed with only preparatory messages. The parent read its terminal thread and checked all six main owned files against the captured SHA-256 baseline: unchanged. AGY-CHEKAOUMI-PRO, Gemini 3.8 Flash, thinking_level high is the owner's explicitly authorized fallback; no API or ownership scope changes accompany the replacement.

## Execution discipline

No commits, resets, checkouts, dependency upgrades, further delegates, global formatting or changes outside your lane. All lanes share the dirty working tree. Do not run concurrent builds/tests or stop testhost/app processes; the parent owns compilation and suite execution after integration. You may inspect source and write meaningful tests, reporting them as not run. If an owned signature conflicts with this contract, explain it in your delivery note instead of changing another lane's API. Apply clean-code-guard and test-guard to your changes; no weakened/skipped tests or fake success paths.

Return changed files, concrete behavior delivered, test scenarios added, commands actually run, and limitations. A progress-only sentence is not a completed delivery report. Existing policy and later tickets must remain honestly incomplete.
