# Code review: ImportCenter separation of concerns and coupling

## Summary

The current import boundary needs work to meet batch 1, "الاستيراد حدّ، لا بوابة". Reader, validator, and committer ports already separate file I/O from persistence, but the UI still interprets source-specific identities and serialized data, and durable provenance is grade-specific rather than an import-wide batch ledger.

Scope: the observed working tree, including pre-existing uncommitted changes, on 2026-11-04. This is a review against the owner's requested architecture, not a review of a particular commit diff. Production code and tests are unchanged by this review. Evidence is static source inspection; no build or tests were run. Target gaps below are missing requested capabilities, separate from the P2 maintenance/design ratings; no special redefinition of P1 is used.

Reproducibility limitation: the working tree was not frozen at the original inspection. The planning base is `ddf2aeb5bfe51cf059e39d77c1cd25dffdd6ceb7`, which does not include the uncommitted evidence. Line links are navigation aids, not immutable proof. Each finding identifies stable symbols below; [implementation ticket 01](../../.scratch/import-boundary/issues/01-evidence-and-regression-baseline.md) captures a source/patch/hash baseline and checks drift before implementation. A later snapshot must not be described as recovery of the earlier uncaptured tree.

## Critical findings

No critical correctness/security defect was established by this review. The requested capability gaps and design risks follow.

## Important findings

### 1. Target gap — Import-wide durable batches are missing

Stable symbols: `GradesCommitter.CommitAsync`, `StudentsCommitter.CommitAsync`, `PprTeachersCommitter.CreateCommitResult`, `FetTimetableCommitter.CreateSavedResult`, `EfImportAuditSink.RecordCommittedAsync`.

