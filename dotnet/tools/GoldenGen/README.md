# GoldenGen

## Overview

F13 Golden fixture generator. Executes original Electron JavaScript engines under Node.js and emits golden JSON fixtures into `dotnet/fixtures/golden/` alongside `manifest.json`. The .NET rule engines are verified against these fixtures with exact comparison (see §6 of the migration plan).

Usage:
```powershell
# From this directory. ELECTRON_REPO defaults to the sibling checkout.
$env:ELECTRON_REPO = 'D:\Projects\gestionScholaire3'
$env:ELECTRON_BASELINE_TAG = 'electron-freeze-baseline' # P0.20 tag, when set
npm run gen
```

Rules and Developer Notes:
- Regenerate deliberately only: a regenerated fixture needs a `decisions.md` entry (see §13 freeze protocol).
- No real personal data flows through here; all inputs are fixed seeds or synthetic test matrices.
- The xUnit side loads fixtures with `Golden.Load<T>()` (test helper owned by the test projects) and compares exactly; any tolerance must be documented per engine in `decisions.md`.

## Interface

- `[package.json:scripts.gen]` — `"node golden-gen.js"` npm script running the fixture generator.
- `[golden-gen.js:ELECTRON_REPO]` — Path configuration resolving the original Electron repository (`process.env.ELECTRON_REPO || 'D:/Projects/gestionScholaire3'`).
- `[golden-gen.js:BASELINE_TAG]` — Baseline commit tag recorded in generated manifest (`process.env.ELECTRON_BASELINE_TAG || 'unpinned'`).
- `[golden-gen.js:OUT_DIR]` — Target output directory for emitted fixtures (`process.argv[2] || path.join(__dirname, '..', '..', 'fixtures', 'golden')`).
- `[golden-gen.js:ONLY]` — Filter set defining subset of engines to run (`process.env.GOLDEN_ONLY`).
- `[golden-gen.js:run]` — Engine evaluation runner executing engines: `risk`, `bm`, `student-averages`, `thresholds`, `levels`, `lockout`, `permissions`, `cc-rules`, `timetable`, and `aliases`.
- `[golden-gen.js:callToJson]` — Helper serializing engine function outputs and captured exceptions into deterministic JSON structures.

## Invariants

- `[golden-gen.js:run]` — Guarded engine execution: missing exports or evaluation failures mark an engine as skipped in `manifest.json` with a reason string instead of aborting the generator run.
- `[golden-gen.js:ONLY]` — When `GOLDEN_ONLY` is defined and `manifest.json` exists in `OUT_DIR`, previous engine manifest records and baseline tag are preserved across partial runs.
- `[golden-gen.js:callToJson]` — Clones engine return values through JSON serialization (`JSON.parse(JSON.stringify(out === undefined ? null : out))`) to ensure deterministic representation of `undefined` and complex structures.
- `[golden-gen.js:emit]` — Computes SHA-256 digest of each emitted JSON fixture file and records the hash in `manifest.engines[name].sha256`.
- `[README.md:Rules]` — Inputs are fixed synthetic matrices without personal or identifiable data.

## Side Effects

- `[golden-gen.js:emit]` — Recursively creates `OUT_DIR` and writes `<engine>.json` fixture files to disk.
- `[golden-gen.js:main]` — Writes or updates `manifest.json` in `OUT_DIR` containing generator run timestamp, repo path, baseline tag, case counts, and SHA-256 digests.
- `[golden-gen.js:emit]` — Emits generation progress and skip notices to standard output.

## Verification

- Run: `npm run gen`
- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj --filter FullyQualifiedName~Golden`
