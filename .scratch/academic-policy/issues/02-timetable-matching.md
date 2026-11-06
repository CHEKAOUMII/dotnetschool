# Canonical teacher and annual section matching for FET
Status: ready-for-agent
Delivery: resumed implementation and review after quota interruption;138 combined Application tests are prior bounded evidence only
Owner: Copilot gpt-6.1-terra, reasoning_effort high (owner-authorized replacement)

Implement spec section 4 and acceptance scenarios 9–10. Reuse existing teacher alias review and complete section matching to the selected year's canonical sections. Original source names remain visible. Ambiguity requires explicit review, and saving mappings never renames/duplicates canonical identities. Preserve subgroup/joint activity/concurrency/source identity through persistence, editing and output. Use existing guard API pending ticket 01 and list integration needs. Prefer existing tables/metadata where their scope is correct; coordinate any migration with the orchestrator.

Completion requires reachable review UI and real persistence/consumers, stale target/context refusal and tests for spelling differences, ambiguity, annual isolation and preserved subgroup membership. Read-only unresolved views produce no writes.

## Comments

Owner authorized OpenCode takeover after AGY quota failure. Fix the evidence-backed findings in ../validation/02-agy-interrupted-review.md and complete the original acceptance criteria. Do not declare the earlier compilable code complete.

2026-11-05 Copilot lane: partial current-year review, storage, stale-context,
typed group/output and XML round-trip work delivered. Real migrated SQLite and
ViewModel evidence, exact commands, and remaining gaps are recorded in
`../validation/02-copilot-completion.md`. Historical mapping correction,
complete grade-sync/consumer coverage, and final acceptance remain open.
