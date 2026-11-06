# Offline rule packages and supported policy parameters
Status: ready-for-agent
Delivery: partial — codec validation hardened; actual publication/export/restore UI, persisted policy and runtime consumption remain unimplemented
Blocked by: 03
Owner: Copilot gpt-6.1-terra, reasoning_effort high

Implement spec section 3 and acceptance scenarios 7–8. Deliver supported-format local package preview/diff, confirmation, atomic publication, export and restore-as-new-revision. Parameterize thresholds/bands with compatible defaults; preserve established rounding and grading algorithms. Distinguish local analytical absence thresholds from official grading policy. Validate all keys, scopes, versions, weights and bands, and reject unsupported algorithm/schema versions. No executable formula language.

Completion requires real offline UI-to-persistence behavior and invalid-package atomicity tests plus grading golden parity. Do not change missing-assessment completeness policy without an explicit requirement.

## Comments

2026-11-05 Copilot continuation: see [validation/04-copilot-packages.md](../validation/04-copilot-packages.md) for exact changes, codec API, normal test results and outstanding acceptance gaps. No publication or policy runtime is claimed; historical package writes have no exact correction adapter.
