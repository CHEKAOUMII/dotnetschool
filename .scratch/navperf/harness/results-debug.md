# NavPerf — Pencil2 page-navigation measurement

Standalone harness at `dotnet/tools/NavPerf` (Release). It builds the **production DI
container** on a throw-away data dir, provisions it exactly like `App.OnStartup`
(first-run admin + recovery key, SQLCipher migrations, lookup seeding, login,
`AppSession.InitializeAfterLoginAsync`, `EnsureYearRulesAsync`, page-role overrides),
seeds a realistic dataset, then measures navigation on one real WPF UI thread.

## Environment

| item | value |
|---|---|
| measured | 2026-10-31 23:19:29 |
| runtime | .NET 10.0.14 / Windows 10.0.26300.0 |
| machine | LEGION052025, 16 logical CPUs |
| build | Debug (byte-identical copy of the WIP working tree) |
| data | `D:\Projects\dotnetschool\.scratch\navperf\harness\data\pencil2.db` |
| seed | students=2000 (seeded 2000), files=8000, absences=2400, movements=280, sections=10, levels=1APIC/2APIC/3APIC |
| provisioning | fresh db: key init + migrate + lookup seed + admin + LoginService in 24.7s; students seeded=2000 |
| school year / cycle | 2026/2027 / secondary_collegial |
| iterations | 3 (+ pre-loop warm-up navigation for the shell run) |
| UI stall sampler | background thread posts `Dispatcher.BeginInvoke(Input)` every 20 ms; reported value = longest wait |

## Headline

- **New physical SQLCipher connection** (open + `sqlite3_key` + pragmas + validate): 640.5 ms mean, up to 658.3 ms.
- **Pooled EF logical open** (already-keyed handle reused from the ADO.NET pool): 0.4 ms mean. That contrast is the KDF question squared away: the PBKDF2 cost is paid only when a *new* physical handle is created, not on every query.
- **Warm pooled query** (`CreateDbContext` + `Students.CountAsync`): 0.7 ms mean. So the fixed DB cost is small once the pool is warm.
- **Warm isolated navigation** (no shell): total 1355.6 ms mean, 6589.2 ms worst; longest single UI-thread stall 6510.5 ms; up to 25 EF connection(s) opened per navigation.
- **Real ShellWindow navigation**: the `NavigateCommand.Execute` call itself blocks the UI thread for 891.2 ms mean / 6572.3 ms worst; longest UI stall over the whole navigation 1000.5 ms mean / 6682.6 ms worst.
- **Verdict: the freeze reproduces** (>300 ms of one uninterrupted UI-thread block on real shell navigation).

## Fixed DB cost per operation (measured on the UI thread)

`ef-opens/op` = number of `SqlitePragmaInterceptor` applies (i.e. logical connection opens) per operation,
counted through the key provider. `max UI stall` = longest UI-thread block during the N runs.

| scenario | N | mean ms | min ms | max ms | max UI stall ms | ef-opens/op |
|---|---:|---:|---:|---:|---:|---:|
| A. CreateDbContext only (no connection opened) | 10 | 0.1 | 0.0 | 0.2 | 0.0 | 0.00 |
| B. EF Database.OpenConnectionAsync (pooled logical open; interceptor applies sqlite3_key) | 10 | 0.4 | 0.3 | 0.5 | 0.0 | 1.00 |
| C. EF open after ClearAllPools (physical open + key + pragmas) | 5 | 650.7 | 645.6 | 658.3 | 644.3 | 1.00 |
| D. raw SqliteConnection Open + ApplyKeyAndPragmas (pooled) | 10 | 0.1 | 0.1 | 0.2 | 0.0 | 0.00 |
| E. raw keyed Open + ApplyKeyAndPragmas, Pooling=false (physical) | 5 | 630.4 | 602.4 | 650.4 | 632.9 | 0.00 |
| F. control: plaintext :memory: Open (no key, no KDF) | 10 | 0.0 | 0.0 | 0.1 | 0.0 | 0.00 |
| G. control: :memory: Open + ApplyKeyAndPragmas with 32-byte key (KDF only, no file I/O) | 5 | 0.3 | 0.2 | 0.3 | 0.0 | 0.00 |
| H. diagnostic: raw 32-byte key via PRAGMA key=x'..' (skips PBKDF2), Pooling=false | 5 | 0.7 | 0.6 | 0.9 | 0.0 | 0.00 |
| I. EF ctx.Students.CountAsync (pooled logical open + key + query) | 10 | 0.7 | 0.6 | 1.1 | 0.0 | 1.00 |
| J. EF ctx.Students.CountAsync after ClearAllPools (physical open + key + query) | 5 | 650.7 | 626.2 | 663.2 | 659.1 | 1.00 |

