# NavPerf — Pencil2 page-navigation measurement (Release vs Debug)

Standalone harness at `dotnet/tools/NavPerf` (built from a byte-identical copy of the WIP
working tree; production DI container; throw-away encrypted SQLCipher data dir; real WPF
UI thread). Run labels: `release`, `debug`, `reconcile`.

| item | value |
|---|---|
| combined at | 2026-10-31 23:34:05 |
| runtime | .NET 10.0.14 / Windows 10.0.26300.0 |
| machine | LEGION052025, 16 logical CPUs |
| UI stall sampler | background thread posts `Dispatcher.BeginInvoke(Input)` every 20 ms; reported value = longest wait |
| window | offscreen 1280x800, real layout/render; no DWM present cost attributed |

# Release run

## Headline

- **New physical SQLCipher connection** (open + `sqlite3_key` + pragmas + validate): 633.1 ms mean, up to 681.3 ms.
- **Pooled EF logical open** (already-keyed handle reused from the ADO.NET pool): 0.4 ms mean. That contrast is the KDF question squared away: the PBKDF2 cost is paid only when a *new* physical handle is created, not on every query.
- **Warm pooled query** (`CreateDbContext` + `Students.CountAsync`): 0.8 ms mean. So the fixed DB cost is small once the pool is warm.
- **Warm isolated navigation** (no shell): total 1397.6 ms mean, 6751.7 ms worst; longest single UI-thread stall 6675.5 ms; up to 25 EF connection(s) opened per navigation.
- **Real ShellWindow navigation**: the `NavigateCommand.Execute` call itself blocks the UI thread for 922.3 ms mean / 6616.2 ms worst; longest UI stall over the whole navigation 1041.6 ms mean / 6733.7 ms worst.
- **Verdict: the freeze reproduces** (>300 ms of one uninterrupted UI-thread block on real shell navigation).

## Fixed DB cost per operation (measured on the UI thread)

`ef-opens/op` = number of `SqlitePragmaInterceptor` applies (i.e. logical connection opens) per operation,
counted through the key provider. `max UI stall` = longest UI-thread block during the N runs.

| scenario | N | mean ms | min ms | max ms | max UI stall ms | ef-opens/op |
|---|---:|---:|---:|---:|---:|---:|
| A. CreateDbContext only (no connection opened) | 10 | 0.1 | 0.0 | 0.2 | 0.0 | 0.00 |
| B. EF Database.OpenConnectionAsync (pooled logical open; interceptor applies sqlite3_key) | 10 | 0.4 | 0.3 | 0.6 | 0.0 | 1.00 |
| C. EF open after ClearAllPools (physical open + key + pragmas) | 5 | 655.3 | 638.3 | 681.3 | 678.2 | 1.00 |
| D. raw SqliteConnection Open + ApplyKeyAndPragmas (pooled) | 10 | 0.2 | 0.1 | 0.3 | 0.0 | 0.00 |
| E. raw keyed Open + ApplyKeyAndPragmas, Pooling=false (physical) | 5 | 610.9 | 591.7 | 646.2 | 645.8 | 0.00 |
| F. control: plaintext :memory: Open (no key, no KDF) | 10 | 0.0 | 0.0 | 0.1 | 0.0 | 0.00 |
| G. control: :memory: Open + ApplyKeyAndPragmas with 32-byte key (KDF only, no file I/O) | 5 | 0.1 | 0.1 | 0.1 | 0.0 | 0.00 |
| H. diagnostic: raw 32-byte key via PRAGMA key=x'..' (skips PBKDF2), Pooling=false | 5 | 0.6 | 0.4 | 0.8 | 0.0 | 0.00 |
| I. EF ctx.Students.CountAsync (pooled logical open + key + query) | 10 | 0.8 | 0.5 | 1.3 | 0.0 | 1.00 |
| J. EF ctx.Students.CountAsync after ClearAllPools (physical open + key + query) | 5 | 647.9 | 619.8 | 690.2 | 668.7 | 1.00 |

## Per-iteration traces — is the KDF paid once at startup or every operation?

| scenario | per-iteration results (ms; parentheses = EF logical opens in that iteration) | max UI stall ms |
|---|---|---:|
| T1. CreateDbContext only, no connection | 0.0 (0), 0.1 (0), 0.0 (0), 0.0 (0), 0.0 (0), 0.0 (0), 0.0 (0), 0.0 (0), 0.0 (0), 0.0 (0) | 0.0 |
| T2. CreateDbContext + Students.CountAsync (UI thread, the page query shape) | 0.7 (1), 0.7 (1), 0.6 (1), 0.5 (1), 0.5 (1), 0.6 (1), 0.5 (1), 1.8 (1), 1.0 (1), 0.7 (1) | 0.4 |
| T3. CreateDbContext + Students.ToListAsync (UI thread, 2k rows) | 47.1 (1), 40.0 (1), 45.2 (1), 37.4 (1), 49.7 (1), 39.3 (1), 38.6 (1), 26.9 (1), 54.1 (1), 36.9 (1) | 46.1 |
| T4. ISchoolIdentityStore.GetAsync (small read, representative page first query) | 0.7 (1), 0.7 (1), 0.5 (1), 0.5 (1), 0.5 (1), 0.5 (1), 0.8 (1), 0.5 (1), 0.5 (1), 0.5 (1) | 0.0 |
| T5. raw SqliteConnection Open + ApplyKeyAndPragmas, pooled | 0.1 (0), 0.1 (0), 0.1 (0), 0.1 (0), 0.1 (0), 0.1 (0), 0.1 (0), 0.1 (0), 0.1 (0), 0.1 (0) | 0.0 |
| T6. raw SqliteConnection Open + ApplyKeyAndPragmas, physical (ClearAllPools each) | 642.0 (0), 647.0 (0), 652.7 (0), 697.2 (0), 687.9 (0) | 678.0 |

## Sync-under-async SQLite proof

Microsoft.Data.Sqlite "async" APIs run synchronously on the calling thread. If a page awaits one
directly on the dispatcher thread, the UI freezes for the whole call. `Task.Run` is the control.

| scenario | mode | runs | wall mean ms | max UI stall ms | ef-opens/run |
|---|---|---:|---:|---:|---:|
| UI thread: await ctx.Students.ToListAsync() | ui | 3 | 32.4 | 74.3 | 1.00 |
| UI thread: await ctx.Students.CountAsync() | ui | 3 | 0.4 | 0.0 | 1.00 |
| Task.Run control: ctx.Students.ToListAsync() | background | 3 | 36.2 | 2.0 | 1.00 |
| Task.Run control: ctx.Students.CountAsync() | background | 3 | 0.6 | 0.0 | 1.00 |

## Isolated view construction (BAML/XAML parse)

