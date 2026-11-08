# 05 — Resolve raw-data purpose, access and retention policy

Status: needs-info
Type: task
Blocked by: 01
Spec: [Section 8](../spec.md)
Plan: [Delivery plan](../plan.md)

## Outcome

An explicit effective policy required before real raw evidence is retained. Metadata-ledger work may continue independently.

## Information to resolve

- Institutional purpose: explain source interpretation/rejections, or also reproduce/replay the complete original file? The recommended first release targets explanation, not archival.
- Allowed source fields for students, staff, grades, absences and timetables, including any justified otherwise-unmapped fields. Do not retain all unmapped columns by default.
- Roles and year/cycle scope for raw read and export. Import permission alone does not imply raw-read permission.
- Raw duration and starting point; separate metadata retention; handling of rejected/failed attempts; how stricter policy changes affect old evidence. No arbitrary duration or inherited audit-log default.
- Backup/offline-copy expiry, restore behavior, and institution-specific review of applicable CNDP/legal obligations.

## Work and acceptance

- Compare selected parsed records, full original-file archival, and metadata-only storage; document why the chosen scope supports the purpose.
- Save the resolved field matrix, role matrix, retention rules and responsible decision owner, linked from ADR-0002. Never include real personal records as examples.
- Record policy versioning and fail-closed behavior when no effective policy is configured. The exact storage/API names are implementation choices; synthetic development can proceed without an institutional policy value.
- Mark this ticket ready-for-agent only after the missing policy information is resolved and the remaining implementation requirements are explicit. Until then no real raw-retention activation is authorized by completion of the metadata milestone.

## Comments

This ticket requests missing product/institutional policy, not repeated approval for routine implementation. It does not assign a legal conclusion or a guessed retention period to an agent.
