# 09 — Replace dictionary interpretation with typed inputs per kind

Status: ready-for-agent
Type: task
Blocked by: 08
Spec: [Sections 1–3, 6–7](../spec.md)
Plan: [Delivery plan](../plan.md)

## Outcome

Adapters translate once, validators validate typed inputs, and application write services/committers apply them without source-layout interpretation.

## Delivery slices

1. Students: normalize code/name/date/level once at the source boundary; remove committer dependence on template/header matching.
2. Student status: preserve matching, status vocabulary, actor/year/cycle and current no-op/refusal semantics.
3. NotesCC grades: typed identity/cells, field-level rejects, confirmations, old/new grade batch linkage and undo.
4. Monthly absences: typed periods/totals and full-day/justification semantics; preserve absolute totals and compact structured audit.
5. PPR: typed staff data and related activity/assignment context without exposing XML table/column names downstream.
6. FET: typed source bundle/activity/placement metadata, mapping/skip diagnostics and document/revision identity compatibility.

## Work and acceptance

- Use a common envelope for trusted source/context/provenance references and distinct payloads by kind. Name proposed concrete types when their consumers exist; do not introduce an unused universal hierarchy.
- Keep raw evidence separate from canonical decisions. Use source-record keys to connect multiple projected cells/placements without expecting one output per row.
- For each slice, migrate reader, stage, validator, committer and query consumers together; remove the old interpretation path once that kind is complete. A temporary internal bridge must have a concrete removal point; no parallel permanent pipeline.
- Two supported source layouts for the same logical student input produce equivalent canonical payloads. Test Arabic/French names, digit variants, leading-zero IDs, missing/damaged values and date boundaries.
- Re-run live validation inside the unit, not just parse-time validation; preserve tokens, context invalidation, hash/source manifests, confirmation and closed-year checks.
- Show per-kind behavior parity using existing meaningful tests plus necessary boundary cases. Do not silently fix unrelated domain rules or reinterpret old save-state counts during refactoring.

## Comments

Each slice is separately reviewable and tested. Full milestone C is complete only after the last supported kind no longer depends on source dictionaries at its application boundary.
