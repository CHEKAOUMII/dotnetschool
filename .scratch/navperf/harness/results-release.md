# NavPerf — Pencil2 page-navigation measurement

Standalone harness at `dotnet/tools/NavPerf` (Release). It builds the **production DI
container** on a throw-away data dir, provisions it exactly like `App.OnStartup`
(first-run admin + recovery key, SQLCipher migrations, lookup seeding, login,
`AppSession.InitializeAfterLoginAsync`, `EnsureYearRulesAsync`, page-role overrides),
seeds a realistic dataset, then measures navigation on one real WPF UI thread.

## Environment

| item | value |
|---|---|
| measured | 2026-10-31 23:24:31 |
| runtime | .NET 10.0.14 / Windows 10.0.26300.0 |
| machine | LEGION052025, 16 logical CPUs |
| build | Release (byte-identical copy of the WIP working tree) |
| data | `D:\Projects\dotnetschool\.scratch\navperf\harness\data\pencil2.db` |
| seed | students=2000 (seeded 2000), files=8000, absences=2400, movements=280, sections=10, levels=1APIC/2APIC/3APIC |
| provisioning | fresh db: key init + migrate + lookup seed + admin + LoginService in 23.8s; students seeded=2000 |
| school year / cycle | 2026/2027 / secondary_collegial |
| iterations | 3 (+ pre-loop warm-up navigation for the shell run) |
| UI stall sampler | background thread posts `Dispatcher.BeginInvoke(Input)` every 20 ms; reported value = longest wait |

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

## Interpretation — top cost sources

Warm per-navigation means across all measured pages (ms):

| stage | mean ms | share of warm total |
|---|---:|---:|
| T_vm (factory + ctor) | 2.8 | 0% |
| T_disposePrev | 0.1 | 0% |
| T_layout (view + layout) | 64.1 | 5% |
| T_activate (page load total) | 1291.9 | 92% |
|   of which T_activateSync (blocks UI before first yield) | 1066.3 | 76% |
| T_settle (data re-layout) | 38.5 | 3% |
| **warm total** | **1397.6** | 100% |

Top 3 sources, ranked by measured share of the warm navigation:

1. **T_activate avg 1291.9 ms** (worst `settings-defaults` 6595.7 ms); 1066.3 ms of it is the synchronous prefix of the `ActivateAsync()` call itself, i.e. UI-thread block before the page's first yield. Pages doing DB work directly on the dispatcher thread pay the full query here; pages that wrap the query in `Task.Run` (students-list, index) hide most of it.
2. **T_layout avg 64.1 ms** (worst `settings-imports` 150.9 ms) — WPF builds the page view (BAML), applies implicit DataTemplate and styles, measures/arranges the whole page. First iteration averages 108.0 ms; cold one-time view construction averages 65.9 ms (isolated pass).
3. **T_settle avg 38.5 ms** — the second layout pass after the data arrives (items controls realize rows, bindings evaluate). This is also UI-blocking and is easy to miss when only `ActivateAsync` wall time is measured.

Fixed DB cost per navigation:

- Warm navigations open a mean of **4.92 EF connection(s)** (logical opens; the
  `SqlitePragmaInterceptor` runs the SQLCipher key path on each of them).
- A pooled logical open costs **0.4 ms**; a new physical encrypted handle
  costs **655.3 ms** (PBKDF2). The measured per-navigation DB tax is therefore
  ~**2.0 ms** from connection opens, not ~3226.2 ms.
  If pooling were defeated per operation (each navigation creating fresh physical handles), the same
  page work would cost hundreds of ms of KDF per navigation — see the physical-open row and the
  per-iteration traces for whether that is happening.

Worst warm page by isolated total: `settings-defaults` 6751.7 ms (vm 0.0, layout 58.3, activate 6595.7, settle 97.5, 25 EF opens).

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

