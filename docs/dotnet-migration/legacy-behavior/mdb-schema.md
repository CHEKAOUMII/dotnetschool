# Attadbir `.mdb` concept schema (P0.15) — TEMPLATE

Status: **UNFILLED** — fill from a real `.mdb` the owner is entitled to use.
Commit concept-level tables/columns/types/keys + synthetic sample rows only.
No personal data, no binaries.

Plan ref: §3 P0.15. French table names below are Attadbir's; they map to
**concepts only** — our schema uses its own names (see `mapping.md`).

## Source file

| Field | Value |
|---|---|
| File | — (filename only, do not commit) |
| Owner entitlement | confirmed per `../legal.md`: yes/no — |
| Access version / code page | — |
| Password supplied by owner | yes/no — (never commit the password) |
| Extraction method | CSV export / `mdbtools` / 32-bit OleDb helper — |

## Concept tables (fill per table)

Repeat this block per table (`eleves`, `scolarite`, `controle_mat`,
`emploi_prof`, `emploi_classe`, `feuil_irsal`, `feuil_warid`, …):

### `<attadbir_table>` → concept: `<concept>`

| Column (concept) | Type | Key | Notes |
|---|---|---|---|
| — | — | PK/FK/— | — |

- Row count: —
- Synthetic sample row (invented values, same shape): —
- Relationship to other concepts: —

## Open questions for P0.15

- Full table list (anything beyond the known French names?).
- Key strategy (autonumber PKs? composite keys?).
- Encoding of Arabic/French text fields.
- Date storage format in Access columns.
