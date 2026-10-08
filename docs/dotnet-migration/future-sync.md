# Future sync design note (F16) — design only, no code

Cloud sync is **dropped** for v1: no Firebase/Firestore. This note preserves
the outbox / quarantine / id-map design for a possible future server.
Plan refs: §1 P6, §4 F16, §7 DROP set, §9 R7.

Electron evidence: `preload.js` exposes `sync:*` and `ownerTelemetry:*`
channels; `main/` contains `sync/`, `firebase/`, `licensing/` modules —
all in the DROP set (confirm channel-by-channel in P0.2).

## What survives in v1 (seam only)

- `ISyncService` interface in Application (ports) with **no implementation**.
- Per-entity `Id` / `CreatedAt` / `UpdatedAt` / `DeletedAt` (ISO-8601 UTC
  text, interceptor-set). Soft delete makes deletes ordinary updates, so
  there is no `DEL` tombstone problem for a future sync.
- Integer IDs kept (see §9.2 Q5); add GUID/`SyncId` only if sync is revived.

## Dropped tables (verify in P0.3)

`sync_*` (outbox, id_map, config, pull_state, quarantine, snapshots,
conflicts), `owner_sync_*`. They survive **only** as this design note.

## Future design sketch (if sync is ever revived)

1. **Outbox**: same-transaction event rows (EntityType, EntityId, Op,
   Payload, OccurredAtUtc, ActorUserId); a background sender pushes in
   order, marks Acked; never blocks the UI transaction.
2. **Id map**: server-id ↔ local-id pairs per entity; client creates with
   local id, reconciles on ack; conflicts resolved server-side with a
   per-entity version/last-writer rule documented before coding.
3. **Quarantine**: server-rejected or locally-invalid inbound rows held for
   operator review with reason codes; never silently dropped or auto-fixed.
4. **Deletes**: propagate as `DeletedAt` updates (soft), never hard deletes.
5. **Security**: per-device auth, TLS, no secrets in payloads; audit-log
   parity for synced mutations.

## Non-goals

No implementation, no schema for these tables, no Firestore references, no
sync UI. Revisit only via an explicit owner decision after v1.
