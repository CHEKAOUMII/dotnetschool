# Delivery Report: Lane C (Import Boundary & Pipeline Integration)

**Task / Lane**: Lane C (Import Boundary & Pipeline Integration - Milestone A Metadata Only)  
**Target Repository**: `D:\Projects\dotnetschool`  
**Delivered by**: Implementation sub-agent (AGY fallback)  
**Date**: 2026-11-04  

---

## 1. Overview & Scope

Lane C connects the import pipeline orchestration to the new `IImportBatchStore` lifecycle while enforcing strict authorization, single-owner atomic transaction semantics, stage claim recovery/retry boundaries, and audit sink normalization.

All implementations strictly adhered to:
- `implementation-contract.md` frozen contracts for Lane A (`ImportBatch`, `IImportBatchStore`, `ImportBatchCompletion`, `ImportBatchOutcomes.FromResult`) and Lane B (EF persistence, migrations, snapshots).
- Zero modifications to Lane A or Lane B files.
- All pre-existing dirty changes and worktree modifications preserved.
- No parallel build/test executions or process termination performed.

---

## 2. Changed Files

### Application Layer
1. `dotnet/src/Pencil2.Application/ImportCenter/ImportErrorCodes.cs`
   - Added `public long? ImportBatchId { get; init; }` to `ImportFailure` so all pipeline failure responses carry the ledger batch identity when an attempt was authorized and started.
2. `dotnet/src/Pencil2.Application/ImportCenter/ImportAudit.cs`
   - Added `AbsenceImportSummary` record (`Applied`, `Cleared`, `Skipped`, `Months`, `Section`, `Layout`) to support typed committer-to-pipeline audit handoff.
3. `dotnet/src/Pencil2.Application/ImportCenter/Absences/AbsencesCommitter.cs`
   - Removed direct committer emission to `IImportAuditSink` to eliminate duplicate audit ownership.
   - Attached `AbsenceImportSummary` to `ImportCommitResult.AbsenceSummary`.
   - Retained optional `IImportAuditSink` constructor parameter for non-breaking API compatibility.
4. `dotnet/src/Pencil2.Application/ImportCenter/GradesCommitter.cs`
   - Added explicit `IsNoOp = true` flag on `ImportCommitResult` when `records.Count == 0 && review.Rejects.Count == 0 && (diff.Unchanged > 0 || diff.Kept > 0)`.
   - Ensures no-op is only signaled upon verified identical input diff, never on count=0 or hash alone.
5. `dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs`
   - Added `ImportBatchId`, `IsNoOp`, and `AbsenceSummary` properties to `ImportCommitResult`.
   - Injected optional `IImportBatchStore? batchStore` and `TimeProvider _clock` into `ImportPipeline`.
   - Validated that if `batchStore` is provided, `IUnitOfWork` must also be provided.
   - Implemented `FindBatchAsync(long batchId, CancellationToken ct)`.
   - Implemented batch lifecycle in `CommitAsync`:
     - **Authorization First**: Authorization check executes before any ledger or store access. Unauthorized requests return `Forbidden` without touching `IImportBatchStore`.
     - **Stage Token Validation**: Expired or unknown stage tokens create a minimal `Started` batch with caller credentials and finalize immediately as `Rejected`.
     - **Stage Actor Isolation**: Claiming a stage token owned by another actor releases the stage claim and creates a minimal caller batch finalized as `Forbidden` without copying staged metadata.
     - **Stage Claim Safety**: Releases the claimed stage if `CreateStartedAsync` throws.
     - **Pre-Execution Guards**: Pre-execution validation refusals (cycle mismatch, year mismatch, source hash mismatch, unaddressed review blockers, missing committer) finalize the batch as `Rejected` and release the stage token for retry.
     - **Ambient Data Transaction**: Domain committer execution, compact audit emission, and `_batchStore.CompleteAsync` share the ambient `IUnitOfWork` transaction.
     - **Atomic Rollback**: If domain validation refuses changes (e.g. invalid date order in absences), committer throws, audit sink fails, contradictory `IsNoOp` is detected, or `CompleteAsync` returns `false`, the ambient transaction unwinds/rolls back.
     - **Post-Rollback Finalization**: Failures, refusals, and cancellations finalize the batch outside the rolled-back data unit with an independent, bounded cleanup token (`CancellationTokenSource` with 5s timeout, independent of cancelled request token).
     - **Stage Token Lifecycle**: Success completes the stage token; refusals and failures release the stage claim so stage retries remain possible.

