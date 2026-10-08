# SyntheticDb (F12)

Generates a synthetic **Electron-schema** database for importer tests,
golden import checksums, and performance budgets (H2). Deterministic:
same seed → same bytes modulo SQLite page layout.

## Usage

```powershell
# From this directory. Needs better-sqlite3 resolvable from the Electron
# repo's node_modules (or npm install better-sqlite3 here).
$env:ELECTRON_REPO = 'D:\Projects\gestionScholaire3'
node synthetic-db.js --out ..\..\fixtures\synthetic\synthetic.db --seed 42
```

Options: `--out <path>` (required-ish, default shown above),
`--seed <int>` (default 42), `--students <n>` per cycle (default 2000),
`--teachers <n>` (default 100).

## How it works

1. Creates the schema with the Electron app's own `initDatabase()`
   (base tables + all migrations), so the fixture always matches the
   frozen Electron schema without copying DDL.
2. Inserts synthetic rows with a seeded PRNG. All names are generated
   (`TilmId 0001` …); nothing resembles a real person.
3. Prints per-table counts + FNV-1a checksums for the importer golden test.

The admin login is `admin` / `Admin!1234` (scrypt hash produced by the
Electron hasher itself, so F9 login tests can verify the real format).

Output lives in `fixtures/synthetic/` (gitignored if large).
