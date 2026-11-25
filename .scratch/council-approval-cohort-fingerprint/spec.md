# Council Approval Cohort-Result Fingerprint Specification

- **Feature slug**: `council-approval-cohort-fingerprint`
- **Source review**: [Finding 2 in codebase-design-review-2026-11-22.md](../../docs/reviews/codebase-design-review-2026-11-22.md)
- **Domain vocabulary**: Canonical terms (`data school year`, `education cycle`, `education level`, `section`, `grade record`, `stage rule set`) follow [GLOSSARY.md](../../GLOSSARY.md).
- **Status**: Draft specification, ready for implementation.

## Problem Statement

Class council approval (`ClassCouncilService.ApproveDecisionsAsync`, `ClassCouncilService.cs#L447-L462`) guards against stale calculations by comparing `ApproveClassCouncilStudentInput.ExpectedInputSnapshotHash` against `ComputedCohortStudentResult.TermInputSnapshotHash`. Today, `ClassResultsCalculationService.ComputeCohortCouncilResultsAsync` (`ClassResultsCalculationService.cs#L449`) assigns `TermInputSnapshotHash` directly from `ComputeInputSnapshotHash` (`#L650-L699`), which hashes only the individual student's grade records, section/level, stage rule set and policy revisions, and reference date.

However, the approved snapshot frozen onto `ClassCouncilDecision` (`ClassCouncilService.cs#L780-L785, L821-L826`) also records six peer-dependent rank facts calculated across eligible peers (`ComputeCompetitionRanks`, `ClassResultsCalculationService.cs#L412-L418`):
- `ClassRank`, `ClassCohortSize`, `IsClassTie` (section cohort)
- `LevelRank`, `LevelCohortSize`, `IsLevelTie` (education-level cohort across all sections in the cycle and data school year)

This leaves four concrete gaps:

1. **Silent rank drift before approval**: Changing only a peer's grade record between preview and approval can alter a student's section rank, education-level rank, tie state, or cohort size while `TermInputSnapshotHash` stays identical, allowing `ApproveDecisionsAsync` to freeze unreviewed rank facts into an immutable official decision.
2. **Unchecked official revisions**: `ClassCouncilService.CreateRevisionAsync` (`ClassCouncilService.cs#L541-L650`) takes `ReviseClassCouncilDecisionRequest` with no expected fingerprint at all, silently freezing whatever live grades and ranks exist when revision confirmation executes.
3. **Incomplete diff reporting**: `BuildInputDiffs` (`ClassCouncilService.cs#L855-L863`) compares only `ClassRank` and `LevelRank`, ignoring `ClassCohortSize`, `IsClassTie`, `LevelCohortSize`, and `IsLevelTie`. When a peer creates a tie or expands the cohort without changing the rank integer, `BuildInputDiffs` falls back to an opaque truncated hash.
4. **Conflict banner erased on preview refresh**: In `ClassCouncilViewModel.ApproveInputsAsync` (`ClassCouncilViewModel.cs#L839-L845`), setting `ConflictBannerText` and `StatusMessage` *before* calling `await LoadPreviewAsync(ct)` causes `LoadPreviewAsync` (`#L614, #L673`) to immediately clear `ConflictBannerText` to `null` and overwrite `StatusMessage` whenever no saved Draft/Approved row exists in the database.

## Goals & Non-Goals

### Goals
- Bind `ComputedCohortStudentResult.TermInputSnapshotHash` to a **versioned (`v2:`) cohort-result fingerprint** combining the student's v1 input digest with all six frozen rank facts (`ClassRank`, `ClassCohortSize`, `IsClassTie`, `LevelRank`, `LevelCohortSize`, `IsLevelTie`), while keeping `ComputedStudentResult.InputSnapshotHash` (used by unranked `ComputeGradeGroupedResultsAsync`) unchanged.
- Preserve **100% backward compatibility** with existing persisted `ClassCouncilDecision` rows (which hold unprefixed v1 hashes inside SHA-256-verified `SnapshotJson`) without any database migration or false `HasStaleInputs = true` flags.
- Enforce the same expected-fingerprint check on `CreateRevisionAsync` (failing closed via `BusinessRuleException` before `SupersedeAndCreateRevisionAsync` runs).
- Surface section and education-level rank, tie, and cohort-size diffs in `BuildInputDiffs` using the application's standard rank format (`"{rank} / {size}"` and `"{rank} / {size} (تعادل)"`).
- Fix `ClassCouncilViewModel` conflict handling so both approval conflicts (including draft-less approvals) and revision conflicts refresh the preview **and** preserve the conflict banner and status message on screen.

### Non-Goals
- Adding an `IUnitOfWork` transaction around `LoadSectionCouncilAsync` + `ApproveBatchAsync` (Pencil2 is a single-instance offline WPF application displaying one active page at a time, and `EfUnitOfWork` opens default SQLite `DEFERRED` transactions; the defect addressed here is user-time preview-to-approval drift).
- Hashing deterministic localized strings (`Mention`, `Comment`, `PassingText`), which are pure functions of `(grades, ruleSetId, ruleRevision, policyRuleSetId, policyRevision)` already covered by the student input hash.
- Adding an expected-fingerprint gate to `SaveDraftReviewAsync` (drafts are non-official working saves that intentionally capture the latest live calculation).
- Echoing reviewed averages/ranks back on `ApproveClassCouncilStudentInput` solely to format draft-less conflict banners (draft-less conflicts identify the affected student and fingerprint mismatch and immediately refresh the preview so the user reviews the live numbers).
- Splitting `HasStaleInputs` into separate UI flags for own-input drift vs. cohort-rank drift (explicit product decision below).
- Changing any EF Core schema, migrations, `Pencil2.Domain`, or `Pencil2.Infrastructure` code.

