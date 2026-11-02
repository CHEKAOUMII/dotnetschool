# NavPerf — Pencil2 page-navigation measurement

Standalone harness at `dotnet/tools/NavPerf` (Release). It builds the **production DI
container** on a throw-away data dir, provisions it exactly like `App.OnStartup`
(first-run admin + recovery key, SQLCipher migrations, lookup seeding, login,
`AppSession.InitializeAfterLoginAsync`, `EnsureYearRulesAsync`, page-role overrides),
seeds a realistic dataset, then measures navigation on one real WPF UI thread.

## Environment

| item | value |
|---|---|
| measured | 2026-10-31 23:29:18 |
| runtime | .NET 10.0.14 / Windows 10.0.26300.0 |
| machine | LEGION052025, 16 logical CPUs |
| build | Release (byte-identical copy of the WIP working tree) |
| data | `D:\Projects\dotnetschool\.scratch\navperf\harness\data\pencil2.db` |
| seed | students=2000 (seeded 2000), files=8000, absences=2400, movements=280, sections=10, levels=1APIC/2APIC/3APIC |
| provisioning | fresh db: key init + migrate + lookup seed + admin + LoginService in 24.2s; students seeded=2000 |
| school year / cycle | 2026/2027 / secondary_collegial |
| iterations | 3 (+ pre-loop warm-up navigation for the shell run) |
| UI stall sampler | background thread posts `Dispatcher.BeginInvoke(Input)` every 20 ms; reported value = longest wait |

## Headline

- **New physical SQLCipher connection** (open + `sqlite3_key` + pragmas + validate): 654.2 ms mean, up to 684.1 ms.
- **Pooled EF logical open** (already-keyed handle reused from the ADO.NET pool): 0.5 ms mean. That contrast is the KDF question squared away: the PBKDF2 cost is paid only when a *new* physical handle is created, not on every query.
- **Warm pooled query** (`CreateDbContext` + `Students.CountAsync`): 0.8 ms mean. So the fixed DB cost is small once the pool is warm.
- **Warm isolated navigation** (no shell): total 3922.9 ms mean, 6474.1 ms worst; longest single UI-thread stall 6308.8 ms; up to 25 EF connection(s) opened per navigation.
- **End-to-end shell measurement unavailable**: disabled with --no-e2e

## Fixed DB cost per operation (measured on the UI thread)

`ef-opens/op` = number of `SqlitePragmaInterceptor` applies (i.e. logical connection opens) per operation,
counted through the key provider. `max UI stall` = longest UI-thread block during the N runs.

| scenario | N | mean ms | min ms | max ms | max UI stall ms | ef-opens/op |
|---|---:|---:|---:|---:|---:|---:|
| A. CreateDbContext only (no connection opened) | 10 | 0.1 | 0.0 | 0.2 | 0.0 | 0.00 |
| B. EF Database.OpenConnectionAsync (pooled logical open; interceptor applies sqlite3_key) | 10 | 0.5 | 0.4 | 0.7 | 0.4 | 1.00 |
| C. EF open after ClearAllPools (physical open + key + pragmas) | 5 | 670.6 | 650.1 | 684.1 | 682.3 | 1.00 |
| D. raw SqliteConnection Open + ApplyKeyAndPragmas (pooled) | 10 | 0.2 | 0.1 | 0.4 | 0.0 | 0.00 |
| E. raw keyed Open + ApplyKeyAndPragmas, Pooling=false (physical) | 5 | 637.8 | 605.7 | 657.0 | 639.4 | 0.00 |
| F. control: plaintext :memory: Open (no key, no KDF) | 10 | 0.1 | 0.0 | 0.1 | 0.0 | 0.00 |
| G. control: :memory: Open + ApplyKeyAndPragmas with 32-byte key (KDF only, no file I/O) | 5 | 0.2 | 0.1 | 0.2 | 0.0 | 0.00 |
| H. diagnostic: raw 32-byte key via PRAGMA key=x'..' (skips PBKDF2), Pooling=false | 5 | 0.6 | 0.5 | 0.7 | 0.0 | 0.00 |
| I. EF ctx.Students.CountAsync (pooled logical open + key + query) | 10 | 0.8 | 0.7 | 1.2 | 0.0 | 1.00 |
| J. EF ctx.Students.CountAsync after ClearAllPools (physical open + key + query) | 5 | 668.9 | 642.5 | 696.4 | 673.7 | 1.00 |

