# WPF page-switch slowness — diagnosis (Pencil2)

Date: 2026-10-31 · branch `school-architecture` (WIP) · .NET 10 WPF + SQLCipher SQLite

Skill used: `wpf-slow-page-diagnosis` (workflow: bucket the cause before fixing → red-flag scan → ranked fixes → verify).

## Symptom (user report)

Switching sidebar pages is slow; the **whole window freezes** (no clicks) **until the page appears**.
Reported slow: **Settings / Import Center** and **Students pages**; "every switch".

## What was measured (not guessed)

Harness: `dotnet/tools/NavPerf` — production DI container, real WPF UI thread, real `ShellWindow`
+ `ShellViewModel`, encrypted DB with 2,000 students, Release **and** Debug builds, 3 iterations,
UI-thread stall sampler (background dispatcher ping every 20 ms). Companion static audits:
`.scratch/navperf/findings-pages.md`, `.scratch/navperf/findings-data.md`.
Full numbers: `.scratch/navperf/harness/results.md`.

### Warm repeat switch, Release (total ms / longest single UI-thread stall ms / cached-swap ms)

| page | total | UI stall | cached swap |
|---|---:|---:|---:|
| settings-defaults (StageRules) | **6516** | **6676** | 10 |
| student-profile-prototype (opened with a student) | **3606** | **3594** | 10 |
| absence-daily | **2254** | **2150** | 12 |
| settings-imports (Import Center) | **2195** | **2072** | 15 |
| teachers-list | 1500 | 739 | 13 |
| students-list | 958 | 101 | 10 |
| index (dashboard) | 843 | 32 | 10 |
| settings-school | 59 | 50 | 17 |
| students-register / status / movement / files | 23–75 | 17–52 | 10 |
| settings-users | 39 | 35 | 22 |

Real `ShellWindow` navigation (`NavigateCommand.Execute` itself): **922 ms mean, 6.6 s worst** of one
uninterrupted UI-thread block. Debug ≈ Release (0.81–1.23×) → **not a debugger/build artifact**.

### Mechanism, reproduced: navigation loads pages inline on the UI thread

`ShellViewModel.NavigateAsync` → `NavigationService.NavigateAsync` (new VM from DI) → `OnNavigated`
sets `CurrentContent` and starts `ActivatePageCommand` **inside the same click frame**.
`Microsoft.Data.Sqlite` "async" completes synchronously (repo already documents this:
`StudentsListViewModel.cs:374-377`, `DashboardViewModel.cs:144-150`; harness proved
`OpenAsync/ExecuteScalarAsync` return completed tasks), so every `await` inside
`ActivateAsync` runs inline. The window cannot repaint or process input until it finishes → the
freeze. Pages that wrap their queries in `Task.Run` (Dashboard, Teachers fetch, Students list
roster) do **not** block (`executeCall` 1–7 ms) — they only take time to fill.

### Ruled out, with numbers

- **SQLCipher KDF is not the per-switch cost.** New physical connection = 580–700 ms, but ADO.NET
  pooling is intact: pooled logical open **0.4 ms**, warm `CreateDbContext` **0.1 ms**, warm
  students query 3–45 ms, identity/rules/audit 0.4–4.3 ms. KDF is startup-only (or after
  backup/restore/pool clear).
- **DB work is only 15.5 / 42.4 / 27.4 / 60.9 ms** for settings-defaults / settings-imports /
  absence-daily / student-profile when the same services are called directly.
- **View rebuild is real but small**: warm `T_layout` ≈ 65 ms mean (worst imports 147–210 ms),
  cold BAML 4–461 ms once per process. It is not the multi-second block — but it *is* paid on
  every switch because there is no page cache (`Navigation.cs:296,307-314`).
- **Caching pays off, measured**: reusing the same VM+view drops a switch to **8–34 ms** with
  ≤16 ms stall (10–493× less than today). This is the headline fix.
- **Debug is not the cause** (ratio 0.81–1.23×).

### Unresolved (stated honestly)

The multi-second warm blocks inside `ActivateAsync` on settings-defaults / imports / profile are
**not explained by DB, KDF, view construction or Debug**. Same-process reconciliation showed the
first navigation to such a page at 6.4 s and an immediately following identical navigation at 43 ms,
while the full per-iteration passes reproduced seconds on every iteration. So a **one-time /
first-use initialization cost is being paid inside the page load** (candidates: EF model + query-shape
compilation, WPF first-use of the heavy DataGrid/TabControl templates, JIT of the VM/view graph, GC
from per-navigation object graphs). Which of those dominates has not been proven yet; it needs an
in-app Stopwatch/dotnet-trace split (patch below). This does not change the fixes — both fixes remove
the block regardless of which one it is.