## Per-iteration traces — is the KDF paid once at startup or every operation?

| scenario | per-iteration results (ms; parentheses = EF logical opens in that iteration) | max UI stall ms |
|---|---|---:|
| T1. CreateDbContext only, no connection | 0.0 (0), 0.0 (0), 0.0 (0), 0.0 (0), 0.0 (0), 0.0 (0), 0.0 (0), 0.0 (0), 0.0 (0), 0.0 (0) | 0.0 |
| T2. CreateDbContext + Students.CountAsync (UI thread, the page query shape) | 0.8 (1), 0.7 (1), 0.6 (1), 0.6 (1), 0.6 (1), 0.7 (1), 1.0 (1), 1.1 (1), 0.7 (1), 1.1 (1) | 0.0 |
| T3. CreateDbContext + Students.ToListAsync (UI thread, 2k rows) | 57.6 (1), 43.1 (1), 45.6 (1), 43.0 (1), 57.0 (1), 36.3 (1), 40.7 (1), 37.4 (1), 64.7 (1), 34.7 (1) | 52.0 |
| T4. ISchoolIdentityStore.GetAsync (small read, representative page first query) | 0.9 (1), 0.5 (1), 0.4 (1), 0.4 (1), 0.5 (1), 0.5 (1), 0.5 (1), 0.5 (1), 0.5 (1), 0.5 (1) | 0.0 |
| T5. raw SqliteConnection Open + ApplyKeyAndPragmas, pooled | 0.2 (0), 0.2 (0), 0.2 (0), 0.1 (0), 0.1 (0), 0.1 (0), 0.1 (0), 0.1 (0), 0.1 (0), 0.1 (0) | 0.0 |
| T6. raw SqliteConnection Open + ApplyKeyAndPragmas, physical (ClearAllPools each) | 635.1 (0), 643.5 (0), 661.7 (0), 660.6 (0), 643.8 (0) | 636.7 |

## Sync-under-async SQLite proof

Microsoft.Data.Sqlite "async" APIs run synchronously on the calling thread. If a page awaits one
directly on the dispatcher thread, the UI freezes for the whole call. `Task.Run` is the control.

| scenario | mode | runs | wall mean ms | max UI stall ms | ef-opens/run |
|---|---|---:|---:|---:|---:|
| UI thread: await ctx.Students.ToListAsync() | ui | 3 | 34.5 | 94.6 | 1.00 |
| UI thread: await ctx.Students.CountAsync() | ui | 3 | 0.7 | 0.0 | 1.00 |
| Task.Run control: ctx.Students.ToListAsync() | background | 3 | 41.0 | 0.8 | 1.00 |
| Task.Run control: ctx.Students.CountAsync() | background | 3 | 1.0 | 0.1 | 1.00 |

## Isolated view construction (BAML/XAML parse)