## Proposed Architecture

### Versioned Cohort-Result Fingerprint (`v2:`)

In `ClassResultsCalculationService`:
- **v1 student input hash (`ComputedStudentResult.InputSnapshotHash`)** stays unchanged: lowercase 64-char hex SHA-256 over the student's canonical grades, section, level, rule set/revision, policy rule set/revision, and reference date. `ComputeGradeGroupedResultsAsync` continues returning this unranked hash.
- **v2 cohort-result fingerprint (`ComputedCohortStudentResult.TermInputSnapshotHash`)** is computed **after** `ComputeCompetitionRanks` (`ClassResultsCalculationService.cs#L412-L418`):
  - Prefix: `internal const string CohortFingerprintVersionPrefix = "v2:";`
  - Canonical JSON payload (serialized with existing `DigestJsonOptions`):
    ```json
    {
      "version": 2,
      "studentInputSnapshotHash": "<64-char lowercase v1 hex>",
      "classRank": 1,
      "classCohortSize": 28,
      "isClassTie": false,
      "levelRank": 3,
      "levelCohortSize": 112,
      "isLevelTie": true
    }
    ```
  - Output: `"v2:" + Convert.ToHexStringLower(SHA256.HashData(utf8Json))` (67 characters).
  - For students ineligible for ranking (`classRanks`/`levelRanks` miss), `RankInfo` defaults to `(null, 0, false)`, producing a deterministic `v2:` digest.
  - Because only this student's derived rank facts—not all peers' raw grades—enter the digest, changing a lower-ranked peer's grade without altering this student's rank, tie flag, or cohort size leaves `TermInputSnapshotHash` **unchanged**.

### Legacy Persisted-Decision Compatibility (Zero Migration)

Existing databases contain `ClassCouncilDecision` rows whose `input_snapshot_hash` column (and immutable `SnapshotJson.inputSnapshotHash`) holds an unprefixed 64-char v1 hash alongside explicit `ClassRank`, `ClassCohortSize`, `IsClassTie`, `LevelRank`, `LevelCohortSize`, and `IsLevelTie` columns (`ClassCouncilDecision.cs#L57-L63`).

`ClassCouncilService.MatchesPersistedSnapshot(ClassCouncilDecision current, ComputedCohortStudentResult computed)` handles both formats deterministically:
- **If `current.InputSnapshotHash` starts with `"v2:"`**: compare directly with `computed.TermInputSnapshotHash` (ordinal ignore-case).
- **Otherwise (legacy unprefixed v1 hash)**: return `true` if and only if `current.InputSnapshotHash` matches `computed.Student.InputSnapshotHash` (ordinal ignore-case) **and** all six persisted rank columns (`ClassRank`, `ClassCohortSize`, `IsClassTie`, `LevelRank`, `LevelCohortSize`, `IsLevelTie`) equal the live `computed` values.

Result:
- Unchanged legacy approved/draft rows evaluate to `HasStaleInputs = false` (no false invalidation, `SnapshotHash` untouched).
- Legacy rows whose peer ranks drifted evaluate to `HasStaleInputs = true` with concrete rank/tie/cohort diffs in `InputDiffs`.
- Newly persisted drafts, approvals, and revisions store `"v2:<64-hex>"` in `InputSnapshotHash` and `SnapshotJson`.

### Product Decision on `HasStaleInputs` for Already-Approved Rows

When a peer's grade record changes and alters an already-approved student's live section or education-level rank, tie state, or cohort size:
- The approved decision remains **immutable** (`GetPrintableRowsAsync` continues reproducing its frozen snapshot).
- `HasStaleInputs` becomes `true` for the affected students whose own frozen rank facts changed, and `InputDiffs` explicitly shows the exact rank/tie/cohort change (e.g., `"رتبة المستوى": ("1 / 4" ← "2 / 4")`), while unaffected peers keep `HasStaleInputs = false`.
- One unified `HasStaleInputs` flag is retained because the review drawer (`ClassCouncilView.xaml#L312`) immediately renders `InputDiffs`, allowing the council to tell at a glance whether own averages or cohort ranks shifted and decide whether to create a documented revision.

### Conflict Identification Across Approval & Revision Paths

1. **`BuildInputDiffs` (`ClassCouncilService.cs#L844-L891`)**:
   - Compares `(ClassRank, ClassCohortSize, IsClassTie)` as one composite `"رتبة القسم"` diff using `FormatRankForDiff` (`"{rank} / {size}"`, appending `" (تعادل)"` when `isTie` is true, or `"—"` when rank is null)—matching `ClassCouncilIndividualPdfDocument.FormatRank` (`ClassCouncilPdfDocument.cs#L303-L306`).
   - Compares `(LevelRank, LevelCohortSize, IsLevelTie)` identically under `"رتبة المستوى"`.
   - Uses a null-safe `ShortFingerprint(string? hash)` helper (`"v2:" + 8 hex chars` for v2 hashes, `8` chars for unprefixed hashes, `"—"` for null/empty) for fallback hash diffs.