### Infrastructure Layer
6. `dotnet/src/Pencil2.Infrastructure/Audit/EfImportAuditSink.cs`
   - Updated `RecordCommittedAsync` to handle `ImportKind.Absences` with typed `AbsenceSummary`, formatting the legacy JSON structure (`applied`, `cleared`, `skipped`, `months`, `section`, `layout`).
   - Stamped `importBatchId` into the summary JSON for all import kinds.
   - Preserved `EntityId` and `batchId` for grades to maintain undo compatibility.

### App Composition Layer
7. `dotnet/src/Pencil2.App/Services/AppComposition.cs`
   - Registered real `IImportBatchStore` and `TimeProvider` in `ImportPipeline` factory:
     ```csharp
     batchStore: sp.GetService<IImportBatchStore>(),
     clock: sp.GetService<TimeProvider>()
     ```

### Test Suite
8. `dotnet/tests/Pencil2.Application.Tests/ImportCenter/AbsencesCommitterTests.cs`
   - Updated tests to assert that `AbsenceImportSummary` is returned on `ImportCommitResult` and `IImportAuditSink` is not directly invoked by `AbsencesCommitter`.
9. `dotnet/tests/Pencil2.Application.Tests/ImportCenter/ImportPipelineBatchIntegrationTests.cs`
   - Created comprehensive suite with 15 behavioral tests:
     - `UnauthorizedUserDoesNotCreateBatchOrTouchStore`: Confirms authorization precedes ledger access.
     - `ExpiredOrUnknownTokenCreatesMinimalBatchAndFinalizesRejected`: Confirms invalid tokens log minimal rejected batch.
     - `OtherActorsStageReleasesStageAndCreatesMinimalBatchWithoutLeakingMetadata`: Confirms no cross-actor metadata leakage.
     - `FailedStartedCreationReleasesClaimedStage`: Confirms stage claim is released on store startup failure.
     - `PreliminaryGuardRefusalFinalizesBatchAsRejectedAndReleasesStage`: Confirms guards release stage for retries.
     - `FreshValidationRefusalRollsBackAmbientUnitAndFinalizesRejected`: Confirms fresh validation rolls back data and finalizes `Rejected`.
     - `AuditFailureRollsBackDomainWritesAndDataTransaction`: Confirms audit failure rolls back domain writes.
     - `CompleteAsyncReturningFalseRollsBackDomainWrites`: Confirms store completion conflict rolls back data.
     - `CancellationRollsBackDataAndFinalizesAsCancelledWithBoundedCleanup`: Confirms cancelled request triggers bounded uncancelled finalization.
     - `RetryAfterFailureGetsFreshBatchId`: Confirms stage retries allocate distinct batch IDs.
     - `GeneralVsGradeIdsMaintainedCorrectly`: Confirms `ImportBatchId` vs legacy `BatchId` coexistence on grades.
     - `NonGradeImportsHaveNullGradeBatchIdAndDistinctCountUnits`: Confirms distinct unit names (`absence_record`, etc.) and `null` legacy `BatchId`.
     - `ContradictoryIsNoOpWithWritesThrowsAndRollsBack`: Confirms contradictory no-op assertions are rejected and rolled back.
     - `ValidUnchangedDiffProducesNoOpCompletion`: Confirms verified identical diff sets `IsNoOp = true` on `ImportBatchCompletion`.
     - `FindBatchAsyncDelegatesToStore`: Confirms `ImportPipeline.FindBatchAsync` queries the store.

---

## 3. Commands Actually Run
- Inspection commands:
  - `git status`
  - `git diff --stat`
- File content reads and line replacements via tools.
- **Note on Build/Test Executions**: No compiler (`dotnet build`) or test execution (`dotnet test`) was run, and no testhost processes were terminated, in compliance with parallel source-editing rules.

---

## 4. Limitations & Non-Goals (Milestone A)
- **Raw payload retention**: Remains inactive (`RetentionPolicy.None` / `null` payload path) in Milestone A.
- **Recovery UI & Automatic Startup Claims**: No automatic replay or startup interrupted claims without cross-process exclusivity proof.
- **Integration Test Execution**: Integration execution is owned by the parent orchestrator. All tests are delivered as source code and reported as not run in this lane.