| page | cold (first `Activator.CreateInstance(viewType)`) ms | warm mean ms | warm max ms | max UI stall ms | note |
|---|---:|---:|---:|---:|---|
| index | 496.2 | 10.2 | 11.7 | 490.2 |  |
| students-list | 114.4 | 23.0 | 24.3 | 110.6 |  |
| students-register | 31.4 | 8.1 | 8.8 | 27.3 |  |
| students-status | 11.8 | 9.9 | 10.4 | 1.6 |  |
| students-movement | 9.8 | 9.3 | 9.6 | 9.8 |  |
| students-files | 3.4 | 2.7 | 2.8 | 0.0 |  |
| student-profile-prototype | 121.3 | 67.1 | 71.3 | 195.1 |  |
| settings-school | 9.9 | 6.5 | 6.8 | 7.3 |  |
| settings-imports | 37.9 | 39.6 | 56.2 | 94.0 |  |
| settings-users | 19.0 | 9.0 | 10.9 | 17.0 |  |
| settings-defaults | 23.0 | 21.9 | 22.9 | 45.7 |  |
| absence-daily | 20.4 | 7.6 | 7.9 | 6.3 |  |
| teachers-list | 54.2 | 30.5 | 32.0 | 70.9 |  |

Note: this pass runs before the navigation-stage pass, so the view types are BAML-warm there.
The one-time cold view cost therefore shows up in this table, not in `T_layout` below.

## Isolated navigation stages (single offscreen 1280x800 window, shell-like implicit DataTemplates)

Per iteration: `T_vm` = registered factory (DI + VM ctor); `T_layout` = set Content + `UpdateLayout()`
+ dispatcher idle (includes template instantiation, layout, and any view-Loaded work); `T_activate` =
`((IPageActivation)vm).ActivateAsync()` until the task completes; `T_settle` = dispatcher idle after
activation (data-bound re-layout); `total` = all stages including the previous page's Dispose.
The shell executes activation after navigation; here it is measured sequentially, which is close but
not identical to production interleaving.

### First navigation (iteration 0)

| page | T_vm | T_disposePrev | T_layout | T_activate | T_actSync | T_settle | total | max UI stall | EF opens |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| index | 8.1 | 0.0 | 159.8 | 2203.6 | 712.7 | 112.1 | 2485.7 | 719.1 | 3 |
| students-list | 7.9 | 0.2 | 213.7 | 869.4 | 7.1 | 292.7 | 1384.1 | 283.5 | 5 |
| students-register | 2.2 | 0.4 | 147.5 | 0.0 | 0.0 | 0.1 | 150.9 | 142.5 | 0 |
| students-status | 9.7 | 0.0 | 96.2 | 0.0 | 0.0 | 0.1 | 106.7 | 82.3 | 0 |
| students-movement | 0.6 | 0.0 | 113.1 | 0.0 | 0.0 | 0.0 | 113.8 | 94.5 | 0 |
| students-files | 0.5 | 0.0 | 44.3 | 0.0 | 0.0 | 0.1 | 45.5 | 38.8 | 0 |
| student-profile-prototype | 13.5 | 0.0 | 155.9 | 6163.9 | 6163.9 | 57.4 | 6392.0 | 6197.5 | 12 |
| settings-school | 0.7 | 0.0 | 75.1 | 10.4 | 10.4 | 11.6 | 97.9 | 53.8 | 1 |
| settings-imports | 33.6 | 0.0 | 269.7 | 3725.4 | 3725.4 | 4.9 | 4034.4 | 3707.5 | 10 |
| settings-users | 1.4 | 0.2 | 56.1 | 0.0 | 0.0 | 0.1 | 58.0 | 48.4 | 0 |
| settings-defaults | 2.6 | 0.0 | 107.4 | 7803.1 | 7803.1 | 103.5 | 8016.8 | 7863.5 | 25 |
| absence-daily | 5.3 | 0.2 | 104.5 | 2290.6 | 2290.6 | 186.3 | 2587.9 | 2445.9 | 4 |
| teachers-list | 10.0 | 0.0 | 146.3 | 1472.6 | 7.0 | 3.2 | 1632.2 | 770.9 | 4 |