2. **`ApproveDecisionsAsync` (`ClassCouncilService.cs#L450-L462`)**:
   - Treats null/whitespace `ExpectedInputSnapshotHash` or mismatch against `live.LiveInputSnapshotHash` as a conflict without writing any decisions.
   - Uses `live.InputDiffs` when a saved Draft exists (reporting exact average/rank/tie/cohort diffs); when no Draft exists, returns a conflict identifying the student (`StudentCode`, `StudentName`) with `"نتيجة المعاينة (بصمة الحساب والترتيب)"` and `ShortFingerprint` values.
3. **`CreateRevisionAsync` (`ClassCouncilService.cs#L541-L650`)**:
   - `ReviseClassCouncilDecisionRequest` requires `string ExpectedInputSnapshotHash` (non-defaulted parameter, fail-closed by construction).
   - After loading live results and verifying eligibility (`#L599`), verifies `request.ExpectedInputSnapshotHash` matches `live.LiveInputSnapshotHash` (ordinal ignore-case). On mismatch, throws `BusinessRuleException` with error code `ClassCouncilService.RevisionStaleInputsErrorCode` (`"REVISION_STALE_INPUTS"`) and an Arabic message naming the student and diff details before calling `SupersedeAndCreateRevisionAsync`.
4. **`ClassCouncilViewModel` (`ApproveInputsAsync` & `ConfirmRevisionAsync`)**:
   - On approval conflict or `REVISION_STALE_INPUTS`, awaits `LoadPreviewAsync(ct)` **first** (which refreshes `_allRows`, `FilteredRows`, and re-binds `SelectedRow` via `ApplyClientFilters` at `#L1055-L1059`), and **then** sets `ConflictBannerText`, `StatusMessage`, and `HasWarning = true` so the banner stays visible and the next retry uses the refreshed `LiveInputSnapshotHash`.

## Alternatives Considered

| Option | Summary | Trade-Offs & Disposition |
| --- | --- | --- |
| **A (Selected): Versioned `v2:` fingerprint on `TermInputSnapshotHash` + legacy v1 column-verified fallback** | Keep v1 `ComputedStudentResult.InputSnapshotHash` intact; compute `"v2:<sha256>"` over `(v1Hash, classRank/size/tie, levelRank/size/tie)` for `TermInputSnapshotHash`; match legacy persisted rows via v1 hash + saved rank columns. | **Chosen.** Zero DB migration, zero `SnapshotHash` breakage on historical rows, zero spurious staleness on unrelated peer edits, and exact detection of rank, tie, and cohort-size changes. |
| **B (Rejected): Mutate `ComputeInputSnapshotHash` in place without versioning** | Fold rank facts directly into the unprefixed 64-char hex digest. | **Rejected.** Falsely marks every already-persisted `ClassCouncilDecision` row in existing SQLite databases as `HasStaleInputs = true`, cannot be backfilled without invalidating immutable `SnapshotHash`, and leaks cohort data into unranked `ComputeGradeGroupedResultsAsync`. |
| **C (Rejected): Hash all peers' raw grade records in the section and education level** | Compute a cohort-wide hash over every student's grades in the level. | **Rejected.** Changing any low-ranked peer's grade by 0.25 points would invalidate every student in the entire education level even when no ranks, ties, or cohort sizes changed. |
| **D (Rejected): Add a new `CohortFingerprint` DB column via EF Core migration** | Store the cohort fingerprint separately from `input_snapshot_hash`. | **Rejected.** Adds an EF Core migration, repository copy changes, and dual-column snapshot schema for information already captured cleanly by the `"v2:"` prefix in `input_snapshot_hash`. |
| **E (Rejected): Change `CreateRevisionAsync` return type to a new `ReviseClassCouncilResult` record** | Mirror `ApproveClassCouncilResult` instead of throwing `BusinessRuleException`. | **Rejected.** `CreateRevisionAsync` operates on a single student and already reports every business-rule failure via coded `BusinessRuleException` (`REVISION_INELIGIBLE`, `NO_APPROVED_DECISION`, `REVISION_CALCULATION_BLOCKED`). Adding `REVISION_STALE_INPUTS` keeps the API consistent and minimizes caller churn. |

## Risks & Limits

- **Education-level staleness fan-out on rank shifts**: If a top student's grade changes late in the term, every already-approved student in that education level whose `LevelRank`, `IsLevelTie`, or `LevelCohortSize` shifted will show `HasStaleInputs = true`. Approved decisions remain immutable for printing, and `InputDiffs` clarifies that only education-level rank changed.
- **No cross-process / multi-writer DB transaction lock**: Because `LoadSectionCouncilAsync` and `ApproveBatchAsync` / `SupersedeAndCreateRevisionAsync` do not run inside an explicit `BEGIN IMMEDIATE` transaction, a hypothetical concurrent writer modifying grades during the milliseconds between reload and write would not be blocked. This is acceptable for Pencil2's single-instance offline WPF architecture (`SingleInstanceService` prevents concurrent app instances on the same DB).
- **Draft-less conflict granularity**: When a user previews and clicks Approve directly without saving a Draft first, `ClassCouncilService` has no prior saved row to diff field-by-field; the conflict identifies the student and fingerprint mismatch, and `ClassCouncilViewModel` immediately refreshes the preview so the updated averages and ranks are shown before re-approval.
- **Term 2 prior-year `History` is not hashed**: Prior-year enrollments/decisions shown on Term 2 come from historical years locked by `ClosedYearBackstop` and are out of scope for peer-grade cohort ranking drift.

