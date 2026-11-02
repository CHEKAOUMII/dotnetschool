---
name: wpf-slow-page-diagnosis
description: Diagnose and fix slow page, window, or view loading in WPF (.NET / .NET Framework) desktop apps, including data-heavy apps such as school, student, attendance, grade, or timetable management systems. Use this skill whenever the user says a WPF page, window, UserControl, DataGrid, or ListView is slow to open, freezes, lags, hangs on navigation, or takes a long time to load or start, even if they don't say "performance". Also use it when they paste XAML, code-behind, a ViewModel, or Entity Framework queries and ask why something is slow, or ask how to add loading spinners, async loading, paging, or virtualization in WPF.
---

# WPF slow page diagnosis

Slow WPF pages almost always come from one of three places: **data loading** (database, network, ORM), **UI rendering** (visual tree, DataGrid, images, bindings), or **one-time warm-up** (first query, first window, JIT). Guessing wastes the user's time because the fixes for each are completely different, so the goal is to work out which bucket the problem is in, using measurements or evidence from the code, and only then recommend fixes.

Reply in the language the user writes in. Many users of this skill are not native English speakers, so keep explanations plain and short, and let the code carry the detail.

## Workflow

### 1. Gather only what is missing

Check what the conversation already tells you before asking anything. The facts that change the diagnosis are:

- Which page or window is slow, and what it shows (list, grid, dashboard, report)
- Slow on the **first** open only, or on **every** open
- Roughly how many rows are displayed or queried
- Data access: EF Core, EF6, Dapper, ADO.NET, or an API; where the database lives (local file, LAN server, cloud)
- Pattern: MVVM or code-behind; .NET version
- Debug build or Release build

Ask at most two or three of these in one message, and give a best-effort answer in the same message when you can. If the user pasted code, skip the questions and start reviewing.

### 2. Decide which bucket the problem is in

Give the user this quick split test. It takes two minutes and removes most of the guessing.

```csharp
var sw = Stopwatch.StartNew();
var data = await LoadDataAsync();          // the data call only
Debug.WriteLine($"Data: {sw.ElapsedMilliseconds} ms");

sw.Restart();
Students = new ObservableCollection<Student>(data);
await Dispatcher.Yield(DispatcherPriority.ContextIdle);  // wait until the UI has rendered
Debug.WriteLine($"UI: {sw.ElapsedMilliseconds} ms");
```

| Result | Bucket | Read next |
|---|---|---|
| Data time is large | Data loading | `references/data-layer.md` |
| Data is fast, UI time is large | UI rendering | `references/ui-rendering.md` |
| Only the first open is slow | Warm-up | "Warm-up" section below |
| Slow only under the debugger | Debug overhead | Ask the user to retest a Release build run without the debugger (Ctrl+F5) |

If the user cannot measure, use the red-flag scan below to make a ranked guess and say clearly that it is a guess.

### 3. Scan pasted code for red flags

When code is available, look for these first. They are the most common causes and are quick to spot:

- Database or file calls in a constructor, `Loaded` handler, or property getter that run synchronously on the UI thread
- `.Result`, `.Wait()`, or `.GetAwaiter().GetResult()` on a task (freezes the UI and can deadlock)
- `ToList()` or a loop that queries inside the loop (N+1 pattern); navigation properties read in a loop with lazy loading on
- Loading a whole table with no `Where`, `Take`, or paging
- `ObservableCollection.Add` inside a loop while the collection is already bound
- A `DataGrid` or `ListView` inside a `ScrollViewer` or `StackPanel` (this disables virtualization)
- Converters, getters, or `DataTemplate` triggers that do real work or touch the database
- Large images loaded at full size, or `DropShadowEffect` on many items
- A new page, window, or `DbContext` with a large model created on every navigation

### 4. Recommend fixes in order of payoff

Rank by expected improvement divided by effort. Usually that means: stop blocking the UI thread, stop loading unneeded data, then fix rendering. Do not list every possible optimization; name the one to three that match the evidence.

For each fix, show a small before-and-after code snippet that fits the user's pattern (MVVM or code-behind), not a generic one. Prefer `async`/`await` with the ORM's own async methods (`ToListAsync`) over `Task.Run` when the ORM supports it.

### 5. Tell the user how to verify

End with one concrete check: the same Stopwatch numbers before and after, or a profiler run. A fix that is not measured is only a hope.

Profiling options, simplest first: the Stopwatch split above, the Visual Studio Performance Profiler (CPU Usage and .NET Async tools), the Output window for binding errors, `dotnet-trace` or PerfView for deeper work, and Snoop or the Live Visual Tree to inspect the element count.

## Warm-up (slow only on first open)

- EF builds and caches its model on the first query, which can take seconds. Fix: run a trivial query (`await db.Database.CanConnectAsync()` or a `Take(1)` query) on a background task during app startup or while the splash or login screen is showing.
- JIT and first-time XAML parsing add cost to the first visit of any page. Consider ReadyToRun or tiered compilation settings for .NET 6+ apps, and make sure the app is a Release build.
- Do not run warm-up on a `DbContext` that the UI later uses concurrently. `DbContext` is not thread-safe; give the warm-up its own instance.

## Patterns that fit school-management apps

These pages tend to be heavy, and each has a standard remedy:

- **Student, teacher, or parent lists:** server-side filtering and paging, project to a small DTO with `Select` (name, class, id) instead of loading full entities with photos and related collections.
- **Attendance and gradebook grids:** load one class and one date range at a time, never the whole year; virtualize rows and columns; load the cells in one query, grouped in memory, not one query per student.
- **Dashboards with many counts:** combine into one or a few queries, or load each card independently so the page appears immediately and cards fill in as they finish. If cards run in parallel, each needs its own `DbContext`.
- **Lookup data (classes, subjects, academic years, grading scales):** load once at startup and cache in memory; these rarely change.
- **Report cards and printable views:** build them on demand when the user clicks, not when the page opens.
- **Tabs on a page:** load a tab's data the first time it is selected, not all tabs at once.
- **Student photos:** store thumbnails, decode with `DecodePixelWidth`, and load lazily.

## Gotchas to mention when relevant

- Always show a loading indicator (`IsBusy` bound to a `ProgressBar` or overlay) so slow loads feel intentional while the real fix is made.
- `async void` is acceptable only for event handlers; use `async Task` elsewhere and handle exceptions, otherwise load failures disappear silently.
- Never modify a bound `ObservableCollection` from a background thread. Fetch on the background thread, then assign a new collection on the UI thread.
- If the user navigates away during a load, cancel it with a `CancellationToken` so stale results do not overwrite the new page.
- Caching pages with `KeepAlive` or reusing ViewModels avoids reloading, but stale data then needs an explicit refresh path.

## Response format

Keep the answer short and structured so a busy developer can act on it:

1. **Likely cause** (one or two sentences, with the evidence it is based on, or a clear note that it is a guess)
2. **Fix** (the top one to three changes, each with a short code snippet)
3. **How to verify** (the specific measurement to repeat)

Offer to review the full ViewModel, XAML, or query if it was not provided, instead of asking for everything up front.
