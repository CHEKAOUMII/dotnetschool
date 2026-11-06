# Persist and atomically publish reviewed rule packages
Status: ready-for-agent
Delivery: current-year publication backend implemented; UI, runtime and historical package adapter remain follow-up work
Owner: Copilot gpt-6.1-terra, reasoning_effort high
Related: 03, 04, 08, 10, 11

Deliver the concrete current-year package backend needed by04: fresh-catalog preview, canonical captured content and expected-revision/session binding, transactional successor publication, revision-policy/applicability/algorithm persistence, and export/restore through the same validated publication route. Reuse the existing publisher and preserve previous revisions and other cycles. No UI or runtime grading changes in this bounded ticket; those remain mandatory follow-up04 work.

Reserve additive migration0022, its designer and the model snapshot. Policy is cycle-specific even though RuleSet is year-scoped and can contain several cycles. Keep coefficient/count/weight values authoritative in the existing rule tables; do not introduce a second authoritative copy in stored full-package JSON. Clone unchanged policy when existing editor/seed routes publish successors; preserve immutable policy and exact historical editor effect checking. Legacy revisions without policy remain readable with explicit legacy-default metadata rather than provisioning new historical rules.

Publication must reject malformed, unsupported, wrong-year/cycle, stale revision/catalog/session, unauthorized or partially invalid input without writes. Reject optional local absenceRisk content until a real runtime consumer is integrated. Historical package publication stays denied until an exact separate adapter exists. Restoring exported earlier values creates a new revision and does not edit history. Export is read-only and works for historical revisions; data without established legacy applicability is labelled honestly.

Completion requires production registration and meaningful migrated SQLite tests covering upgrade/history stability, whole-package atomicity and rollback/retry, concurrent/stale preview refusal, other-cycle preservation, policy cloning/immutability, export/reparse/restore, historical/future write denial and existing correction-route regression. Record exact API and normal command results in validation/12-rule-package-publication.md. No declaration of whole04 completion from this backend.

## Comments

Parent independently reran the normal Release Application StageRules.Packages selection after the codec continuation:127 passed,0failed/skipped. That is bounded parser evidence and does not prove a publication path.

The registered backend now captures a session-bound review and publishes a
transactional, cycle-scoped successor with persisted policy, immutable revision
history, audit and assignment rebinding. Migration 0022 preserves legacy rows
without inventing policy; export reports absent or unrepresentable policy
honestly. Normal Release validation: Application packages 127 passed;
Infrastructure package and rule/student/teacher correction selection 108 passed;
remaining StageRules selections 17 and 29 passed; App composition/correction
selection 7 passed; none failed or skipped. See
`validation/12-rule-package-publication.md` for the callable API, guard
integration, commands, limitations and remaining parent-owned scope.