---

## Detailed Implementation Plan

### Target Scope & File Boundary

#### Create
- None.

#### Modify — Production
- `dotnet/src/Pencil2.Application/Grades/ClassResultsCalculationService.cs`
- `dotnet/src/Pencil2.Application/Councils/ClassCouncilModels.cs`
- `dotnet/src/Pencil2.Application/Councils/ClassCouncilService.cs`
- `dotnet/src/Pencil2.App/Councils/ClassCouncilViewModel.cs`

#### Modify — Documentation
- `dotnet/src/Pencil2.Application/Grades/README.md`

#### Modify — Tests
- `dotnet/tests/Pencil2.Application.Tests/Grades/ClassResultsCalculationServiceTests.cs`
- `dotnet/tests/Pencil2.Application.Tests/Councils/ClassCouncilServiceTests.cs`
- `dotnet/tests/Pencil2.App.Tests/Councils/ClassCouncilViewModelTests.cs`

#### Delete
- None.

---

### Phase 1: Versioned Cohort-Result Fingerprint in `ClassResultsCalculationService`

#### Step 1.1 — `dotnet/src/Pencil2.Application/Grades/ClassResultsCalculationService.cs`
1. Add internal version prefix constant near the top of `ClassResultsCalculationService` (after `ExcludedExamMarkers`, around line 31):
   ```csharp
   internal const string CohortFingerprintVersionPrefix = "v2:";
   ```
2. In `ComputeCohortCouncilResultsAsync` (`#L429-L450`), compute `TermInputSnapshotHash` after looking up `classRank` and `levelRank`:
   ```csharp
   string cohortFingerprint = ComputeCohortResultFingerprint(
       r.InputSnapshotHash,
       classRank,
       levelRank);
   return new ComputedCohortStudentResult(
       Student: r.Base,
       Term1Incomplete: r.Term1Incomplete,
       Term2Incomplete: r.Term2Incomplete,
       HasTerm1Grades: r.HasTerm1Grades,
       HasTerm2Grades: r.HasTerm2Grades,
       GradeCount: r.GradeCount,
       ClassRank: classRank.Rank,
       ClassCohortSize: classRank.CohortSize,
       IsClassTie: classRank.IsTie,
       LevelRank: levelRank.Rank,
       LevelCohortSize: levelRank.CohortSize,
       IsLevelTie: levelRank.IsTie,
       IsEligibleForOfficialDecision: r.EligibleForApproval,
       IneligibilityReason: r.IneligibilityReason,
       TermMissingReasons: r.MissingReasons,
       TermInputSnapshotHash: cohortFingerprint);
   ```
3. Add `ComputeCohortResultFingerprint` immediately after `ComputeInputSnapshotHash` (`#L699`):
   ```csharp
   private static string ComputeCohortResultFingerprint(
       string studentInputSnapshotHash,
       RankInfo classRank,
       RankInfo levelRank)
   {
       var payload = new
       {
           version = 2,
           studentInputSnapshotHash,
           classRank = classRank.Rank,
           classCohortSize = classRank.CohortSize,
           isClassTie = classRank.IsTie,
           levelRank = levelRank.Rank,
           levelCohortSize = levelRank.CohortSize,
           isLevelTie = levelRank.IsTie,
       };

       string json = JsonSerializer.Serialize(payload, DigestJsonOptions);
       byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(json));
       return CohortFingerprintVersionPrefix + Convert.ToHexStringLower(hash);
   }
   ```
4. Leave `ComputeInputSnapshotHash` (`#L650-L699`) and `ComputeGradeGroupedResultsAsync` (`#L158, #L191`) completely unchanged.

#### Phase 1 Checkpoint
- Run:
  ```powershell
  dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj --filter "FullyQualifiedName~ClassResultsCalculationServiceTests"
  ```
- Existing calculation tests (including `Term1InputSnapshotHashIgnoresTerm2GradeAdditions`) must pass with 0 failures.

---

### Phase 2: Council Service Compatibility, Rank/Tie/Cohort Diffs, and Revision Guard

#### Step 2.1 — `dotnet/src/Pencil2.Application/Councils/ClassCouncilModels.cs`
Update `ReviseClassCouncilDecisionRequest` (`#L242-L253`) to require `ExpectedInputSnapshotHash`:
```csharp
public sealed record ReviseClassCouncilDecisionRequest(
    string SchoolYear,
    string TermCode,
    string SectionCode,
    string StudentCode,
    string? DecisionCode,
    string DecisionLabel,
    string? OverrideReason,
    string? CouncilNote,
    string RevisionReason,
    string ExpectedInputSnapshotHash,
    DateOnly? ReferenceDate = null,
    string? ReferenceDateText = null);
```

