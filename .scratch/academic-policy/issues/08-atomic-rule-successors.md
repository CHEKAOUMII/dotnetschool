# Atomic successor revisions for the existing rule editing paths
Status: ready-for-agent
Delivery: implemented and parent-verified with 85 passing normal combined-tree tests; remaining broader ticket03 work is tracked separately
Owner: Copilot gpt-6.1-terra, reasoning_effort high
Related: 03, 04

Implement only this bounded part of ticket03: every existing coefficient/count/weight custom upsert/reset and official seed update publishes a fresh complete revision, preserving earlier effective values. Use existing RuleSet/revision/status fields; no new schema, output subsystem or effective-period fields in this step. First-create and clone operate as draft within the existing transaction, then publish; old active revision becomes closed, while its data rows remain unchanged. Preserve custom/official precedence, deletion semantics and no-op behavior, and retain audit old/new/reason/memo against the new revision. Read paths still select the latest active revision.

Add an EF save guard against modifying/deleting/appending rows under published active/closed revisions outside draft publication; allow normal initial aggregate construction and draft population. Do not exempt the whole context or disable current-year authorization. Preserve prior imported/legacy rule sets and provide an explicit by-ID revision read for later document evidence.

Tests use migrated temporary databases and fixed clocks: custom edit/reset successor with old revision unchanged, seed successor preserving custom values, invalid/failed publication rollback, no-op without extra revision, and direct published-row mutation refused. Adapt old tests that intentionally assumed in-place editing to assert the new behavior without weakening their authorization/audit assertions.

Historical correction adapters, offline packages, policy metadata and durable print issuance remain separately required by03/04/05; do not claim those are delivered by this step.

## Comments

Parent reran the report's normal Release Infrastructure filter after final guard-overload/savepoint changes: 85 passed, 0 failed/skipped, no source override. Reviewed publisher, immutable-row guard, actual edit/seed paths and DbContext overloads. See validation/progress.md. Historical rule correction is ticket11; packages/output integration remains03/04/05.
