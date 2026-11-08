# Cross-feature regression, WPF/print verification and delivery record

Status: ready-for-human
Type: task
Blocked by: 06, 08, 09, 10, 11
Spec: [Approved rebuild specification](../spec.md)
Plan: [Delivery plan](../plan.md)

## Outcome

Verify the complete approved workflow and record evidence before declaring the rebuild complete.

## Implementation

- Build the small combined fixtures described in plan.md; cover every spec acceptance gate with focused test or manual evidence.
- Run layer tests for changed behavior and the Release restore/build/test commands matching repository CI.
- Exercise actual navigation, shared-draft lifecycle, editing/moves/Clear, redistribution/swaps, grade sync, imports, printing and exports.
- Verify migration/revision, cross-cycle races, rollback, unknown metadata, readers, permissions, closed years/terms and error recovery.
- Manually review native WPF RTL/theme/scaling/focus behavior and complete multi-page output; record observations and artifact locations.
- Update ticket comments/spec references to actual implementation; preserve unrelated working-tree changes.

## Acceptance and validation

- All specification gates have recorded evidence and linked regressions for the confirmed legacy defects.
- Release solution build/tests pass, or pre-existing unrelated failures are precisely identified and remaining release blockers are stated.
- Native WPF and printed-output verification is complete; test-only/mocked output is not accepted as visual proof.
- No placeholder Clear/Redo, unavailable required port, false-success path or silent subgroup overwrite remains.

## Comments

- 2026-11-03 final automated gate: the frozen Release solution passed all 3,231 tests (Domain 74, Application 1,642, Infrastructure 683, App 832), with zero failures/skips. Parent verified the TRX counters. See [final validation](../final-validation.md). This ticket remains open only for the native live interaction checks documented in the delivery record.

- 2026-11-02: Created from the approved grilling decisions. Implementation not started.


- 2026-11-03: Release verification remains dependent on the repair/UI/output assignments. Do not treat historical test counts or helper-only implementation as current release evidence.

- 2026-11-03: Implementation follow-through is recorded in ../delivery-2026-11-03.md. Actual synthetic WPF/print renders and command/SQLite tests exist. Both Windows automation surfaces fail to connect to the native pipe, so live mouse/keyboard, shell/import, scaling and printer-dialog checks require a working Windows automation session or human verification. Automated final gate is being rerun separately; no claim of full release acceptance.