### Iteration 1

| page | T_vm | T_disposePrev | T_layout | T_activate | T_actSync | T_settle | total | max UI stall | EF opens |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| index | 0.7 | 1.0 | 32.4 | 728.3 | 1.1 | 35.7 | 798.3 | 25.3 | 3 |
| students-list | 1.1 | 0.0 | 49.5 | 808.6 | 2.2 | 85.9 | 945.2 | 63.5 | 5 |
| students-register | 0.4 | 0.0 | 72.1 | 0.0 | 0.0 | 0.0 | 72.7 | 60.3 | 0 |
| students-status | 0.7 | 0.0 | 46.7 | 0.0 | 0.0 | 0.0 | 47.8 | 27.7 | 0 |
| students-movement | 0.4 | 0.0 | 45.1 | 0.0 | 0.0 | 0.0 | 45.9 | 33.3 | 0 |
| students-files | 0.3 | 0.0 | 21.1 | 0.0 | 0.0 | 0.1 | 21.7 | 15.2 | 0 |
| student-profile-prototype | 1.6 | 0.0 | 83.6 | 3348.1 | 3348.1 | 20.9 | 3454.6 | 3346.6 | 12 |
| settings-school | 0.5 | 0.0 | 36.7 | 2.0 | 2.0 | 6.1 | 72.3 | 56.3 | 1 |
| settings-imports | 6.1 | 0.0 | 155.8 | 2010.4 | 2010.4 | 4.0 | 2176.9 | 1995.2 | 10 |
| settings-users | 0.8 | 0.0 | 36.1 | 0.0 | 0.0 | 0.0 | 37.1 | 16.9 | 0 |
| settings-defaults | 0.4 | 0.0 | 63.3 | 6431.6 | 6431.6 | 93.8 | 6589.2 | 6510.5 | 25 |
| absence-daily | 0.7 | 0.0 | 64.5 | 1915.7 | 1915.7 | 144.2 | 2125.2 | 2029.1 | 4 |
| teachers-list | 1.9 | 0.0 | 111.6 | 1342.8 | 1.3 | 4.3 | 1460.7 | 652.6 | 4 |

### Iteration 2

| page | T_vm | T_disposePrev | T_layout | T_activate | T_actSync | T_settle | total | max UI stall | EF opens |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| index | 0.8 | 0.1 | 35.6 | 727.3 | 1.5 | 33.9 | 797.9 | 29.6 | 3 |
| students-list | 1.5 | 0.0 | 55.4 | 693.6 | 1.5 | 98.8 | 849.4 | 87.5 | 5 |
| students-register | 0.1 | 0.0 | 67.6 | 0.0 | 0.0 | 0.1 | 68.5 | 43.1 | 0 |
| students-status | 0.0 | 0.0 | 47.7 | 0.0 | 0.0 | 0.1 | 48.0 | 33.8 | 0 |
| students-movement | 0.0 | 0.0 | 44.5 | 0.0 | 0.0 | 0.1 | 44.7 | 36.9 | 0 |
| students-files | 0.0 | 0.0 | 22.0 | 0.0 | 0.0 | 0.1 | 22.3 | 17.3 | 0 |
| student-profile-prototype | 1.8 | 0.0 | 72.8 | 3166.7 | 3166.7 | 61.1 | 3302.7 | 3178.5 | 12 |
| settings-school | 0.0 | 0.0 | 62.5 | 2.8 | 2.8 | 6.2 | 71.7 | 43.7 | 1 |
| settings-imports | 7.8 | 0.0 | 137.2 | 1925.0 | 1925.0 | 3.7 | 2133.2 | 1915.9 | 10 |
| settings-users | 0.6 | 0.0 | 45.9 | 0.0 | 0.0 | 0.1 | 46.7 | 25.0 | 0 |
| settings-defaults | 0.0 | 0.0 | 46.9 | 6282.1 | 6282.1 | 87.1 | 6416.6 | 6347.8 | 25 |
| absence-daily | 0.1 | 0.0 | 84.9 | 1952.7 | 1952.7 | 187.3 | 2225.3 | 2093.0 | 4 |
| teachers-list | 5.1 | 0.0 | 94.0 | 1269.1 | 0.9 | 2.8 | 1371.2 | 621.7 | 4 |

