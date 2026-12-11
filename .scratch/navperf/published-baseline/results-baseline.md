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
| 200 | settings-school | 1069 | 1069 | 617 | 1079 | 25060 | 1 | 0 | 3 | 222 |
| 200 | students-list | 3768 | 3768 | 283 | 3977 | 23763 | 6 | 0 | 7 | 606 |
| 200 | settings-defaults | 6531 | 6531 | 5836 | 6395 | 24490 | 27 | 0 | 29 | 744 |
| 2000 | settings-school | 1116 | 1116 | 611 | 1031 | 24926 | 1 | 0 | 2 | 21 |
| 2000 | students-list | 3469 | 3469 | 238 | 2827 | 22851 | 10 | 0 | 11 | 5830 |
| 2000 | settings-defaults | 4167 | 4168 | 3455 | 6930 | 22116 | 27 | 0 | 29 | 2544 |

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
- Startup max stall: 2287 ms, samples ≥ 100 ms: 1
- Startup window: logical opens 32 (physical 0, pooled 32), first open 4.8 ms, max open 4.8 ms, commands 31, command wall 21032 ms, reads 225, query compilations 19, contexts 16, JIT events 0, GC suspensions 0.
- Cold click window: logical opens 1 (physical 0, pooled 1), first open 0.2 ms, max open 0.2 ms, commands 3, command wall 764 ms, reads 222, query compilations 2, contexts 2, JIT events 0, GC suspensions 0.
- Warm click window: logical opens 1 (physical 0, pooled 1), first open 0.0 ms, max open 0.0 ms, commands 2, command wall 616 ms, reads 22, query compilations 0, contexts 1, JIT events 0, GC suspensions 0.
- Run directory: `D:\Projects\dotnetschool\.scratch\navperf\published-baseline\runs\s200-settings-school-1`

Attribution from this process only: the click-to-useful wait is 1069 ms and the UI-thread stall peaked at 617 ms. EF command wall inside the click window is 764 ms across 3 commands and 222 reads. Opens in the click window were pooled, so a new SQLCipher connection does not explain this click. The longest UI stall is shorter than the click wait, so the rest of that wait is off the UI thread or between samples.

### 200 / students-list

- Hook loaded: yes
- Open-record control enabled: True
- Grid rows / text length: 25 / -
- Startup max stall: 2261 ms, samples ≥ 100 ms: 1
- Startup window: logical opens 32 (physical 0, pooled 32), first open 6.5 ms, max open 6.5 ms, commands 31, command wall 20016 ms, reads 225, query compilations 19, contexts 16, JIT events 0, GC suspensions 0.
- Cold click window: logical opens 6 (physical 0, pooled 6), first open 0.1 ms, max open 0.2 ms, commands 7, command wall 2472 ms, reads 606, query compilations 2, contexts 6, JIT events 0, GC suspensions 0.
- Warm click window: logical opens 6 (physical 0, pooled 6), first open 0.1 ms, max open 0.3 ms, commands 7, command wall 1971 ms, reads 607, query compilations 0, contexts 6, JIT events 0, GC suspensions 0.
- Run directory: `D:\Projects\dotnetschool\.scratch\navperf\published-baseline\runs\s200-students-list-1`

Attribution from this process only: the click-to-useful wait is 3768 ms and the UI-thread stall peaked at 283 ms. EF command wall inside the click window is 2472 ms across 7 commands and 606 reads. Opens in the click window were pooled, so a new SQLCipher connection does not explain this click. The longest UI stall is shorter than the click wait, so the rest of that wait is off the UI thread or between samples.

### 200 / settings-defaults

- Hook loaded: yes
- Open-record control enabled: not applicable
- Grid rows / text length: 30 / -
- Startup max stall: 1980 ms, samples ≥ 100 ms: 1
- Startup window: logical opens 32 (physical 0, pooled 32), first open 5.0 ms, max open 5.0 ms, commands 31, command wall 20187 ms, reads 225, query compilations 19, contexts 16, JIT events 0, GC suspensions 0.
- Cold click window: logical opens 27 (physical 0, pooled 27), first open 0.1 ms, max open 0.4 ms, commands 29, command wall 6034 ms, reads 744, query compilations 19, contexts 10, JIT events 0, GC suspensions 0.
- Warm click window: logical opens 26 (physical 0, pooled 26), first open 0.1 ms, max open 0.2 ms, commands 27, command wall 5862 ms, reads 543, query compilations 0, contexts 9, JIT events 0, GC suspensions 0.
- Post-sample tab probe: 517 ms, ok=yes
- Run directory: `D:\Projects\dotnetschool\.scratch\navperf\published-baseline\runs\s200-settings-defaults-1`

Attribution from this process only: the click-to-useful wait is 6531 ms and the UI-thread stall peaked at 5836 ms. EF command wall inside the click window is 6034 ms across 29 commands and 744 reads. Opens in the click window were pooled, so a new SQLCipher connection does not explain this click. The stall covers most of the click, and the command wall overlaps that same interval, so the dispatcher was blocked for most of what the user would feel. Those two durations are not added.

### 2000 / settings-school

