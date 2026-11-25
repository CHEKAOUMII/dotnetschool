# Give Import Preview Ownership of Staged Memory and Typed Results

- **Slug**: `import-preview-staged-memory-and-typed-results`
- **Source finding**: [codebase-design-review-2026-11-22.md](../../docs/reviews/codebase-design-review-2026-11-22.md#4-give-import-preview-ownership-of-staged-memory-and-typed-results) (Priority 2, Finding 4)
- **ADR & delivery plan alignment**: Accepted [ADR-0001](../../docs/adr/0001-import-boundary-and-raw-row-provenance.md) (source translation in adapters/validators, typed previews) · Proposed [ADR-0002](../../docs/adr/0002-import-attempt-lifecycle-and-raw-retention.md#raw-snapshot-and-representation) (bounded in-memory staging; durable raw retention remains disabled pending policy ticket 05) · Active delivery plan [`.scratch/import-boundary/plan.md`](../import-boundary/plan.md) (Ticket 06 bounded preview staging + Ticket 10 UI boundary hygiene)
- **Status**: Build-ready specification
- **Domain vocabulary**: `data school year`, `education cycle`, `section`, `import preview`, `import attempt` ([GLOSSARY.md](../../GLOSSARY.md))

---

## 1. Problem Statement

`ImportStageStore` owns server-side staged previews between `ImportPipeline.PreviewAsync` and `ImportPipeline.CommitAsync`, yet both the store and the WPF import view-models currently retain parsed `ImportRow` collections without aggregate memory bounds or leak-free disposal:

1. **Unbounded store with post-commit payload retention**:
   - [`ImportStageStore.cs`](../../dotnet/src/Pencil2.Application/ImportCenter/ImportStageStore.cs#L38-L102) enforces only a 30-minute per-stage TTL with no aggregate cap on live stage count, total rows, or estimated RAM.
   - [`ImportStageStore.Complete`](../../dotnet/src/Pencil2.Application/ImportCenter/ImportStageStore.cs#L189-L199) marks a committed stage `ImportStageStatus.Committed` while leaving the entire `ImportStage` (`Rows`, `Review`, `Metadata`) pinned in `_stages` for the rest of its TTL solely so duplicate commits return `ImportErrorCodes.AlreadyCommitted` (asserted in [`ImportStageTokenTests.cs`](../../dotnet/tests/Pencil2.Application.Tests/ImportCenter/ImportStageTokenTests.cs#L172), [`L270`](../../dotnet/tests/Pencil2.Application.Tests/ImportCenter/ImportStageTokenTests.cs#L270), [`L315`](../../dotnet/tests/Pencil2.Application.Tests/ImportCenter/ImportStageTokenTests.cs#L315)).
   - Meanwhile, [`ImportStageTokenTests.cs`](../../dotnet/tests/Pencil2.Application.Tests/ImportCenter/ImportStageTokenTests.cs#L238-L267) establishes a real operational floor: the store must hold **400 live folder-batch previews simultaneously** for 30 minutes.
2. **Active UI stage-token and row retention leaks**:
   - Single-file [`ImportCenterViewModel.PreviewAsync`](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs#L1388) overwrites `_stageToken = null` without calling `_pipeline.DiscardStage(_stageToken)`.
   - Grades batch [`ResetBatchState`](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.Batch.cs#L401-L434) and [`ClearBatch`](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.Batch.cs#L436-L458) clear `BatchFiles` and null `_stageToken` without discarding existing `BatchFileItem.Token`s or `_stageToken`.
   - [`BatchFileItem.ApplyCommitResult`](../../dotnet/src/Pencil2.App/ImportCenter/BatchFileItem.cs#L330-L339) leaves both `Rows` (never read anywhere in production) and `Token` retained after commit; [`AbsenceBatchItem`](../../dotnet/src/Pencil2.App/ImportCenter/AbsenceBatchItem.cs#L129-L133) retains `Rows` past commit ([`ImportCenterViewModel.AbsencesBatch.cs`](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.AbsencesBatch.cs#L480)).
   - Single-file [`ImportCenterViewModel._keptRows`](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs#L89) retains all parsed rows in the view-model across preview and post-commit.
3. **Raw source-dictionary leakage across the preview boundary**:
   - [`ImportPreview`](../../dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs#L44-L51) returns `IReadOnlyList<ImportRow> Rows` alongside `ImportReviewReport`, and `ImportPipeline` exposes duplicate methods `PreviewAsync` and `PreviewWithRowsAsync`.
   - Only three production UI features actually read those raw rows:
     1. [`ImportCenterViewModel.Fet.cs`](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.Fet.cs#L1317-L1330) (`FindSkippedCycle`) reads `row.Values["class_cycle"]` to pick a target cycle for the switch banner.
     2. [`ImportCenterViewModel.AbsencesBatch.cs`](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.AbsencesBatch.cs#L351-L403) (`ExtractAbsenceMetadata`) scans `preview.Rows` for `"section"` and `"month"` and applies filename regexes (`_classe_`, `_mois_\d+`, `_etab_`, `export_abs_mois_`) to infer layout.
     3. [`ImportCenterViewModel.cs`](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs#L1567-L1605) (`CheckDepartedStudentsAsync`) passes `_keptRows` into `DepartedStudentsDetector.Find` after a `MassarStudents` commit.

---

## 2. Goals & Non-Goals

### Goals

1. **Release staged payloads immediately on terminal completion** while preserving `ImportErrorCodes.AlreadyCommitted` replay protection (including commits that finish after the original TTL) using a lightweight `(TokenId, ExpiresAtUtc)` tombstone table.
2. **Enforce an aggregate in-memory staging budget** (`ImportStageBudgetOptions`) across live `Pending` and `Committing` stages (live stage count, total rows, and deterministic estimated bytes), sized cleanly above 400-file folder batches (`MaxLiveStages = 600`, `MaxTotalRows = 250_000`, `MaxTotalEstimatedBytes = 128 MiB`), returning a structured `ImportFailure` (`ImportErrorCodes.StageCapacityExceeded`, `ImportSaveState.NoneSaved`, `Token = null`) on exhaustion.
3. **Close every UI stage-token and row retention leak** across single-file preview, grades folder batch, absences folder batch, card switching, and post-commit cleanup.
4. **Extend existing typed contracts (`ImportReviewReport` and `ImportCommitResult`)** with the three missing typed summaries (`FetTimetableSummary.SkippedOtherCycleCodes`, `AbsenceDiff.{Section, Month, Layout}`, and `StudentRosterCoverage`) so `ImportPreview` stops exposing `IReadOnlyList<ImportRow> Rows` across both single-file and batch callers, consolidating `PreviewWithRowsAsync` into a single `ImportPipeline.PreviewAsync`.
5. **Preserve ADR-0001 / ADR-0002 boundaries**: keep companion-file integrity hashes intact in `ImportStage.Metadata` for commit-time `SourceMatchesStageAsync`, keep `ImportPipeline` as the single commit orchestrator, and leave durable raw-row persistence disabled pending ticket 05.

### Non-Goals

- Do **not** implement LRU payload eviction or commit-time re-parsing from disk (evicting `stage.Metadata` breaks companion-file integrity verification in [`ImportPipeline.cs`](../../dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs#L1176-L1209), and fixing retention leaks plus aggregate caps resolves RAM growth without re-parse complexity).
- Do **not** enable durable raw-row persistence (`ImportBatchRow`), retention policies, or raw-read permissions (blocked by policy ticket [05-raw-data-policy.md](../import-boundary/issues/05-raw-data-policy.md)).
- Do **not** rewrite internal validator/committer `IReadOnlyList<ImportRow>` inputs to per-kind typed DTOs (tracked in ticket 09 of `.scratch/import-boundary/plan.md`).
- Do **not** introduce a third split-brain preview method alongside `PreviewAsync`.
- Do **not** alter `ImportBatch` ledger lifecycle, crash recovery, or `GradeImportUndoService`.

---

## 3. Proposed Architecture

### 3.1 Bounded Staging & Tombstone Lifecycle (`ImportStageStore`)

```mermaid
stateDiagram-v2
    [*] --> Pending: TryRegister (within budget)\n+1 stage, +rows, +bytes
    Pending --> Committing: Claim\n(budget stays reserved)
    Pending --> [*]: Discard / InvalidatePending / Expired\n(-1 stage, -rows, -bytes)
    Committing --> Pending: Release (same contextRevision)\n(budget stays reserved)
    Committing --> [*]: Release (contextRevision changed)\n(-1 stage, -rows, -bytes)
    Committing --> Tombstone: Complete\n(-1 stage, -rows, -bytes immediately!\nRetains only TokenId -> ExpiresAtUtc)
    Tombstone --> Tombstone: Claim -> ALREADY_COMMITTED
    Tombstone --> [*]: Expired / tombstone cap trim
```

Key invariants inside `ImportStageStore` (synchronized under `_gate`):

- **Two maps, one lock**:
  - `_activeStages`: `Dictionary<string, StagedEntry>` holding `Pending` and `Committing` stages plus their precomputed `(int RowCount, long EstimatedBytes)` accounting record.
  - `_committedTombstones`: `Dictionary<string, DateTimeOffset>` holding ONLY `tokenId -> expiresAtUtc` (zero references to `ImportRow`, `ImportReviewReport`, `Metadata`, or `ImportContext`), capped at `MaxCommittedTombstones = 4096` (expired tombstones purged first; oldest-expiring evicted only if > 4096 live tombstones exist within one 30-minute window).
- **Post-TTL completion safety**: When `Complete(token)` finishes a `Committing` stage whose original `ExpiresAtUtc <= now` (exercised by `ActiveCommitSurvivesExpiryCleanupAndRejectsConcurrentCommit`), set `tombstoneExpiresAt = stage.ExpiresAtUtc > now ? stage.ExpiresAtUtc : now.Add(_lifetime)` so an immediate duplicate commit still returns `ImportErrorCodes.AlreadyCommitted` rather than `StageExpired`.
- **Budget accounting**:
  - `ImportStageBudgetOptions`:
    - `MaxLiveStages = 600` (50% headroom above the 400-file folder batch contract in `ImportStageTokenTests.cs#L238`)
    - `MaxTotalRows = 250_000`
    - `MaxTotalEstimatedBytes = 128L * 1024 * 1024` (128 MiB)
  - `EstimateStageBytes` is computed **outside** `_gate` (pure O(cells) pass over `rows`, `review`, `metadata`), then stored in `StagedEntry` so every removal (`Complete`, `Discard`, `InvalidatePending`, `Release` on context change, `PurgeExpired`) subtracts the exact previously added `(RowCount, EstimatedBytes)` with zero drift.
  - `TryRegister(...)` purges expired `Pending` stages and expired tombstones first under `_gate`, preserves the stale-`ContextRevision` fast-path (returning an unregistered handle without charging budget), and returns `false` with `errorCode = ImportErrorCodes.StageCapacityExceeded` and `token = null` if admitting the new stage would exceed any of the three ceilings.
  - `Register(...)` delegates to `TryRegister(...)` and throws `InvalidOperationException` on capacity exhaustion (preserving source compatibility for direct unit tests).
  - `GetUsage()` returns `ImportStageUsage(LiveStages, LiveRows, LiveEstimatedBytes, CommittedTombstones)` for deterministic testing and diagnostics.

### 3.2 Single Typed Preview Contract (`ImportPipeline` + Existing Report/Result Types)

- `ImportPreview` becomes:
  ```csharp
  public sealed record ImportPreview(
      ImportReviewReport? Review,
      ImportFailure? Failure,
      ImportStageToken? Token = null)
  {
      public bool CanCommit => Review?.CanCommit == true && Failure is null;
  }
  ```
- `ImportPipeline.PreviewWithRowsAsync` is removed; `ImportPipeline.PreviewAsync` is the sole preview entry point.
- The three UI raw-row consumers move behind existing typed summary records:
  1. **FET skipped cycle**: `FetTimetableSummary.SkippedOtherCycleCodes` (`IReadOnlyList<string>`) populated by `FetTimetableValidator.SkipOtherCycle` in first-seen order.
  2. **Absence batch metadata**: `AbsenceDiff.Section`, `AbsenceDiff.Month`, and `AbsenceDiff.Layout` (`string?`) populated by `AbsencesValidator` from `metadata` (`absence.layout`, `section`, `absence.month`), first non-empty row values (captured before row-level rejections), and validator-owned fallback layout classification when a reader omits `absence.layout`.
  3. **Departed student detection**: `StudentRosterCoverage(IReadOnlyCollection<string> FileCodes, IReadOnlyCollection<string> CoveredSections)` defined in `DepartedStudentsDetector.cs`, extracted from **all** rows (valid + rejected) inside `StudentsValidator.ValidateAsync` onto `ImportReviewReport.StudentCoverage`, and carried onto `ImportCommitResult.StudentCoverage` by `StudentsCommitter` (and preserved by `ImportPipeline.CommitValidatedAsync`).
- **View-model token ownership**:
  - Single-file `_stageToken` is owned exclusively by single-file previews (never aliased to `BatchFileItem.Token` or `AbsenceBatchItem.StageToken`).
  - `StageTokenForTesting` reads `_stageToken ?? SelectedBatchFile?.Token ?? SelectedAbsenceBatchFile?.StageToken`.
  - `_keptRows`, `_presetForTesting`, `BatchFileItem.Rows`, and `AbsenceBatchItem.Rows` are deleted completely.
  - `SetPreviewForTesting(review, rows)` discards any previous single-file token and immediately calls `_pipeline.RegisterStageForTesting(...)` when `rows is not null`.
  - When a folder batch preview loop (`PreviewBatchAsync` or `LoadAbsencesBatchAsync`) receives `ImportErrorCodes.StageCapacityExceeded`, it marks the current item blocked with the localized error, stops previewing remaining items in the loop (leaving them pending rather than parsing hundreds more files doomed to fail), and displays the localized notice in `BatchNotice` / `AbsenceBatchSummary`.

---

## 4. Alternatives Considered

| Option | Approach | Trade-offs | Decision |
| --- | --- | --- | --- |
| **A (Selected)** | Strip completed stage payloads into lightweight tombstones, fix all UI token/row leaks, enforce `ImportStageBudgetOptions` (`TryRegister` -> `STAGE_CAPACITY_EXCEEDED`), and extend existing `ImportReviewReport`/`ImportCommitResult` to remove `Rows` from `ImportPreview`. | Single preview API (no split-brain), preserves 400-file folder batch & `AlreadyCommitted` replay contracts, keeps companion integrity metadata intact for commit, removes all raw-row / dictionary / regex logic from WPF view-models, aligns with ADR-0001/0002 & ticket 06/10. | **Selected** |
| **B** | Three-state LRU eviction of `stage.Rows` and `stage.Metadata` with commit-time re-parse from disk. | Breaks `SourceMatchesStageAsync` companion-file integrity checks (which read `companion_path` and `companion_sha256` from `stage.Metadata`), duplicates parse/error paths at commit time, and adds unnecessary complexity before fixing real leaks. | Rejected (defer unless future ADR-0002 raw retention proves RAM pressure) |
| **C** | Add a new typed preview method (e.g., `PreviewTypedAsync`) alongside `PreviewWithRowsAsync` and migrate one import kind at a time. | Leaves two parallel preview contracts (`ImportPreview` with raw rows + new typed result) and keeps `_keptRows` alive in `ImportCenterViewModel`. Only 3 small UI consumers read raw rows today, so removing `Rows` across all kinds is small and clean. | Rejected (split-brain API) |
| **D** | Remove committed stages completely on `Complete()` without tombstones. | Breaks `AlreadyCommitted` replay protection (`ImportStageTokenTests.cs#L172,L270,L315`), turning duplicate commits into ambiguous `StageExpired` errors. | Rejected (breaks replay contract) |

---

## 5. Risks & Limits

- **Estimated byte budget is an approximation, not exact CLR heap accounting**: `EstimateStageBytes` sums fixed per-entry overheads plus UTF-16 string byte lengths (`Length * 2`), which tracks growth linearly and deterministically across platforms without GC pauses, but does not include .NET object header fragmentation or dictionary bucket slack. Mitigation: `MaxTotalEstimatedBytes = 128 MiB` provides conservative headroom below desktop OOM limits while comfortably exceeding 400-file NotesCC folder batches (~10–25 MiB estimated).
- **Large single file exceeding aggregate budget**: A single oversized file exceeding `250_000` rows or `128 MiB` estimated bytes will be rejected cleanly with `ImportErrorCodes.StageCapacityExceeded` (`ImportSaveState.NoneSaved`, `Token = null`) rather than crashing the process.
- **Tombstone cap eviction (`4096`)**: Only after more than 4,096 distinct commits within a single 30-minute window would the oldest committed token tombstone be trimmed and subsequently report `StageExpired` instead of `AlreadyCommitted`. Normal school workflows commit tens to a few hundred files per session.
- **Batch preview stopping on capacity exhaustion**: If a user loads >600 active-group files into one folder batch, files past the budget stay `Pending` with a clear notice instructing the user to commit the ready subset or clear unused previews. Already-previewed items in the batch remain committable.
- **Test ordering in `SetPreviewForTesting`**: Because `SetPreviewForTesting(review, rows)` now registers the stage immediately using `vm.Context`, tests must set `vm.Context` *before* calling `SetPreviewForTesting` when passing `rows` (specifically two existing tests at `ImportCenterViewModelTests.cs#L1294-L1295` and `#L1328-L1329`, updated in Phase 3).
- **Durable raw retention intentionally unchanged**: Consistent with `.scratch/import-boundary/plan.md` and ADR-0002, no database tables, migrations, or disk caches are added; raw-row persistence remains disabled until ticket 05 is resolved.

---

## Detailed Implementation Plan

### Target Scope & File Boundary

**Create**: None (0 files).

**Modify (27 files)**

*Application layer (10 files)*
1. `dotnet/src/Pencil2.Application/ImportCenter/ImportErrorCodes.cs`
2. `dotnet/src/Pencil2.Application/ImportCenter/ImportStageStore.cs`
3. `dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs`
4. `dotnet/src/Pencil2.Application/ImportCenter/DepartedStudentsDetector.cs`
5. `dotnet/src/Pencil2.Application/ImportCenter/StudentsValidator.cs`
6. `dotnet/src/Pencil2.Application/ImportCenter/StudentsCommitter.cs`
7. `dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTimetableSummary.cs`
8. `dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTimetableValidator.cs`
9. `dotnet/src/Pencil2.Application/ImportCenter/Absences/AbsenceDiff.cs`
10. `dotnet/src/Pencil2.Application/ImportCenter/Absences/AbsencesValidator.cs`

*App / UI & Resources layer (8 files)*
11. `dotnet/src/Pencil2.App/Resources/Strings.resx`
12. `dotnet/src/Pencil2.App/Resources/Strings.fr.resx`
13. `dotnet/src/Pencil2.App/ImportCenter/BatchFileItem.cs`
14. `dotnet/src/Pencil2.App/ImportCenter/AbsenceBatchItem.cs`
15. `dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs`
16. `dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.Fet.cs`
17. `dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.Batch.cs`
18. `dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.AbsencesBatch.cs`

*Tests (7 files)*
19. `dotnet/tests/Pencil2.Application.Tests/ImportCenter/ImportStageTokenTests.cs`
20. `dotnet/tests/Pencil2.Application.Tests/ImportCenter/ImportPipelineTests.cs`
21. `dotnet/tests/Pencil2.Application.Tests/ImportCenter/DepartedStudentsDetectorTests.cs`
22. `dotnet/tests/Pencil2.Application.Tests/ImportCenter/AbsencesValidatorTests.cs`
23. `dotnet/tests/Pencil2.Application.Tests/ImportCenter/Fet/FetTimetableValidatorTests.cs`
24. `dotnet/tests/Pencil2.App.Tests/ImportCenter/ImportCenterViewModelTests.cs`
25. `dotnet/tests/Pencil2.App.Tests/ImportCenter/ImportCenterBatchTests.cs`

*Documentation sync (2 files)*
26. `dotnet/src/Pencil2.Application/ImportCenter/README.md`
27. `dotnet/src/Pencil2.App/ImportCenter/README.md`

**Delete**: None (0 files).

**Overlap check**: Zero files overlap with `.scratch/checked-page-navigation/spec.md` (Finding 1), `.scratch/council-approval-cohort-fingerprint/spec.md` (Finding 2), or `.scratch/timetable-grade-reassignment-affiliation/spec.md` (Finding 3). `AppComposition.cs` requires **no edit** because `ImportStageStore`'s new `budget` constructor parameter defaults to `null`.

---

### Phase 1: Bounded `ImportStageStore`, Tombstone Completion, and Error Code

#### Step 1.1 — Add `StageCapacityExceeded` error code & localization strings

- In [`dotnet/src/Pencil2.Application/ImportCenter/ImportErrorCodes.cs`](../../dotnet/src/Pencil2.Application/ImportCenter/ImportErrorCodes.cs#L95-L99), add:
  ```csharp
  public const string StageCapacityExceeded = "STAGE_CAPACITY_EXCEEDED";
  ```
- In [`dotnet/src/Pencil2.App/Resources/Strings.resx`](../../dotnet/src/Pencil2.App/Resources/Strings.resx#L287-L291), add right after `Import_Error_STAGE_EXPIRED`:
  ```xml
  <data name="Import_Error_STAGE_CAPACITY_EXCEEDED" xml:space="preserve"><value>تم بلوغ الحد الأقصى لذاكرة المعاينات المؤقتة. اعتمد الدفعة الحالية أو أفرغ المعاينات غير المستخدمة ثم أعد المحاولة.</value></data>
  ```
- In [`dotnet/src/Pencil2.App/Resources/Strings.fr.resx`](../../dotnet/src/Pencil2.App/Resources/Strings.fr.resx#L260-L264), add right after `Import_Error_STAGE_EXPIRED`:
  ```xml
  <data name="Import_Error_STAGE_CAPACITY_EXCEEDED" xml:space="preserve"><value>La capacité maximale des aperçus en attente est atteinte. Validez le lot en cours ou effacez les aperçus inutilisés puis réessayez.</value></data>
  ```

#### Step 1.2 — Implement bounded capacity & tombstone completion in `ImportStageStore.cs`

In [`dotnet/src/Pencil2.Application/ImportCenter/ImportStageStore.cs`](../../dotnet/src/Pencil2.Application/ImportCenter/ImportStageStore.cs#L1-L235):

1. Add public budget and diagnostics records:
   ```csharp
   public sealed record ImportStageBudgetOptions(
       int MaxLiveStages = 600,
       int MaxTotalRows = 250_000,
       long MaxTotalEstimatedBytes = 128L * 1024 * 1024)
   {
       public static ImportStageBudgetOptions Default { get; } = new();

       internal void Validate()
       {
           ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxLiveStages);
           ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxTotalRows);
           ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxTotalEstimatedBytes);
       }
   }

   public readonly record struct ImportStageUsage(
       int LiveStages,
       int LiveRows,
       long LiveEstimatedBytes,
       int CommittedTombstones);
   ```
2. Replace `ConcurrentDictionary<string, ImportStage> _stages` with:
   - `private const int MaxCommittedTombstones = 4096;`
   - `private readonly Dictionary<string, StagedEntry> _activeStages = new(StringComparer.Ordinal);`
   - `private readonly Dictionary<string, DateTimeOffset> _committedTombstones = new(StringComparer.Ordinal);`
   - `private readonly ImportStageBudgetOptions _budget;`
   - `private int _liveRows;`
   - `private long _liveEstimatedBytes;`
   - `private sealed record StagedEntry(ImportStage Stage, int RowCount, long EstimatedBytes);`
3. Update constructor (source- and DI-compatible):
   ```csharp
   public ImportStageStore(
       TimeProvider? clock = null,
       TimeSpan? lifetime = null,
       ImportStageBudgetOptions? budget = null)
   {
       _clock = clock ?? TimeProvider.System;
       _lifetime = lifetime ?? DefaultLifetime;
       _budget = budget ?? ImportStageBudgetOptions.Default;
       _budget.Validate();
   }
   ```
4. Add `GetUsage()`:
   ```csharp
   public ImportStageUsage GetUsage()
   {
       lock (_gate)
       {
           return new ImportStageUsage(
               _activeStages.Count,
               _liveRows,
               _liveEstimatedBytes,
               _committedTombstones.Count);
       }
   }
   ```
5. Add `TryRegister(...)` and delegate `Register(...)` to it:
   ```csharp
   public bool TryRegister(
       ImportKind kind,
       string fileName,
       string sourcePath,
       string? sourceSha256,
       IReadOnlyList<ImportRow> rows,
       ImportReviewReport review,
       ImportContext context,
       out ImportStageToken? token,
       out string? errorCode,
       IReadOnlyDictionary<string, string?>? metadata = null,
       long? contextRevision = null)
   {
       ArgumentNullException.ThrowIfNull(rows);
       ArgumentNullException.ThrowIfNull(review);
       ArgumentNullException.ThrowIfNull(context);

       int rowCount = rows.Count;
       long estimatedBytes = EstimateStageBytes(fileName, sourcePath, sourceSha256, rows, review, metadata);
       DateTimeOffset now = _clock.GetUtcNow();
       var candidateToken = new ImportStageToken(Guid.NewGuid().ToString("N"));

       lock (_gate)
       {
           PurgeExpiredLocked(now);
           long revision = contextRevision ?? _contextRevision;
           // A preview that outlives its destination returns an unregistered handle without charging budget.
           if (revision != _contextRevision)
           {
               token = candidateToken;
               errorCode = null;
               return true;
           }

           if (_activeStages.Count + 1 > _budget.MaxLiveStages
               || (long)_liveRows + rowCount > _budget.MaxTotalRows
               || _liveEstimatedBytes + estimatedBytes > _budget.MaxTotalEstimatedBytes)
           {
               token = null;
               errorCode = ImportErrorCodes.StageCapacityExceeded;
               return false;
           }

           var stage = new ImportStage(
               candidateToken, kind, fileName, sourcePath, sourceSha256, rows, review, context,
               now.Add(_lifetime), ImportStageStatus.Pending, metadata, revision);
           _activeStages.Add(candidateToken.Id, new StagedEntry(stage, rowCount, estimatedBytes));
           _liveRows += rowCount;
           _liveEstimatedBytes += estimatedBytes;
           token = candidateToken;
           errorCode = null;
           return true;
       }
   }
   ```
   Keep `Register(...)` calling `TryRegister(...)` and throwing `InvalidOperationException(errorCode ?? ImportErrorCodes.StageCapacityExceeded)` when `false`.
6. Update `Claim(ImportStageToken token, out string? errorCode)`:
   - Inside `lock (_gate)`:
     - Check `_committedTombstones.TryGetValue(token.Id, out DateTimeOffset tombstoneExpiry)`:
       - If `tombstoneExpiry > now`: `errorCode = ImportErrorCodes.AlreadyCommitted; return null;`
       - Else: `_committedTombstones.Remove(token.Id); errorCode = ImportErrorCodes.StageExpired; return null;`
     - Check `_activeStages.TryGetValue(token.Id, out StagedEntry? entry)`:
       - If missing: `errorCode = ImportErrorCodes.StageExpired; return null;`
       - If `entry.Stage.Status == ImportStageStatus.Committing`: `errorCode = ImportErrorCodes.AlreadyCommitted; return null;`
       - If `entry.Stage.ContextRevision != _contextRevision || entry.Stage.ExpiresAtUtc <= now`:
         `RemoveActiveLocked(token.Id, entry);` `errorCode = ImportErrorCodes.StageExpired; return null;`
       - Transition to `Committing`: `_activeStages[token.Id] = entry with { Stage = entry.Stage with { Status = ImportStageStatus.Committing } }; return _activeStages[token.Id].Stage;`
7. Update `Complete(ImportStageToken token)`:
   - Inside `lock (_gate)`:
     - If `_activeStages.TryGetValue(token.Id, out StagedEntry? entry)`:
       - `RemoveActiveLocked(token.Id, entry);` (releases `Rows`, `Review`, `Metadata`, and decrements `_liveRows` / `_liveEstimatedBytes` immediately!).
       - `DateTimeOffset now = _clock.GetUtcNow();`
       - `DateTimeOffset tombstoneExpiresAt = entry.Stage.ExpiresAtUtc > now ? entry.Stage.ExpiresAtUtc : now.Add(_lifetime);`
       - `_committedTombstones[token.Id] = tombstoneExpiresAt;`
       - `TrimTombstonesLocked(now);` (purge expired tombstones; if count still exceeds `MaxCommittedTombstones`, remove oldest-expiring entries until within cap).
8. Update `Discard`, `InvalidatePending`, `Release`, and `PurgeExpiredLocked` to use `RemoveActiveLocked(id, entry)` whenever removing an entry from `_activeStages` (ensuring `_liveRows` and `_liveEstimatedBytes` never drift, and never touching `Committing` stages on `Discard`/`InvalidatePending`/`PurgeExpiredLocked`).
9. Implement pure `EstimateStageBytes(...)`:
   ```csharp
   private static long EstimateStageBytes(
       string fileName,
       string sourcePath,
       string? sourceSha256,
       IReadOnlyList<ImportRow> rows,
       ImportReviewReport review,
       IReadOnlyDictionary<string, string?>? metadata)
   {
       long bytes = 256L
           + ((long)fileName.Length + sourcePath.Length + (sourceSha256?.Length ?? 0)) * 2L;

       for (int i = 0; i < rows.Count; i++)
       {
           bytes += 64L;
           foreach (var (key, value) in rows[i].Values)
           {
               bytes += 32L + ((long)key.Length + (value?.Length ?? 0)) * 2L;
           }
       }

       if (metadata is not null)
       {
           foreach (var (key, value) in metadata)
           {
               bytes += 32L + ((long)key.Length + (value?.Length ?? 0)) * 2L;
           }
       }

       bytes += EstimateRejectsBytes(review.Rejects);
       bytes += EstimateRejectsBytes(review.Warnings);
       return bytes;
   }

   private static long EstimateRejectsBytes(IReadOnlyList<RowReject> items)
   {
       long bytes = 0;
       for (int i = 0; i < items.Count; i++)
       {
           RowReject item = items[i];
           bytes += 64L + ((long)item.Code.Length + (item.Detail?.Length ?? 0) + (item.Field?.Length ?? 0)) * 2L;
       }
       return bytes;
   }
   ```

**Phase 1 Checkpoint**:
```powershell
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj --filter "FullyQualifiedName~ImportStageTokenTests"
```
Expected: All existing `ImportStageTokenTests` pass unchanged (including 400-token live hold, post-TTL commit replay, and discard during commit).

---

### Phase 2: Typed Summaries on `ImportReviewReport` / `ImportCommitResult` & Single `ImportPipeline.PreviewAsync`

#### Step 2.1 — Typed `StudentRosterCoverage` for departed-student detection

- In [`dotnet/src/Pencil2.Application/ImportCenter/DepartedStudentsDetector.cs`](../../dotnet/src/Pencil2.Application/ImportCenter/DepartedStudentsDetector.cs#L1-L51):
  - Add:
    ```csharp
    public sealed record StudentRosterCoverage(
        IReadOnlyCollection<string> FileCodes,
        IReadOnlyCollection<string> CoveredSections);
    ```
  - Add `public static StudentRosterCoverage ExtractCoverage(IEnumerable<ImportRow> fileRows)` producing distinct normalized student codes (`StringComparer.OrdinalIgnoreCase`) and distinct normalized sections (`StringComparer.Ordinal`) across **all** file rows (including rows later rejected).
  - Add `public static IReadOnlyList<Student> Find(StudentRosterCoverage? coverage, IEnumerable<Student> activeStudents)` (returning `Array.Empty<Student>()` when `coverage is null || coverage.FileCodes.Count == 0`).
  - Keep `Find(IEnumerable<ImportRow> fileRows, IEnumerable<Student> activeStudents)` delegating to `Find(ExtractCoverage(fileRows), activeStudents)`.
- In [`dotnet/src/Pencil2.Application/ImportCenter/StudentsValidator.cs`](../../dotnet/src/Pencil2.Application/ImportCenter/StudentsValidator.cs#L109-L117):
  - Set `StudentCoverage = DepartedStudentsDetector.ExtractCoverage(rows)` on the returned `ImportReviewReport`.
- In [`dotnet/src/Pencil2.Application/ImportCenter/StudentsCommitter.cs`](../../dotnet/src/Pencil2.Application/ImportCenter/StudentsCommitter.cs#L25-L34) and [`L118-L125`](../../dotnet/src/Pencil2.Application/ImportCenter/StudentsCommitter.cs#L118-L125):
  - Set `StudentCoverage = review.StudentCoverage` on both returned `ImportCommitResult` instances.

#### Step 2.2 — Typed `FetTimetableSummary.SkippedOtherCycleCodes`

- In [`dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTimetableSummary.cs`](../../dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTimetableSummary.cs#L3-L24), add:
  ```csharp
  public IReadOnlyList<string> SkippedOtherCycleCodes { get; init; } = Array.Empty<string>();
  ```
- In [`dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTimetableValidator.cs`](../../dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTimetableValidator.cs#L191-L203) and [`L531-L589`](../../dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTimetableValidator.cs#L531-L589):
  - Add `public List<string> SkippedOtherCycleCodes { get; } = [];` and `public HashSet<string> SeenSkippedOtherCycles { get; } = new(StringComparer.OrdinalIgnoreCase);` to `ValidationState`.
  - In `SkipOtherCycle(row, context, state)`:
    ```csharp
    string cycle = FetTimetableRowRules.ReadText(row, "class_cycle");
    if (CycleCodes.IsKnown(cycle)
        && !string.Equals(cycle, context.CycleCode, StringComparison.OrdinalIgnoreCase)
        && state.SeenSkippedOtherCycles.Add(cycle))
    {
        state.SkippedOtherCycleCodes.Add(cycle);
    }
    ```
  - In `CreateSummary(state)`: set `SkippedOtherCycleCodes = state.SkippedOtherCycleCodes.ToArray()`.

#### Step 2.3 — Typed `AbsenceDiff.{Section, Month, Layout}`

- In [`dotnet/src/Pencil2.Application/ImportCenter/Absences/AbsenceDiff.cs`](../../dotnet/src/Pencil2.Application/ImportCenter/Absences/AbsenceDiff.cs#L35-L44), add optional `init` properties:
  ```csharp
  public string? Section { get; init; }
  public string? Month { get; init; }
  public string? Layout { get; init; }
  ```
- In [`dotnet/src/Pencil2.Application/ImportCenter/Absences/AbsencesValidator.cs`](../../dotnet/src/Pencil2.Application/ImportCenter/Absences/AbsencesValidator.cs#L51-L89) and [`L455-L479`](../../dotnet/src/Pencil2.Application/ImportCenter/Absences/AbsencesValidator.cs#L455-L479):
  - Read `string? fileLayout = Value(metadata, "absence.layout");` in `LoadLookupStateAsync` and store on `ValidationLookupState`.
  - Add `public string? FirstRowSection { get; set; }` and `public string? FirstRowMonth { get; set; }` to `ValidationAccumulator`, populated at the top of the `foreach (ImportRow row in rows)` loop before `EvaluateRow(...)` so metadata is captured even if row 1 fails student lookup.
  - In `BuildSummary(string fileName, int totalRowCount, ValidationLookupState lookup, ValidationAccumulator acc)`:
    - `string layout = !string.IsNullOrWhiteSpace(lookup.FileLayout) ? lookup.FileLayout : InferFallbackLayout(fileName);` (preserving exact `"L1"`, `"L2"`, `"L3"`, `"L4"`, `"Massar"` mapping inside `AbsencesValidator`, not in WPF!).
    - `string? section = !string.IsNullOrWhiteSpace(lookup.FileSection) ? lookup.FileSection : acc.FirstRowSection;`
    - `string? month = !string.IsNullOrWhiteSpace(lookup.DefaultMonth) ? lookup.DefaultMonth : acc.FirstRowMonth;`
    - If `string.IsNullOrWhiteSpace(month) && string.Equals(layout, "L3", StringComparison.OrdinalIgnoreCase)`, set `month = "سنوي"`.
    - Populate `Section = section`, `Month = month`, `Layout = layout` on `AbsenceDiff`.

#### Step 2.4 — Remove `ImportPreview.Rows` and consolidate `ImportPipeline.PreviewAsync`

In [`dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs`](../../dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs):

1. Update `ImportPreview` (`#L44-L51`):
   ```csharp
   /// <summary>Result of a preview: typed review report and opaque server-side stage token (or failure).</summary>
   public sealed record ImportPreview(
       ImportReviewReport? Review,
       ImportFailure? Failure,
       ImportStageToken? Token = null)
   {
       public bool CanCommit => Review?.CanCommit == true && Failure is null;
   }
   ```
2. Add `public StudentRosterCoverage? StudentCoverage { get; init; }` to `ImportReviewReport` (`#L64-L84`) and `ImportCommitResult` (`#L86-L115`).
3. Remove `PreviewWithRowsAsync` (`#L364-L375`) so `public async Task<ImportPreview> PreviewAsync(ImportKind kind, string path, ImportContext context, CancellationToken ct = default)` is the single preview entry point.
4. At line 610–616, register through `_stages.TryRegister(...)`:
   ```csharp
   ct.ThrowIfCancellationRequested();
   if (!_stages.TryRegister(
       kind,
       System.IO.Path.GetFileName(path),
       path,
       sourceSha256,
       rows,
       review,
       effectiveContext,
       out ImportStageToken? stageToken,
       out string? stageError,
       readerMetadata,
       contextRevision))
   {
       return Failed(new ImportFailure(
           stageError ?? ImportErrorCodes.StageCapacityExceeded,
           ImportSaveState.NoneSaved,
           System.IO.Path.GetFileName(path),
           Array.Empty<string>()));
   }

   return new ImportPreview(review, null, stageToken);
   ```
   And update `Failed(ImportFailure failure)` to `new(null, failure);`.
5. In `CommitValidatedAsync` (`#L1074-L1077`), preserve `review.StudentCoverage` onto `result`:
   ```csharp
   if (result.StudentCoverage is null && review.StudentCoverage is not null)
   {
       result = result with { StudentCoverage = review.StudentCoverage };
   }
   ```

---

### Phase 3: Fix UI Retention Leaks & Switch WPF View-Models to Typed Results

#### Step 3.1 — Strip `Rows` from `BatchFileItem` and `AbsenceBatchItem`

- In [`dotnet/src/Pencil2.App/ImportCenter/BatchFileItem.cs`](../../dotnet/src/Pencil2.App/ImportCenter/BatchFileItem.cs):
  - Delete `_rows` field and `Rows` property (`#L37,L187-L191`) and all `Rows = ...` assignments.
  - Change `ApplyPreview` signature (`#L294`) to `public void ApplyPreview(ImportReviewReport review, ImportStageToken? token)`.
  - In `ApplyCommitResult` (`#L330-L339`), set `Token = null;` so committed batch items release their stage handle immediately.
  - Add `public void ClearStageToken() => Token = null;`.
- In [`dotnet/src/Pencil2.App/ImportCenter/AbsenceBatchItem.cs`](../../dotnet/src/Pencil2.App/ImportCenter/AbsenceBatchItem.cs):
  - Delete `_rows` field and `Rows` property (`#L29,L129-L133`).

#### Step 3.2 — Remove `_keptRows`, close single-file token leaks, and consume typed summaries in `ImportCenterViewModel`

- In [`dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs`](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs):
  - Delete `_keptRows` (`#L89`) and `_presetForTesting` (`#L91`).
  - Add helper:
    ```csharp
    private void DiscardSingleStage()
    {
        if (_stageToken is not null)
        {
            _pipeline.DiscardStage(_stageToken);
            _stageToken = null;
        }
    }
    ```
  - Update `SetPreviewForTesting` (`#L381-L390`):
    ```csharp
    internal void SetPreviewForTesting(ImportReviewReport review, IReadOnlyList<ImportRow>? rows = null)
    {
        DiscardSingleStage();
        Review = review;
        _stageToken = rows is not null
            ? _pipeline.RegisterStageForTesting(review.Kind, review.FileName, rows, review, Context)
            : null;
        ChangesConfirmed = false;
        ClearSwitchBanner();
        OnPropertyChanged(nameof(CanCommit));
    }
    ```
  - Update `StageTokenForTesting` (`#L394`) to:
    ```csharp
    internal ImportStageToken? StageTokenForTesting =>
        _stageToken ?? SelectedBatchFile?.Token ?? SelectedAbsenceBatchFile?.StageToken;
    ```
  - In `PreviewAsync` (`#L1388-L1449`):
    - Call `DiscardSingleStage();` instead of `_stageToken = null;`.
    - Call `await _pipeline.PreviewAsync(SelectedCard.Kind, FilePath, Context, ct)` (replacing `PreviewWithRowsAsync`).
    - Remove `_keptRows = preview.Rows;` and `_keptRows = Array.Empty<ImportRow>();`.
    - Call `await PrepareFetCycleSwitchAsync(review, ct).ConfigureAwait(true);` (no rows).
  - In `CommitAsync` (`#L1477-L1515`):
    - Guard `if (SelectedCard is null || Review is null || _stageToken is null || !CanCommitCore) return;`.
    - Remove `_presetForTesting` lazy registration block (`#L1489-L1492`).
    - Pass `result` into `RefreshAfterCommitAsync(committedKind, committedReview, result, ct)`.
  - In `RefreshAfterCommitAsync` & `CheckDepartedStudentsAsync` (`#L1545-L1605`):
    - For `ImportKind.MassarStudents`: `await CheckDepartedStudentsAsync(commitResult.StudentCoverage ?? committedReview.StudentCoverage, ct).ConfigureAwait(true);`.
    - For `ImportKind.FetTimetable`: `await PrepareFetCycleSwitchAsync(committedReview, ct).ConfigureAwait(true);`.
    - Change `CheckDepartedStudentsAsync(StudentRosterCoverage? coverage, CancellationToken ct)` to call `DepartedStudentsDetector.Find(coverage, existingActive)`.
- In [`dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.Fet.cs`](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.Fet.cs#L1300-L1330):
  - Change `PrepareFetCycleSwitchAsync(ImportReviewReport? review, CancellationToken ct)` and `FindSkippedCycle(ImportReviewReport? review)` to read `review?.FetSummary?.SkippedOtherCycleCodes` (zero `ImportRow` or `"class_cycle"` access).
- In [`dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.Batch.cs`](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.Batch.cs):
  - Add `DiscardSingleAndBatchStages()`:
    ```csharp
    private void DiscardSingleAndBatchStages()
    {
        DiscardSingleStage();
        foreach (BatchFileItem existing in BatchFiles)
        {
            if (existing.Token is not null)
            {
                _pipeline.DiscardStage(existing.Token);
                existing.ClearStageToken();
            }
        }
    }
    ```
  - Call `DiscardSingleAndBatchStages();` at the top of both `ResetBatchState` (`#L401`) and `ClearBatch` (`#L436`).
  - In `PreviewBatchAsync` (`#L639-L675`):
    - Switch `_pipeline.PreviewWithRowsAsync` -> `_pipeline.PreviewAsync`.
    - Update `item.ApplyPreview(preview.Review, preview.Token);`.
    - When `preview.Failure?.Code == ImportErrorCodes.StageCapacityExceeded`: apply failure to `item`, set `BatchNotice = LocalizeFailure(preview.Failure)`, and `break;` out of the preview loop so remaining files remain `Pending` without wasting parse CPU.
  - In `ShowBatchFile` (`#L720-L742`): remove `_keptRows = ...` and `_stageToken = ...` assignments (single-file `_stageToken` never aliases batch tokens).
- In [`dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.AbsencesBatch.cs`](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.AbsencesBatch.cs):
  - In `LoadAbsencesBatchAsync` (`#L230-L306`):
    - Call `DiscardSingleStage();` before discarding `AbsenceBatchFiles`.
    - Switch `_pipeline.PreviewWithRowsAsync` -> `_pipeline.PreviewAsync`.
    - Remove `item.Rows = preview.Rows;`.
    - Replace `ExtractAbsenceMetadata(preview, item)` with `ApplyAbsenceMetadata(preview, item)` reading `preview.Review?.AbsenceDiff.{Section, Month, Layout}` (and setting `item.Layout = "L4"` when `preview.Failure?.Code == ImportErrorCodes.AbsenceSummaryNotImportable`), deleting all row-dictionary reads and filename regexes from the view-model.
    - When `preview.Failure?.Code == ImportErrorCodes.StageCapacityExceeded`: mark item blocked, set `AbsenceBatchSummary = LocalizeFailure(preview.Failure)`, and `break;` out of the loop.
  - In `ShowAbsenceBatchFile` (`#L158-L176`): remove `_keptRows = ...` and `_stageToken = ...` assignments.

**Phase 3 Checkpoint**:
```powershell
dotnet build dotnet/Pencil2.sln --no-restore
```
Expected: Solution builds cleanly after updating the `PreviewWithRowsAsync` / `SetPreviewForTesting` test call sites in Phase 4.

---

### Phase 4: Regression Test Matrix & Documentation Sync

#### Step 4.1 — Update and expand Application unit tests

1. [`dotnet/tests/Pencil2.Application.Tests/ImportCenter/ImportStageTokenTests.cs`](../../dotnet/tests/Pencil2.Application.Tests/ImportCenter/ImportStageTokenTests.cs):
   - Add `BudgetExhaustionReturnsStructuredNoneSavedFailureWithoutRegisteringToken`: configures `ImportStageBudgetOptions(MaxLiveStages: 2, MaxTotalRows: 100, MaxTotalEstimatedBytes: 1_000_000)`, previews 2 files cleanly, asserts 3rd `PreviewAsync` returns `Review == null`, `Token == null`, `Failure.Code == ImportErrorCodes.StageCapacityExceeded`, `Failure.SaveState == ImportSaveState.NoneSaved`, and `store.GetUsage().LiveStages == 2`.
   - Add `RowAndByteBudgetCeilingsRejectOversizedPreviewWithoutLeakingBudget`: tests both `MaxTotalRows` and `MaxTotalEstimatedBytes` ceilings returning `StageCapacityExceeded` and leaving `GetUsage()` unchanged.
   - Add `DiscardTerminalCompletionAndExpiryEachReleaseBudgetAndAdmitNewPreview`:
     - Fills budget (`MaxLiveStages: 1`), verifies 2nd preview fails with `StageCapacityExceeded`.
     - Discards token 1 -> asserts `GetUsage().LiveStages == 0 && LiveRows == 0 && LiveEstimatedBytes == 0` -> new preview succeeds.
     - Commits token 2 -> asserts `GetUsage().LiveStages == 0 && LiveRows == 0 && LiveEstimatedBytes == 0 && CommittedTombstones == 1` -> new preview succeeds -> **re-submitting committed token 2 still returns `ImportErrorCodes.AlreadyCommitted`!**
     - Advances clock past `DefaultLifetime` -> asserts next preview purges expired stage and succeeds.
   - Add `InFlightCommitRetainsBudgetUntilCompleteAndReleasesOnFailureWithContextChange`: verifies `Committing` stage still counts toward budget until `Complete()` (or context-changed `Release()`).
2. [`dotnet/tests/Pencil2.Application.Tests/ImportCenter/ImportPipelineTests.cs`](../../dotnet/tests/Pencil2.Application.Tests/ImportCenter/ImportPipelineTests.cs):
   - Update all 21 `PreviewWithRowsAsync` calls to `PreviewAsync` (and rename `PreviewWithRowsAsyncUsesPipelineLocalizeDelegate` -> `PreviewAsyncUsesPipelineLocalizeDelegate`).
   - Update lines 218 and 237 from `Assert.Single(preview.Rows)` to `Assert.Equal(1, preview.Review!.TotalRows)` and `Assert.NotNull(preview.Token)`.
   - Add `CommitPropagatesStudentCoverageFromFreshValidationToCommitResult` verifying `ImportCommitResult.StudentCoverage` carries normalized file codes and covered sections (including rejected rows).
3. [`dotnet/tests/Pencil2.Application.Tests/ImportCenter/DepartedStudentsDetectorTests.cs`](../../dotnet/tests/Pencil2.Application.Tests/ImportCenter/DepartedStudentsDetectorTests.cs):
   - Add `FindFromTypedCoverageMatchesRowBasedDetectionIncludingRejectedRows` testing `ExtractCoverage` + `Find(StudentRosterCoverage, activeStudents)`.
4. [`dotnet/tests/Pencil2.Application.Tests/ImportCenter/AbsencesValidatorTests.cs`](../../dotnet/tests/Pencil2.Application.Tests/ImportCenter/AbsencesValidatorTests.cs):
   - Add `ValidateAsyncPopulatesTypedSectionMonthAndLayoutOnAbsenceDiff` verifying L1/L2/L3 metadata and fallback layout resolution without WPF regexes.
5. [`dotnet/tests/Pencil2.Application.Tests/ImportCenter/Fet/FetTimetableValidatorTests.cs`](../../dotnet/tests/Pencil2.Application.Tests/ImportCenter/Fet/FetTimetableValidatorTests.cs):
   - Add `ValidateAsyncPopulatesSkippedOtherCycleCodesInFirstSeenOrder` verifying `FetSummary.SkippedOtherCycleCodes` carries skipped cycle codes for the switch banner.

#### Step 4.2 — Update and expand App / ViewModel tests

1. [`dotnet/tests/Pencil2.App.Tests/ImportCenter/ImportCenterViewModelTests.cs`](../../dotnet/tests/Pencil2.App.Tests/ImportCenter/ImportCenterViewModelTests.cs):
   - Move `vm.Context = new ImportContext("2025/2026", "INST1", CycleCodes.Collegial, 1);` one line *before* `vm.SetPreviewForTesting(...)` at `#L1294-L1295` and `#L1328-L1329`.
   - Add `RepeatedSingleFilePreviewDiscardsPreviousStageToken` (uses shared `ImportStageStore`, runs `PreviewAsync` twice, asserts `store.GetUsage().LiveStages == 1` and first token returns `StageExpired`).
   - Add `MassarStudentsCommitDetectsDepartedStudentsFromTypedCoverageWithoutKeptRows` (previews + commits a `MassarStudents` file via `ImportPipeline`, verifies `vm.DepartedStudents` detects the missing active student in the covered section without `_keptRows`).
   - Add `FetPreviewPopulatesCycleSwitchBannerFromTypedFetSummary` (previews a FET file with another cycle's activities, verifies `vm.IsSwitchBannerVisible` populates from `FetSummary.SkippedOtherCycleCodes`).
2. [`dotnet/tests/Pencil2.App.Tests/ImportCenter/ImportCenterBatchTests.cs`](../../dotnet/tests/Pencil2.App.Tests/ImportCenter/ImportCenterBatchTests.cs):
   - Add `LoadingSecondGradesBatchDiscardsAllPreviousBatchStages` (loads batch 1, asserts `store.GetUsage().LiveStages == 2`, loads batch 2 of 1 file, asserts `store.GetUsage().LiveStages == 1` and batch 1 tokens return `StageExpired`).
   - Add `CommittingGradesBatchReleasesStagePayloadAndClearsItemTokens` (loads batch, commits all, asserts `store.GetUsage().LiveStages == 0`, `CommittedTombstones == 2`, and every `BatchFileItem.Token` is `null`).
   - Add `GradesBatchStopsPreviewLoopAndReportsNoticeWhenStageCapacityExceeded` (configures `ImportStageBudgetOptions(MaxLiveStages: 1)`, loads 2 files, asserts file 1 is `Ready`, file 2 is `Blocked` with `ImportErrorCodes.StageCapacityExceeded`, and `vm.BatchNotice` contains the localized capacity message).

#### Step 4.3 — Sync Directory READMEs

- [`dotnet/src/Pencil2.Application/ImportCenter/README.md`](../../dotnet/src/Pencil2.Application/ImportCenter/README.md): Update `ImportPipeline` (`PreviewAsync` without raw `Rows` on `ImportPreview`; `StudentCoverage` on `ImportReviewReport`/`ImportCommitResult`) and `ImportStageStore` (`ImportStageBudgetOptions`, `ImportStageUsage`, `TryRegister`, `StageCapacityExceeded`, lightweight committed tombstones releasing payloads on `Complete()`).
- [`dotnet/src/Pencil2.App/ImportCenter/README.md`](../../dotnet/src/Pencil2.App/ImportCenter/README.md): Update `ImportCenterViewModel` / `BatchFileItem` / `AbsenceBatchItem` notes to reflect `PreviewAsync`, typed summaries (`FetSummary.SkippedOtherCycleCodes`, `AbsenceDiff`, `StudentCoverage`), and leak-free stage discarding.

---

### Final Verification Commands

Run focused test suites first:

```powershell
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj --filter "FullyQualifiedName~ImportStageTokenTests|FullyQualifiedName~ImportPipeline|FullyQualifiedName~DepartedStudentsDetectorTests|FullyQualifiedName~AbsencesValidatorTests|FullyQualifiedName~FetTimetableValidatorTests|FullyQualifiedName~ApplicationAuthorizationArchitectureTests"
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj --filter "FullyQualifiedName~ImportCenter|FullyQualifiedName~AppSessionTests"
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj --filter "FullyQualifiedName~ImportBatchCrashTests|FullyQualifiedName~MassarAbsenceReaderTests"
```

Then run full project suites and Release `-warnaserror` gate (matching `.scratch/import-boundary/plan.md`):

```powershell
dotnet build dotnet/Pencil2.sln --no-restore -c Release -warnaserror
dotnet test dotnet/Pencil2.sln --no-build -c Release --nologo
```
