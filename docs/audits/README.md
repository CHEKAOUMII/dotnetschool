# Audit runbook (Step 1 — data audit + unmatched-value policy)

Read-only. Nothing here writes to the source database. The C# harness
(`AuditHarness` in `dotnet/tests/Pencil2.Infrastructure.Tests/Audit/`)
works over exported DISTINCT values, never over a live connection.

## 0. Premise

- No sample, source, or synthetic SQLite database exists in this repo
  (verified 2026-10-11: no `*.db` / `*.sqlite*` files; `synthetic-db.js`
  generates data but no checked-in database). So the live runs below are
  documented as exact steps; the kit itself is proven runnable by
  `AuditHarnessTests.SqlKit_*` against a synthetic legacy-schema database.
- The one live confirmation still owed per the analysis doc is the
  `sqlite_master` column set for ALTER-added `cycle_code` (section 2).
  `column-confirmation.sql` IS that check — run it first on the real copy.

## 1. Copy the source database

```powershell
Copy-Item '<source>.db' "$env:TEMP\audit-copy.db"
# If the source uses WAL, copy the -wal/-shm sidecars too, or checkpoint first.
```

Never run the kit against the original. The kit is SELECT-only, but the
copy rule protects against accidents (typos, tool auto-checkpointing).

## 2. Confirm live columns (ALTER-added `cycle_code`)

Run `docs/audits/column-confirmation.sql` against the copy with any
SQLite client (`sqlite3`, DB Browser for SQLite, VS Code extension):

```powershell
sqlite3 "$env:TEMP\audit-copy.db" ".read docs/audits/column-confirmation.sql"
```

Record in the policy template (section 0):

- C1: which of the nine A2 tables have `cycle_code` live.
- C2/C3: for `students`, `timetable_data`, `support_sessions`, whether
  `cycle_code` is present and its position/type/nullability.
- If a table lacks `cycle_code` live, drop its line from A2 before running
  (the query would otherwise fail with "no such column").

## 3. Run the audit kit A1–A10

```powershell
sqlite3 "$env:TEMP\audit-copy.db" ".read docs/audits/audit-kit-A1-A10.sql"
```

Block by block:

| Block | What it yields | Where it goes |
| ----- | -------------- | ------------- |
| A1 | NULL/empty rate per lookup-backed column | Policy rows, `null_or_empty` column |
| A2 | NULL-cycle counts per table (backfill-or-quarantine list) | Policy template, kept SEPARATE from mismatch counts |
| A3 | Unmatched (section, year) groups, NULL-cycle excluded | Mismatch counts + DISTINCT export for the normalized pass |
| A4 | Raw alias collisions (one normalized alias, 2+ teachers) | Input to the A4 normalizer re-run (harness) |
| A5 | — (no SQL) | Export via A5-EXPORT, run the harness for coverage % |
| A6 | `''`-default rate in teaching assignments | Policy rows for the three assignment columns |
| A7a/b/c | Rule codes/levels with no catalog row; observed streams | Policy rows for rule tables; case variants go to the harness |
| A8 | Generator for per-table `school_year` distributions | Paste output with UNION ALL, human judges variants |
| A9 | Student codes in 2+ cycles | Backfill-or-quarantine input (needs live `cycle_code`) |
| A10 | `name_aliases` inventory by entity type | Retirement plan: every type needs a home or an explicit drop |
| A11 | `grades.(section, level)` fill rates (supplement) | Open decision: same FK treatment or drop |
| A12 | Teacher-alias year-scope evidence (supplement) | Open decision: per-year vs year-less |

## 4. Run the normalized passes (C# harness)

The harness consumes DISTINCT exports (CSV or lists) plus catalog values
and applies the step-0 normalizer (`LookupNormalizer`, pinned contract C1):

- **A3/A7 case-variant pass** — `AuditHarness.NormalizedCoverage(observed,
  catalog)`: splits observed values into exact hits, normalized-only hits
  (case/orthography/spacing variants), and true mismatches. Report the
  normalized-only list as alias candidates, not mismatches.
- **A4 re-run** — `AuditHarness.FindAliasCollisions(rows)`: re-groups raw
  `(alias, teacher_id)` pairs through the new normalizer. Acceptance: every
  collision is dispositioned — `NoUnresolvedCollisions` with a policy that
  maps each collision to a canonical (`Map`/`Alias`) or quarantines it
  (`Quarantine`) with a recorded reason. Nothing stays unresolved.
- **A5 coverage** — export via A5-EXPORT, then
  `AuditHarness.LevelDerivationCoverage(pairs, deriveLevel)` with the
  current section matchers as `deriveLevel`: reports derivable / total /
  percent. Gates the §4 end state (derived `level`).

Run the harness checks:

```powershell
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests --filter AuditHarness
```

## 5. Fill the policy template

Copy `docs/audits/policy-template.md`, fill one row per lookup-backed
column with the decision (`map` = add alias/canonical, `quarantine`,
`reject`), keeping NULL-cycle counts separate from mismatch counts, and
record the A5 coverage percent and the A4 disposition. The filled copy is
the step-2b input: alias population + resolve-stage policy.