| page | cold (first `Activator.CreateInstance(viewType)`) ms | warm mean ms | warm max ms | max UI stall ms | note |
|---|---:|---:|---:|---:|---|
| index | 410.5 | 9.9 | 11.7 | 387.1 |  |
| students-list | 105.8 | 23.1 | 24.1 | 81.0 |  |
| students-register | 27.6 | 7.4 | 8.8 | 4.5 |  |
| students-status | 14.0 | 11.7 | 15.0 | 15.3 |  |
| students-movement | 9.7 | 9.1 | 9.3 | 22.6 |  |
| students-files | 3.9 | 3.0 | 3.1 | 4.7 |  |
| student-profile-prototype | 117.3 | 58.4 | 59.0 | 150.6 |  |
| settings-school | 9.8 | 6.3 | 8.3 | 7.9 |  |
| settings-imports | 53.7 | 36.9 | 47.9 | 90.2 |  |
| settings-users | 18.2 | 5.5 | 6.1 | 16.3 |  |
| settings-defaults | 22.3 | 19.1 | 19.4 | 54.3 |  |
| absence-daily | 20.4 | 7.9 | 8.9 | 24.4 |  |
| teachers-list | 43.1 | 30.0 | 33.2 | 70.8 |  |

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
| index | 6.4 | 0.0 | 159.9 | 2079.2 | 754.8 | 87.3 | 2334.0 | 746.5 | 3 |
| students-list | 6.5 | 0.2 | 170.4 | 834.7 | 9.0 | 229.1 | 1240.9 | 215.2 | 5 |
| students-register | 2.9 | 0.3 | 108.2 | 0.0 | 0.0 | 0.0 | 111.7 | 94.0 | 0 |
| students-status | 8.5 | 0.0 | 77.8 | 0.0 | 0.0 | 0.9 | 87.7 | 58.2 | 0 |
| students-movement | 0.5 | 0.0 | 105.2 | 0.0 | 0.0 | 0.1 | 105.9 | 96.6 | 0 |
| students-files | 0.3 | 0.0 | 39.1 | 0.0 | 0.0 | 0.1 | 39.6 | 36.9 | 0 |
| student-profile-prototype | 11.1 | 0.0 | 128.1 | 5542.2 | 5542.2 | 29.9 | 5711.7 | 5536.8 | 12 |
| settings-school | 0.5 | 0.0 | 47.7 | 8.7 | 8.7 | 8.2 | 65.3 | 23.8 | 1 |
| settings-imports | 23.6 | 0.0 | 230.0 | 2702.1 | 2702.1 | 4.8 | 2960.7 | 2677.0 | 10 |
| settings-users | 1.2 | 0.1 | 36.0 | 0.0 | 0.0 | 0.0 | 37.5 | 7.1 | 0 |
| settings-defaults | 2.4 | 0.0 | 75.0 | 6633.2 | 6633.2 | 104.5 | 6815.3 | 6716.0 | 25 |
| absence-daily | 4.9 | 0.2 | 105.0 | 1989.6 | 1989.6 | 146.2 | 2246.0 | 2112.1 | 4 |
| teachers-list | 7.8 | 0.0 | 121.3 | 1373.1 | 6.0 | 4.0 | 1506.3 | 692.2 | 4 |

### Iteration 1

| page | T_vm | T_disposePrev | T_layout | T_activate | T_actSync | T_settle | total | max UI stall | EF opens |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| index | 2.2 | 1.1 | 33.2 | 678.5 | 1.4 | 34.5 | 749.7 | 31.5 | 3 |
| students-list | 1.0 | 0.0 | 47.2 | 687.5 | 1.9 | 113.2 | 849.1 | 100.8 | 5 |
| students-register | 0.5 | 0.0 | 50.6 | 0.0 | 0.0 | 0.1 | 51.6 | 32.7 | 0 |
| students-status | 3.0 | 0.0 | 57.7 | 0.0 | 0.0 | 0.2 | 61.2 | 52.1 | 0 |
| students-movement | 2.0 | 0.0 | 42.3 | 0.0 | 0.0 | 0.1 | 44.7 | 33.5 | 0 |
| students-files | 1.1 | 0.0 | 20.1 | 0.0 | 0.0 | 0.1 | 21.7 | 17.0 | 0 |
| student-profile-prototype | 1.7 | 0.0 | 72.8 | 3322.2 | 3322.2 | 113.8 | 3510.8 | 3324.4 | 12 |
| settings-school | 1.3 | 0.0 | 59.9 | 2.5 | 2.5 | 7.1 | 71.0 | 50.1 | 1 |
| settings-imports | 9.2 | 0.0 | 150.9 | 1977.9 | 1977.9 | 4.2 | 2142.7 | 1975.6 | 10 |
| settings-users | 2.8 | 0.0 | 36.8 | 0.0 | 0.0 | 0.0 | 39.8 | 34.9 | 0 |
| settings-defaults | 0.4 | 0.0 | 65.7 | 6128.7 | 6128.7 | 84.9 | 6279.8 | 6184.7 | 25 |
| absence-daily | 5.0 | 0.0 | 68.3 | 2013.5 | 2013.5 | 148.8 | 2236.0 | 2128.4 | 4 |
| teachers-list | 2.0 | 0.0 | 123.7 | 1460.4 | 1.1 | 4.6 | 1591.5 | 739.4 | 4 |

### Iteration 2

| page | T_vm | T_disposePrev | T_layout | T_activate | T_actSync | T_settle | total | max UI stall | EF opens |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| index | 1.3 | 0.1 | 34.4 | 862.9 | 1.1 | 38.3 | 937.1 | 29.6 | 3 |
| students-list | 3.5 | 0.0 | 60.6 | 894.5 | 12.3 | 107.1 | 1065.9 | 89.4 | 5 |
| students-register | 0.0 | 0.0 | 97.5 | 0.0 | 0.0 | 0.1 | 97.7 | 49.8 | 0 |
| students-status | 0.0 | 0.0 | 56.6 | 0.0 | 0.0 | 0.1 | 57.1 | 39.8 | 0 |
| students-movement | 0.0 | 0.0 | 44.1 | 0.0 | 0.0 | 0.1 | 44.4 | 23.8 | 0 |
| students-files | 0.0 | 0.0 | 23.8 | 0.0 | 0.0 | 0.3 | 24.2 | 6.9 | 0 |
| student-profile-prototype | 4.5 | 0.0 | 80.6 | 3583.8 | 3583.8 | 30.6 | 3700.1 | 3593.5 | 12 |
| settings-school | 0.0 | 0.0 | 38.5 | 1.8 | 1.8 | 5.8 | 46.3 | 37.2 | 1 |
| settings-imports | 19.7 | 0.0 | 143.5 | 2079.2 | 2079.2 | 3.8 | 2246.7 | 2071.8 | 10 |
| settings-users | 1.4 | 0.0 | 35.7 | 0.0 | 0.0 | 0.0 | 37.3 | 28.5 | 0 |
| settings-defaults | 0.0 | 0.0 | 58.3 | 6595.7 | 6595.7 | 97.5 | 6751.7 | 6675.5 | 25 |
| absence-daily | 0.1 | 0.0 | 67.3 | 2000.5 | 2000.5 | 203.4 | 2271.4 | 2150.3 | 4 |
| teachers-list | 10.7 | 0.0 | 95.5 | 1300.3 | 1.0 | 2.4 | 1409.0 | 654.2 | 4 |

