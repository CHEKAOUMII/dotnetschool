# NavPerf — Pencil2 page-navigation measurement

Standalone harness at `dotnet/tools/NavPerf` (Release). It builds the **production DI
container** on a throw-away data dir, provisions it exactly like `App.OnStartup`
(first-run admin + recovery key, SQLCipher migrations, lookup seeding, login,
`AppSession.InitializeAfterLoginAsync`, `EnsureYearRulesAsync`, page-role overrides),
seeds a realistic dataset, then measures navigation on one real WPF UI thread.

## Environment

| item | value |
|---|---|
| measured | 2026-10-31 23:33:46 |
| runtime | .NET 10.0.14 / Windows 10.0.26300.0 |
| machine | LEGION052025, 16 logical CPUs |
| build | Release (byte-identical copy of the WIP working tree) |
| data | `D:\Projects\dotnetschool\.scratch\navperf\harness\data\pencil2.db` |
| seed | students=2000 (seeded 2000), files=8000, absences=2400, movements=280, sections=10, levels=1APIC/2APIC/3APIC |
| provisioning | fresh db: key init + migrate + lookup seed + admin + LoginService in 21.6s; students seeded=2000 |
| school year / cycle | 2026/2027 / secondary_collegial |
| iterations | 2 (+ pre-loop warm-up navigation for the shell run) |
| UI stall sampler | background thread posts `Dispatcher.BeginInvoke(Input)` every 20 ms; reported value = longest wait |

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

## Interpretation — top cost sources

Warm per-navigation means across all measured pages (ms):

| stage | mean ms | share of warm total |
|---|---:|---:|
| T_vm (factory + ctor) | 3.8 | 0% |
| T_disposePrev | 0.0 | 0% |
| T_layout (view + layout) | 98.2 | 2% |
| T_activate (page load total) | 4219.0 | 97% |
|   of which T_activateSync (blocks UI before first yield) | 4219.0 | 97% |
| T_settle (data re-layout) | 43.8 | 1% |
| **warm total** | **4365.1** | 100% |

Top 3 sources, ranked by measured share of the warm navigation:

1. **T_activate avg 4219.0 ms** (worst `student-profile-prototype` 6891.0 ms); 4219.0 ms of it is the synchronous prefix of the `ActivateAsync()` call itself, i.e. UI-thread block before the page's first yield. Pages doing DB work directly on the dispatcher thread pay the full query here; pages that wrap the query in `Task.Run` (students-list, index) hide most of it.
2. **T_layout avg 98.2 ms** (worst `settings-imports` 148.5 ms) — WPF builds the page view (BAML), applies implicit DataTemplate and styles, measures/arranges the whole page. First iteration averages 273.5 ms; cold one-time view construction averages 215.1 ms (isolated pass).
3. **T_settle avg 43.8 ms** — the second layout pass after the data arrives (items controls realize rows, bindings evaluate). This is also UI-blocking and is easy to miss when only `ActivateAsync` wall time is measured.

Fixed DB cost per navigation:

- Warm navigations open a mean of **15.67 EF connection(s)** (logical opens; the
  `SqlitePragmaInterceptor` runs the SQLCipher key path on each of them).
- A pooled logical open costs **0.5 ms**; a new physical encrypted handle
  costs **587.5 ms** (PBKDF2). The measured per-navigation DB tax is therefore
  ~**7.1 ms** from connection opens, not ~9204.5 ms.
  If pooling were defeated per operation (each navigation creating fresh physical handles), the same
  page work would cost hundreds of ms of KDF per navigation — see the physical-open row and the
  per-iteration traces for whether that is happening.

Worst warm page by isolated total: `student-profile-prototype` 6996.8 ms (vm 2.8, layout 80.7, activate 6891.0, settle 22.0, 12 EF opens).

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

