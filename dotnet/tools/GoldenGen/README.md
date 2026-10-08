# GoldenGen (F13)

Runs the **original** Electron JS engines under Node and emits golden JSON
fixtures into `dotnet/fixtures/golden/`. The .NET rule engines are verified
against these fixtures with exact comparison (see §6 of the migration plan).

## Usage

```powershell
# From this directory. ELECTRON_REPO defaults to the sibling checkout.
$env:ELECTRON_REPO = 'D:\Projects\gestionScholaire3'
$env:ELECTRON_BASELINE_TAG = 'electron-freeze-baseline'  # P0.20 tag, when set
npm run gen
```

Outputs `dotnet/fixtures/golden/<engine>.json` plus `manifest.json`
(engine file, baseline tag, case counts, skipped engines).

## Rules

- Regenerate deliberately only: a regenerated fixture needs a `decisions.md`
  entry (see §13 freeze protocol).
- No real personal data flows through here; all inputs are fixed seeds.
- The xUnit side loads fixtures with `Golden.Load<T>()` (test helper owned
  by the test projects) and compares exactly; any tolerance must be
  documented per engine in `decisions.md`.
