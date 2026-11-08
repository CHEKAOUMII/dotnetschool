# 03 — Add general batch persistence without changing grade identity

Status: ready-for-agent
Type: task
Blocked by: 02
Spec: [Section 7](../spec.md)
Plan: [Delivery plan](../plan.md)

## Outcome

Additive metadata storage and an application-owned port for durable attempts; old grade history remains valid.

## Work

- Add the general batch model/configuration and additive migration after the actual latest migration at implementation time. Do not hard-code a migration number from this plan or regenerate the baseline.
- Persist the resolved lifecycle fields, trusted context, source metadata when known, timestamps, reason codes, explicit counts, and raw-coverage marker. Permit unavailable source metadata for a rejected expired token; never invent it.
- Add conditional terminal updates and batch queries through application contracts implemented in Infrastructure. Support short standalone operations and joining the existing unit for terminal success; test both.
- Scope history/lookup queries through application authorization and known academic context; attempts with unresolved source context must not become globally visible by default. Minimize metadata too: do not persist unrestricted local file paths or raw exception details as substitute source identity.
- Add a distinctly named general ID/link alongside the grade-only ID. Preserve `GradeImportBatch.Id`, `GradeImportChange.BatchId`, `GradeRecord.ImportBatchId`, and the existing `ImportCommitResult.BatchId` meaning.
- Leave old grade batches/audit events intact with unavailable raw provenance. New grade executions may acquire explicit links; do not backfill old associations by filename/hash/time heuristics or fabricate lifecycle precision.

## Acceptance and verification

- Fresh and representative pre-upgrade SQLCipher databases migrate successfully and retain old IDs, counts, undo links and audit readability.
- Standalone Started survives reopening; terminal updates cannot overwrite another terminal outcome.
- A failed outer data unit rolls back a proposed terminal success. No raw payload is stored or new import business behavior enabled in this ticket.

## Comments

This is the persistence foundation; lifecycle wiring belongs to ticket 04. Historical record counts are not automatically evidence that an old import had zero rejected rows.

- 2026-11-04: Lane B delivered metadata mapping/store, migration 0020,
  registration, the narrow closed-year exemption and SQLCipher test source.
  Parent review tightened Started invariants and added a real two-store race.
  Subsequent parent verification passed the reviewed solution build and 14
  SQLCipher ledger/migration/audit tests, including rollback and terminal-update
  concurrency. A typed authorized history reader/service is now implemented;
  its scope/order/cap database tests passed. Final Release build has zero
  warnings/errors, and the corrected complete Infrastructure suite passed 723.
  See [delivery status](../validation/progress.md) for the separate full project
  runs and remaining milestone scope.
