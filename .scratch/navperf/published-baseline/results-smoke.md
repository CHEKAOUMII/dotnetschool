# Published fresh-process baseline

Each sample is one new `Pencil2.App.exe` process. The process logs in, the product opens home, then the harness clicks one route. There is no NavPerf SQL or view warmup before that click. The return sample is a later click on the same route after home, in that same process.

## Machine

- `appDllSha256`: 6E096BA204574A9F268045600A898880A037D75C059E2E6095D1363C030D10C3
- `dotnetTrace`: not installed; stage timings use the measurement startup hook
- `exe`: C:\Users\cheka\AppData\Local\Temp\Pencil2-PageLoadingBaseline-22b194f6784742f69ab2f670031d5f6b\published\Pencil2.App.exe
- `fileVersion`: 0.1.0.0
- `memoryBytes`: 34204614656
- `os`: Microsoft Windows NT 10.0.26300.0
- `processor`: AMD Ryzen 7 5800H with Radeon Graphics         
- `processors`: 16
- `productVersion`: 0.1.0
- `publishDir`: C:\Users\cheka\AppData\Local\Temp\Pencil2-PageLoadingBaseline-22b194f6784742f69ab2f670031d5f6b\published
- `screen`: 2048x1280

## Samples

| Students | Route | Cold useful ms | Cold secondary ms | Cold max stall ms | Warm useful ms | Shell ready ms | Logical opens (cold) | Physical opens (cold) | Commands (cold) | Reads (cold) |
|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 200 | settings-school | 1023 | 1023 | 552 | 869 | 39710 | 1 | 0 | 3 | 22 |

## What these clocks are

- **Shell ready** is process start until the shell window answers `SendMessageTimeout` promptly. It includes automated login. Login-window and post-submit splits are in the JSON.
- **Cold useful** is the sidebar page click until the external UI signal: school-name field has text, the student grid has a row and an enabled open-record button, or the coefficient grid has a row. Personal values are not stored; text is recorded as a length only.
- **Secondary** is the later of UI-thread quiet and the last EF command-completed event in that click window. Those two are not added together.
- **Logical opens** count EF `ConnectionOpened` events. **Physical opens** are the ones whose open duration is at least 50 ms (SQLCipher key derivation). Faster opens are pooled reuse. This is a duration classification, not a SQLite pool handle counter.
- **Reads** prefer EF `DataReaderDisposing.ReadCount`. Command duration sum is stored in JSON and is not a wall-clock figure.

## Per sample

### 200 / settings-school

- Hook loaded: yes
- Open-record control enabled: not applicable
- Grid rows / text length: - / 24
- Startup max stall: 1589 ms, samples ≥ 100 ms: 2
- Startup window: logical opens 37 (physical 0, pooled 37), max open 4.3 ms, commands 35, command wall 33047 ms, reads 232, query compilations 19, contexts 20, JIT events 0, GC suspensions 0.
- Cold click window: logical opens 1 (physical 0, pooled 1), max open 0.2 ms, commands 3, command wall 535 ms, reads 22, query compilations 1, contexts 1, JIT events 0, GC suspensions 0.
- Warm click window: logical opens 1 (physical 0, pooled 1), max open 0.0 ms, commands 2, command wall 518 ms, reads 22, query compilations 0, contexts 1, JIT events 0, GC suspensions 0.
- Run directory: `D:\Projects\dotnetschool\.scratch\navperf\published-baseline\runs\s200-settings-school-1`

Attribution from this process only: the click-to-useful wait is 1023 ms and the UI-thread stall peaked at 552 ms. EF command wall inside the click window is 535 ms across 3 commands and 22 reads. Opens in the click window were pooled, so a new SQLCipher connection does not explain this click. The longest UI stall is shorter than the click wait, so the rest of that wait is off the UI thread or between samples.

## Gaps

- The database gate's wait time and hold time are not separate events on this pre-marker build.
- XAML parse, row publish, and layout are not separate events. The UI signal is after all of them.
- `dotnet-trace` was not on PATH, so there is no `.nettrace`. JIT and GC suspension counts come from an in-process `EventListener` inside the measurement hook.
- Physical versus pooled is inferred from EF open duration. A pool flush is visible only as a later slow open.
- The product itself navigates home before the measured click. That startup is in the shell-ready window. The harness does not run its older SQL or view warmups first.
- Virtualized row-container count is not available externally. The student signal is grid row count plus an enabled open-record button, and the button name is not recorded.
- Opt-in production diagnostics belong to the other implementer. These numbers do not depend on them.

## Artifacts

- Report: `D:\Projects\dotnetschool\.scratch\navperf\published-baseline\results-smoke.md`
- JSON: `D:\Projects\dotnetschool\.scratch\navperf\published-baseline\results-smoke.json`
- Raw log: `D:\Projects\dotnetschool\.scratch\navperf\published-baseline\raw-smoke.txt`