### Warm navigation — mean of iterations 1..N per page

| page | T_vm | T_layout | T_activate | T_actSync | T_settle | total | max UI stall | EF opens | activation |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---|
| index | 1.8 | 33.8 | 770.7 | 1.3 | 36.4 | 843.4 | 31.5 | 3.0 | IPageActivation |
| students-list | 2.2 | 53.9 | 791.0 | 7.1 | 110.1 | 957.5 | 100.8 | 5.0 | IPageActivation |
| students-register | 0.2 | 74.0 | 0.0 | 0.0 | 0.1 | 74.6 | 49.8 | 0.0 | none (view only) |
| students-status | 1.5 | 57.1 | 0.0 | 0.0 | 0.1 | 59.1 | 52.1 | 0.0 | none (view only) |
| students-movement | 1.0 | 43.2 | 0.0 | 0.0 | 0.1 | 44.6 | 33.5 | 0.0 | none (view only) |
| students-files | 0.6 | 21.9 | 0.0 | 0.0 | 0.2 | 22.9 | 17.0 | 0.0 | none (view only) |
| student-profile-prototype | 3.1 | 76.7 | 3453.0 | 3453.0 | 72.2 | 3605.5 | 3593.5 | 12.0 | IPageActivation |
| settings-school | 0.7 | 49.2 | 2.2 | 2.2 | 6.5 | 58.7 | 50.1 | 1.0 | IPageActivation |
| settings-imports | 14.5 | 147.2 | 2028.5 | 2028.5 | 4.0 | 2194.7 | 2071.8 | 10.0 | IPageActivation |
| settings-users | 2.1 | 36.3 | 0.0 | 0.0 | 0.0 | 38.5 | 34.9 | 0.0 | none (view only) |
| settings-defaults | 0.2 | 62.0 | 6362.2 | 6362.2 | 91.2 | 6515.7 | 6675.5 | 25.0 | IPageActivation |
| absence-daily | 2.6 | 67.8 | 2007.0 | 2007.0 | 176.1 | 2253.7 | 2150.3 | 4.0 | IPageActivation |
| teachers-list | 6.3 | 109.6 | 1380.4 | 1.1 | 3.5 | 1500.2 | 739.4 | 4.0 | IPageActivation |

Legend: `T_disposePrev` is the production `NavigationService` behaviour of disposing the replaced
page synchronously inside the next navigation, so production adds it to that navigation's freeze.

## Cached view/VM swap (KeepAlive page-cache simulation)

Every page was built once (VM + view + activation) and its view instance kept alive; then
navigations swap directly between those cached view instances (no BAML parse, no VM ctor,
no data load). Compare with the warm uncached total above: this is the ceiling of a
"cache pages/views" fix.

| page | uncached warm total ms | uncached warm max stall ms | cached swap mean ms | cached swap max stall ms | speed-up |
|---|---:|---:|---:|---:|---:|
| index | 843.4 | 31.5 | 10.0 | 9.5 | 84.5x |
| students-list | 957.5 | 100.8 | 9.6 | 9.5 | 99.5x |
| students-register | 74.6 | 49.8 | 10.0 | 8.1 | 7.4x |
| students-status | 59.1 | 52.1 | 9.9 | 9.6 | 6.0x |
| students-movement | 44.6 | 33.5 | 10.2 | 4.5 | 4.4x |
| students-files | 22.9 | 17.0 | 10.0 | 0.0 | 2.3x |
| student-profile-prototype | 3605.5 | 3593.5 | 9.7 | 2.8 | 371.1x |
| settings-school | 58.7 | 50.1 | 16.7 | 16.9 | 3.5x |
| settings-imports | 2194.7 | 2071.8 | 15.3 | 13.1 | 143.2x |
| settings-users | 38.5 | 34.9 | 22.4 | 14.2 | 1.7x |
| settings-defaults | 6515.7 | 6675.5 | 10.4 | 7.0 | 628.4x |
| absence-daily | 2253.7 | 2150.3 | 11.8 | 9.0 | 190.5x |
| teachers-list | 1500.2 | 739.4 | 11.0 | 10.9 | 136.9x |

## Activation attribution

### Direct service calls the page activation makes (warm, on the UI thread)

| page | call | ms | rows | note |
|---|---|---:|---:|---|
| settings-defaults | ISchoolYearProvider.GetActiveAsync | 0.6 | 1 |  |
| settings-defaults | ICycleProvider.GetActiveAsync | 0.0 | 1 |  |
| settings-defaults | IReferenceDataService.GetCatalogsAsync | 2.1 | 1 |  |
| settings-defaults | IReferenceDataService.GetCoefficientsAsync | 1.9 | 30 |  |
| settings-defaults | IReferenceDataService.GetExamCountsAsync | 2.1 | 0 |  |
| settings-defaults | IReferenceDataService.GetWeightsAsync | 1.9 | 10 |  |
| settings-defaults | IReferenceDataService.GetMissingRulesAsync | 4.3 | 4 |  |
| settings-defaults | IReferenceDataService.GetLabelsAsync | 1.9 | 53 |  |
| settings-defaults | IReferenceDataService.GetChangeLogAsync(200) | 0.6 | 1 |  |
| settings-imports | ISchoolIdentityStore.GetAsync | 0.4 | 1 |  |
| settings-imports | ISchoolYearProvider.GetActiveAsync | 0.7 | 1 |  |
| settings-imports | IStudentRepository.ListByYearAsync | 40.2 | 2000 |  |
| settings-imports | IAuditReader.ListAsync(pageSize 50) | 1.2 | 50 |  |
| absence-daily | ISchoolYearProvider.GetActiveAsync | 0.4 | 1 |  |
| absence-daily | IStudentRepository.ListByYearAsync | 27.0 | 2000 |  |
| student-profile-prototype | IStudentRepository.ListByYearAsync (picker) | 29.8 | 2000 |  |
| student-profile-prototype | IStudentProfileQuery.BuildAsync | 31.1 | 1 |  |

Per-page sum of the direct calls above:

| page | direct DB/data ms | largest call |
|---|---:|---|
| settings-defaults | 15.5 | IReferenceDataService.GetMissingRulesAsync 4.3 ms |
| settings-imports | 42.4 | IStudentRepository.ListByYearAsync 40.2 ms |
| absence-daily | 27.4 | IStudentRepository.ListByYearAsync 27.0 ms |
| student-profile-prototype | 60.9 | IStudentProfileQuery.BuildAsync 31.1 ms |

### Activation with the page view attached vs detached (same warm VM code)

A fresh view-model runs `ActivateAsync()` once with the page view in the stage window and
once with the content detached. The difference is WPF binding/layout work triggered by
filling bound collections while a view is listening.