## Fixes, ordered by payoff

### 1. Keep pages alive (cache VM+view per page id) — measured 8–34 ms per switch

No page cache today: every click constructs a VM (DI), a view (`InitializeComponent`), applies the
implicit `DataTemplate` (`ShellWindow.xaml.cs:93-117`), lays the whole page out, then tears the old
page down (`Navigation.cs:307-314`).

Sketch (contained in `ShellWindow`/`ShellViewModel`; `ActivateAsync` still reloads data):

```csharp
// ShellWindow: cache the instantiated view per page id, reuse it on later navigations.
private readonly Dictionary<string, FrameworkElement> _pageViews = new(StringComparer.OrdinalIgnoreCase);

private FrameworkElement GetOrCreateView(PageViewEntry entry)
{
    if (!_pageViews.TryGetValue(entry.PageId, out var view))
    {
        view = (FrameworkElement)Activator.CreateInstance(entry.ViewType)!;
        _pageViews[entry.PageId] = view;
    }
    return view;
}

// OnNavigated: PageHost.Content = GetOrCreateView(entry); view.DataContext = vm; (no template needed)
```

Also cache the VM (or at least stop disposing it on navigation) if its construction is expensive;
re-run `ActivateAsync` on every show so data stays fresh. Trade-off: memory + stale data → refresh
on activation and a `CancellationToken` per page.

### 2. Never load a page on the UI thread — one helper, used by every `IPageActivation`

```csharp
internal static class UiLoad
{
    // SQLite's async is fake: run the whole read+projection on the pool,
    // then hand the UI a finished, immutable list.
    public static Task<T> RunAsync<T>(Func<Task<T>> work, CancellationToken ct) =>
        Task.Run(work, ct);
}
```

```csharp
public async Task ActivateAsync(CancellationToken ct = default)
{
    IsBusy = true;
    try
    {
        var rows = await UiLoad.RunAsync(async () =>
        {
            await using var lease = /* short-lived context, as repositories already do */;
            return await _queries.ListAsync(..., ct);          // sync-over-async SQLite is fine here
        }, ct).ConfigureAwait(true);
        Rows = rows;                                          // one assignment on the UI thread
    }
    finally { IsBusy = false; }
}
```

Pages already doing this: Dashboard, Teachers (fetch), Students list (roster). Missing everywhere
else (StageRules, Import Center, StudentProfile, SchoolIdentity, DailyAbsences, staff pages…).

Additionally: **stop filling bound `ObservableCollection`s item-by-item**. Build a `List<T>` off
thread and assign an `IReadOnlyList<T>` property (or `ObservableRangeCollection.ReplaceAll` raising a
single Reset). `ObservableCollection.Add` in a loop while the grid is bound is a classic per-row
re-layout/notification storm (`StageRulesViewModel.LoadTabDataAsync:735-814`,
`ImportCenterViewModel.RefreshCardsAndCountsAsync:701-747`, absence/profile equivalents).

### 3. Reduce per-page load work on the heavy pages

- **settings-defaults (StageRules ≈6.5 s)**: load only the visible tab; defer the other five until
  the tab is selected; cache catalogs per (year, cycle) instead of re-reading every navigation;
  batch the ~16 queries into 2–3. The per-instance `IsInitialized` guard (`:398-399`) makes it
  reload on every switch.
- **settings-imports (Import Center ≈2.2 s)**: remove the duplicate timetable JSON parse
  (`FetTeacherMappingService.cs:107-124` + card count), defer audit history / recent imports /
  departed students / undo probe to the sections that show them; replace the
  `OnPropertyChanged` override that fires 23 `NotifyCanExecuteChanged` per property change
  (`ImportCenterViewModel.cs:198-222`) with targeted notifications or a 100 ms debounce.
- **student-profile (≈3.6 s)**: load the picker roster only when the picker is shown; create tab
  VMs lazily; parse tab JSON, risk/BM and guidance off the UI thread; the WIP rebuild grew the view
  107→898 lines / VM 256→642 and removed the old `Task.Run` around tab loading.
