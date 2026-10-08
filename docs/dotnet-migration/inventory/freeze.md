# P0.20 — Electron freeze baseline

## Baseline

- Spec repo: `D:/Projects/gestionScholaire3` (`gestion-scolaire`, v1.0.42, branch `main`).
- **Tag required**: owner creates tag `electron-spec-baseline` at the G0 commit
  (no git commands were run during discovery; HEAD ref observed: `refs/heads/main`).
- From G0 approval: **fixes only** (security, data-integrity, regulatory/curriculum).
  New features → `docs/dotnet-migration/backlog-post-migration.md` (to be created).

## Post-tag fix log

| Date | Electron fix | Affected parity/golden | Re-checked |
|---|---|---|---|
| - | (none yet) | - | - |

## Known bugs: fix-there vs carry

- Carry as **preserved quirk** (default): absence analytics `max-0.01` edge (verify in
  M2), JS `toFixed`/`Math.round` rounding (§9.2-13: replicate exactly).
- Fix in Electron first (data integrity): any new integrity bug found during slicing —
  log here, then mirror in .NET.

## Process

Any post-tag fix is logged above and re-checked against the affected `parity/*.md`
and golden fixtures (fixtures regenerated deliberately with a `decisions.md` entry).