| page | mode | total ms | sync-prefix ms | max UI stall ms | EF opens |
|---|---|---:|---:|---:|---:|
| settings-defaults | detached | 16.7 | 16.7 | 11.9 | 25 |
| settings-defaults | attached | 109.1 | 109.1 | 591.0 | 25 |
| settings-imports | detached | 3537.1 | 3537.1 | 3493.7 | 10 |
| settings-imports | attached | 5761.5 | 5761.5 | 5750.6 | 10 |
| absence-daily | detached | 2963.2 | 2963.2 | 2951.7 | 4 |
| absence-daily | attached | 62.5 | 62.5 | 219.8 | 4 |
| student-profile-prototype | detached | 7307.7 | 7307.7 | 7273.7 | 12 |
| student-profile-prototype | attached | 420.8 | 420.8 | 429.5 | 12 |

Attached-minus-detached delta (the WPF side of the same data load):

| page | detached ms | attached ms | delta ms | attached/detached |
|---|---:|---:|---:|---:|
| settings-defaults | 16.7 | 109.1 | +92.4 | 6.5x |
| settings-imports | 3537.1 | 5761.5 | +2224.4 | 1.6x |
| absence-daily | 2963.2 | 62.5 | -2900.7 | 0.0x |
| student-profile-prototype | 7307.7 | 420.8 | -6886.9 | 0.1x |

- `settings-defaults`: detached activation 16.7 ms vs direct-call sum 15.5 ms and attached activation 109.1 ms; attached-only WPF/binding cost ~92.4 ms.
- `settings-imports`: detached activation 3537.1 ms vs direct-call sum 42.4 ms and attached activation 5761.5 ms; attached-only WPF/binding cost ~2224.4 ms.
- `absence-daily`: detached activation 2963.2 ms vs direct-call sum 27.4 ms and attached activation 62.5 ms; attached-only WPF/binding cost ~0.0 ms.
- `student-profile-prototype`: detached activation 7307.7 ms vs direct-call sum 60.9 ms and attached activation 420.8 ms; attached-only WPF/binding cost ~0.0 ms.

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
| index | 711.3 | 711.5 | 2060.3 | 2093.8 | 707.5 | 3 |  |
| students-list | 2.1 | 74.7 | 803.3 | 803.4 | 63.8 | 5 |  |
| students-register | 0.4 | 71.9 | 71.9 | 72.5 | 60.3 | 0 |  |
| students-status | 0.5 | 43.0 | 43.0 | 43.5 | 28.0 | 0 |  |
| students-movement | 0.4 | 41.2 | 41.2 | 42.7 | 27.2 | 0 |  |
| students-files | 0.5 | 25.0 | 25.0 | 26.6 | 13.9 | 0 |  |
| student-profile-prototype | 43.6 | 122.2 | 122.2 | 123.3 | 116.2 | 2 |  |
| settings-school | 1.6 | 58.7 | 58.7 | 59.1 | 46.8 | 1 |  |
| settings-imports | 3702.0 | 3848.6 | 3848.6 | 3873.4 | 3828.9 | 10 |  |
| settings-users | 0.4 | 34.2 | 34.2 | 34.6 | 19.3 | 0 |  |
| settings-defaults | 6191.4 | 6344.1 | 6344.1 | 6344.7 | 6322.1 | 25 |  |
| absence-daily | 1990.8 | 2235.9 | 2235.9 | 2237.4 | 2203.9 | 4 |  |
| teachers-list | 1.7 | 101.4 | 1284.2 | 1284.2 | 641.0 | 4 |  |

### First shell navigation (iteration 0)

| page | executeCall ms | viewLoaded ms | activationDone ms | total ms | max UI stall ms | EF opens | error |
|---|---:|---:|---:|---:|---:|---:|---|
| index | 1.4 | 37.2 | 744.4 | 744.9 | 24.1 | 3 |  |
| students-list | 2.0 | 82.3 | 818.3 | 818.4 | 76.7 | 5 |  |
| students-register | 0.4 | 51.9 | 51.9 | 52.8 | 44.4 | 0 |  |
| students-status | 0.5 | 68.6 | 68.6 | 69.1 | 52.9 | 0 |  |
| students-movement | 0.3 | 42.8 | 42.8 | 43.2 | 32.7 | 0 |  |
| students-files | 0.3 | 19.6 | 19.6 | 20.0 | 11.5 | 0 |  |
| student-profile-prototype | 38.8 | 105.3 | 105.3 | 106.3 | 96.2 | 2 |  |
| settings-school | 1.5 | 42.5 | 42.5 | 42.7 | 36.8 | 1 |  |
| settings-imports | 3788.6 | 3901.0 | 3901.0 | 3901.4 | 3894.5 | 10 |  |
| settings-users | 0.3 | 59.1 | 59.1 | 59.6 | 55.4 | 0 |  |
| settings-defaults | 6302.2 | 6447.5 | 6447.5 | 6448.0 | 6424.6 | 25 |  |
| absence-daily | 1881.3 | 2096.4 | 2096.4 | 2097.7 | 2091.9 | 4 |  |
| teachers-list | 1.6 | 112.3 | 1212.5 | 1212.5 | 605.4 | 4 |  |

### Shell iteration 1

| page | executeCall ms | viewLoaded ms | activationDone ms | total ms | max UI stall ms | EF opens | error |
|---|---:|---:|---:|---:|---:|---:|---|
| index | 1.3 | 51.9 | 726.2 | 726.3 | 39.1 | 3 |  |
| students-list | 1.7 | 102.9 | 798.6 | 798.7 | 94.7 | 5 |  |
| students-register | 0.2 | 49.5 | 49.5 | 52.1 | 32.1 | 0 |  |
| students-status | 0.4 | 43.3 | 43.3 | 45.2 | 36.1 | 0 |  |
| students-movement | 0.4 | 43.2 | 43.2 | 43.8 | 39.4 | 0 |  |
| students-files | 0.6 | 39.2 | 39.2 | 39.8 | 18.8 | 0 |  |
| student-profile-prototype | 26.7 | 107.6 | 107.6 | 108.3 | 105.6 | 2 |  |
| settings-school | 1.2 | 44.2 | 44.2 | 45.0 | 36.4 | 1 |  |
| settings-imports | 3133.0 | 3245.8 | 3245.8 | 3246.5 | 3237.6 | 10 |  |
| settings-users | 0.5 | 36.6 | 36.6 | 37.3 | 19.2 | 0 |  |
| settings-defaults | 6217.4 | 6360.7 | 6360.7 | 6372.1 | 6347.5 | 25 |  |
| absence-daily | 2126.9 | 2413.6 | 2413.6 | 2414.7 | 2409.5 | 4 |  |
| teachers-list | 1.6 | 134.3 | 1349.4 | 1349.5 | 629.6 | 4 |  |

### Shell iteration 2