#### Step 2.2 — `dotnet/src/Pencil2.Application/Councils/ClassCouncilService.cs`
1. Add public error-code constant right after `DefaultSuggestionUnavailableText` (`#L14`):
   ```csharp
   public const string RevisionStaleInputsErrorCode = "REVISION_STALE_INPUTS";
   ```
2. In `LoadSectionCouncilAsync` (`#L155-L162`), replace the raw `string.Equals` check with `MatchesPersistedSnapshot`:
   ```csharp
   IReadOnlyList<ClassCouncilInputDiffItem> diffs = Array.Empty<ClassCouncilInputDiffItem>();
   bool hasStaleInputs = false;
   if (current is not null && !MatchesPersistedSnapshot(current, computed))
   {
       hasStaleInputs = true;
       diffs = BuildInputDiffs(current, computed, cohort);
   }
   ```
3. In `ApproveDecisionsAsync` (`#L450-L462`), handle null/empty expected hash safely and update the draft-less fallback label/short-hash formatting:
   ```csharp
   bool expectedMismatch = string.IsNullOrWhiteSpace(input.ExpectedInputSnapshotHash)
       || !string.Equals(
           input.ExpectedInputSnapshotHash,
           live.LiveInputSnapshotHash,
           StringComparison.OrdinalIgnoreCase);

   if (expectedMismatch)
   {
       IReadOnlyList<ClassCouncilInputDiffItem> diffs = live.InputDiffs.Count > 0
           ? live.InputDiffs
           : [new ClassCouncilInputDiffItem(
               "نتيجة المعاينة (بصمة الحساب والترتيب)",
               ShortFingerprint(input.ExpectedInputSnapshotHash),
               ShortFingerprint(live.LiveInputSnapshotHash))];
       conflicts.Add(new ClassCouncilApprovalConflict(live.StudentCode, live.StudentName, diffs));
       continue;
   }
   ```
4. In `CreateRevisionAsync` (immediately after `#L599`, before `string trimmedDecision = ...`), enforce the expected cohort-result fingerprint check:
   ```csharp
   if (string.IsNullOrWhiteSpace(request.ExpectedInputSnapshotHash)
       || !string.Equals(
           request.ExpectedInputSnapshotHash,
           live.LiveInputSnapshotHash,
           StringComparison.OrdinalIgnoreCase))
   {
       IReadOnlyList<ClassCouncilInputDiffItem> diffs = live.InputDiffs.Count > 0
           ? live.InputDiffs
           : [new ClassCouncilInputDiffItem(
               "نتيجة المعاينة (بصمة الحساب والترتيب)",
               ShortFingerprint(request.ExpectedInputSnapshotHash),
               ShortFingerprint(live.LiveInputSnapshotHash))];
       string diffDetail = string.Join(
           "، ",
           diffs.Select(d => $"{d.FieldLabel}: ({d.SavedValue} ← {d.CurrentValue})"));
       throw new BusinessRuleException(
           $"تغيرت نتائج الحساب أو الترتيب للتلميذ(ة) {live.StudentName} منذ المعاينة ({diffDetail}). تم تحديث المعاينة؛ راجع الفروق قبل إعادة المراجعة.",
           RevisionStaleInputsErrorCode);
   }
   ```
5. In `BuildInputDiffs` (`#L855-L888`), update rank diffs and fallback short-fingerprint formatting:
   ```csharp
   if (saved.ClassRank != live.ClassRank
       || saved.ClassCohortSize != live.ClassCohortSize
       || saved.IsClassTie != live.IsClassTie)
   {
       diffs.Add(new(
           "رتبة القسم",
           FormatRankForDiff(saved.ClassRank, saved.ClassCohortSize, saved.IsClassTie),
           FormatRankForDiff(live.ClassRank, live.ClassCohortSize, live.IsClassTie)));
   }

   if (saved.LevelRank != live.LevelRank
       || saved.LevelCohortSize != live.LevelCohortSize
       || saved.IsLevelTie != live.IsLevelTie)
   {
       diffs.Add(new(
           "رتبة المستوى",
           FormatRankForDiff(saved.LevelRank, saved.LevelCohortSize, saved.IsLevelTie),
           FormatRankForDiff(live.LevelRank, live.LevelCohortSize, live.IsLevelTie)));
   }
   ```
   And update the empty-diffs fallback (`#L882-L888`):
   ```csharp
   if (diffs.Count == 0)
   {
       diffs.Add(new(
           "مدخلات النقط التفصيلية",
           ShortFingerprint(saved.InputSnapshotHash),
           ShortFingerprint(live.TermInputSnapshotHash)));
   }
   ```
