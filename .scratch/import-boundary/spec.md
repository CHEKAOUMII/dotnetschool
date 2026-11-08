# Import boundary and durable provenance — batch 1

Status: proposed implementation specification
Date: 2026-11-04
Scope: metadata implementation in progress; raw-evidence retention remains inactive.

Implementation evidence and remaining gates: [current delivery status](validation/progress.md). Requirements below describe the full target, not a claim that every milestone is implemented.

[Delivery plan](plan.md) · [Source review](../../docs/reviews/import-boundary-review-2026-11-04.md) · [Accepted boundary](../../docs/adr/0001-import-boundary-and-raw-row-provenance.md) · [Proposed persistence decision](../../docs/adr/0002-import-attempt-lifecycle-and-raw-retention.md)

## 1. Outcome and scope

Make ImportCenter a boundary: source readers/adapters translate files into application inputs, validators enforce rules, and application services perform authorized writes. The UI receives typed previews, planning decisions, status summaries, and results. Source column aliases, XML structure, serialized storage layout, and source-specific name/code conversion stay behind that boundary. Student identifiers and multilingual names remain legitimate domain data.

Cover all currently wired ImportCenter flows: Massar students, student status, NotesCC grades, monthly absences, PPR staff, and FET timetables, including single-file and folder/batch entry points. Preserve CSV/XLS/XLSX and accepted FET source/companion variants. Excel is a format used by source templates, not a mutually exclusive business import kind. An execution of a FET source bundle is one import, even if it consumes companion files. A folder queue contains multiple executions; it is not one database transaction.

The separate Electron database migration/Attadbir import paths and unsupported Orientation flow are outside this delivery. Inventory them in ticket 01 and document that "every import" in this specification means every supported ImportCenter execution, not every migration utility in the repository. Adding a new supported ImportCenter kind must include the same lifecycle contract.

No new general ETL framework, plugin system, server synchronization, generic undo for all kinds, full-file archive, or unrelated business-rule changes. Keep grade undo; do not invent undo for timetables or staff.

## 2. Non-negotiable existing guarantees

1. Application authorization, actor ownership, data school year, education cycle, context revision, and closed-year protections remain authoritative. Preview destination information never silently changes session context.
2. Stage tokens remain opaque, expiring, application-owned, and protected by atomic claim. Session changes invalidate pending stages; a claimed successful execution retains its current allowed completion behavior.
3. Preserve source-hash checks, fresh validation inside the data transaction, replacement/change confirmations, and the existing retry/replay error contracts. Add fingerprints for actually consumed companion files when the adapter contract is upgraded; do not weaken the primary-file check.
4. Domain writes and the successful batch outcome plus compact import audit are atomic. An audit/finalization failure rolls back domain writes.
5. Preserve row-scope versus cell-scope rejection, partial acceptance, mappings, timetable identity/revision metadata, and grade batch/change/undo IDs.
6. Do not put source payloads in `Student`, audit JSON, log messages, exception text, analytics, or temporary plaintext files.
7. A planning document is not test evidence. All checks below are future implementation acceptance criteria.

## 3. Proposed vocabulary and ownership

These names describe proposed contracts, not APIs that already exist.

- **Preview:** an inspection of source data with an expiring stage; no durable execution batch is created by preview alone.
- **Execution attempt / ImportBatch:** one authenticated, authorized explicit request to execute an import against a destination. Retrying explicitly creates a new attempt. Folder files each have their own attempt; a FET bundle has one attempt.
- **Source record:** one physical spreadsheet row or a source-defined logical XML record, before source-to-canonical normalization. One record may produce multiple grade cells or timetable placements.
- **Canonical payload:** typed application input for one import kind. Different kinds share an envelope, not a catch-all student DTO.
- **Raw evidence:** the policy-approved subset of source values, source locators, and interpretation metadata. It is not a full-file archive or proof that every source column was retained.

One application orchestration point owns attempt creation/finalization and compact audit emission. Readers own file I/O and translation; validators own validation; committers coordinate the existing write use cases/stores. Infrastructure implements persistence and parsing. Presentation selects files, displays progress/diagnostics, asks for existing confirmations, and invokes commands.

Existing `ImportPipeline` can evolve to own orchestration; do not add another pass-through pipeline merely to rename it. In particular, bring absence-specific import-audit emission back under that owner without losing its structured details or duplicating its event.

## 4. Proposed lifecycle contract