- Hook loaded: yes
- Open-record control enabled: not applicable
- Grid rows / text length: - / 24
- Startup max stall: 1946 ms, samples ≥ 100 ms: 1
- Startup window: logical opens 32 (physical 0, pooled 32), first open 6.7 ms, max open 6.7 ms, commands 31, command wall 21385 ms, reads 225, query compilations 19, contexts 16, JIT events 0, GC suspensions 0.
- Cold click window: logical opens 1 (physical 0, pooled 1), first open 0.1 ms, max open 0.1 ms, commands 2, command wall 558 ms, reads 21, query compilations 1, contexts 1, JIT events 0, GC suspensions 0.
- Warm click window: logical opens 1 (physical 0, pooled 1), first open 0.2 ms, max open 0.2 ms, commands 2, command wall 528 ms, reads 22, query compilations 0, contexts 1, JIT events 0, GC suspensions 0.
- Run directory: `D:\Projects\dotnetschool\.scratch\navperf\published-baseline\runs\s2000-settings-school-1`

Attribution from this process only: the click-to-useful wait is 1116 ms and the UI-thread stall peaked at 611 ms. EF command wall inside the click window is 558 ms across 2 commands and 21 reads. Opens in the click window were pooled, so a new SQLCipher connection does not explain this click. The longest UI stall is shorter than the click wait, so the rest of that wait is off the UI thread or between samples.

### 2000 / students-list

- Hook loaded: yes
- Open-record control enabled: True
- Grid rows / text length: 25 / -
- Startup max stall: 1966 ms, samples ≥ 100 ms: 1
- Startup window: logical opens 32 (physical 0, pooled 32), first open 4.3 ms, max open 4.3 ms, commands 31, command wall 19085 ms, reads 225, query compilations 19, contexts 16, JIT events 0, GC suspensions 0.
- Cold click window: logical opens 10 (physical 0, pooled 10), first open 0.0 ms, max open 0.3 ms, commands 11, command wall 2481 ms, reads 5830, query compilations 2, contexts 6, JIT events 0, GC suspensions 0.
- Warm click window: logical opens 10 (physical 0, pooled 10), first open 0.1 ms, max open 0.2 ms, commands 11, command wall 1897 ms, reads 5831, query compilations 0, contexts 6, JIT events 0, GC suspensions 0.
- Run directory: `D:\Projects\dotnetschool\.scratch\navperf\published-baseline\runs\s2000-students-list-1`

Attribution from this process only: the click-to-useful wait is 3469 ms and the UI-thread stall peaked at 238 ms. EF command wall inside the click window is 2481 ms across 11 commands and 5830 reads. Opens in the click window were pooled, so a new SQLCipher connection does not explain this click. The longest UI stall is shorter than the click wait, so the rest of that wait is off the UI thread or between samples.

### 2000 / settings-defaults

- Hook loaded: yes
- Open-record control enabled: not applicable
- Grid rows / text length: 30 / -
- Startup max stall: 1942 ms, samples ≥ 100 ms: 1
- Startup window: logical opens 32 (physical 0, pooled 32), first open 5.1 ms, max open 5.1 ms, commands 31, command wall 18353 ms, reads 225, query compilations 19, contexts 16, JIT events 0, GC suspensions 0.
- Cold click window: logical opens 27 (physical 0, pooled 27), first open 0.1 ms, max open 0.2 ms, commands 29, command wall 3748 ms, reads 2544, query compilations 19, contexts 10, JIT events 0, GC suspensions 0.
- Warm click window: logical opens 26 (physical 0, pooled 26), first open 0.0 ms, max open 0.2 ms, commands 27, command wall 6259 ms, reads 543, query compilations 0, contexts 9, JIT events 0, GC suspensions 0.
- Post-sample tab probe: 668 ms, ok=yes
- Run directory: `D:\Projects\dotnetschool\.scratch\navperf\published-baseline\runs\s2000-settings-defaults-1`

Attribution from this process only: the click-to-useful wait is 4167 ms and the UI-thread stall peaked at 3455 ms. EF command wall inside the click window is 3748 ms across 29 commands and 2544 reads. Opens in the click window were pooled, so a new SQLCipher connection does not explain this click. The stall covers most of the click, and the command wall overlaps that same interval, so the dispatcher was blocked for most of what the user would feel. Those two durations are not added.

## Gaps

- The database gate's wait time and hold time are not separate events on this pre-marker build.
- XAML parse, row publish, and layout are not separate events. The UI signal is after all of them.
- `dotnet-trace` was not on PATH, so there is no `.nettrace`. The hook's JIT and GC counters stayed at zero in the smoke sample, so they are not evidence that JIT or GC was absent.
- Physical versus pooled is inferred from EF open duration. A pool flush is visible only as a later slow open.
- The product itself navigates home before the measured click. That startup is in the shell-ready window. The harness does not run its older SQL or view warmups first.
- Virtualized row-container count is not available externally. The student signal is grid row count plus an enabled open-record button, and the button name is not recorded.
- Secondary completion collapsed onto the first-useful time in every sample. The dispatcher was already answering when the signal appeared, and the trace window closed there, so this run does not show a separate tail of background work.
- No open lasted 50 ms, including the first open of each process (4.3–6.7 ms). A forced pool flush after backup was not run, so the 1.7 s physical-open case was not reproduced.
- Opt-in production diagnostics belong to the other implementer. These numbers do not depend on them.

## Artifacts

- Report: `D:\Projects\dotnetschool\.scratch\navperf\published-baseline\results-baseline.md`
- JSON: `D:\Projects\dotnetschool\.scratch\navperf\published-baseline\results-baseline.json`
- Raw log: `D:\Projects\dotnetschool\.scratch\navperf\published-baseline\raw-baseline.txt`