6. Add three private static helpers near `BuildInputDiffs`:
   ```csharp
   private static bool MatchesPersistedSnapshot(
       ClassCouncilDecision current,
       ComputedCohortStudentResult computed)
   {
       if (current.InputSnapshotHash.StartsWith(
           ClassResultsCalculationService.CohortFingerprintVersionPrefix,
           StringComparison.Ordinal))
       {
           return string.Equals(
               current.InputSnapshotHash,
               computed.TermInputSnapshotHash,
               StringComparison.OrdinalIgnoreCase);
       }

       // Legacy v1 hash (unprefixed 64-char hex): covers only the student's own inputs.
       // Compare against live v1 student input hash plus persisted rank/cohort/tie columns.
       return string.Equals(
               current.InputSnapshotHash,
               computed.Student.InputSnapshotHash,
               StringComparison.OrdinalIgnoreCase)
           && current.ClassRank == computed.ClassRank
           && current.ClassCohortSize == computed.ClassCohortSize
           && current.IsClassTie == computed.IsClassTie
           && current.LevelRank == computed.LevelRank
           && current.LevelCohortSize == computed.LevelCohortSize
           && current.IsLevelTie == computed.IsLevelTie;
   }

   private static string FormatRankForDiff(int? rank, int cohortSize, bool isTie) =>
       rank is { } r
           ? isTie
               ? $"{r.ToString(CultureInfo.InvariantCulture)} / {cohortSize.ToString(CultureInfo.InvariantCulture)} (تعادل)"
               : $"{r.ToString(CultureInfo.InvariantCulture)} / {cohortSize.ToString(CultureInfo.InvariantCulture)}"
           : "—";

   private static string ShortFingerprint(string? hash)
   {
       if (string.IsNullOrWhiteSpace(hash))
       {
           return "—";
       }

       string trimmed = hash.Trim();
       int length = trimmed.StartsWith(
           ClassResultsCalculationService.CohortFingerprintVersionPrefix,
           StringComparison.Ordinal)
           ? ClassResultsCalculationService.CohortFingerprintVersionPrefix.Length + 8
           : 8;
       return trimmed[..Math.Min(length, trimmed.Length)];
   }
   ```

#### Step 2.3 — `dotnet/src/Pencil2.App/Councils/ClassCouncilViewModel.cs`
1. Update the stale banner text at `#L656`:
   ```csharp
   ConflictBannerText = $"تنبيه: تغيرت مدخلات الحساب أو الترتيب (النقط أو الترتيب أو القواعد أو تاريخ المرجعية) لـ {staleCount} تلميذ(ة) منذ المعاينة/المراجعة السابقة. راجع الفروق قبل الاعتماد.";
   ```
2. In `ApproveInputsAsync` (`#L837-L846`), refresh preview **before** setting `ConflictBannerText` and `StatusMessage` so `LoadPreviewAsync` (`#L614, #L673`) does not wipe out draft-less conflict feedback:
   ```csharp
   if (result.Conflicts.Count > 0)
   {
       ClassCouncilApprovalConflict first = result.Conflicts[0];
       string diffDetail = string.Join("، ", first.Diffs.Select(d => $"{d.FieldLabel}: ({d.SavedValue} ← {d.CurrentValue})"));
       string conflictMessage = $"تعارض نتائج لـ {result.Conflicts.Count} تلميذ(ة) — مثال ({first.StudentName}): {diffDetail}. تم تحديث المعاينة؛ راجع الفروق قبل إعادة الاعتماد.";
       await LoadPreviewAsync(ct).ConfigureAwait(true);
       ConflictBannerText = conflictMessage;
       StatusMessage = conflictMessage;
       HasWarning = true;
       return;
   }
   ```
3. In `ConfirmRevisionAsync` (`#L879-L905`):
   - Pass `SelectedRow.Dto.LiveInputSnapshotHash` as `ExpectedInputSnapshotHash` in `ReviseClassCouncilDecisionRequest`.
   - Handle `ClassCouncilService.RevisionStaleInputsErrorCode` before the generic `catch (Exception ex)` block:
     ```csharp
     ClassCouncilDecision revised = await _service.CreateRevisionAsync(
         new ReviseClassCouncilDecisionRequest(
             SchoolYear,
             SelectedTermCode,
             SelectedSectionCode,
             SelectedRow.StudentCode,
             EditorDecisionCode,
             EditorDecisionLabel,
             EditorOverrideReason,
             EditorCouncilNote,
             EditorRevisionReason ?? string.Empty,
             SelectedRow.Dto.LiveInputSnapshotHash,
             CalculationReferenceDate.TryParseDate(ReferenceDateText),
             ReferenceDateText),
         ct).ConfigureAwait(true);
     ```
     and:
     ```csharp
     catch (BusinessRuleException ex) when (string.Equals(
         ex.Code,
         ClassCouncilService.RevisionStaleInputsErrorCode,
         StringComparison.Ordinal))
     {
         await LoadPreviewAsync(ct).ConfigureAwait(true);
         ConflictBannerText = ex.Message;
         StatusMessage = ex.Message;
         HasWarning = true;
     }
     ```
   (Ensure `using Pencil2.Domain.Common;` is present at the top of `ClassCouncilViewModel.cs` for `BusinessRuleException`.)

#### Step 2.4 — Update Existing Caller in `dotnet/tests/Pencil2.Application.Tests/Councils/ClassCouncilServiceTests.cs`
In `AuthorizedRevisionSupersedesApprovedDecisionAndTracksRevisionHistory` (`#L117-L133`), pass `preview.Rows.Single(r => r.StudentCode == "S1").LiveInputSnapshotHash` as `ExpectedInputSnapshotHash` in `new ReviseClassCouncilDecisionRequest(...)`.