### Warm navigation — mean of iterations 1..N per page

| page | T_vm | T_layout | T_activate | T_actSync | T_settle | total | max UI stall | EF opens | activation |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---|
| index | 0.8 | 34.0 | 727.8 | 1.3 | 34.8 | 798.1 | 29.6 | 3.0 | IPageActivation |
| students-list | 1.3 | 52.4 | 751.1 | 1.8 | 92.3 | 897.3 | 87.5 | 5.0 | IPageActivation |
| students-register | 0.2 | 69.9 | 0.0 | 0.0 | 0.1 | 70.6 | 60.3 | 0.0 | none (view only) |
| students-status | 0.4 | 47.2 | 0.0 | 0.0 | 0.0 | 47.9 | 33.8 | 0.0 | none (view only) |
| students-movement | 0.2 | 44.8 | 0.0 | 0.0 | 0.1 | 45.3 | 36.9 | 0.0 | none (view only) |
| students-files | 0.2 | 21.6 | 0.0 | 0.0 | 0.1 | 22.0 | 17.3 | 0.0 | none (view only) |
| student-profile-prototype | 1.7 | 78.2 | 3257.4 | 3257.4 | 41.0 | 3378.6 | 3346.6 | 12.0 | IPageActivation |
| settings-school | 0.3 | 49.6 | 2.4 | 2.4 | 6.2 | 72.0 | 56.3 | 1.0 | IPageActivation |
| settings-imports | 7.0 | 146.5 | 1967.7 | 1967.7 | 3.9 | 2155.0 | 1995.2 | 10.0 | IPageActivation |
| settings-users | 0.7 | 41.0 | 0.0 | 0.0 | 0.0 | 41.9 | 25.0 | 0.0 | none (view only) |
| settings-defaults | 0.2 | 55.1 | 6356.9 | 6356.9 | 90.4 | 6502.9 | 6510.5 | 25.0 | IPageActivation |
| absence-daily | 0.4 | 74.7 | 1934.2 | 1934.2 | 165.8 | 2175.3 | 2093.0 | 4.0 | IPageActivation |
| teachers-list | 3.5 | 102.8 | 1305.9 | 1.1 | 3.5 | 1416.0 | 652.6 | 4.0 | IPageActivation |

Legend: `T_disposePrev` is the production `NavigationService` behaviour of disposing the replaced
page synchronously inside the next navigation, so production adds it to that navigation's freeze.

## Cached view/VM swap (KeepAlive page-cache simulation)

Every page was built once (VM + view + activation) and its view instance kept alive; then
navigations swap directly between those cached view instances (no BAML parse, no VM ctor,
no data load). Compare with the warm uncached total above: this is the ceiling of a
"cache pages/views" fix.

| page | uncached warm total ms | uncached warm max stall ms | cached swap mean ms | cached swap max stall ms | speed-up |
|---|---:|---:|---:|---:|---:|
| index | 798.1 | 29.6 | 11.0 | 5.3 | 72.8x |
| students-list | 897.3 | 87.5 | 10.1 | 7.3 | 88.8x |
| students-register | 70.6 | 60.3 | 14.0 | 11.7 | 5.0x |
| students-status | 47.9 | 33.8 | 12.4 | 4.1 | 3.9x |
| students-movement | 45.3 | 36.9 | 18.3 | 6.5 | 2.5x |
| students-files | 22.0 | 17.3 | 8.1 | 0.0 | 2.7x |
| student-profile-prototype | 3378.6 | 3346.6 | 10.3 | 3.8 | 329.2x |
| settings-school | 72.0 | 56.3 | 16.1 | 15.4 | 4.5x |
| settings-imports | 2155.0 | 1995.2 | 16.6 | 14.6 | 129.7x |
| settings-users | 41.9 | 25.0 | 14.0 | 7.9 | 3.0x |
| settings-defaults | 6502.9 | 6510.5 | 11.1 | 0.1 | 588.2x |
| absence-daily | 2175.3 | 2093.0 | 13.5 | 14.6 | 160.9x |
| teachers-list | 1416.0 | 652.6 | 15.9 | 8.4 | 88.8x |

