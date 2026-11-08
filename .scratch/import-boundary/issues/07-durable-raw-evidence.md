# 07 — Persist policy-selected records and outcome links

Status: ready-for-agent
Type: task
Blocked by: 05, 06
Spec: [Sections 5–8](../spec.md)
Plan: [Delivery plan](../plan.md)

## Outcome

Durable policy-selected source records for actual attempts, including row/cell rejects, developed and verified with synthetic data before the activation gate.

## Work

- Add the finalized versioned raw-record schema with an additive migration. Keep payloads separate from `Student`, grade undo changes and compact audit records.
- Let the common lifecycle owner persist all available permitted records in an evidence transaction before the data transaction and before rejection filtering. Write in bounded batches with reused connections/commands; no save/context per row.
- Store policy/expiry snapshot and coverage reason. Preflight failures without a trustworthy/eligible snapshot are marked not captured; historical data is unavailable, not an empty original record.
- Record one-to-many dispositions/diagnostics with source references, respecting grade cell rejects and FET placements. Distinguish source-row, cell and placement counts; do not mark all children successful because the batch is Partial.
- Keep raw evidence on confirmed Failed/Cancelled attempts according to policy; failed data rollback must not erase already-committed evidence. If required evidence persistence fails, do not commit domain data.
- Ensure generic entity auditing/change interception never serializes raw payloads. Use bounded reason codes rather than raw-value exception/log text.

## Acceptance and verification

- Reopen SQLCipher after success/partial/failure and trace accepted and rejected source records to the correct batch and known outcomes.
- A raw-write failure leaves no partial evidence transaction and no domain writes; a later domain/audit failure retains permitted evidence and a correct non-success outcome or an honestly unresolved Started.
- Original locators survive normalization; policy-excluded columns do not reach storage, logs or audit JSON.
- Existing grade history and undo survive migration and new imports. Real activation remains blocked until ticket 08 is verified.

## Comments

The raw data is parsed evidence for approved fields, not a complete copy of the workbook/XML file. Do not label selective capture as full archival provenance.
