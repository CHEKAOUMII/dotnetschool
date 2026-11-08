# Durable import attempts and policy-selected raw evidence

Status: proposed. Date: 2026-11-04. Metadata-only implementation in progress; raw retention is not approved or enabled.

Current implemented scope and executed checks are tracked in [delivery status](../../.scratch/import-boundary/validation/progress.md). The evidence and policy sections below remain target requirements.

[ADR-0001](0001-import-boundary-and-raw-row-provenance.md) accepts the boundary. This proposal defines how ImportCenter tracks execution and retains source evidence without changing `Student` or grade undo identity. Its recommended design is explicit below; retention purpose, fields, roles, durations and backup obligations still require resolution in [ticket 05](../../.scratch/import-boundary/issues/05-raw-data-policy.md) before real raw retention can activate. Lifecycle details are frozen in ticket 02 before implementing the ledger; raw representation is proved in ticket 06 before its schema is finalized.

## Considered alternatives

| Option | Benefit | Cost and disposition |
| --- | --- | --- |
| Summary audit only | Small storage, already supported | Cannot explain original records or track all attempt outcomes. Retain compact audit, but it does not satisfy the requested provenance. |
| Policy-selected parsed records under a general batch | Direct row/cell diagnostics, bounded source evidence and data minimization | Extra storage and schema/adapter versioning; not byte-exact archival. Recommended first-release evidence strategy, conditional on policy. |
| Original content-addressed file plus locators/dispositions | Exact source preservation and possible later reparsing | Retains all personal data in the file; needs encrypted blob storage, access, lifecycle and parser-version management. Worth reconsidering if exact replay/archive becomes an explicit requirement; not the default first release. |
| Expand `GradeImportBatch` to every kind | Reuses an existing batch table | Its fields, result IDs and undo/change relationships are grade-specific. Prefer an additive general ledger with explicit new-grade links; do not overload old IDs. |

## Lifecycle and transaction ownership

One existing/evolved application orchestration point owns Started and terminal outcomes; committers return structured outcomes/details instead of independently emitting import audit events. Proposed states are Started, Succeeded, Partial, Rejected, NoOp, Failed, Cancelled and Interrupted; their transition rules and guard/preview cut points are in [the specification](../../.scratch/import-boundary/spec.md). A repeat hash is evidence of file equality, not proof that the selected destination needs no changes. Explicit retries are new attempts and still obey stage replay protections.

After authorization, commit Started in a short metadata transaction. Preserve current stage/context/source/year checks. If policy permits capture and a trustworthy snapshot is available, persist selected evidence in a short transaction before domain writes. Then perform fresh validation, accepted writes, per-input results, compact audit and terminal successful outcome in one data transaction. The owner has all source records, including rejected ones; a committer may receive only accepted canonical inputs.

After a confirmed rollback/cancellation, unwind the data transaction and ambient scope before conditionally writing Failed/Cancelled. Never start a competing SQLite writer inside the active data transaction or overwrite committed success after response loss. If the database cannot store the failure outcome, Started remains unresolved and the limitation is surfaced. On restart, mark Interrupted only when recovery proves that the old executor cannot still run and no terminal data commit exists; otherwise leave it unresolved. Do not replay automatically. A real process-termination test must validate these boundaries.

## Raw snapshot and representation

Retain only the policy-approved source fields, before source-to-canonical normalization, alongside the existing expiring in-memory stage. Preserve current invalidation, claim ownership and hash/path checks; a moved or changed source still requires another preview. Bound total staged memory and avoid plaintext spill files or a new durable preview cache.

Proposed child records such as `ImportBatchRow.RawRow` carry the versioned source record and original locator. Spreadsheet representation distinguishes original header/cell position, stored value/type and displayed text where available; date systems, leading zeros and optional formula/cached-value capture must be proved against actual reader support. XML representation is dialect-specific logical records with referenced locations, not arbitrary node counts. FET records can project to multiple placements and may depend on a consumed-file manifest. Missing reader facts remain explicitly unavailable. This evidence does not reconstruct the original source bytes.

Coverage distinguishes selected evidence retained, not captured, historical evidence unavailable and purged. Raw evidence captured before the data transaction can survive a failed attempt with incomplete final dispositions; retain it only under the effective policy. Never represent omitted fields or unavailable old records as complete raw provenance.

## Access, retention, and historical data

No effective policy means no real raw retention. The policy must specify purpose, allowed fields, raw-read/export roles and academic scope, retention period/start, rejected/failed handling, stricter-policy changes, metadata retention and backup/restore expiry. Authorization and expiry are enforced at application query boundaries; storage uses the existing encrypted database and backup mechanisms. Reusing audit-log retention or assuming import writers may read raw evidence is not justified.

Expire access before scheduled purge, delete payloads in bounded resumable work, and preserve batch outcomes and grade undo records. Apply current restrictions after restoring older backups. Live deletion does not promise forensic erasure of SQLite free pages/WAL or external copies; backup obligations must be explicit before activation. [CNDP conditions](https://www.cndp.ma/conditions/) inform the institutional policy review without this ADR claiming a legal applicability determination.

Use additive migrations and a distinct general batch ID. Keep old grade and audit records readable through legacy history, label missing evidence honestly, and link new executions explicitly. Do not fabricate old raw records, infer complete historical outcomes, or match old records by filename/hash/time alone. Generic audit/change interception must never serialize raw child payloads.

## Consequences and adoption

This design adds evidence/metadata transactions, recovery cases, storage growth and a controlled personal-data copy. It permits metadata-only delivery while retention questions are unresolved, preserves current domain/undo semantics, and gives source translation a clear owner. The [delivery plan](../../.scratch/import-boundary/plan.md) sequences ledger/lifecycle, controlled evidence, typed inputs, then UI decoupling; required policy and verification gates cannot be replaced by a successful build alone.