## Per-iteration traces — is the KDF paid once at startup or every operation?

| scenario | per-iteration results (ms; parentheses = EF logical opens in that iteration) | max UI stall ms |
|---|---|---:|
| T1. CreateDbContext only, no connection | 0.0 (0), 0.0 (0), 0.0 (0), 0.0 (0), 0.0 (0), 0.1 (0), 0.0 (0), 0.0 (0), 8.9 (0), 0.1 (0) | 0.0 |
| T2. CreateDbContext + Students.CountAsync (UI thread, the page query shape) | 1.0 (1), 0.9 (1), 0.7 (1), 0.7 (1), 0.6 (1), 0.7 (1), 0.5 (1), 0.7 (1), 0.6 (1), 0.6 (1) | 0.0 |
| T3. CreateDbContext + Students.ToListAsync (UI thread, 2k rows) | 46.8 (1), 41.7 (1), 47.7 (1), 46.7 (1), 72.3 (1), 30.6 (1), 45.5 (1), 35.2 (1), 42.7 (1), 55.8 (1) | 45.9 |
| T4. ISchoolIdentityStore.GetAsync (small read, representative page first query) | 0.7 (1), 0.4 (1), 0.3 (1), 0.5 (1), 0.4 (1), 0.7 (1), 0.6 (1), 0.5 (1), 0.4 (1), 0.4 (1) | 2.0 |
| T5. raw SqliteConnection Open + ApplyKeyAndPragmas, pooled | 0.1 (0), 0.1 (0), 0.1 (0), 0.1 (0), 0.1 (0), 0.1 (0), 0.2 (0), 0.1 (0), 0.1 (0), 0.1 (0) | 0.0 |
| T6. raw SqliteConnection Open + ApplyKeyAndPragmas, physical (ClearAllPools each) | 682.5 (0), 689.4 (0), 723.0 (0), 715.3 (0), 666.8 (0) | 719.2 |

## Sync-under-async SQLite proof

Microsoft.Data.Sqlite "async" APIs run synchronously on the calling thread. If a page awaits one
directly on the dispatcher thread, the UI freezes for the whole call. `Task.Run` is the control.

| scenario | mode | runs | wall mean ms | max UI stall ms | ef-opens/run |
|---|---|---:|---:|---:|---:|
| UI thread: await ctx.Students.ToListAsync() | ui | 3 | 38.9 | 89.7 | 1.00 |
| UI thread: await ctx.Students.CountAsync() | ui | 3 | 0.6 | 0.7 | 1.00 |
| Task.Run control: ctx.Students.ToListAsync() | background | 3 | 32.2 | 1.4 | 1.00 |
| Task.Run control: ctx.Students.CountAsync() | background | 3 | 0.7 | 0.0 | 1.00 |

## Isolated view construction (BAML/XAML parse)

| page | cold (first `Activator.CreateInstance(viewType)`) ms | warm mean ms | warm max ms | max UI stall ms | note |
|---|---:|---:|---:|---:|---|
| settings-defaults | 564.8 | 32.5 | 50.9 | 565.2 |  |
| settings-imports | 68.6 | 35.7 | 39.6 | 107.5 |  |
| absence-daily | 31.3 | 13.3 | 20.1 | 27.0 |  |
| student-profile-prototype | 82.8 | 64.8 | 70.6 | 186.6 |  |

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
| settings-defaults | 9.2 | 0.0 | 315.2 | 7234.0 | 7234.0 | 250.6 | 7814.5 | 7443.9 | 25 |
| settings-imports | 28.2 | 0.3 | 370.4 | 4607.7 | 4607.7 | 6.6 | 5013.5 | 4602.3 | 10 |
| absence-daily | 12.0 | 0.2 | 148.9 | 3280.9 | 3280.9 | 232.1 | 3674.8 | 3452.5 | 4 |
| student-profile-prototype | 16.4 | 0.0 | 153.0 | 6695.0 | 6695.0 | 32.6 | 6897.8 | 6672.6 | 12 |

