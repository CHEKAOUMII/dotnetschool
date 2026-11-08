# 08 — Enforce raw access, expiry, purge and restore behavior

Status: ready-for-agent
Type: task
Blocked by: 07
Spec: [Section 8](../spec.md)
Plan: [Delivery plan](../plan.md)

## Outcome

The raw-retention release gate is enforceable in Application and storage, including after restart/restore.

## Work

- Enforce policy-approved role, school-year/cycle and expiry rules on every raw read/export path. Do not rely on WPF visibility or grant all import writers raw access.
- Make missing/invalid policy fail closed for real raw retention; protect any synthetic-only development path from production activation.
- Purge expired payloads in bounded, resumable, idempotent work under database lifecycle coordination. Keep batch metadata and grade undo rows; do not reuse audit-log retention values/minimums for raw evidence.
- Emit compact policy/purge audit summaries without payloads or identifying field values. Define current-policy effects when retention is shortened.
- Apply current expiry/access decisions after restoring an older encrypted backup and before raw read/export. Document live deletion versus WAL/free pages/older external copies, backup ageing and any exceptions from the resolved policy.
- Keep metadata retention separate and prevent its purge from orphaning grade links. Do not add a general evidence browser/export product feature beyond the required access boundary.

## Acceptance and verification

- With injected time, expired raw is unreadable before purge, remains unreadable after interrupted purge/restart, and is not resurrected by restore. No sleeps are needed.
- Direct service calls by unauthorized actors are refused; authorized access is scoped. Audit/log/error output stays free of raw values.
- Deleting expired evidence leaves counts, lifecycle outcomes, old/new grade undo and mappings intact. Purge does not compete unsafely with an active import/backup.
- The effective policy, SQLCipher storage/backup behavior and required tests are recorded before real raw retention can activate. This closes milestone B, not the entire feature.

## Comments

Do not promise forensic erasure of existing backups or SQLite pages. If backup policy is unresolved, the activation gate remains closed rather than quietly narrowing the promise.