| page | executeCall ms | viewLoaded ms | activationDone ms | total ms | max UI stall ms | EF opens | error |
|---|---:|---:|---:|---:|---:|---:|---|
| index | 1.0 | 48.5 | 760.8 | 761.2 | 112.2 | 3 |  |
| students-list | 1.9 | 75.0 | 812.6 | 812.7 | 64.0 | 5 |  |
| students-register | 0.3 | 96.4 | 96.4 | 97.2 | 83.9 | 0 |  |
| students-status | 0.3 | 45.1 | 45.1 | 45.7 | 43.3 | 0 |  |
| students-movement | 0.3 | 44.0 | 44.0 | 44.5 | 23.6 | 0 |  |
| students-files | 0.2 | 21.1 | 21.1 | 21.7 | 5.9 | 0 |  |
| student-profile-prototype | 46.5 | 124.8 | 124.8 | 125.9 | 98.3 | 2 |  |
| settings-school | 15.4 | 62.3 | 62.3 | 62.7 | 46.2 | 1 |  |
| settings-imports | 3495.4 | 3634.9 | 3634.9 | 3637.1 | 3618.7 | 10 |  |
| settings-users | 0.3 | 41.5 | 41.5 | 42.0 | 19.2 | 0 |  |
| settings-defaults | 6616.2 | 6750.1 | 6750.1 | 6751.5 | 6733.7 | 25 |  |
| absence-daily | 2259.4 | 2607.3 | 2607.3 | 2609.0 | 2588.9 | 4 |  |
| teachers-list | 1.6 | 165.8 | 1457.2 | 1457.3 | 692.2 | 4 |  |


# Debug run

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


# Reconcile run

## Headline

- **New physical SQLCipher connection** (open + `sqlite3_key` + pragmas + validate): 580.0 ms mean, up to 606.8 ms.
- **Pooled EF logical open** (already-keyed handle reused from the ADO.NET pool): 0.5 ms mean. That contrast is the KDF question squared away: the PBKDF2 cost is paid only when a *new* physical handle is created, not on every query.
- **Warm pooled query** (`CreateDbContext` + `Students.CountAsync`): 0.9 ms mean. So the fixed DB cost is small once the pool is warm.
- **Warm isolated navigation** (no shell): total 4365.1 ms mean, 6996.8 ms worst; longest single UI-thread stall 6880.8 ms; up to 25 EF connection(s) opened per navigation.
- **End-to-end shell measurement unavailable**: disabled with --no-e2e

## Fixed DB cost per operation (measured on the UI thread)

`ef-opens/op` = number of `SqlitePragmaInterceptor` applies (i.e. logical connection opens) per operation,
counted through the key provider. `max UI stall` = longest UI-thread block during the N runs.

| scenario | N | mean ms | min ms | max ms | max UI stall ms | ef-opens/op |
|---|---:|---:|---:|---:|---:|---:|
| A. CreateDbContext only (no connection opened) | 10 | 0.1 | 0.0 | 0.2 | 2.3 | 0.00 |
| B. EF Database.OpenConnectionAsync (pooled logical open; interceptor applies sqlite3_key) | 10 | 0.5 | 0.3 | 0.7 | 0.0 | 1.00 |
| C. EF open after ClearAllPools (physical open + key + pragmas) | 5 | 587.5 | 569.7 | 606.8 | 596.6 | 1.00 |
| D. raw SqliteConnection Open + ApplyKeyAndPragmas (pooled) | 10 | 0.1 | 0.1 | 0.2 | 0.0 | 0.00 |
| E. raw keyed Open + ApplyKeyAndPragmas, Pooling=false (physical) | 5 | 572.5 | 551.9 | 593.3 | 585.8 | 0.00 |
| F. control: plaintext :memory: Open (no key, no KDF) | 10 | 0.0 | 0.0 | 0.0 | 0.0 | 0.00 |
| G. control: :memory: Open + ApplyKeyAndPragmas with 32-byte key (KDF only, no file I/O) | 5 | 0.2 | 0.1 | 0.3 | 0.0 | 0.00 |
| H. diagnostic: raw 32-byte key via PRAGMA key=x'..' (skips PBKDF2), Pooling=false | 5 | 0.7 | 0.6 | 0.8 | 0.0 | 0.00 |
| I. EF ctx.Students.CountAsync (pooled logical open + key + query) | 10 | 0.9 | 0.5 | 1.3 | 0.0 | 1.00 |
| J. EF ctx.Students.CountAsync after ClearAllPools (physical open + key + query) | 5 | 736.1 | 626.9 | 840.6 | 832.4 | 1.00 |

## Per-iteration traces — is the KDF paid once at startup or every operation?

| scenario | per-iteration results (ms; parentheses = EF logical opens in that iteration) | max UI stall ms |
|---|---|---:|
| T1. CreateDbContext only, no connection | 0.0 (0), 0.1 (0), 0.0 (0), 0.0 (0), 0.0 (0), 0.1 (0), 0.0 (0), 0.0 (0), 0.0 (0), 0.0 (0) | 0.0 |
| T2. CreateDbContext + Students.CountAsync (UI thread, the page query shape) | 0.7 (1), 0.7 (1), 0.5 (1), 0.4 (1), 0.4 (1), 0.8 (1), 1.1 (1), 0.8 (1), 0.6 (1), 0.5 (1) | 1.0 |
| T3. CreateDbContext + Students.ToListAsync (UI thread, 2k rows) | 41.0 (1), 25.7 (1), 33.6 (1), 37.3 (1), 55.6 (1), 24.3 (1), 36.6 (1), 25.3 (1), 53.7 (1), 23.6 (1) | 41.0 |
| T4. ISchoolIdentityStore.GetAsync (small read, representative page first query) | 1.0 (1), 0.8 (1), 0.6 (1), 0.6 (1), 0.6 (1), 0.6 (1), 0.7 (1), 0.6 (1), 0.6 (1), 11.3 (1) | 0.0 |
| T5. raw SqliteConnection Open + ApplyKeyAndPragmas, pooled | 0.1 (0), 0.1 (0), 0.1 (0), 0.1 (0), 0.1 (0), 0.1 (0), 0.1 (0), 0.1 (0), 0.1 (0), 0.1 (0) | 0.0 |
| T6. raw SqliteConnection Open + ApplyKeyAndPragmas, physical (ClearAllPools each) | 600.9 (0), 621.8 (0), 591.6 (0), 619.9 (0), 604.8 (0) | 619.9 |

## Sync-under-async SQLite proof

Microsoft.Data.Sqlite "async" APIs run synchronously on the calling thread. If a page awaits one
directly on the dispatcher thread, the UI freezes for the whole call. `Task.Run` is the control.

| scenario | mode | runs | wall mean ms | max UI stall ms | ef-opens/run |
|---|---|---:|---:|---:|---:|
| UI thread: await ctx.Students.ToListAsync() | ui | 3 | 29.1 | 82.0 | 1.00 |
| UI thread: await ctx.Students.CountAsync() | ui | 3 | 0.6 | 0.0 | 1.00 |
| Task.Run control: ctx.Students.ToListAsync() | background | 3 | 37.2 | 1.1 | 1.00 |
| Task.Run control: ctx.Students.CountAsync() | background | 3 | 0.5 | 0.0 | 1.00 |

## Isolated view construction (BAML/XAML parse)

