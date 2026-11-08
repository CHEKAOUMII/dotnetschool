# 02 — Define attempt lifecycle and one application owner

Status: ready-for-agent
Type: task
Blocked by: 01
Spec: [Sections 3–5](../spec.md)
Plan: [Delivery plan](../plan.md)

## Outcome

An implementation-ready lifecycle contract, independent of raw retention and the typed-payload rewrite.

## Work

- Freeze the proposed states/allowed transitions and map every existing kind's result to them without silently changing current public save states, errors, or counters. Distinguish NoOp, rejection, confirmed failure, cancellation and unresolved interruption.
- Define the authorized execution cut point, minimal trusted metadata for expired tokens, same-token concurrency/replay, explicit retry IDs, and no batch for preview-only failures. No hash-only deduplication.
- Select one orchestration owner, preferably the existing pipeline. Define the structured committer outcome needed for per-kind counts and audit details; plan removal of the absence audit special case without a second event.
- Specify Started/evidence/data/failure transaction ordering, conditional terminal updates, failure-finalization failure, and cancellation cleanup. Check existing ambient scope disposal behavior rather than creating a concurrent SQLite writer.
- Verify how diagnostic batch writes are allowed for closed data school years without exempting actual academic writes from the closed-year guard. Keep authorization checks ahead of ledger access.
- Document recovery proof: which existing mechanism excludes a live executor, including other processes. If none provides proof, keep unresolved attempts unresolved until a narrowly scoped exclusivity solution exists; do not add speculative heartbeat infrastructure.

## Acceptance and verification

- A transition/outcome matrix covers all supported kinds and every relevant guard; counts name their units.
- Transaction sequence and crash points are unambiguous; late cancellation cannot overwrite committed success.
- ADR-0002 lifecycle decisions are resolved or have explicit blocking questions before ticket 03 changes production code. Raw-policy questions do not block metadata-only work.

## Comments

Use behavior assertions for transitions/outcomes where new lifecycle code is introduced. Do not add tests that merely copy the enum or assert implementation structure.

- 2026-11-04: The metadata implementation uses the frozen lifecycle in
  [the implementation contract](../implementation-contract.md): explicit NoOp
  proof, counted-work units, Started outside the data transaction, conditional
  finalization, and bounded cleanup after rollback. No cross-process exclusivity
  mechanism has been established, so there is no automatic Interrupted marking
  or replay. Raw retention is a separate unresolved decision.
