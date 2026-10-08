# Attadbir black-box reference (P0.15–P0.17)

Attadbir (legacy commercial app, net452/WinForms/Access) is a **behavior and
data reference only**, via black-box observation. Never a code base.
See `../legal.md` (P0.14 gate) and plan §14 before adding anything here.

Rules: synthetic data only; no personal data; no `.mdb` binaries; no
decompiled code; no copied table/column names in our schema (concept mapping
only); no copied report layouts or UI; CSV/PDF samples go in a **private,
non-committed** folder, never here.

## Contents

- `mdb-schema.md` — P0.15 concept-level schema from an owner-entitled `.mdb`.
- `scenarios/` — P0.16 input→output scenarios (running program, synthetic data).
- `mapping.md` — P0.17 concept map: Access table → target entity.
- `report-matrix.md` — P0.17 report list to cover (layouts designed from scratch).