| Outcome | Meaning | Domain writes from this attempt |
| --- | --- | --- |
| Started | Durable attempt exists; no terminal outcome yet | Not implied |
| Succeeded | Execution committed all accepted work without rejected/skipped work | Committed |
| Partial | Some work committed, and some input was rejected/skipped | Committed subset |
| Rejected | A guard/validation refused execution, or no usable input remained | None |
| NoOp | Validated execution explicitly established that no changes were necessary | None |
| Failed | Execution failed and rollback/no-write outcome is confirmed | None |
| Cancelled | User cancellation completed and no commit occurred | None |
| Interrupted | Original executor can no longer run; no terminal commit exists | None under the new atomic contract |

`Started` may transition once to a terminal outcome. Only a verified surviving committed outcome establishes success; cancellation or response loss after commit must not overwrite it. Keep grade undo as a separate later action rather than rewriting the original successful import as a failure.

Do not infer `NoOp` from a repeated hash or from the existing `ImportSaveState.NoneSaved` alone. Committers must distinguish a valid unchanged result from validation rejection. Keep current public save-state/error behavior until a separately reviewed compatibility change is necessary; lifecycle status is a new, explicit field, not a silent reinterpretation of the old result.

Authorization remains before import-data persistence. Requests denied authentication/import permission do not create batches or read source evidence. After authorization, record explicit execution requests rejected for expired/unknown/replayed tokens, context mismatch, changed/missing sources, closed years, or blocked validation. Use only trusted known metadata; an expired token may yield a batch without a source hash/kind/destination, with the stable refusal code. Never accept caller-supplied rows or guessed metadata to fill those gaps. Preview parse errors are still preview failures, not execution batches.

Two concurrent requests may create two attempt records, but the stage claim permits only one data execution; the loser is Rejected. Same-context retries after a confirmed failure/cancellation remain possible under current stage rules and receive a new attempt ID. Do not add a second idempotency protocol on top of stage tokens.

## 5. Transactions, raw handoff, and recovery

1. Authorize using the current trusted actor. Create `Started` in a short committed metadata transaction outside the later data unit of work. If this fails, abort before domain writes.
2. Claim/validate the stage and preserve current context/hash/year guards. A guard refusal finalizes Rejected with zero domain writes. If no trusted source snapshot is available, record why raw evidence is unavailable.
3. When an effective retention policy permits raw storage, persist the bounded, immutable source snapshot of the claimed stage in a short all-or-nothing evidence transaction, before domain writes and before dropping rejected rows. Preflight refusals may have no stored raw evidence; represent that explicitly. If evidence persistence is required for this enabled kind and fails, abort the import rather than silently losing evidence.
4. Execute fresh validation, accepted domain writes, per-record/cell dispositions, compact audit, and terminal success/partial/no-op outcome through the existing ambient data unit of work. Only this transaction may establish committed success. All source records remain available to the orchestration owner; a committer may receive only accepted canonical inputs.
5. If step 4 throws or is cancelled, fully unwind/dispose that transaction and ambient scope before writing Failed/Cancelled in a new short metadata transaction. Use conditional finalization so it cannot replace an already committed outcome. Do not open a competing SQLite writer while the data transaction is active. Use bounded cleanup independent of the already-cancelled request token; preserve cancellation/error behavior to the caller.
6. If terminal metadata cannot be written, preserve Started, report/log the reference without raw data, and reconcile later. Do not claim reliable failure persistence when the database itself is unavailable.

On restart, reconcile Started attempts only after SQLite recovery and proof that the previous executor cannot still run. Reuse an existing exclusive application/database-lifecycle mechanism if it supplies that proof; do not assume an in-process gate excludes another process. If exclusivity cannot be established, leave the record unresolved rather than guessing Failed/Interrupted. Do not automatically replay it. A crash after the data commit already has a terminal outcome in that transaction; a crash before it must not leave domain writes for that attempt. Raw records stored before a crash can remain without a final disposition and expire normally.

## 6. Raw representation and stage lifetime

Recommended storage is policy-selected source records in the existing encrypted database, as children of a general batch, with versioned schema and source adapter identity. No unconditional retention of unmapped columns. Capture before normalization while retaining original source field identity for allowed fields.

Recommended handoff: retain the allowed raw snapshot with the existing canonical stage data in memory until execution, cancellation, context invalidation, expiry, or process exit. Keep the current expiry; do not extend it or add a durable preview cache. Budget total retained bytes across stages, not just one row/file. Do not spill plaintext to disk. If source movement/change violates existing hash/path guards, reject and require a new preview; do not use cached raw data as permission to bypass those guards. A snapshot released from the registry remains owned by a currently claimed execution until it completes.

