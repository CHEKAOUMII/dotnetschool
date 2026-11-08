# 06 — Prove raw representation and bounded preview handoff

Status: ready-for-agent
Type: task
Blocked by: 04
Spec: [Sections 5–6](../spec.md)
Plan: [Delivery plan](../plan.md)

## Outcome

Versioned source-record snapshots captured before normalization, using synthetic fixtures, without changing current file guards or enabling real raw retention.

## Work

- Specify original locators, adapter/schema versions, approved-field projection and one-to-many input/output references. Verify APIs actually available in ClosedXML, ExcelDataReader and XML/CSV readers.
- Prove XLSX/XLS identifier leading zeros, stored/displayed values, date serial/system, and formula/cached-value availability without evaluating formulas or external links. Explicitly represent unavailable facts.
- Prove PPR person/activity/service record grouping and FET dialect-specific activity/entry grouping; record every consumed source/companion fingerprint and its deterministic locator. Cover CSV encodings already supported.
- Extend the application-owned stage to retain an immutable permitted snapshot with existing inputs. Do not force the later complete typed-payload rewrite into this ticket; a temporary dictionary compatibility layer is allowed behind the boundary.
- Enforce memory and input budgets derived from baseline/probe results across the whole stage registry. Preserve expiry, cancellation, context invalidation, claim/retry semantics, and retained ownership by an in-flight claim.
- Keep primary hash/path validation and extend consumed-companion checks when that representation is introduced. A moved/changed file requires a new preview; cached evidence does not authorize bypass.

## Acceptance and verification

- Synthetic fixtures establish exact retained-field/locator semantics for each reader; stripped fields are absent and missing values differ from unsupported capture.
- Stage expiry/invalidation/disposal releases pending snapshots; a valid in-flight execution still owns its snapshot. Parallel stages cannot exceed the total budget silently.
- Rejected records are still available to the lifecycle owner even when a committer receives only accepted inputs.
- No real raw persistence, plaintext temporary cache, indefinite preview retention, or public UI schema dependency is introduced. ADR-0002 representation choices are frozen before ticket 07.

## Comments

If the reader cannot supply a proposed representation without replacing a parsing library, document the limitation and use an honest narrower representation; do not silently invent original cell facts.

- 2026-11-04: [Preliminary spreadsheet capture inventory](../validation/source-capture-inventory.md)
  records the current value projections and lost source locators. This is static
  preparation only; library capability probes, synthetic fixtures, stage budgets
  and snapshot implementation are not delivered by that inventory.