- Evidence: [GradesCommitter.cs](../../dotnet/src/Pencil2.Application/ImportCenter/GradesCommitter.cs#L154) creates a real `GradeImportBatch` and returns its ID. Its table is configured in [LookupChildEntityConfigurations.cs](../../dotnet/src/Pencil2.Infrastructure/Data/LookupChildEntityConfigurations.cs#L130). In contrast, [StudentsCommitter.cs](../../dotnet/src/Pencil2.Application/ImportCenter/StudentsCommitter.cs#L118), [PprTeachersCommitter.cs](../../dotnet/src/Pencil2.Application/ImportCenter/Ppr/PprTeachersCommitter.cs#L298), and [FetTimetableCommitter.cs](../../dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTimetableCommitter.cs#L572) return results without durable batch IDs.
- Trigger/impact: import students, staff, or a timetable, then reopen import history. [EfImportAuditSink.cs](../../dotnet/src/Pencil2.Infrastructure/Audit/EfImportAuditSink.cs#L35) stores summary counts and a filename, with `EntityId` equal to the kind for non-grade imports. Each audit event still has its own identity, but it is not a batch with source-row and outcome links. [ImportStageStore.cs](../../dotnet/src/Pencil2.Application/ImportCenter/ImportStageStore.cs#L39) is an in-memory dictionary with expiry; it cannot supply durable provenance after restart. Failed/blocked attempts return failures before the successful-import audit path in [ImportPipeline.cs](../../dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs#L783).
- Principle violated: the requested traceability responsibility has no import-wide owner; audit history, preview staging, and grade undo implement different partial responsibilities.
- Suggested fix: introduce an application-owned batch persistence port, backed by Infrastructure, for every actual import execution and a universal batch ID in results. Keep grade-specific change/undo links. Record a durable attempt and finalize its outcome; make successful data plus batch completion atomic, and retain failed status outside the rolled-back data transaction. Keep previews distinct from committed imports.

### 2. Target gap — The original source row cannot be recovered from the current row contract

Stable symbols: `XlsxReader.ReadWorkbook`, `ImportRow`, `ImportPipeline.CommitValidatedAsync`, `GradeImportChange`.

- Evidence: [XlsxReader.cs](../../dotnet/src/Pencil2.Infrastructure/ImportCenter/Readers/XlsxReader.cs#L121) copies only bound columns into `values`, adds metadata fallbacks, maps aliases, and assigns a synthetic `overallRowIndex`. Original unmapped columns and physical worksheet row coordinates are not carried into the returned `ImportRow`. [ImportPipeline.cs](../../dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs#L53) provides only `RowNumber` and a string dictionary. Its commit path removes row-scope rejects before calling a committer at line 864. [GradeImportEntities.cs](../../dotnet/src/Pencil2.Domain/Grading/GradeImportEntities.cs#L45) keeps changed cell values, not raw imported records.
- Trigger/impact: investigate why a source record was rejected, matched, or normalized after the file is moved or the process restarts. Neither the summary audit nor grade old/new values can explain the original cell/header context. Saving `ImportRow.Values` now would preserve an already transformed projection rather than the raw source row.
- Principle violated: provenance is lost at the adapter boundary; transformed application input and original evidence are conflated.
- Suggested fix: capture policy-approved source fields before projection/normalization, with original source locators, and persist them as children of the batch, including eligible rejected records and their diagnostics. Pass typed canonical payloads onward. Unmapped columns are not automatically retained; identify capture limitations explicitly. Treat exact-file archival as a separate capability; a parsed raw row does not reproduce the original workbook bytes.

### 3. P2 — NotesCC interpretation and duplicate selection live in the UI assembly

Stable symbols: `ImportBatchPlanner.ResolveDestination`, `BuildDestination`, `DuplicateKey`, `ResolveTimestamp`, and `ImportCenterViewModel.LoadBatchAsync`.

- Evidence: [ImportBatchPlanner.cs](../../dotnet/src/Pencil2.App/ImportCenter/ImportBatchPlanner.cs#L129) resolves `NotesCcYear` and `NotesCcCycle`; line 171 resolves source subject labels; line 190 computes duplicate keys using source codes, normalized labels, and NotesCC semester resolution. Line 23 recognizes the source filename's timestamp convention. These decisions are used by [ImportCenterViewModel.Batch.cs](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.Batch.cs#L293) to prepare the actual import queue.
- Trigger/impact: a source naming or identity convention changes. Import grouping and which duplicate file is selected now require edits in Presentation as well as source interpretation code. An alternate client must reproduce these rules.
- Principle violated: source translation and import policy leak into presentation; the planner mixes application decisions with view-state updates.
- Suggested fix: move source identity resolution, timestamp extraction, grouping, and duplicate selection into the application import boundary. Return canonical file descriptors and duplicate decisions. The UI retains file selection, localization, progress, and collection binding. File filters and showing "Massar" to users are not themselves coupling defects.

### 4. P2 — FET card rendering depends on persisted JSON and internal row keys

Stable symbols: `ImportCenterViewModel.ReadFetCardsAsync`, `ReadFetTeacherCounts`, and `FindSkippedCycle`.

- Evidence: [ImportCenterViewModel.Fet.cs](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.Fet.cs#L388) loads teacher/timetable records, tests the source marker `"agent_xml"`, and passes `TimetableDataRow.DataJson` to a JSON parser. At line 820, `ReadFetTeacherCounts` knows `"teachers"` and `"unresolvedTeacherKeys"`; at line 799, `FindSkippedCycle` reads the adapter key `"class_cycle"`.
- Trigger/impact: a timetable storage schema or reader key changes. Import card counts, mapping preparation, and cycle-switch suggestions depend on those representation details despite unchanged screen requirements. This is persisted/internal JSON coupling, not evidence that the UI directly parses FET XML.
- Principle violated: presentation depends on source/storage representations instead of application query results.
- Suggested fix: expose typed import-status/mapping query results and typed skipped-cycle information in the review report. Keep JSON decoding and source-marker interpretation behind that query. The UI should format counts and display the returned destination.

### 5. P2 — The shared dictionary is a transport bag, not a canonical payload

Stable symbols: `ImportRow`, `StudentsValidator.ValidateAsync`, and `StudentsCommitter.CommitAsync`.

- Evidence: `ImportRow(int RowNumber, IReadOnlyDictionary<string, string?> Values)` in [ImportPipeline.cs](../../dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs#L53) reaches both validator and committer. [StudentsValidator.cs](../../dotnet/src/Pencil2.Application/ImportCenter/StudentsValidator.cs#L41) normalizes the student code and assembles names from `first_name`/`family_name`; [StudentsCommitter.cs](../../dotnet/src/Pencil2.Application/ImportCenter/StudentsCommitter.cs#L41) repeats those interpretations, parses the date, and calls `MassarTemplateMatcher.NormalizeLevel` at line 71.
- Trigger/impact: add another student source, or change name/date/source-level interpretation. The writer remains coupled to import text conventions, with multiple consumers interpreting dictionary keys. Compiler checks do not protect the adapter-to-validator-to-service contract. This is a maintenance risk; no mismatched saved value was established during this review.
- Principle violated: translation continues downstream of the adapter; duplicated interpretation makes the boundary shallow.
- Suggested fix: normalize once into a typed student import payload, validate it, and apply it through the application write use case. Use a shared envelope plus payloads per import kind rather than one nullable catch-all DTO for students, staff, grades, and schedules. Keep the existing server-owned stage/hash/revalidation guarantees.

### 6. P2 — Absence-specific audit knowledge is split between the pipeline and committer

Stable symbols: `ImportPipeline.CommitValidatedAsync`, `AbsencesCommitter.CommitAsync`, and `IImportAuditSink.RecordAbsenceImportedAsync`. This is a lifecycle prerequisite for target gap 1, not a claim of broken absence auditing; P2 reflects the cross-module change cost.

- Evidence: [ImportPipeline.cs](../../dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs#L877) explicitly excludes `ImportKind.Absences` from its audit call. [AbsencesCommitter.cs](../../dotnet/src/Pencil2.Application/ImportCenter/Absences/AbsencesCommitter.cs#L167) separately assembles audit details including `absence.layout` and calls `RecordAbsenceImportedAsync`. That method is also part of the common audit port in [ImportAudit.cs](../../dotnet/src/Pencil2.Application/ImportCenter/ImportAudit.cs#L16).
- Trigger/impact: add import-wide batch/raw-row persistence or another import-specific audit summary. Lifecycle rules require coordinated special cases in orchestration, a concrete committer, and the audit contract. Missing the exclusion risks duplicate events; missing the committer hook risks no event. The current absence path is present, so this is not a claim that absence imports are unaudited.
- Principle violated: one lifecycle concern has multiple owners and kind-specific dispatch leaks into the generic pipeline.
- Suggested fix: return typed commit outcome details from committers and let one application orchestration point own batch finalization and compact audit emission. Preserve the current one-event behavior and transaction boundary.

## Nits

None reported. This review prioritizes boundaries and traceability over naming or function-length rules.

## What's good

- `IImportReader`, `IImportValidator`, and `IImportCommitter` are application-owned contracts; concrete workbook/XML readers are in Infrastructure. Composition registers real implementations in [AppComposition.cs](../../dotnet/src/Pencil2.App/Services/AppComposition.cs#L167).
- `CommitAsync` claims an opaque token, checks the source hash, revalidates staged rows, and joins the unit of work when auditing. These guards should survive any DTO or ledger changes; the current production path already groups commit/audit in a transaction.
- Grade imports have actual batch IDs, source hashes, actor/context information, and cell-level change records. Extend this foundation without breaking undo history.
- `Student` contains domain data rather than an Excel-column bag or XML fragments. Its `Code` and multilingual names are valid domain concepts; source-alias comments alone do not establish runtime source-schema coupling.
- Infrastructure owns XML parsing. [SafeXml.cs](../../dotnet/src/Pencil2.Infrastructure/ImportCenter/Readers/SafeXml.cs) provides bounded loading and prohibited-DTD handling; the review found no direct ClosedXML, XML-element, or CNE-header parsing in the ImportCenter UI.

## Target and adoption order

The accepted boundary is [ADR-0001](../adr/0001-import-boundary-and-raw-row-provenance.md). Persistence/lifecycle/retention details are separately [proposed in ADR-0002](../adr/0002-import-attempt-lifecycle-and-raw-retention.md). The owner's accepted feedback is captured in the [detailed plan](../../.scratch/import-boundary/plan.md) and [implementation specification](../../.scratch/import-boundary/spec.md); neither claims completed implementation.

1. Capture source evidence/baseline and resolve lifecycle ownership; deliver the general metadata ledger and its atomic outcomes without requiring the typed-payload rewrite.
2. Resolve the raw-data policy, prove representation/staging, persist selected source records and enforce access/expiry/backup behavior before real raw-retention activation.
3. Introduce typed inputs incrementally by kind while preserving source references, current business rules and grade undo.
4. Move NotesCC planning and FET status/skip interpretation behind application results; simplify ViewModels and verify mixed old/new history.

Future verification includes equivalent canonical inputs from different layouts; rejected-record traceability after restart; distinct attempts for repeated hashes without hash-only NoOp assumptions; failed/interrupted transaction recovery; historical data without raw records; bulk-write resource costs; denied/expired access and resumable purge; backup restore expiry; and unchanged grade undo/audit behavior. The plan assigns each to a delivery ticket. These are proposed checks, not tests run during this review.

Existing migration decisions D-HP4 keep audit summaries compact; D-RF25 explicitly describes row-list readers as temporary and protects opaque staging. The accepted boundary preserves those guarantees. The raw-storage proposal introduces separate selected provenance with a policy gate; it is not unconditional retention of all source columns or a full-file archive. This plan covers supported ImportCenter execution, not the independent legacy database migration utilities.

## Delegated review coverage

- AGY-CHEKAOUMI-PRO, `gemini-3.8-flash`, `thinking_level=high`: no detailed result was available for this assessment; cancellation was requested at the planning cutoff. No findings are attributed to this run and no replacement review is required by the plan.
- OpenCode, `opencode/crouton-alpha-free`, `variant=max`: the run completed with progress observations rather than the requested line-referenced findings. Its grade-provenance observation was treated as a lead, not a completed audit. The parent independently verified the findings above against source.

## Verification scope

- Inspected reader/validator/committer contracts, stage ownership, commit/audit transaction paths, grade batch/change mapping, and the named UI source-decoding paths.
- Checked source comments against the inspected implementation; excluded style-only findings and distinguished shared envelopes from a catch-all payload.
- Parent source findings can guide planning despite incomplete delegated coverage. They do not certify runtime correctness, complete repository coverage or a reproducible historical working tree.
- No build, runtime tests, UI automation or performance measurements were run for this review or the documentation-only planning pass.
