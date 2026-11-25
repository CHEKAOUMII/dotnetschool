# SyntheticDb

## Overview

F12 Synthetic database generator. Builds a deterministic synthetic Electron-schema SQLite database for importer tests, golden import checksums, and performance budgets (H2). Deterministic: the same seed yields identical bytes modulo SQLite page layout.

Usage:
```powershell
# From this directory. Needs better-sqlite3 resolvable from the Electron
# repo's node_modules (or npm install better-sqlite3 here).
$env:ELECTRON_REPO = 'D:\Projects\gestionScholaire3'
node synthetic-db.js --out ..\..\fixtures\synthetic\synthetic.db --seed 42
```

Options:
- `--out <path>`: Output database file path (defaults to `../../fixtures/synthetic/synthetic.db`).
- `--seed <int>`: PRNG seed integer (default `42`).
- `--students <n>`: Student count generated per cycle (default `2000`).
- `--teachers <n>`: Teacher count generated (default `100`).

How it works:
1. Creates the database schema using the original Electron application's bootstrap (`setDb`, `applyConnectionPragmas`, `createTables`, `runMigrations`, `ensureStageTransitionSchema`, with `electron` stubbed via `Module._load`) so the fixture matches the frozen Electron schema without duplicating DDL.
2. Inserts synthetic records via a seeded PRNG (`mulberry32`). Generated names use fixed `FIRST`/`LAST` lists (`${pick(FIRST)} ${pick(LAST)} ${pad(seq, 5)}`, codes `STU-000001`…, Massar `M<seed><seq>`); no real personal data is generated.
3. Overwrites runtime wall-clock timestamps and random password salts with seed-derived deterministic values so identical seeds yield identical checksums across runs.
4. Emits per-table row counts and FNV-1a 64-bit checksums to `<out>.summary.json` for golden importer tests.

Seeded test credentials are `admin` / `Admin!1234`, `principal` / `Principal!1234`, and `teacher1` / `Teacher!1234` (hashed using the Electron scrypt implementation for F9 authentication parity testing). Output database files live under `dotnet/fixtures/synthetic/` (gitignored when large).

## Interface

- `[package.json:scripts.gen]` — `"node synthetic-db.js"` npm script running the synthetic database generator.
- `[synthetic-db.js:ELECTRON_REPO]` — Environment variable configuring source Electron repository (`process.env.ELECTRON_REPO || 'D:/Projects/gestionScholaire3'`).
- `[synthetic-db.js:args]` — CLI argument parser handling `--seed`, `--students`, `--teachers`, and `--out`.
- `[synthetic-db.js:rng]` — Deterministic 32-bit mulberry32 pseudorandom generator factory producing uniform floats in `[0, 1)`.
- `[synthetic-db.js:insert]` — Defensive row insertion helper probing column existence and backfilling missing non-null fields.
- `[synthetic-db.js:loadBetterSqlite3]` — SQLite binding loader smoke-testing Electron repo `node_modules`, local directory, and `NODE_PATH` candidates.

## Invariants

- `[synthetic-db.js:loadBetterSqlite3]` — Requires a functional `better-sqlite3` native binding verified against an in-memory database (`:memory:`); exits with status code 2 if none can be loaded.
- `[synthetic-db.js:insert]` — Defensive schema evolution: inspects `sqlite_master` and `PRAGMA table_info`, omitting row keys not found in table columns and supplying defaults (`0` or `'x'`) for `NOT NULL` columns lacking database default values.
- `[synthetic-db.js:rng]` — Deterministic generation: all pseudo-random entity properties (names, student codes, grades, attendance dates) derive strictly from the seeded mulberry32 generator.
- `[synthetic-db.js:main]` — Timestamp and hash normalization: updates timestamp columns (`created_at`, `updated_at`, `applied_at`, etc.) and user password hashes to seed-derived fixed values to ensure reproducible database hashes.
- `[synthetic-db.js:FIRST]` / `[synthetic-db.js:LAST]` — Privacy invariant: entities use artificial name permutations and padded sequences without real personal data.

## Side Effects

- `[synthetic-db.js:main]` — Creates target directories recursively, unlinks any existing database file at `opts.out`, and writes the generated SQLite database file.
- `[synthetic-db.js:main]` — Writes `<out>.summary.json` containing table row counts and FNV-1a checksums.
- `[synthetic-db.js:main]` — Outputs generation statistics and summary file location to standard output.

## Verification

- Run: `node synthetic-db.js --out ../../fixtures/synthetic/synthetic.db --seed 42`
- Run: `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj --filter FullyQualifiedName~ScryptVectorsTests`