| page | cold (first `Activator.CreateInstance(viewType)`) ms | warm mean ms | warm max ms | max UI stall ms | note |
|---|---:|---:|---:|---:|---|
| settings-defaults | 504.6 | 26.1 | 36.7 | 506.8 |  |
| settings-imports | 67.2 | 24.8 | 26.3 | 64.3 |  |
| student-profile-prototype | 73.4 | 54.7 | 65.3 | 137.9 |  |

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
| settings-defaults | 11.0 | 0.0 | 381.1 | 7055.1 | 7055.1 | 200.0 | 7651.5 | 7219.2 | 25 |
| settings-imports | 31.9 | 0.3 | 335.5 | 4120.2 | 4120.2 | 6.3 | 4494.6 | 4114.3 | 10 |
| student-profile-prototype | 38.7 | 0.1 | 103.9 | 7366.9 | 7366.9 | 35.1 | 7548.7 | 7383.7 | 12 |

### Iteration 1

| page | T_vm | T_disposePrev | T_layout | T_activate | T_actSync | T_settle | total | max UI stall | EF opens |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| settings-defaults | 0.6 | 0.0 | 65.4 | 3146.4 | 3146.4 | 105.4 | 3318.3 | 3230.2 | 25 |
| settings-imports | 7.8 | 0.0 | 148.5 | 2619.7 | 2619.7 | 4.1 | 2780.2 | 2613.5 | 10 |
| student-profile-prototype | 2.8 | 0.0 | 80.7 | 6891.0 | 6891.0 | 22.0 | 6996.8 | 6880.8 | 12 |

### Warm navigation — mean of iterations 1..N per page

| page | T_vm | T_layout | T_activate | T_actSync | T_settle | total | max UI stall | EF opens | activation |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---|
| settings-defaults | 0.6 | 65.4 | 3146.4 | 3146.4 | 105.4 | 3318.3 | 3230.2 | 25.0 | IPageActivation |
| settings-imports | 7.8 | 148.5 | 2619.7 | 2619.7 | 4.1 | 2780.2 | 2613.5 | 10.0 | IPageActivation |
| student-profile-prototype | 2.8 | 80.7 | 6891.0 | 6891.0 | 22.0 | 6996.8 | 6880.8 | 12.0 | IPageActivation |

Legend: `T_disposePrev` is the production `NavigationService` behaviour of disposing the replaced
page synchronously inside the next navigation, so production adds it to that navigation's freeze.

## Cached view/VM swap (KeepAlive page-cache simulation)

Every page was built once (VM + view + activation) and its view instance kept alive; then
navigations swap directly between those cached view instances (no BAML parse, no VM ctor,
no data load). Compare with the warm uncached total above: this is the ceiling of a
"cache pages/views" fix.

| page | uncached warm total ms | uncached warm max stall ms | cached swap mean ms | cached swap max stall ms | speed-up |
|---|---:|---:|---:|---:|---:|
| settings-defaults | 3318.3 | 3230.2 | 13.9 | 3.8 | 238.0x |
| settings-imports | 2780.2 | 2613.5 | 21.6 | 23.9 | 128.8x |
| student-profile-prototype | 6996.8 | 6880.8 | 21.5 | 15.7 | 324.7x |

## Activation attribution

### Direct service calls the page activation makes (warm, on the UI thread)

| page | call | ms | rows | note |
|---|---|---:|---:|---|
| settings-defaults | ISchoolYearProvider.GetActiveAsync | 0.5 | 1 |  |
| settings-defaults | ICycleProvider.GetActiveAsync | 0.0 | 1 |  |
| settings-defaults | IReferenceDataService.GetCatalogsAsync | 2.9 | 1 |  |
| settings-defaults | IReferenceDataService.GetCoefficientsAsync | 1.9 | 30 |  |
| settings-defaults | IReferenceDataService.GetExamCountsAsync | 1.8 | 0 |  |
| settings-defaults | IReferenceDataService.GetWeightsAsync | 2.3 | 10 |  |
| settings-defaults | IReferenceDataService.GetMissingRulesAsync | 3.1 | 4 |  |
| settings-defaults | IReferenceDataService.GetLabelsAsync | 1.5 | 53 |  |
| settings-defaults | IReferenceDataService.GetChangeLogAsync(200) | 0.8 | 1 |  |
| settings-imports | ISchoolIdentityStore.GetAsync | 0.6 | 1 |  |
| settings-imports | ISchoolYearProvider.GetActiveAsync | 0.5 | 1 |  |
| settings-imports | IStudentRepository.ListByYearAsync | 27.2 | 2000 |  |
| settings-imports | IAuditReader.ListAsync(pageSize 50) | 1.1 | 50 |  |
| absence-daily | ISchoolYearProvider.GetActiveAsync | 0.6 | 1 |  |
| absence-daily | IStudentRepository.ListByYearAsync | 45.2 | 2000 |  |
| student-profile-prototype | IStudentRepository.ListByYearAsync (picker) | 39.0 | 2000 |  |
| student-profile-prototype | IStudentProfileQuery.BuildAsync | 20.9 | 1 |  |

Per-page sum of the direct calls above:

| page | direct DB/data ms | largest call |
|---|---:|---|
| settings-defaults | 14.8 | IReferenceDataService.GetMissingRulesAsync 3.1 ms |
| settings-imports | 29.4 | IStudentRepository.ListByYearAsync 27.2 ms |
| absence-daily | 45.8 | IStudentRepository.ListByYearAsync 45.2 ms |
| student-profile-prototype | 59.8 | IStudentRepository.ListByYearAsync (picker) 39.0 ms |

### Activation with the page view attached vs detached (same warm VM code)

A fresh view-model runs `ActivateAsync()` once with the page view in the stage window and
once with the content detached. The difference is WPF binding/layout work triggered by
filling bound collections while a view is listening.

| page | mode | total ms | sync-prefix ms | max UI stall ms | EF opens |
|---|---|---:|---:|---:|---:|
| settings-defaults | detached#1 | 27.7 | 27.7 | 12.3 | 25 |
| settings-defaults | attached#1 | 23.1 | 23.1 | 104.5 | 25 |
| settings-defaults | detached#2 | 14.2 | 14.2 | 12.3 | 25 |
| settings-defaults | attached#2 | 25.7 | 25.7 | 99.7 | 25 |
| settings-imports | detached#1 | 2760.7 | 2760.7 | 2756.8 | 10 |
| settings-imports | attached#1 | 4522.7 | 4522.7 | 4497.9 | 10 |
| settings-imports | detached#2 | 4399.9 | 4399.9 | 4377.7 | 10 |
| settings-imports | attached#2 | 4441.7 | 4441.7 | 4436.3 | 10 |
| absence-daily | detached#1 | 2672.5 | 2672.5 | 2654.0 | 4 |
| absence-daily | attached#1 | 52.8 | 52.8 | 179.6 | 4 |
| absence-daily | detached#2 | 36.5 | 36.5 | 13.4 | 4 |
| absence-daily | attached#2 | 84.3 | 84.3 | 192.6 | 4 |
| student-profile-prototype | detached#1 | 5708.2 | 5708.2 | 5704.8 | 12 |
| student-profile-prototype | attached#1 | 77.8 | 77.8 | 53.6 | 12 |
| student-profile-prototype | detached#2 | 50.3 | 50.3 | 22.0 | 12 |
| student-profile-prototype | attached#2 | 63.6 | 63.6 | 61.5 | 12 |