| Source | Required representation decision |
| --- | --- |
| XLSX/XLS | Original sheet identity and physical row/column; original header; stored value/type and display text where exposed. Define date-system/serial and number-format treatment so identifiers with leading zeros remain explainable. Formula text/cached results require explicit policy inclusion and reader support; never recalculate, follow external links, or fabricate a value the reader cannot expose. |
| CSV | Original logical record/field location and header, selected decoded values, decoding/adapter version; retain conversion limitations without storing an unrestricted original line. |
| PPR | Define a logical person record and its related permitted activity/service fields; stable locators reference the relevant source tables/records. Do not copy the entire personnel subtree by default. |
| FET/XML | Define the source dialect's logical activity or timetable entry, with permitted referenced teacher/group/placement evidence and locators. Preserve one-to-many projection links and the consumed-file manifest; do not fabricate a universal XML row number. |

Ticket 06 must prove these representations using supported reader APIs and synthetic fixtures before freezing the storage schema. Missing reader-level facts are marked unavailable; exact byte reconstruction remains out of scope.

## 7. Data model and historical compatibility

Proposed model, to be finalized by tickets 02–03 and 06:

- `ImportBatch`: a new general ID, nullable trusted kind/source metadata when unresolved, actor, bound data context where known, timestamps, source hash/manifest, adapter version, lifecycle outcome/reason, counters with explicit units, raw coverage/policy version/expiry, optional retry relation.
- `ImportBatchRow`: batch ID plus stable source-record identity and source locator, versioned permitted `RawRow`, diagnostics/disposition, and projection references where known. Grade cells and FET placements may have multiple results per record; row, cell, and placement counts are not interchangeable.
- Raw coverage distinguishes selected fields retained, not captured, unavailable for legacy data, and purged. A null payload must not masquerade as an empty original row. Purging evidence must not erase batch outcomes or grade undo/change rows.

Use additive migrations. Keep `GradeImportBatch.Id`, `GradeImportChange.BatchId`, and `GradeRecord.ImportBatchId` meanings and existing values. Add an explicitly named general `ImportBatchId`/link rather than reusing the existing grade-only `ImportCommitResult.BatchId` integer. Nullable additive links permit old data and staged rollout.

Historical grade batches may have optional deterministic links when backed by existing trusted identifiers, but do not manufacture original rows or imply a proven complete outcome from incomplete historical counts. Recommended first release: leave old grade batches/audit events available through the legacy history path, label raw provenance unavailable, and link new grade executions to the general ledger. Do not match old batches/events merely by filename, hash, or approximate timestamp. Store any later backfill decision separately.

Batch metadata is distinct from the compact audit log and its retention period. Keep the one existing Imported event for a data-writing import and no newly fabricated successful event for rejection/no-op. The new ledger represents those outcomes. Preserve old grade audit IDs for undo; expose typed history items so the UI need not decode audit JSON or infer entity-type identity.

## 8. Privacy gate and release conditions

Before retaining real raw evidence, record an effective policy covering purpose, allowed fields by source, raw access roles/scope, retention duration and start time, separate metadata retention, rejected/failed-attempt handling, and backup/restore handling. Do not pick an arbitrary number of days or copy the audit-log retention default. Confirm applicable institutional/CNDP obligations as part of that policy decision; this specification is not a legal applicability determination. [CNDP conditions](https://www.cndp.ma/conditions/) are the primary reference.

Until ticket 05 is resolved and ticket 08 verifies enforcement, real raw retention stays inactive. Metadata-only ledger work and synthetic-fixture development can proceed. Raw query/export permissions require application checks, not merely hidden UI; an import writer is not automatically a raw-evidence reader. Policy changes and purges emit compact non-payload audit summaries.

Purge expired payloads in bounded batches using the database lifecycle/transaction machinery; enforce expiry on reads even before physical purge runs. Retry interrupted purges idempotently. Do not cascade into grades/undo. Keep policy snapshots so existing batches remain interpretable; define how a later stricter policy shortens retention. Validate restore against current expiry before raw access resumes. Document that deletion from the live database is not immediate forensic erasure of SQLite pages/WAL or external backup copies; backup retention is a separate obligation.

## 9. Verification and completion

The [plan](plan.md) maps scenarios to tickets and delivery gates. Completion requires supported kinds to return general attempt IDs, typed application boundaries, no source/schema decoding in ImportCenter UI, verified historical grade undo, durable outcomes after restart, correct row/cell provenance and purge behavior, and a documented resolved privacy policy before any real raw retention. If that policy remains unresolved, deliver only the metadata milestone and mark the raw-provenance milestone incomplete.

Interacting specifications remain authoritative for their own scope: [academic-context import boundaries](../ssot-academic-context/issues/06-import-destination-boundaries.md) and [timetable importer integration](../timetable-rebuild/issues/09-import-and-consumer-integration.md). Rebase the implementation against their actual state rather than reintroducing earlier destination-switching or timetable JSON conventions.