## End-to-end through the real ShellWindow + ShellViewModel

Constructed exactly like `App.OnStartup` (page factories registered on `INavigationService`,
`ShellViewModel` with session/cycles/lifecycle, `DestinationSwitchBridge.Attach`, real `ShellWindow`).
`executeCall` = time the `NavigateCommand.Execute(pageId)` call itself keeps the UI thread busy
(dirty guard + factory + Content swap + activation synchronous prefix); this is the sharpest
"window frozen" number. `viewLoaded` = first layout cycle in which the page view exists and IsLoaded.
`activationDone` = `ActivatePageCommand` completed. `total` = through the post-navigation settle.

### Shell warm-up navigation (before the measured loop)

| page | executeCall ms | viewLoaded ms | activationDone ms | total ms | max UI stall ms | EF opens | error |
|---|---:|---:|---:|---:|---:|---:|---|
| index | 679.1 | 679.2 | 1993.3 | 2024.8 | 681.5 | 3 |  |
| students-list | 2.4 | 71.7 | 852.3 | 852.6 | 67.0 | 5 |  |
| students-register | 0.5 | 64.3 | 64.4 | 65.0 | 49.0 | 0 |  |
| students-status | 0.6 | 48.2 | 48.2 | 48.5 | 32.9 | 0 |  |
| students-movement | 0.5 | 39.9 | 39.9 | 40.3 | 32.5 | 0 |  |
| students-files | 0.3 | 19.4 | 19.4 | 20.1 | 12.8 | 0 |  |
| student-profile-prototype | 48.6 | 134.2 | 134.2 | 135.4 | 109.4 | 2 |  |
| settings-school | 1.6 | 43.1 | 43.1 | 43.4 | 40.5 | 1 |  |
| settings-imports | 3845.8 | 3973.2 | 3973.2 | 3973.9 | 3967.2 | 10 |  |
| settings-users | 0.3 | 32.7 | 32.7 | 33.6 | 14.8 | 0 |  |
| settings-defaults | 6137.9 | 6279.4 | 6279.4 | 6280.0 | 6264.1 | 25 |  |
| absence-daily | 1998.6 | 2404.2 | 2404.2 | 2406.0 | 2393.1 | 4 |  |
| teachers-list | 2.7 | 202.6 | 1722.5 | 1722.5 | 720.6 | 4 |  |

### First shell navigation (iteration 0)

| page | executeCall ms | viewLoaded ms | activationDone ms | total ms | max UI stall ms | EF opens | error |
|---|---:|---:|---:|---:|---:|---:|---|
| index | 1.6 | 54.4 | 777.2 | 777.8 | 52.1 | 3 |  |
| students-list | 1.9 | 92.6 | 929.6 | 929.7 | 75.9 | 5 |  |
| students-register | 0.4 | 92.6 | 92.6 | 93.5 | 71.1 | 0 |  |
| students-status | 0.4 | 43.2 | 43.2 | 43.8 | 21.3 | 0 |  |
| students-movement | 0.3 | 41.3 | 41.3 | 41.8 | 22.4 | 0 |  |
| students-files | 0.3 | 23.7 | 23.7 | 24.3 | 4.5 | 0 |  |
| student-profile-prototype | 43.8 | 144.7 | 144.7 | 145.4 | 121.4 | 2 |  |
| settings-school | 1.6 | 60.8 | 60.8 | 61.2 | 49.8 | 1 |  |
| settings-imports | 3440.2 | 3563.6 | 3563.6 | 3564.4 | 3545.7 | 10 |  |
| settings-users | 0.4 | 34.1 | 34.1 | 34.9 | 32.0 | 0 |  |
| settings-defaults | 6572.3 | 6704.8 | 6704.8 | 6705.5 | 6682.6 | 25 |  |
| absence-daily | 1923.1 | 2198.5 | 2198.5 | 2200.1 | 2191.9 | 4 |  |
| teachers-list | 1.3 | 122.5 | 1225.7 | 1225.8 | 586.9 | 4 |  |

