# Legal gate + clean-room log (P0.14)

Status: **PENDING** — EULA review not yet performed. Phase 0 Attadbir work is
limited to P0.15–P0.17 on data the owner is entitled to use. No commercial
release before owner + lawyer clearance.

Plan refs: §3 P0.14, §14, §9.2 Q16, §5 M14, risk "Legal exposure from Attadbir
reverse engineering".

## P0.14 gate checklist

- [ ] Locate Attadbir license/EULA (media, installer text, contract).
- [ ] Record answers: reverse-engineering clause? Decompilation ban?
- [ ] Record answers: derivative-works clause? Data-ownership clause?
- [ ] Record what the owner is entitled to use (own `.mdb` data: yes/no).
- [ ] Owner consults a qualified lawyer before any commercial release.
- [ ] Gate outcome recorded below (CLEARED / LIMITED / BLOCKED).

## Gate outcome

| Field | Value |
|---|---|
| Outcome | PENDING |
| Date | — |
| Reviewed by | — |
| EULA source | — |
| Permitted scope | Black-box observation + owner-data concept schema only (until cleared) |

## Rules (from §14, not legal advice)

Allowed (subject to P0.14): functional/domain ideas; observed input→output
behavior of the running program on **synthetic** data; the owner's own data
and concept-level schema of the owner's own `.mdb` files.

Not allowed: copying or translating code; copying table/column/identifier
names (map French names to our own); copying report layouts, UI designs, or
resources; reusing the licensing scheme. Recovered/decompiled C# stays
outside this repository and is never an implementation source.

Process: observations written as neutral scenarios under `legacy-behavior/`;
implementation written from our own specs/tests. No real personal data,
`.mdb` files, or screenshots with personal data committed — synthetic only.

## M14 go/no-go input (for G0)

M14 (optional Attadbir `.mdb` importer) proceeds only if: (1) P0.14 outcome
is CLEARED or LIMITED-with-data-rights, (2) P0.15–P0.17 show the mapping is
feasible, (3) Jet/x86 access path is confirmed (CSV/`mdbtools` export or
32-bit OleDb helper). Otherwise M14 = NO-GO; `legacy-behavior/` remains a
behavior reference only.

## Clean-room log

| Date | Person | Source consulted | Purpose | Output |
|---|---|---|---|---|
| 2026-10-08 | migration worker | `dotnet-migration-plan.md` §14 only | scaffold legal/legacy docs | this file + `legacy-behavior/` templates |
| 2026-10-28 | Subagent 1 | QuestPDF Community License v3.0 | Arabic PDF spike & licensing record (Task 5) | `dotnet/tools/PdfSpike`, output PDF/PNG, license recorded |

## QuestPDF license record (Task 5 / D-SA10)

| Field | Value |
|---|---|
| Owner | CHEKAOUMI |
| Package | QuestPDF |
| Version tested | 2026.9.1 |
| License | QuestPDF Community License version 3.0 |
| Effective date | 6 July 2026 |
| Eligibility | Individual / organization with < $1M gross annual revenue |
| Date checked | 2026-10-28 |
| Permitted scope | PDF generation and 300+ DPI rasterization for Moroccan school management |
| Gate status | Pending: revised visual/print sign-off and Arabic search/copy verification. Extraction returns presentation forms; owner decision required before adopting a fallback. |