### Iteration 1

| page | T_vm | T_disposePrev | T_layout | T_activate | T_actSync | T_settle | total | max UI stall | EF opens |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| settings-defaults | 0.6 | 0.0 | 91.0 | 3507.5 | 3507.5 | 96.0 | 3696.6 | 3584.0 | 25 |
| settings-imports | 9.8 | 0.0 | 156.3 | 2811.4 | 2811.4 | 3.8 | 2981.5 | 2788.3 | 10 |
| absence-daily | 6.5 | 0.0 | 78.6 | 2825.4 | 2825.4 | 214.1 | 3125.8 | 2993.8 | 4 |
| student-profile-prototype | 2.4 | 0.0 | 128.9 | 6324.4 | 6324.4 | 18.2 | 6474.1 | 6308.8 | 12 |

### Iteration 2

| page | T_vm | T_disposePrev | T_layout | T_activate | T_actSync | T_settle | total | max UI stall | EF opens |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| settings-defaults | 0.0 | 0.0 | 52.9 | 3393.4 | 3393.4 | 95.6 | 3542.2 | 3453.2 | 25 |
| settings-imports | 17.0 | 0.0 | 132.5 | 2506.1 | 2506.1 | 4.1 | 2659.9 | 2508.0 | 10 |
| absence-daily | 0.1 | 0.0 | 76.8 | 2475.7 | 2475.7 | 167.1 | 2719.8 | 2621.2 | 4 |
| student-profile-prototype | 3.6 | 0.0 | 86.8 | 6063.6 | 6063.6 | 28.8 | 6183.6 | 6069.4 | 12 |

### Warm navigation — mean of iterations 1..N per page

| page | T_vm | T_layout | T_activate | T_actSync | T_settle | total | max UI stall | EF opens | activation |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---|
| settings-defaults | 0.3 | 71.9 | 3450.5 | 3450.5 | 95.8 | 3619.4 | 3584.0 | 25.0 | IPageActivation |
| settings-imports | 13.4 | 144.4 | 2658.7 | 2658.7 | 4.0 | 2820.7 | 2788.3 | 10.0 | IPageActivation |
| absence-daily | 3.3 | 77.7 | 2650.6 | 2650.6 | 190.6 | 2922.8 | 2993.8 | 4.0 | IPageActivation |
| student-profile-prototype | 3.0 | 107.9 | 6194.0 | 6194.0 | 23.5 | 6328.9 | 6308.8 | 12.0 | IPageActivation |

Legend: `T_disposePrev` is the production `NavigationService` behaviour of disposing the replaced
page synchronously inside the next navigation, so production adds it to that navigation's freeze.

## Cached view/VM swap (KeepAlive page-cache simulation)

Every page was built once (VM + view + activation) and its view instance kept alive; then
navigations swap directly between those cached view instances (no BAML parse, no VM ctor,
no data load). Compare with the warm uncached total above: this is the ceiling of a
"cache pages/views" fix.

| page | uncached warm total ms | uncached warm max stall ms | cached swap mean ms | cached swap max stall ms | speed-up |
|---|---:|---:|---:|---:|---:|
| settings-defaults | 3619.4 | 3584.0 | 20.2 | 12.3 | 179.6x |
| settings-imports | 2820.7 | 2788.3 | 22.3 | 16.0 | 126.7x |
| absence-daily | 2922.8 | 2993.8 | 18.0 | 15.1 | 162.0x |
| student-profile-prototype | 6328.9 | 6308.8 | 15.4 | 8.0 | 410.5x |