- **students-list (≈1 s but responsive)**: keep the roster/filter options in the VM or a singleton
  again instead of re-querying on every show; move `RestoreFilters` JSON I/O, whole-roster
  Arabic-culture sort and filtering off the UI thread; make the 240-line hidden student-card overlay
  lazy (`StudentsListView.xaml:372-615`).

### 4. Pre-warm at startup/login, in the background

Run once, on a background task while the login/shell appears: open one encrypted connection, run one
query per page service (EF model build ≈2.3 s + each new query shape compiles once), and optionally
`Activator.CreateInstance` each `PageRegistrations.ViewType` once (BAML cold up to 460 ms) and
discard it. This removes the multi-second first-visit costs from the user's first click.

### 5. Loading indicator

`StateView`/`IsBusy` already exists, but an indicator cannot animate while the UI thread is blocked.
Fixes 1–2 are prerequisites; after them the click returns immediately and the spinner works.

## Verification (repeat the same measurement after each fix)

Harness (already built, not in the solution):

```powershell
# build in place if you changed sources, then:
dotnet build dotnet/tools/NavPerf/NavPerf.csproj -c Release --no-restore
dotnet/tools/NavPerf/bin/Release/net10.0-windows/NavPerf.exe --out .scratch/navperf/harness --iterations 3 --students 2000
```

Targets: warm `executeCall` < 50 ms, max UI stall < 100 ms, cached-switch < 50 ms; all previously
slow pages should show the page immediately with a busy overlay while data arrives asynchronously.

In the real app (skill's split test):

```csharp
var sw = Stopwatch.StartNew();
var data = await LoadDataAsync();                 // after fix 2 this runs on the pool
Debug.WriteLine($"Data: {sw.ElapsedMilliseconds} ms");
sw.Restart();
Rows = data;                                      // one assignment
await Dispatcher.Yield(DispatcherPriority.ContextIdle);
Debug.WriteLine($"UI: {sw.ElapsedMilliseconds} ms");
```

If you want to pin the still-unknown 6.5 s hotspot first, add Stopwatches around the sections of
`StageRulesViewModel.LoadAsync` (year/cycle read, catalogs, each of the six tab loads) and log to
Serilog; `dotnet-trace collect` / VS CPU profiler on the same click gives the same answer.

## Addendum — final cross-check (page-analyst update, 23:4x)

- **Student profile nuance**: the multi-second freeze is the **parameterised path** ("full profile"
  from the students list / student card), measured 3.45 s warm / 5.5–5.7 s cold stall. A **plain
  sidebar click** on `student-profile-prototype` has no `StudentProfileRequest`, so it only loads the
  2,000-row picker roster: `executeCall` 37 ms, stall 106 ms — it is not one of the multi-second
  offenders in that mode.
- **Global per-switch floor, confirmed on pages with no page I/O**: `students-files` 17 ms stall /
  23 ms total, `students-movement` 33.5/44.6, `settings-users` 34.9/38.5, `students-register`
  49.8/74.6, `students-status` 52.1/59.1, `settings-school` 50.1/58.7. Cached swap is **12.1 ms mean
  vs 1397.6 ms uncached warm mean (115.7×)** — the structural lever is real and page-agnostic.
- **Anomalies outside the user's page list**: `absence-daily` blocks 2.15–2.59 s; `teachers-list`
  blocks 0.69 s while its fetch is off-thread (cost is in view/settle, not the query);
  `index` totals 0.84 s with only 31.5 ms stall (async dashboard load).
- **Pages with no `IPageActivation`** (register, status, movement, files, users) have no
  page-specific load work — their feel is the per-switch view floor plus entering/leaving the heavy
  pages of the same group.
- The internal attribution of the multi-second blocks for defaults/profile/absence remains
  **mechanism UNKNOWN** (single-pass split did not reproduce consistently); block durations and the
  cached-swap evidence are reproduced in both builds and across e2e iterations.

## Evidence index

- Harness source: `dotnet/tools/NavPerf/` (standalone; not added to `Pencil2.sln`).
- Measurements: `.scratch/navperf/harness/results.md`, `raw.txt`, `measurements.md`.
- Page-side audit: `.scratch/navperf/findings-pages.md`.
- Data-layer audit + SQLCipher/P/Invoke benches: `.scratch/navperf/findings-data.md`, `.scratch/navperf/bench/`.
- No production or test source was modified; the harness was built from a byte-identical source copy
  under `.scratch/navperf/harness/build/repo` because the sandbox denies writes under `dotnet/**`.
  That copy (~100 MB) can be deleted once re-runs are no longer needed.