Attached-minus-detached delta (the WPF side of the same data load):

| page | detached ms | attached ms | delta ms | attached/detached |
|---|---:|---:|---:|---:|
| settings-defaults | 27.7 | 23.1 | -4.6 | 0.8x |
| settings-imports | 2760.7 | 4522.7 | +1762.0 | 1.6x |
| absence-daily | 2672.5 | 52.8 | -2619.8 | 0.0x |
| student-profile-prototype | 5708.2 | 77.8 | -5630.5 | 0.0x |

- `settings-defaults`: detached activation 27.7 ms vs direct-call sum 14.8 ms and attached activation 23.1 ms; attached-only WPF/binding cost ~0.0 ms.
- `settings-imports`: detached activation 2760.7 ms vs direct-call sum 29.4 ms and attached activation 4522.7 ms; attached-only WPF/binding cost ~1762.0 ms.
- `absence-daily`: detached activation 2672.5 ms vs direct-call sum 45.8 ms and attached activation 52.8 ms; attached-only WPF/binding cost ~0.0 ms.
- `student-profile-prototype`: detached activation 5708.2 ms vs direct-call sum 59.8 ms and attached activation 77.8 ms; attached-only WPF/binding cost ~0.0 ms.

## Same-process reconciliation (shell navigation vs isolated activation)

All rows below were measured in one warm process, back to back, after the shell was shown and
warmed. `sync prefix` = time the call blocked the UI thread before its first real yield.

| page | mode | total ms | sync prefix ms | max UI stall ms | EF opens | error |
|---|---|---:|---:|---:|---:|---|
| settings-defaults | shell#1 | 6666.6 | 6461.2 | 6625.8 | 25 |  |
| settings-defaults | shell#2 | 103.0 | 43.1 | 79.4 | 25 |  |
| settings-defaults | isolated-attached#1 | 22.0 | 22.0 | 108.9 | 25 |  |
| settings-defaults | isolated-attached#2 | 34.5 | 34.5 | 82.5 | 25 |  |
| settings-defaults | isolated-attached#3 | 25.0 | 25.0 | 109.3 | 25 |  |
| settings-defaults | replacement-attached#1 | 21.1 | 21.1 | 94.2 | 25 |  |
| settings-defaults | replacement-attached#2 | 22.3 | 22.3 | 101.9 | 25 |  |
| settings-imports | shell#1 | 3955.4 | 3811.5 | 3926.2 | 10 |  |
| settings-imports | shell#2 | 4452.7 | 4425.7 | 4442.9 | 10 |  |
| settings-imports | isolated-attached#1 | 4385.2 | 4385.2 | 4375.7 | 10 |  |
| settings-imports | isolated-attached#2 | 4333.2 | 4333.2 | 4324.3 | 10 |  |
| settings-imports | isolated-attached#3 | 4343.2 | 4343.2 | 4333.1 | 10 |  |
| settings-imports | replacement-attached#1 | 4329.5 | 4329.5 | 4345.5 | 10 |  |
| settings-imports | replacement-attached#2 | 4310.5 | 4310.5 | 4308.2 | 10 |  |
| student-profile-prototype | shell#1 | 1369.1 | 1246.7 | 1363.2 | 2 |  |
| student-profile-prototype | shell#2 | 36.4 | 30.0 | 30.4 | 2 |  |
| student-profile-prototype | isolated-attached#1 | 6048.2 | 6048.2 | 6039.5 | 12 |  |
| student-profile-prototype | isolated-attached#2 | 63.5 | 63.5 | 101.6 | 12 |  |
| student-profile-prototype | isolated-attached#3 | 78.2 | 78.2 | 63.4 | 12 |  |
| student-profile-prototype | replacement-attached#1 | 70.9 | 70.9 | 58.0 | 12 |  |
| student-profile-prototype | replacement-attached#2 | 71.3 | 71.3 | 54.6 | 12 |  |

- `settings-defaults`: shell executeCall **6461.2 ms** (whole shell navigation 6666.6 ms) vs isolated attached activation 27.2 ms vs Part4-style replacement activation 21.7 ms.
- `settings-imports`: shell executeCall **4425.7 ms** (whole shell navigation 4452.7 ms) vs isolated attached activation 4353.9 ms vs Part4-style replacement activation 4320.0 ms.
- `student-profile-prototype`: shell executeCall **1246.7 ms** (whole shell navigation 1369.1 ms) vs isolated attached activation 2063.3 ms vs Part4-style replacement activation 71.1 ms.

## End-to-end through the real ShellWindow + ShellViewModel

Not available: disabled with --no-e2e


# Cross-build comparison

Warm per-navigation cost (mean of iterations ≥1). `stall` = longest uninterrupted UI-thread block.

| page | Release total | Release stall | Debug total | Debug stall | Debug/Release total |
|---|---:|---:|---:|---:|---:|
| index | 843.4 | 31.5 | 798.1 | 29.6 | 0.95x |
| students-list | 957.5 | 100.8 | 897.3 | 87.5 | 0.94x |
| students-register | 74.6 | 49.8 | 70.6 | 60.3 | 0.95x |
| students-status | 59.1 | 52.1 | 47.9 | 33.8 | 0.81x |
| students-movement | 44.6 | 33.5 | 45.3 | 36.9 | 1.02x |
| students-files | 22.9 | 17.0 | 22.0 | 17.3 | 0.96x |
| student-profile-prototype | 3605.5 | 3593.5 | 3378.6 | 3346.6 | 0.94x |
| settings-school | 58.7 | 50.1 | 72.0 | 56.3 | 1.23x |
| settings-imports | 2194.7 | 2071.8 | 2155.0 | 1995.2 | 0.98x |
| settings-users | 38.5 | 34.9 | 41.9 | 25.0 | 1.09x |
| settings-defaults | 6515.7 | 6675.5 | 6502.9 | 6510.5 | 1.00x |
| absence-daily | 2253.7 | 2150.3 | 2175.3 | 2093.0 | 0.97x |
| teachers-list | 1500.2 | 739.4 | 1416.0 | 652.6 | 0.94x |

First navigation to each page in the process (iteration 0; includes cold EF query compilation and JIT):

| page | Release first total | Release first stall | Debug first total | Debug first stall |
|---|---:|---:|---:|---:|
| index | 2334.0 | 746.5 | 2485.7 | 719.1 |
| students-list | 1240.9 | 215.2 | 1384.1 | 283.5 |
| students-register | 111.7 | 94.0 | 150.9 | 142.5 |
| students-status | 87.7 | 58.2 | 106.7 | 82.3 |
| students-movement | 105.9 | 96.6 | 113.8 | 94.5 |
| students-files | 39.6 | 36.9 | 45.5 | 38.8 |
| student-profile-prototype | 5711.7 | 5536.8 | 6392.0 | 6197.5 |
| settings-school | 65.3 | 23.8 | 97.9 | 53.8 |
| settings-imports | 2960.7 | 2677.0 | 4034.4 | 3707.5 |
| settings-users | 37.5 | 7.1 | 58.0 | 48.4 |
| settings-defaults | 6815.3 | 6716.0 | 8016.8 | 7863.5 |
| absence-daily | 2246.0 | 2112.1 | 2587.9 | 2445.9 |
| teachers-list | 1506.3 | 692.2 | 1632.2 | 770.9 |

