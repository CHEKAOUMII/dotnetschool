# 04 — Integrate all supported executions, audit ownership and recovery

Status: ready-for-agent
Type: task
Blocked by: 03
Spec: [Sections 2, 4–5 and 7](../spec.md)
Plan: [Delivery plan](../plan.md)

## Outcome

Every supported ImportCenter execution has a durable attempt, with correct transaction and recovery semantics. This is milestone A; raw retention stays inactive.

## Delivery slices

1. Wire Massar students through the new lifecycle; keep reader/validator dictionary compatibility.
2. Wire grades and explicit old/new batch linkage; prove existing undo behavior.
3. Wire absences and move their import-audit emission to the common owner without losing layout/month/count details.
4. Wire PPR, FET bundles and student status, including folder queues and per-kind result units.
5. Wire startup/recovery and typed metadata history queries, preserving legacy history fallbacks.

## Acceptance and verification

- Started is committed before domain writes; data, compact audit and terminal successful outcome commit or roll back together. Preserve one Imported event for actual data-writing imports and current no-event semantics for no-op/rejected attempts.
- Authorized expired/replayed token, context/hash/year refusal, blocked validation, valid unchanged outcome, partial acceptance, user cancellation and infrastructure failure have distinct expected outcomes with zero unauthorized domain writes.
- Same hash produces a fresh attempt under existing write semantics; it does not skip validation or force NoOp. Concurrent token use cannot double-write domain data. Per-file folder attempts remain independently committed.
- After rollback/disposal, failure finalization uses a bounded uncancelled cleanup path and conditional update. If it fails, Started remains visible for recovery; no false success or failure is reported as durable.
- Process-termination tests stop before Started commit, after Started, before/after data commit and before UI response. Reopen the file and verify outcomes plus actual rows. A thrown exception alone is not crash evidence.
- Recovery never marks a live executor failed, never replays automatically, and leaves cases unresolved when ownership proof is absent.
- Existing stage expiry/invalidation, source hash, actor/cycle/year, confirmation, grade undo and FET revision tests pass.

## Comments

Keep each slice reviewable. If importing Failed metadata is impossible because the database is unavailable, preserve the original error and record the diagnostic reference without raw content; do not hide the limitation.

- 2026-11-04: Pipeline lifecycle and single-owner absence audit are implemented,
  with parent review corrections. Typed metadata history is registered through
  an own-actor/session-year/cycle application boundary; WPF history remains on
  its existing path until ticket 10. The real SQLCipher pipeline/crash suite
  passed in the corrected full Infrastructure run (723 tests), including four
  child-process termination points. Application fake-unit tests remain separate
  orchestration evidence. Full Domain/Application/App suites also passed; see
  [executed gates](../validation/progress.md).
  No startup reconciliation is enabled without executor-exclusion proof.
