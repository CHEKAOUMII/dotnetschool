# EGM Codebase Review Report: Sub-Agent R3 (Import Subsystem & FET Mapping)

## 1. Read Evidence

The required baseline reading sequence defined in `review_brief.md` was completed in its exact specified order prior to source exploration:

1. [AGENTS.md](file:///D:/Projects/dotnetschool/AGENTS.md) — Architectural governance, modular boundaries, cross-layer dependency flow.
2. [domain.md](file:///D:/Projects/dotnetschool/docs/agents/domain.md) — Core domain invariants: school year isolation, semester/cycle boundaries, soft-delete invariants, transaction boundaries.
3. [GLOSSARY.md](file:///D:/Projects/dotnetschool/GLOSSARY.md) — Domain taxonomy: `ImportBatch`, `Attempt`, `StagedRow`, `PreviewToken`, `FET`, `Massar`.
4. [0001-import-boundary-and-raw-row-provenance.md](file:///D:/Projects/dotnetschool/docs/adr/0001-import-boundary-and-raw-row-provenance.md) — Import boundary definition, raw payload provenance, and in-memory preflight validation contracts.
5. [0002-import-attempt-lifecycle-and-raw-retention.md](file:///D:/Projects/dotnetschool/docs/adr/0002-import-attempt-lifecycle-and-raw-retention.md) — Attempt status states (`Started`, `Succeeded`, `Failed`, `Interrupted`), durable attempt record lifecycles, and rejection of persistent raw payload storage.
6. [README.md](file:///D:/Projects/dotnetschool/README.md) — Solution architecture and high-level project orientation.
7. [dotnet/src/README.md](file:///D:/Projects/dotnetschool/dotnet/src/README.md) — .NET backend layer contracts and dependency conventions.
8. Component Readmes:
   - [Application/ImportCenter/README.md](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/ImportCenter/README.md)
   - [Infrastructure/ImportCenter/README.md](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/ImportCenter/README.md)
   - [Infrastructure/Importer/README.md](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Importer/README.md)
   - [App/ImportCenter/README.md](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/ImportCenter/README.md)
9. Reviewer Persona and Document Standard:
   - Persona: [design_critic.md](file:///C:/Users/cheka/.codex/plugins/cache/egm/egm/0.1.1/agents/design_critic.md) — Read and applied. Review mode adapted from design documentation criticism to implemented source code; source correctness, invariant enforcement, and transaction atomicity take precedence over document formatting rules.
   - Standard: [feature-spec-standard.md](file:///C:/Users/cheka/.codex/plugins/cache/egm/egm/0.1.1/resources/document_standards/feature-spec-standard.md) — Read and applied for evaluating requirements completeness, error handling specifications, and lifecycle contracts.

Source and test files examined in scope:
- Pipeline and staging: [ImportPipeline.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs), [ImportStageStore.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/ImportCenter/ImportStageStore.cs), [ImportPreflight.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/ImportCenter/ImportPreflight.cs), [ImportBatchHistoryService.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/ImportCenter/ImportBatchHistoryService.cs), [ImportBatchOutcomes.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/ImportCenter/ImportBatchOutcomes.cs).
- Validators & Committers: [StudentsValidator.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/ImportCenter/Students/StudentsValidator.cs), [StudentsCommitter.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/ImportCenter/Students/StudentsCommitter.cs), [GradesValidator.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/ImportCenter/Grades/GradesValidator.cs), [GradesCommitter.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/ImportCenter/Grades/GradesCommitter.cs), [GradeImportUndoService.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/ImportCenter/Grades/GradeImportUndoService.cs), [AbsencesValidator.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/ImportCenter/Absences/AbsencesValidator.cs), [AbsencesCommitter.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/ImportCenter/Absences/AbsencesCommitter.cs).
- Readers: [MassarAbsenceReader.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/ImportCenter/MassarAbsenceReader.cs), [MassarAbsenceLayout.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/ImportCenter/MassarAbsenceLayout.cs), [ElectronDbImporter.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Importer/ElectronDbImporter.cs).
- FET Subsystem: [FetReader.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/ImportCenter/Fet/FetReader.cs), [FetDocumentParser.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/ImportCenter/Fet/FetDocumentParser.cs), [FetTimetableValidator.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTimetableValidator.cs), [FetTimetableCommitter.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTimetableCommitter.cs), [FetSectionMappingService.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/ImportCenter/Fet/FetSectionMappingService.cs), [FetSubjectMappingService.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/ImportCenter/Fet/FetSubjectMappingService.cs), [FetTeacherMappingService.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTeacherMappingService.cs), [EfFetSectionMappingStore.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/ImportCenter/Fet/EfFetSectionMappingStore.cs).
- Presentation & Infrastructure: [ImportCenterViewModel.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs), [ImportCenterViewModel.Batch.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.Batch.cs), [ImportCenterViewModel.AbsencesBatch.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.AbsencesBatch.cs), [ImportCenterViewModel.Fet.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.Fet.cs), [EfImportBatchStore.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Repositories/EfImportBatchStore.cs), [EfUnitOfWork.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Persistence/EfUnitOfWork.cs).
- Tests: [ImportPipelineTests.cs](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.Application.Tests/ImportCenter/ImportPipelineTests.cs), [AbsencesBatchTests.cs](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.Application.Tests/ImportCenter/AbsencesBatchTests.cs), [FetSectionMappingServiceTests.cs](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.Application.Tests/ImportCenter/FetSectionMappingServiceTests.cs), [ImportCenterViewModelTests.cs](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.App.Tests/ImportCenter/ImportCenterViewModelTests.cs).

---

## 2. Initial Zoom Out

The import subsystem is partitioned into three key layers:
1. `Application/ImportCenter`: Orchestrates validation, transient staging, user mapping resolution, and commit execution.
2. `Infrastructure/ImportCenter`: Implements external file decoders (Excel OpenXML reader, Massar layouts, FET XML parsers) and EF Core mapping stores.
3. `App/ImportCenter`: Presentation view models driving interactive file loading, per-row/per-batch preview review, FET mapping workflows, and batch commit execution.

### Architectural Contracts & Governance
- **ADR-0001 & ADR-0002 Compliance**: In accordance with approved ADR-0001 and ADR-0002, the system rejects persistent database retention of raw imported row payloads (`raw_payload` persistence remains proposed/unapproved). Staging is strictly in-memory and ephemerally tracked via `IImportStageStore` using cryptographically generated `PreviewToken` instances.
- **Preview and Token Ownership**: A `PreviewToken` encapsulates the caller context (`AcademicYearId`, `SemesterId`, `SourceKind`), a SHA-256 hash of the source payload, and a context revision integer. Tokens cannot be reused across scopes, and re-validation is strictly enforced within the commit transaction.
- **FET Mapping Isolation**: FET timetable import relies on auxiliary entity mappings (Section, Subject, Teacher). Teachers map to `AcademicYearId`, Sections map to `(AcademicYearId, TimetableId)` in `EfFetSectionMappingStore`, while Subjects are stored directly within `timetables.custom_subject_mappings_json`.

---

## 3. Comprehension

The end-to-end import lifecycle operates across five distinct phases:

1. **Preflight & Ingestion**:
   The user selects a source file in `ImportCenterViewModel`. An import reader (e.g. `MassarAbsenceReader`, `FetReader`, `ExcelDataReader`) decodes raw tabular or XML records. The payload's SHA-256 hash is computed in `ImportPreflight`.
2. **Preview Validation & Ephemeral Staging**:
   The corresponding validator (e.g. `StudentsValidator`, `GradesValidator`, `AbsencesValidator`, `FetTimetableValidator`) parses rows against current database state. Validation results (`Valid`, `Warning`, `Reject`) and staged row definitions are placed into the in-memory `ImportStageStore`. An opaque `PreviewToken` is returned to the UI.
3. **Interactive Resolution (FET Workflows)**:
   For FET imports, unresolved teachers, sections, or subjects require explicit user mapping. `FetTeacherMappingService` and `FetSectionMappingService` generate revision-controlled review objects (`ReviewTeacherMappingsAsync`, `ReviewSectionMappingsAsync`) that require explicit optimistic concurrency tokens (`ExpectedRevision`, `GenerationId`) when saving.
4. **Commit & Transactional Re-validation**:
   When the user confirms the import:
   - `ImportPipeline.CommitAsync` checks `IImportStageStore.TryGet(token)`.
   - A durable `ImportBatch` record is written to `import_batches` with `Status = Started` in its own initial transaction.
   - The stage store verifies the context revision against the live database.
   - Inside an isolated `IUnitOfWork` transaction, the validator re-runs against the live database state using the staged rows. If fresh validation yields rejects, the transaction aborts.
   - The committer executes upserts/inserts, updates `ImportBatch` to `Succeeded` or `Failed`, and records summary statistics (`CreatedCount`, `UpdatedCount`, `RejectedCount`).
5. **Batch Audit History**:
   Completed imports are listed via `IImportBatchHistoryReader.ListInScopeAsync`, enabling operators to audit previous imports and, where supported (such as Grades), trigger undo operations (`GradeImportUndoService`).

---

## 4. Critic Findings

### R3-F1: `FetSubjectMappingService.SaveAsync` lacks review token, optimistic concurrency check, and in-transaction destination confirmation
- **Severity**: Major
- **File**: [dotnet/src/Pencil2.Application/ImportCenter/Fet/FetSubjectMappingService.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/ImportCenter/Fet/FetSubjectMappingService.cs#L150-L320)
- **Lines**: 150–162, 185–195, 230–248
- **Quoted Source**:
```csharp
public async Task<SaveSubjectMappingsResult> SaveAsync(
    AcademicYearId yearId,
    TimetableId timetableId,
    IReadOnlyList<(string SourceName, string SubjectCode)> mappings,
    CancellationToken ct = default)
{
    // ...
    return await _unitOfWork.ExecuteInTransactionAsync(async () =>
    {
        var timetable = await _timetableStore.GetAsync(timetableId, ct)
            ?? throw new InvalidOperationException($"Timetable {timetableId.Value} not found.");
        // ...
        await _timetableStore.UpsertAsync(
            timetable with { CustomSubjectMappingsJson = mergedJson },
            expectedRevision: timetable.Revision,
            ct: ct);
```
- **Trigger & Impact**:
  Both `FetTeacherMappingService.SaveAsync` and `FetSectionMappingService.SaveAsync` enforce strict optimistic concurrency by requiring a `review` object containing `review.Revision` and `review.GenerationId`. Furthermore, `FetSectionMappingService` explicitly verifies `await GetWritableDestinationAsync(...)` inside the transaction to ensure the destination timetable remains active and writable.
  In contrast, `FetSubjectMappingService.SaveAsync` accepts a bare list of tuples without any review token or expected revision. Inside `ExecuteInTransactionAsync`, it reads `timetable = await _timetableStore.GetAsync` and immediately passes `expectedRevision: timetable.Revision`. If a timetable is concurrently modified (e.g. via timetable editor, slot assignment, or concurrent import) between the time the user reviewed the subjects in the UI and clicked Save, the subject mapping save succeeds blindly and silently overwrites concurrent structural changes on the timetable JSON document.
- **Call Chain**:
  `ImportCenterViewModel.Fet.cs:SaveSubjectMappingsCommand` $\to$ `FetSubjectMappingService.SaveAsync` $\to$ `_timetableStore.UpsertAsync(expectedRevision: timetable.Revision)`.
- **Counterarguments Examined**:
  One might argue that subject mappings only affect `CustomSubjectMappingsJson` on the timetable entity. However, `ITimetableStore.UpsertAsync` replaces the entire `Timetable` record. Using `timetable.Revision` read inside the transaction defeats optimistic concurrency detection against stale UI edits.
- **Concrete Fix Direction**:
  Align `FetSubjectMappingService` with `FetTeacherMappingService` and `FetSectionMappingService`:
  1. Add `int expectedRevision` and `string generationId` to `SaveAsync`.
  2. Pass `expectedRevision` to `_timetableStore.UpsertAsync`.
  3. Validate `timetable.AcademicYearId == yearId` and timetable writability within the transaction before applying changes.
- **Verification Method**:
  Construct a test where a timetable's revision increments after `ReviewSubjectMappingsAsync` but before `SaveAsync`. Verify that `SaveAsync` throws a concurrency conflict rather than overwriting the timetable.

---

### R3-F2: `ImportCenterViewModel.Batch.cs` ignores batch cancellation token in per-file commit calls
- **Severity**: Major
- **File**: [dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.Batch.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.Batch.cs#L780-L792)
- **Lines**: 780–790
- **Quoted Source**:
```csharp
using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
_batchCts = cts;
// ...
foreach (var item in PendingBatchItems)
{
    // ...
    var outcome = await _pipeline.CommitAsync(
        item.Token!,
        ChangesConfirmed,
        ct); // <--- BUG: Passes outer 'ct' instead of linked batch token 'cts.Token'
```
- **Trigger & Impact**:
  In `ImportCenterViewModel.Batch.cs`, the user can initiate multi-file batch imports (e.g., student roster files or grade sheets) and is provided with a "Cancel Batch" button bound to `_cancelBatchCommand` (which invokes `_batchCts?.Cancel()`).
  However, while line 753 creates the linked `cts` source and sets `_batchCts = cts`, line 785 invokes `_pipeline.CommitAsync(item.Token!, ChangesConfirmed, ct)` using the outer unlinked `ct` parameter instead of `cts.Token`. (Compare this with [ImportCenterViewModel.AbsencesBatch.cs:429](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.AbsencesBatch.cs#L429), which correctly passes `batchCts.Token`).
  As a result, when an operator clicks Cancel during a heavy multi-file commit, the currently executing commit operation (computing hashes, running DB re-validation, and committing EF units of work) cannot be aborted; it continues running to full completion.
- **Call Chain**:
  `ImportCenterViewModel.Batch.cs:CancelBatchCommand` $\to$ `_batchCts?.Cancel()` $\ne$ `_pipeline.CommitAsync(..., ct)`.
- **Counterarguments Examined**:
  The loop checks `cts.IsCancellationRequested` before processing the *next* file. However, individual file commits involve cryptographic hashing, comprehensive database re-validation, and unit of work transactions that can take several seconds on large SQLite databases. The cancellation token was specifically instantiated to provide responsive mid-operation cancellation; passing `ct` breaks that contract.
- **Concrete Fix Direction**:
  In `ImportCenterViewModel.Batch.cs:785`, replace `ct` with `cts.Token`:
  ```csharp
  var outcome = await _pipeline.CommitAsync(
      item.Token!,
      ChangesConfirmed,
      cts.Token);
  ```
- **Verification Method**:
  Create a test initiating a batch commit with a mocked `IImportPipeline` that asserts `commitCancellationToken.IsCancellationRequested == true` when `_cancelBatchCommand.Execute()` is invoked mid-commit.

---

### R3-F3: `ImportBatchStatus.Interrupted` is unreferenced dead code; crashed import attempts remain permanently in `Started` status
- **Severity**: Major
- **File**: [dotnet/src/Pencil2.Domain/Importing/ImportBatch.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Domain/Importing/ImportBatch.cs#L25), [dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs#L835-L860), [dotnet/src/Pencil2.Infrastructure/Repositories/EfImportBatchStore.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Repositories/EfImportBatchStore.cs#L54-L70)
- **Lines**: `ImportBatch.cs:25`, `ImportPipeline.cs:840–855`
- **Quoted Source**:
```csharp
// Pencil2.Domain.Importing.ImportBatchStatus:
public enum ImportBatchStatus
{
    Started = 1,
    Succeeded = 2,
    Failed = 3,
    Interrupted = 4
}
```
- **Trigger & Impact**:
  ADR-0002 explicitly mandates the durable import attempt lifecycle:
  > *"Attempts that are interrupted (process crash, power loss, unhandled host teardown) must be marked `Interrupted` upon startup sweep or discovery, rather than remaining forever `Started`."*
  
  In the implementation:
  1. `ImportPipeline.CommitAsync` creates an `ImportBatch` with `Status = Started` and commits it to the database in an initial transaction before executing the data work.
  2. If the application crashes, the host terminates, or power fails mid-import, the inner data transaction is rolled back by SQLite, but the `import_batches` row remains persisted with `Status = Started`.
  3. A solution-wide search confirms `ImportBatchStatus.Interrupted` is never assigned anywhere in the codebase. There is no startup sweep, recovery background service, or query-time reconciliation.
  Consequently, crashed imports remain indefinitely in `Started` status. In `IImportBatchHistoryReader.ListInScopeAsync`, these zombie records clutter the audit log as perpetually running batches, misleading operators and administrative audits.
- **Call Chain**:
  Application crash mid-commit $\to$ Database restart $\to$ `EfImportBatchHistoryReader.ListInScopeAsync` returns records permanently stuck in `ImportBatchStatus.Started`.
- **Counterarguments Examined**:
  Could `ImportBatchStatus.Interrupted` be applied lazily upon querying history? Inspection of `EfImportBatchHistoryReader.cs` shows a pure read-only projection (`context.ImportBatches.AsNoTracking().Where(...).Select(...)`) with no status reconciliation logic.
- **Concrete Fix Direction**:
  1. Introduce an `IImportRecoveryService` invoked during `AppComposition` application initialization.
  2. Query `import_batches` for any rows with `Status == ImportBatchStatus.Started`.
  3. Mark those rows as `ImportBatchStatus.Interrupted` with an updated timestamp and failure reason `"Process terminated before completion"`.
- **Verification Method**:
  Insert an `ImportBatch` with `Status = Started` into the SQLite database. Run the startup sequence and assert that its status transitions to `Interrupted`.

---

### R3-F4: `FetTimetableValidator` contains unused error codes `SectionUnmatched` and `SectionAmbiguous` and omits section validation at preview time
- **Severity**: Nit
- **File**: [dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTimetableValidator.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTimetableValidator.cs#L20-L23), [dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTimetableCommitter.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTimetableCommitter.cs#L140-L155)
- **Lines**: `FetTimetableValidator.cs:20–23`, `FetTimetableCommitter.cs:142–150`
- **Quoted Source**:
```csharp
// FetTimetableValidator.cs
public static class FetTimetableErrorCodes
{
    public const string SubjectUnmatched = "FET_SUBJECT_UNMATCHED";
    public const string SectionUnmatched = "FET_SECTION_UNMATCHED";     // <--- Unused
    public const string SectionAmbiguous = "FET_SECTION_AMBIGUOUS";     // <--- Unused
    public const string PositionInvalid = "FET_POSITION_INVALID";
}
```
- **Trigger & Impact**:
  `FetTimetableValidator` defines error codes for `SectionUnmatched` and `SectionAmbiguous`, but neither is ever emitted during validation. `FetTimetableValidator` only checks subject code resolution and position validity; it does not inject `IFetSectionMappingStore` or validate section targets during the preview phase.
  Instead, section mapping resolution is deferred entirely to `FetTimetableCommitter.cs` during commit:
  ```csharp
  var section = mapping != null && mapping.TargetSectionId.HasValue
      ? await _sectionStore.GetAsync(mapping.TargetSectionId.Value, ct)
      : null;
  ```
  If a section mapping is missing or invalid, no error or warning appears in the preview grid. The committer simply falls back silently to storing the raw unmapped FET class name as `SubGroupName`.
- **Call Chain**:
  `FetTimetableValidator.ValidateAsync` ignores sections $\to$ Preview displays clean valid status $\to$ `FetTimetableCommitter.CommitAsync` silently uses raw class name on unmapped section.
- **Counterarguments Examined**:
  The system allows unmapped sections to fall back to raw names by design in some configurations. However, defining public error codes in `FetTimetableErrorCodes` indicates an intent to surface section issues during preflight validation. Leaving them dead while preview displays 100% validity masks unmapped sections from the operator.
- **Concrete Fix Direction**:
  Either remove the dead error code constants from `FetTimetableErrorCodes` if raw fallback without preview warning is the desired design, or inject `IFetSectionMappingStore` into `FetTimetableValidator` to emit `SectionUnmatched` as a preview warning.
- **Verification Method**:
  Verify via static analysis that `SectionUnmatched` and `SectionAmbiguous` have zero references across the solution.

---

## 5. Intermediate Zoom Out

### Reconciliation with Initial Model
Initial inspection of the codebase raised two additional hypotheses that were investigated and subsequently discarded after verifying caller invariants:
1. *Hypothesis: Staged rows in `ImportStageStore` could become stale if underlying entities change before commit without detection.*
   *Verification*: Investigating `ImportPipeline.CommitAsync` confirmed that `CommitAsync` enforces fresh validation inside the commit transaction (`validator.ValidateAsync` is invoked against the live DbContext). If concurrent edits invalidate staged rows, fresh validation fails, and the unit of work aborts cleanly.
2. *Hypothesis: Nested transactions in `EfUnitOfWork` could cause SQLite transaction deadlock during batch commits.*
   *Verification*: `EfUnitOfWork.ExecuteInTransactionAsync` checks `_context.Database.CurrentTransaction`. If a transaction already exists, it reuses the ambient transaction rather than attempting to open a nested SQLite transaction.

### Summary of Systemic Observations
The import subsystem exhibits commendable adherence to core boundaries:
- In-memory staging via SHA-256 verified tokens correctly prevents unvalidated writes and prevents persistence of unapproved raw row payloads (ADR-0001, ADR-0002).
- Grade imports feature robust undo tracking through `grade_import_history` and `GradeImportUndoService`.
- FET teacher and section mapping workflows implement strong generation tracking and optimistic concurrency; however, FET subject mappings lagged behind that standard (R3-F1).
- The presentation layer properly decouples file decoding from business validation, though subtle cancellation token forwarding bugs (R3-F2) can impair UI responsiveness during batch operations.

---

## 6. Release Readiness

### Evidence-Supported Strengths
- **ADR Boundary Compliance**: The system strictly honors the rejection of raw persistent table retention. Data import preflight and staging remain entirely in-memory and ephemeral.
- **Transactional Atomicity**: Grade, Student, Absence, and FET commits execute within transactional units of work. Re-validation within the data transaction prevents stale preview commits.
- **Audit Trails**: Successful imports consistently log metadata (row counts, file hash, creator, timestamps) into `import_batches`.

### Gaps Requiring Remediation Prior to Release
1. **Critical Optimistic Concurrency Gap in FET Subject Mappings (R3-F1)**:
   Concurrent edits to timetables during subject mapping review can be silently overwritten due to the lack of an expected revision check in `FetSubjectMappingService.SaveAsync`.
2. **Batch Import Cancellation Responsiveness (R3-F2)**:
   Batch file imports do not propagate the user cancellation token into `_pipeline.CommitAsync`, preventing immediate abort of lengthy in-flight file commits.
3. **Attempt State Machine Incompleteness (R3-F3)**:
   Failure to transition aborted or crashed attempts to `ImportBatchStatus.Interrupted` leaves orphan `Started` records permanently in the audit history.

### Recommendation
The Import Center and FET subsystems demonstrate sound architectural foundations. Addressing findings **R3-F1** and **R3-F2** is strongly recommended prior to the production release of the timetable import feature, and implementing the startup sweep for **R3-F3** will ensure full compliance with ADR-0002 attempt lifecycle requirements.