Cached (KeepAlive) swap vs uncached warm total — first label in the combine list:

| page | uncached warm total ms | cached swap mean ms | speed-up |
|---|---:|---:|---:|
| index | 843.4 | 10.0 | 84.5x |
| students-list | 957.5 | 9.6 | 99.5x |
| students-register | 74.6 | 10.0 | 7.4x |
| students-status | 59.1 | 9.9 | 6.0x |
| students-movement | 44.6 | 10.2 | 4.4x |
| students-files | 22.9 | 10.0 | 2.3x |
| student-profile-prototype | 3605.5 | 9.7 | 371.1x |
| settings-school | 58.7 | 16.7 | 3.5x |
| settings-imports | 2194.7 | 15.3 | 143.2x |
| settings-users | 38.5 | 22.4 | 1.7x |
| settings-defaults | 6515.7 | 10.4 | 628.4x |
| absence-daily | 2253.7 | 11.8 | 190.5x |
| teachers-list | 1500.2 | 11.0 | 136.9x |

Real ShellWindow navigation — `NavigateCommand.Execute` call = the synchronous UI-thread block:

| page | Release executeCall | Release max stall | Debug executeCall | Debug max stall |
|---|---:|---:|---:|---:|
| index | 1.3 | 112.2 | 1.3 | 52.1 |
| students-list | 1.9 | 94.7 | 5.9 | 89.3 |
| students-register | 0.3 | 83.9 | 0.3 | 71.1 |
| students-status | 0.4 | 52.9 | 0.3 | 73.3 |
| students-movement | 0.3 | 39.4 | 0.4 | 37.7 |
| students-files | 0.4 | 18.8 | 0.3 | 17.4 |
| student-profile-prototype | 37.3 | 105.6 | 37.4 | 121.4 |
| settings-school | 6.0 | 46.2 | 1.5 | 53.1 |
| settings-imports | 3472.4 | 3894.5 | 3226.5 | 3545.7 |
| settings-users | 0.4 | 55.4 | 0.3 | 36.1 |
| settings-defaults | 6378.6 | 6733.7 | 6414.3 | 6682.6 |
| absence-daily | 2089.2 | 2588.9 | 1896.0 | 2191.9 |
| teachers-list | 1.6 | 692.2 | 1.3 | 636.2 |

# Interpretation

- Warm mean isolated navigation total: **Release 1397.6 ms**, **Debug 1355.6 ms** (0.97x build factor).
- **Debug pages with a >300 ms uninterrupted UI-thread block on a warm switch:** student-profile-prototype, settings-imports, settings-defaults, absence-daily, teachers-list.
- Cold first navigation in a process (includes first EF query compilation + JIT): `settings-defaults` 6815.3 ms, `student-profile-prototype` 5711.7 ms, `settings-imports` 2960.7 ms, `index` 2334.0 ms, `absence-daily` 2246.0 ms.
- Caching page views/VMs removes the per-switch view construction+layout+data work: cached swap mean **12.1 ms** vs warm uncached **1397.6 ms** (115.7x faster on average).
- Fixed DB cost: new physical SQLCipher handle 650.7 ms (Debug), pooled logical open 0.4 ms; warm navigations open 4.9 connections on average, so the PBKDF2 KDF is a startup cost, not a per-switch one.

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


## Reconciliation verdict (analyst note, final)

Numbers are only treated as evidence where independent passes (Release full matrix, Debug full matrix,
end-to-end shell, same-process reconciliation) agree on the order of magnitude.

### Agreeing across passes
1. SQLCipher KDF: a NEW physical encrypted handle costs 580-700 ms; a pooled logical open costs
   0.4-0.5 ms; warm navigations open 1-25 logical connections, i.e. a 2-12 ms DB-open tax per switch.
   The PBKDF2 cost is a startup cost only (pooling verified by per-iteration traces T2/T5/T6/I/J).
2. Warm DB reads are millisecond-scale: Students.Count 0.7-0.9 ms, ListByYear(2000) 26-45 ms,
   identity/rules/audit 0.4-4.3 ms, profile BuildAsync 21-31 ms.
3. Per-switch view construction + layout: warm T_layout mean ~65 ms Release / ~61 ms Debug
   (worst settings-imports ~140-210 ms); one-time cold view construction 15-565 ms.
4. Cached view/VM swap (KeepAlive simulation): 8-34 ms mean, max UI stall 16 ms - the ceiling of a
   page/view cache fix (vs 22-6676 ms uncached warm).
5. Debug build ~= Release build: per-page warm-total Debug/Release ratio 0.81-1.23x. The freeze is not
   a Debug-build artifact.
6. Warm every-switch multi-second UI blocks reproduce in BOTH Release and Debug for the same page set
   (settings-defaults ~6.5 s; student-profile ~3.4-3.6 s; absence-daily ~2.2 s; settings-imports ~2.2 s;
   teachers-list ~1.4-1.5 s; index ~0.8 s; students-list ~0.9 s with only ~100 ms stall).

### Unresolved (numbers disagree between passes - do NOT publish as the cause)
- settings-defaults activation: 6.1-6.7 s in every full-matrix/e2e iteration and 6.46 s on the FIRST
  reconciliation shell navigation, but 43 ms on the immediately following shell navigation and 21-34 ms
  for fresh attached/replacement isolated activations in the same warm process. Direct service calls sum
  to ~15.6 ms. Mechanism: UNKNOWN.
- student-profile-prototype: 3.2-3.6 s in full matrix/e2e, 1.25 s then 30 ms in reconciliation,
  isolated first-attached 6.05 s then 64-78 ms. Mechanism: UNKNOWN.
- absence-daily: 2.0-2.4 s in full matrix/e2e, first detached activation 2.7-3.0 s then 36-84 ms.
  Mechanism: UNKNOWN.
- settings-imports: consistently 2.2-5.8 s in ALL modes (shell and isolated, attached AND detached,
  10 EF opens, direct DB calls ~30 ms) -> the cost is VM/service-side CPU, not DB and not the attached
  view; the exact hotspot inside ImportCenterViewModel.RefreshStateAsync / ResumePendingImportAsync was
  not isolated in the time available. Marked UNKNOWN.

Consequence: the only cost that is both large and unambiguously reproducible is the per-switch
page view/VM construction + layout + data pipeline (cacheable: 8-34 ms when kept alive). The multi-second
spikes are real on the shipped-app-shaped shell path but their root mechanism is not pinned down here;
they are NOT attributable to SQLCipher KDF (pool warm) nor, for defaults/profile, to the view being
attached (attribution passes show the same activation fast with the view attached).