### Shell iteration 1

| page | executeCall ms | viewLoaded ms | activationDone ms | total ms | max UI stall ms | EF opens | error |
|---|---:|---:|---:|---:|---:|---:|---|
| index | 1.3 | 31.6 | 668.4 | 668.4 | 24.9 | 3 |  |
| students-list | 1.9 | 71.7 | 831.8 | 831.9 | 66.8 | 5 |  |
| students-register | 0.3 | 57.1 | 57.1 | 57.8 | 49.8 | 0 |  |
| students-status | 0.3 | 82.9 | 82.9 | 83.6 | 73.3 | 0 |  |
| students-movement | 0.3 | 46.5 | 46.5 | 46.9 | 37.7 | 0 |  |
| students-files | 0.2 | 19.6 | 19.6 | 20.0 | 17.4 | 0 |  |
| student-profile-prototype | 38.4 | 106.3 | 106.4 | 107.0 | 88.2 | 2 |  |
| settings-school | 1.6 | 53.9 | 53.9 | 54.2 | 53.1 | 1 |  |
| settings-imports | 3174.9 | 3304.3 | 3304.3 | 3305.2 | 3270.9 | 10 |  |
| settings-users | 0.3 | 37.7 | 37.7 | 38.6 | 36.1 | 0 |  |
| settings-defaults | 6316.2 | 6451.7 | 6451.7 | 6452.8 | 6417.0 | 25 |  |
| absence-daily | 1889.3 | 2135.5 | 2135.5 | 2136.6 | 2108.8 | 4 |  |
| teachers-list | 1.4 | 99.2 | 1277.3 | 1277.3 | 603.4 | 4 |  |

### Shell iteration 2

| page | executeCall ms | viewLoaded ms | activationDone ms | total ms | max UI stall ms | EF opens | error |
|---|---:|---:|---:|---:|---:|---:|---|
| index | 1.1 | 56.6 | 697.0 | 697.1 | 29.3 | 3 |  |
| students-list | 13.8 | 60.7 | 790.0 | 790.2 | 89.3 | 5 |  |
| students-register | 0.3 | 54.3 | 54.3 | 55.9 | 35.6 | 0 |  |
| students-status | 0.3 | 42.6 | 42.6 | 43.3 | 41.0 | 0 |  |
| students-movement | 0.4 | 54.2 | 54.2 | 54.8 | 29.7 | 0 |  |
| students-files | 0.3 | 20.8 | 20.8 | 21.7 | 10.5 | 0 |  |
| student-profile-prototype | 29.9 | 160.1 | 160.1 | 160.7 | 113.4 | 2 |  |
| settings-school | 1.2 | 39.5 | 39.5 | 39.9 | 9.3 | 1 |  |
| settings-imports | 3064.6 | 3178.3 | 3178.3 | 3179.8 | 3154.8 | 10 |  |
| settings-users | 0.3 | 32.8 | 32.8 | 33.3 | 28.9 | 0 |  |
| settings-defaults | 6354.3 | 6481.1 | 6481.1 | 6482.0 | 6439.5 | 25 |  |
| absence-daily | 1875.5 | 2102.6 | 2102.6 | 2104.1 | 2098.7 | 4 |  |
| teachers-list | 1.2 | 128.4 | 1296.4 | 1296.4 | 636.2 | 4 |  |

