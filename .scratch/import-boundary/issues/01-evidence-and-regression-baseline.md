# 01 — Capture source evidence and regression baseline

Status: ready-for-agent
Type: task
Blocked by: none
Spec: [Import boundary specification](../spec.md)
Plan: [Delivery plan](../plan.md)

## Outcome

A reproducible source scope and a measured current-behavior baseline before production changes.

## Work

- Record base commit, branch, relevant tracked binary-capable patch, relevant untracked source files, and SHA-256 manifest. Include code/config/test dependencies necessary for the import evidence; exclude databases, keys, real exports, build artifacts, and unrelated changes. Verify reconstruction of that scope; label any incomplete repository/build snapshot honestly.
- Inventory supported ImportCenter kinds, reader formats, single/folder entry points, validators, committers, audit paths, and current error/save-state/count meanings. Explicitly distinguish Electron/Attadbir migration utilities and unwired Orientation.
- Identify stable symbols for the review's six findings; record any source drift since review. Do not present the current snapshot as a reconstruction of an earlier uncaptured working tree.
- Check actual academic-context and timetable integration state; preserve their authority. Run the current build and relevant import suites, recording pre-existing failures separately.
- Measure preview/commit time, peak stage memory, database growth and database round-trips on small and large synthetic fixtures for supported kinds. Record input sizes and environment; do not invent performance guarantees.

## Acceptance

- Another reviewer can inspect the exact captured import code and map findings to symbols, including uncommitted sources.
- Source manifest, supported-kind matrix, baseline failures, and measurement procedure are saved under this feature's validation directory during implementation.
- No production behavior is changed; no confidential source files enter the repository.

## Comments

- 2026-11-04: Baseline source capture/hash verification, supported-kind inventory,
  Release build and 631 relevant baseline tests were executed before production
  changes. A later 1,049-entry source archive captures the metadata implementation
  under review. See [delivery evidence](../validation/progress.md). Detailed
  per-format preview/commit/memory/growth/round-trip measurements remain open;
  runner durations do not satisfy that benchmark requirement.

The planning baseline commit alone is insufficient because the reviewed tree was dirty. This ticket is the first implementation prerequisite, not a claim that a snapshot/build was already produced.