#### Phase 2 Checkpoint
```powershell
dotnet build dotnet/Pencil2.sln
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj --filter "FullyQualifiedName~ClassCouncilServiceTests|FullyQualifiedName~ClassResultsCalculationServiceTests"
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj --filter "FullyQualifiedName~ClassCouncilViewModelTests"
```
All builds and existing tests must pass with 0 errors and 0 failures.

---

### Phase 3: Regression Test Matrix

Add the following tests across the three test files:

| Test File | Test Method | Setup & Exact Assertions |
| --- | --- | --- |
| `Pencil2.Application.Tests/Grades/ClassResultsCalculationServiceTests.cs` | `CohortTermFingerprintIsVersionedAndChangesWhenSectionPeerAltersRankOrTie` | Two active students `S1` (`16.0`) and `S2` (`14.0`) in `2BACSPF-1`. Assert `s1.TermInputSnapshotHash.StartsWith("v2:")`, `s1.Student.InputSnapshotHash` has length `64` with no `"v2:"` prefix, and `ComputeGradeGroupedResultsAsync` still returns unprefixed 64-char hex. Raise `S2` to `16.0` (tie at rank 1, `IsClassTie: false -> true`) and then `18.0` (`ClassRank: 1 -> 2`): assert `S1.Student.InputSnapshotHash` stays identical across all three runs while `S1.TermInputSnapshotHash` changes on both the tie and the rank drop. |
| `Pencil2.Application.Tests/Grades/ClassResultsCalculationServiceTests.cs` | `CohortTermFingerprintChangesWhenOtherSectionPeerAltersLevelRankOrCohortSize` | Four students across `2BACSPF-1` (`S1=16`, `S2=12`) and `2BACSMA-1` (`S3=14`, `S4` initially no grades). Query filtered to `2BACSPF-1`. (a) Give `S4` grade `10.0` (so `S1` remains level rank `1` while `LevelCohortSize` grows `3 -> 4`): assert `S1.TermInputSnapshotHash` changes while `S1.Student.InputSnapshotHash` is unchanged. (b) Raise `S3` to `18.0` (`S1` level rank `1 -> 2`): assert `S1.TermInputSnapshotHash` changes again. |
| `Pencil2.Application.Tests/Grades/ClassResultsCalculationServiceTests.cs` | `CohortTermFingerprintIgnoresPeerGradeChangeThatDoesNotAffectRankTieOrCohortSize` | Three students `S1=18.0`, `S2=14.0`, `S3=10.0` in `2BACSPF-1`. Change `S3` from `10.0` to `11.5` (still rank 3; `S1` stays `1/3` non-tie in class and level). Assert `S1.TermInputSnapshotHash` is identical before and after. |
| `Pencil2.Application.Tests/Councils/ClassCouncilServiceTests.cs` | `DirectApprovalWithoutDraftDetectsPeerGradeChangeAlteringSectionRankAndWritesNothing` | `S1=15.0`, `S2=12.0` in `2BACSPF-1`. Preview (`S1` rank `1/2`), do NOT save a draft. Mutate `S2` to `18.0` (`S1` drops to `2/2`). Call `ApproveDecisionsAsync` for `S1` with the original `s1.LiveInputSnapshotHash`. Assert `Succeeded == false`, `ApprovedCount == 0`, single conflict for `S1` with non-empty `Diffs`, and `repo.Decisions` is empty. Reload preview and approve with refreshed hash: assert `Succeeded == true` and persisted `ClassRank == 2`. |
| `Pencil2.Application.Tests/Councils/ClassCouncilServiceTests.cs` | `DraftBackedApprovalDetectsPeerSectionRankTieAndCohortSizeChangesWithExplicitDiffs` | Use `S1=15.0`, `S2=12.0` (and optional `S3` initially ungraded) in `2BACSPF-1`. Save Draft for `S1` (`1 / 2`). Exercise three sub-cases: (1) `S2` rises to `18.0` → conflict diff contains `"رتبة القسم"` (`"1 / 2"` → `"2 / 2"`); (2) `S2` rises to `15.0` → conflict diff contains `"رتبة القسم"` (`"1 / 2"` → `"1 / 2 (تعادل)"`); (3) `S3` receives `10.0` → conflict diff contains `"رتبة القسم"` (`"1 / 2"` → `"1 / 3"`). In all three cases assert `Succeeded == false` and persisted status stays `Draft`. |
| `Pencil2.Application.Tests/Councils/ClassCouncilServiceTests.cs` | `DraftBackedApprovalDetectsEducationLevelRankChangeFromPeerInAnotherSection` | Add `S3` in `2BACSMA-1` (level `2BAC`) with `12.0`, `S1` in `2BACSPF-1` with `15.0`. Save Draft for `S1` (`LevelRank = 1 / 3`). Raise `S3` to `18.0` (`S1` stays `ClassRank = 1 / 2` in `2BACSPF-1`, drops to `LevelRank = 2 / 3`). Assert `ApproveDecisionsAsync` for `S1` fails with conflict diff `"رتبة المستوى"` (`"1 / 3"` → `"2 / 3"`) and does not approve. |
| `Pencil2.Application.Tests/Councils/ClassCouncilServiceTests.cs` | `CreateRevisionRejectsStaleCohortFingerprintAndSucceedsAfterPreviewRefresh` | Approve `S1` (`15.0`, `S2=12.0`). Reload preview to obtain `v2:` hash. Mutate `S2` to `18.0`. Call `CreateRevisionAsync` with the pre-mutation hash → assert throws `BusinessRuleException` with `Code == ClassCouncilService.RevisionStaleInputsErrorCode`, `repo.Decisions` still has only revision 1 (`Status == Approved`, `IsCurrent == true`). Reload preview, retry `CreateRevisionAsync` with refreshed hash → succeeds, writes revision 2 with `ClassRank == 2`, supersedes revision 1. |
| `Pencil2.Application.Tests/Councils/ClassCouncilServiceTests.cs` | `LegacyUnprefixedV1PersistedDecisionRemainsNotStaleUntilOwnInputOrRankChanges` | Seed an `Approved` `ClassCouncilDecision` for `S1` with unprefixed `InputSnapshotHash = liveStudentV1Hash` (computed from `ClassResultsCalculationService.ComputeCohortCouncilResultsAsync`'s `Student.InputSnapshotHash`) and matching `ClassRank = 1, ClassCohortSize = 2, IsClassTie = false, LevelRank = 1, LevelCohortSize = 2, IsLevelTie = false`. Load via `LoadSectionCouncilAsync` → assert `HasStaleInputs == false` and `InputDiffs` empty. Mutate peer `S2` to `18.0`, reload → assert `HasStaleInputs == true` and `InputDiffs` contains `"رتبة القسم"` (`"1 / 2"` → `"2 / 2"`). |
| `Pencil2.Application.Tests/Councils/ClassCouncilServiceTests.cs` | `BlankOrNullExpectedFingerprintReturnsConflictWithoutThrowing` | Call `ApproveDecisionsAsync` with `ExpectedInputSnapshotHash = ""` (and `null!`) → returns `Succeeded == false` with conflict for `S1` and `SavedValue == "—"` (no exception). |
| `Pencil2.App.Tests/Councils/ClassCouncilViewModelTests.cs` | `DraftlessApprovalConflictRefreshesSelectedRowAndPreservesConflictBanner` | Mutable grade store (`S1=16`, `S2=12`). Load preview, select `S1` (`ClassRank == 1`), set `EditorDecisionLabel = "لوحة الشرف"`. Mutate `S2` to `18.0`. Execute `ApproveSelectedCommand`. Assert `ConflictBannerText` and `StatusMessage` are non-null and mention `أحمد`, `HasWarning == true`, `SelectedRow.Dto.ClassRank == 2`, and no decision is persisted. Execute `ApproveSelectedCommand` a second time (using refreshed `SelectedRow`) → succeeds and marks `SelectedRow.IsApproved == true`. |
| `Pencil2.App.Tests/Councils/ClassCouncilViewModelTests.cs` | `RevisionConflictRefreshesPreviewPreservesBannerAndAllowsRetry` | Approve `S1` (`16.0`, `S2=12.0`). Open drawer, call `BeginRevisionCommand`, enter `EditorRevisionReason`. Mutate `S2` to `18.0`. Execute `ConfirmRevisionCommand`. Assert `ConflictBannerText` is non-null, `HasWarning == true`, `SelectedRow.Dto.ClassRank == 2`, and revision stays `#1`. Execute `ConfirmRevisionCommand` again → succeeds and updates `SelectedRow.Dto.Revision == 2`. |

#### Phase 3 Checkpoint
```powershell
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj --filter "FullyQualifiedName~ClassResultsCalculationServiceTests|FullyQualifiedName~ClassCouncilServiceTests"
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj --filter "FullyQualifiedName~ClassCouncilViewModelTests|FullyQualifiedName~ClassCouncilPdfDocumentTests"
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj --filter "FullyQualifiedName~ClassCouncilPersistenceTests"
```
All tests must pass with 0 failures.

---

### Phase 4: Documentation Sync & Full Verification

#### Step 4.1 — `dotnet/src/Pencil2.Application/Grades/README.md`
Add `ClassResultsCalculationService` / `IClassResultsCalculationService` to **Interface** and document under **Invariants** that:
- `ComputedStudentResult.InputSnapshotHash` is the unprefixed v1 student-input SHA-256 used by `ComputeGradeGroupedResultsAsync` and legacy fallback comparison.
- `ComputedCohortStudentResult.TermInputSnapshotHash` is the `"v2:"`-prefixed SHA-256 binding the student v1 hash together with `(ClassRank, ClassCohortSize, IsClassTie, LevelRank, LevelCohortSize, IsLevelTie)` computed after `ComputeCompetitionRanks`.

#### Phase 4 Final Checkpoint
```powershell
dotnet build dotnet/Pencil2.sln
dotnet test dotnet/tests/Pencil2.Domain.Tests/Pencil2.Domain.Tests.csproj
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj --filter "FullyQualifiedName~ClassCouncil"
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj --filter "FullyQualifiedName~ClassCouncil"
```
Verify all commands exit 0 with zero test failures and confirm `git status` shows changes strictly inside the Target Scope & File Boundary allowlist above.