## Interpretation — top cost sources

Warm per-navigation means across all measured pages (ms):

| stage | mean ms | share of warm total |
|---|---:|---:|
| T_vm (factory + ctor) | 1.3 | 0% |
| T_disposePrev | 0.1 | 0% |
| T_layout (view + layout) | 62.9 | 5% |
| T_activate (page load total) | 1254.1 | 93% |
|   of which T_activateSync (blocks UI before first yield) | 1040.2 | 77% |
| T_settle (data re-layout) | 33.7 | 2% |
| **warm total** | **1355.6** | 100% |

Top 3 sources, ranked by measured share of the warm navigation:

1. **T_activate avg 1254.1 ms** (worst `settings-defaults` 6431.6 ms); 1040.2 ms of it is the synchronous prefix of the `ActivateAsync()` call itself, i.e. UI-thread block before the page's first yield. Pages doing DB work directly on the dispatcher thread pay the full query here; pages that wrap the query in `Task.Run` (students-list, index) hide most of it.
2. **T_layout avg 62.9 ms** (worst `settings-imports` 155.8 ms) — WPF builds the page view (BAML), applies implicit DataTemplate and styles, measures/arranges the whole page. First iteration averages 130.0 ms; cold one-time view construction averages 73.3 ms (isolated pass).
3. **T_settle avg 33.7 ms** — the second layout pass after the data arrives (items controls realize rows, bindings evaluate). This is also UI-blocking and is easy to miss when only `ActivateAsync` wall time is measured.

Fixed DB cost per navigation:

- Warm navigations open a mean of **4.92 EF connection(s)** (logical opens; the
  `SqlitePragmaInterceptor` runs the SQLCipher key path on each of them).
- A pooled logical open costs **0.4 ms**; a new physical encrypted handle
  costs **650.7 ms** (PBKDF2). The measured per-navigation DB tax is therefore
  ~**2.1 ms** from connection opens, not ~3203.2 ms.
  If pooling were defeated per operation (each navigation creating fresh physical handles), the same
  page work would cost hundreds of ms of KDF per navigation — see the physical-open row and the
  per-iteration traces for whether that is happening.

Worst warm page by isolated total: `settings-defaults` 6589.2 ms (vm 0.4, layout 63.3, activate 6431.6, settle 93.8, 25 EF opens).

## Validity caveats

- **Harness, not the shipped exe**: same WIP working-tree sources and the exact production DI container,
  but built from a copy of the tree under `.scratch/navperf/harness/build/repo` (the sandbox denies
  writes inside `dotnet/**`; only IntermediateOutputPath differs, sources are byte-identical).
- **Synthetic data**: ~2,000 students + files/absences/movements. Relative costs are representative,
  absolute view/layout times vary with window size, DPI, fonts and theme state.
- **Offscreen windows**: both the stage window and the ShellWindow are 1280x800 and positioned off
  screen, so WPF does full layout/render but no compositor/present cost is attributed to DWM.
- **Stage order**: view-construction pass runs before the navigation pass, so navigation `T_layout` is
  BAML-warm; the one-time cold cost is reported separately in the view table.
- **Activation ordering**: the shell starts activation from the `Navigated` event while layout is still
  pending; the isolated pass measures layout then activation sequentially. The end-to-end table is the
  authoritative interleaving.
- **Profile page**: `student-profile-prototype` is measured with a `StudentProfileRequest` for the first
  seeded student (the isolated pass); the shell path uses no parameter, like a plain sidebar click.
- **First shell iteration** for `index` follows the warm-up `NavigateHomeAsync`, so it is a second
  navigation to that page; the per-page deltas elsewhere are first-vs-subsequent.
- **No production source, test or solution file was modified.**

