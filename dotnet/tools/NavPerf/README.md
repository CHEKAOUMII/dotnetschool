# NavPerf

## Overview

Standalone page-navigation performance measurement harness for the Pencil2 WPF application. Builds the production DI container against an isolated throwaway data directory, provisions it identically to `App.OnStartup` (first-run admin setup, SQLCipher encrypted schema creation, lookup seeding, authentication, session initialization, and realistic dataset seeding), and executes benchmarks on a dedicated STA WPF UI thread while concurrently monitoring dispatch responsiveness with a background stall sampler. Generates structured markdown reports (`results-<label>.md`, `results.md`), JSON metrics (`results-<label>.json`), and compact measurement tables.

## Interface

- `[Options.cs:NavPerf.Program]` — Program entry point executing `Main(string[] args)`.
- `[Options.cs:NavPerf.Options]` — CLI options parser and configuration record (`--out`, `--data`, `--students`, `--iterations`, `--no-fresh`, `--skip-seed`, `--no-e2e`, `--reconcile`, `--timeout-min`, `--pages`, `--label`, `--combine`).
- `[Options.cs:NavPerf.RepoRoot]` — Repository root locator `Find()`.
- `[Options.cs:NavPerf.HarnessLog]` — Thread-safe timestamped logger implementing `IDisposable`.
- `[Options.cs:NavPerf.Counter]` — Atomic counter exposing `Current`, `Increment()`, `ReadAndReset()`, and `Reset()`.
- `[Options.cs:NavPerf.OpenCounter]` — Wrapper tracking EF Core connection open operations.
- `[Options.cs:NavPerf.NoopAppRestart]` — `IAppRestart` implementation preventing process relaunch during benchmarking.
- `[HarnessHost.cs:NavPerf.HarnessHost]` — Host container managing DI services, SQLCipher key provisioning, EF migrations, lookup seeds, and test admin credentials.
- `[Results.cs:NavPerf.ResultStore]` — Benchmark metrics store aggregating `OpenCost`, `PerIterationTrace`, `SyncProof`, `ViewCost`, `NavStageSample`, `E2eSample`, `CachedSwapSample`, `DirectCallSample`, `AttachedDetachedSample`, and `ReconcileSample`.
- `[ReportWriter.cs:NavPerf.ReportWriter]` — Report renderer generating markdown documents and combining multi-run JSON results.
- `[Seeding.cs:NavPerf.Seeding]` — Seed generator populating school identity, sections, students, files, absences, and movements.
- `[StallSampler.cs:NavPerf.StallSampler]` — Background responsiveness sampler posting dispatcher callbacks every 20ms at `DispatcherPriority.Input`.
- `[UiMeasurements.cs:NavPerf.UiMeasurements]` — UI thread benchmark orchestrator running view construction, stage benchmarks, shell navigation, and attribution tests.

## Invariants

- `[Options.cs:NavPerf.Program.Main]` — WPF UI measurement phase requires a dedicated thread configured with `ApartmentState.STA`.
- `[Options.cs:NavPerf.Program.Main]` — Execution is bounded by `TimeoutMinutes` (default 30 min); exits with code `64` on invalid CLI arguments, code `2` on timeout, and code `1` on fatal, UI, or combine errors.
- `[UiMeasurements.cs:NavPerf.UiMeasurements.RunAllAsync]` — Runs benchmark phases sequentially (`Part1` → `Part1b` → `Part2` → `Part3` → `Part4` → `Part4c` → optional `Part5` E2E → `Part4d` attribution → optional `Part6` reconciliation); catches `Part5`/`Part6` exceptions locally to preserve earlier results and schedules `Part4d` after `Part5` so attribution does not warm shell E2E state.
- `[Options.cs:NavPerf.Options.Parse]` — Enforces non-negative student counts (`Math.Max(0, students)`), minimum of 1 iteration (`Math.Max(1, iterations)`), and minimum 1 minute timeout.
- `[HarnessHost.cs:NavPerf.HarnessHost.CreateAsync]` — Validates SQLCipher native library availability using `SqliteConnectionFactory.AssertCipherProvider()`.
- `[Options.cs:NavPerf.NoopAppRestart.Restart]` — Suppresses application restart behavior to keep the harness process running.
- `[StallSampler.cs:NavPerf.StallSampler.IntervalMs]` — Fixed 20 ms polling interval posting `DispatcherPriority.Input` actions to measure UI thread dispatch delays.

## Side Effects

- `[HarnessHost.cs:NavPerf.HarnessHost.CreateAsync]` — Deletes existing data directory (unless reusing existing database) and creates new encrypted SQLite database file on disk.
- `[Options.cs:NavPerf.HarnessLog]` — Opens and writes `raw-<label>.txt` in `options.OutputDir` and mirrors log lines to standard output.
- `[ReportWriter.cs:NavPerf.ReportWriter.Write]` — Writes `results-<label>.md` and `results-<label>.json` to `options.OutputDir`, and writes `<WorkspaceRoot>/.scratch/navperf/measurements.md` when `results.Label` equals `"release"` (`OrdinalIgnoreCase`).
- `[ReportWriter.cs:NavPerf.ReportWriter.Combine]` — Writes combined `results.md` and `raw.txt` to `options.OutputDir`.
- `[StallSampler.cs:NavPerf.StallSampler]` — Spawns background thread named `"NavPerf-UiStallSampler"`.
- `[Options.cs:NavPerf.Program.Main]` — Spawns STA UI thread named `"NavPerf-UiThread"`.
- `[HarnessHost.cs:NavPerf.HarnessHost.Dispose]` — Clears SQLite connection pools via `SqliteConnection.ClearAllPools()`.

## Published fresh-process path

The default `dotnet run` path builds views and warms SQL before it times navigation. Phase zero of `docs/page-data-loading-plan.md` uses a separate path. It provisions a synthetic SQLCipher database, copies it, and starts the win-x64 published `Pencil2.App.exe` once per route. The published process is not given the in-process warmup phases. One route is the first click. A return click is measured later in that same process, after home.

The UI clocks are external (login, shell responsiveness, sidebar click, first useful control). A startup hook, loaded only into that measured process, records EF connection-open duration, command completion, reader row counts, and JIT/GC counters. The report counts EF open events with durations of at least 50 ms. Native pool reuse and initialization in the application interceptors require their own measurements. Personal field values are not written. The stage artifact is the hook JSONL. This path does not shell out to `dotnet-trace`.

```powershell
dotnet run --project dotnet/tools/NavPerf/NavPerf.csproj -c Release -- --published --label baseline --sizes 200,2000 --timeout-min 90 --publish-dir C:\path\to\win-x64\published
```

Use `--no-fresh` to reuse a marked synthetic fixture across builds in a copied output directory. Use `--no-hook` to measure the same UI signals with EF event collection disabled. `--self-check` runs the timing aggregation checks and does not launch the app. Tests: `dotnet test dotnet/tools/NavPerf.Tests/NavPerf.Tests.csproj -c Release`.

Outputs, under `--out` (default `.scratch/navperf/published`): `results-<label>.md`, `results-<label>.json`, `machine-<label>.json`, `fixtures/students-<count>/`, and `runs/s<count>-<page>-<iteration>/trace.jsonl`.

## Verification

- Run: `dotnet build dotnet/tools/NavPerf/NavPerf.csproj`
- Published checks: `dotnet test dotnet/tools/NavPerf.Tests/NavPerf.Tests.csproj -c Release`