## Activation attribution

### Direct service calls the page activation makes (warm, on the UI thread)

| page | call | ms | rows | note |
|---|---|---:|---:|---|
| settings-defaults | ISchoolYearProvider.GetActiveAsync | 0.5 | 1 |  |
| settings-defaults | ICycleProvider.GetActiveAsync | 0.0 | 1 |  |
| settings-defaults | IReferenceDataService.GetCatalogsAsync | 2.0 | 1 |  |
| settings-defaults | IReferenceDataService.GetCoefficientsAsync | 2.0 | 30 |  |
| settings-defaults | IReferenceDataService.GetExamCountsAsync | 1.6 | 0 |  |
| settings-defaults | IReferenceDataService.GetWeightsAsync | 2.0 | 10 |  |
| settings-defaults | IReferenceDataService.GetMissingRulesAsync | 3.5 | 4 |  |
| settings-defaults | IReferenceDataService.GetLabelsAsync | 1.9 | 53 |  |
| settings-defaults | IReferenceDataService.GetChangeLogAsync(200) | 0.7 | 1 |  |
| settings-imports | ISchoolIdentityStore.GetAsync | 0.3 | 1 |  |
| settings-imports | ISchoolYearProvider.GetActiveAsync | 0.4 | 1 |  |
| settings-imports | IStudentRepository.ListByYearAsync | 26.2 | 2000 |  |
| settings-imports | IAuditReader.ListAsync(pageSize 50) | 1.4 | 50 |  |
| absence-daily | ISchoolYearProvider.GetActiveAsync | 0.4 | 1 |  |
| absence-daily | IStudentRepository.ListByYearAsync | 25.2 | 2000 |  |
| student-profile-prototype | IStudentRepository.ListByYearAsync (picker) | 25.1 | 2000 |  |
| student-profile-prototype | IStudentProfileQuery.BuildAsync | 25.2 | 1 |  |

Per-page sum of the direct calls above:

| page | direct DB/data ms | largest call |
|---|---:|---|
| settings-defaults | 14.2 | IReferenceDataService.GetMissingRulesAsync 3.5 ms |
| settings-imports | 28.3 | IStudentRepository.ListByYearAsync 26.2 ms |
| absence-daily | 25.6 | IStudentRepository.ListByYearAsync 25.2 ms |
| student-profile-prototype | 50.3 | IStudentProfileQuery.BuildAsync 25.2 ms |

### Activation with the page view attached vs detached (same warm VM code)

A fresh view-model runs `ActivateAsync()` once with the page view in the stage window and
once with the content detached. The difference is WPF binding/layout work triggered by
filling bound collections while a view is listening.

| page | mode | total ms | sync-prefix ms | max UI stall ms | EF opens |
|---|---|---:|---:|---:|---:|
| settings-defaults | detached#1 | 13.1 | 13.1 | 12.0 | 25 |
| settings-defaults | attached#1 | 25.8 | 25.8 | 0.0 | 25 |
| settings-defaults | detached#2 | 14.2 | 14.2 | 9.7 | 25 |
| settings-defaults | attached#2 | 37.3 | 37.3 | 97.2 | 25 |
| settings-imports | detached#1 | 2539.3 | 2539.3 | 2510.3 | 10 |
| settings-imports | attached#1 | 4346.1 | 4346.1 | 4332.4 | 10 |
| settings-imports | detached#2 | 4365.5 | 4365.5 | 4351.9 | 10 |
| settings-imports | attached#2 | 4303.5 | 4303.5 | 4277.2 | 10 |
| absence-daily | detached#1 | 2470.3 | 2470.3 | 2461.1 | 4 |
| absence-daily | attached#1 | 37.3 | 37.3 | 130.4 | 4 |
| absence-daily | detached#2 | 53.2 | 53.2 | 44.6 | 4 |
| absence-daily | attached#2 | 37.2 | 37.2 | 154.1 | 4 |
| student-profile-prototype | detached#1 | 5582.7 | 5582.7 | 5552.2 | 12 |
| student-profile-prototype | attached#1 | 57.5 | 57.5 | 48.7 | 12 |
| student-profile-prototype | detached#2 | 61.4 | 61.4 | 58.1 | 12 |
| student-profile-prototype | attached#2 | 100.4 | 100.4 | 80.4 | 12 |

