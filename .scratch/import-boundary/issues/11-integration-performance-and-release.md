# 11 — Verify migration, failures, performance and release gates

Status: ready-for-agent
Type: task
Blocked by: 10
Spec: [Section 9](../spec.md)
Plan: [Verification matrix and delivery gates](../plan.md)

## Outcome

Evidence that milestones A–D meet the requested boundary/provenance behavior, with no claimed coverage from unrun tests.

## Work

- Run the plan's cross-kind scenarios on synthetic files and real SQLCipher databases: single/folder execution, success/partial/no-op/refusal/failure, concurrent token use, same hash and different destinations, restart recovery, and cancelled/replaced context.
- Exercise actual process termination at transaction boundaries, not only injected exceptions. Verify row data, audit count, attempt status and evidence after reopening; do not automatically replay.
- Migrate a representative old database, import new data, read mixed history and undo a legitimate old/new grade batch under its existing rules. Never invent historical raw payloads.
- Exercise expiry, purge interruption/retry, denied reads, policy changes, concurrent import/backup, and restored expired evidence; verify no raw values in logs/audit/errors/plaintext temp files.
- Repeat the baseline's measured preview/commit/memory/storage/round-trip workload. Agree quantified thresholds from the recorded baseline/probe before release; profile any regression. Prefer deterministic batch/query-count assertions in CI over fragile wall-clock assertions.
- Run relevant tests after each implementation change and the full repository restore/build/test release gate at final integration. Record pre-existing failures and exact limits, not a generic "green" claim.
- Perform a focused WPF smoke check for import progress/cancel/history, Arabic/French values and old grade undo; browser tooling is not needed for the desktop feature.
- Record backup/upgrade/restore steps, actual migrations, removed compatibility paths and policy activation state. Review changed production code, tests and docs with their corresponding guard skills during implementation.

## Acceptance

- Every matrix row links to test/manual evidence or an explicit unresolved blocker; unresolved required cases prevent full-feature completion.
- All supported kinds are inventoried and covered; unsupported utilities are named as outside scope, not hidden behind "all imports".
- No unverified delegated review is counted as completed coverage. The final report names commands actually run, remaining risks and which milestones are deliverable.

## Comments

If policy 05 remains unresolved, milestone A may be delivered separately with real raw retention inactive. It must not be described as the full requested provenance feature.