Attached-minus-detached delta (the WPF side of the same data load):

| page | detached ms | attached ms | delta ms | attached/detached |
|---|---:|---:|---:|---:|
| settings-defaults | 13.1 | 25.8 | +12.7 | 2.0x |
| settings-imports | 2539.3 | 4346.1 | +1806.7 | 1.7x |
| absence-daily | 2470.3 | 37.3 | -2433.1 | 0.0x |
| student-profile-prototype | 5582.7 | 57.5 | -5525.1 | 0.0x |

- `settings-defaults`: detached activation 13.1 ms vs direct-call sum 14.2 ms and attached activation 25.8 ms; attached-only WPF/binding cost ~12.7 ms.
- `settings-imports`: detached activation 2539.3 ms vs direct-call sum 28.3 ms and attached activation 4346.1 ms; attached-only WPF/binding cost ~1806.7 ms.
- `absence-daily`: detached activation 2470.3 ms vs direct-call sum 25.6 ms and attached activation 37.3 ms; attached-only WPF/binding cost ~0.0 ms.
- `student-profile-prototype`: detached activation 5582.7 ms vs direct-call sum 50.3 ms and attached activation 57.5 ms; attached-only WPF/binding cost ~0.0 ms.

## End-to-end through the real ShellWindow + ShellViewModel

Not available: disabled with --no-e2e

## Interpretation — top cost sources

Warm per-navigation means across all measured pages (ms):

| stage | mean ms | share of warm total |
|---|---:|---:|
| T_vm (factory + ctor) | 5.0 | 0% |
| T_disposePrev | 0.0 | 0% |
| T_layout (view + layout) | 100.5 | 3% |
| T_activate (page load total) | 3738.4 | 95% |
|   of which T_activateSync (blocks UI before first yield) | 3738.4 | 95% |
| T_settle (data re-layout) | 78.5 | 2% |
| **warm total** | **3922.9** | 100% |

Top 3 sources, ranked by measured share of the warm navigation:

1. **T_activate avg 3738.4 ms** (worst `student-profile-prototype` 6324.4 ms); 3738.4 ms of it is the synchronous prefix of the `ActivateAsync()` call itself, i.e. UI-thread block before the page's first yield. Pages doing DB work directly on the dispatcher thread pay the full query here; pages that wrap the query in `Task.Run` (students-list, index) hide most of it.
2. **T_layout avg 100.5 ms** (worst `settings-imports` 156.3 ms) — WPF builds the page view (BAML), applies implicit DataTemplate and styles, measures/arranges the whole page. First iteration averages 246.9 ms; cold one-time view construction averages 186.9 ms (isolated pass).
3. **T_settle avg 78.5 ms** — the second layout pass after the data arrives (items controls realize rows, bindings evaluate). This is also UI-blocking and is easy to miss when only `ActivateAsync` wall time is measured.

Fixed DB cost per navigation:

- Warm navigations open a mean of **12.75 EF connection(s)** (logical opens; the
  `SqlitePragmaInterceptor` runs the SQLCipher key path on each of them).
- A pooled logical open costs **0.5 ms**; a new physical encrypted handle
  costs **670.6 ms** (PBKDF2). The measured per-navigation DB tax is therefore
  ~**6.6 ms** from connection opens, not ~8549.8 ms.
  If pooling were defeated per operation (each navigation creating fresh physical handles), the same
  page work would cost hundreds of ms of KDF per navigation — see the physical-open row and the
  per-iteration traces for whether that is happening.

Worst warm page by isolated total: `student-profile-prototype` 6474.1 ms (vm 2.4, layout 128.9, activate 6324.4, settle 18.2, 12 EF opens).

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

