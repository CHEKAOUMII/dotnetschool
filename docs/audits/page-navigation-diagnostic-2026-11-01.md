# Pencil2 page-navigation performance diagnostic

Date: 2026-11-01. Scope: current working-tree source, Computer Use observations from this chat, a new isolated database experiment, and explicitly identified historical workspace measurements. This is a diagnostic report; no production fix has been applied.

## Finding

**The confirmed source-level defect is that navigation starts page activation inline on the WPF dispatcher before the new page has had an opportunity to paint. Import Center performs its refresh through that path without moving database and mapping work off the dispatcher.** SQLite calls with `Async` names can complete synchronously, so awaiting them does not provide the scheduling boundary the UI needs.

This explains the visible symptom: the sidebar indicates the destination while the previous page remains on screen until activation yields or finishes. Every navigation constructs a new view-model, so returning to Import Center repeats its initialization and refresh work.

**Attribution limit:** this establishes the blocking mechanism and repeated-work path. It does not establish which individual query, JSON operation, binding update, or initialization accounts for most of the several seconds observed in the live app. Earlier workspace measurements also leave that internal hotspot unresolved. Reporting a specific expensive query as the proven cause would exceed the evidence.

## 1. Symptoms reproduced in the live app

The signed-in app showed school year 2026/2027, the secondary-collegial cycle, and 877 students. Import Center displayed 88 ministry teachers and a FET card showing 35 teachers and 13 unmatched entries. These are contextual counts, not a captured database dump.

| Route | Observation | Interpretation |
|---|---|---|
| Home → Import Center, attempt 1 | Previous home content still visible in the snapshot returned about 3.275 s after starting the click; Import Center visible at the next observation, about 6.401 s after starting the click | Destination selection precedes visible content replacement |
| Home → Import Center, attempt 2 | Previous home content still visible at about 3.290 s; Import Center visible at the next observation, about 8.522 s | Delay repeats on a return visit |
| Student List → Import Center through the Import button | Previous student-list content still visible at about 3.274 s | Reproduces through another entry point; not confined to the sidebar route |
| Import Center → Home | Populated home page visible in the first snapshot at about 2.018 s | Faster observed return; does not prove the page always takes this long |
| Another return to Home | Loading state visible at about 0.676 s; populated at the next observation, about 4.776 s | Home can paint before its data is ready |
| Import Center → Student List | Populated student list visible in the first snapshot at about 1.697 s | List was ready by the first observation |
| Initial Student List visit | Loading state, followed by 877 students; exact completion instant was not sampled | Data-load latency is present separately from navigation latency |
| Student files, movements, daily absences, absence analytics | Destination visible in the first snapshots during the earlier pass | No multi-second stale-content state established for those routes in that pass |

These are observation timestamps, **not precise application latency measurements**. They include input injection, state capture, and screenshot overhead. Later snapshots were separated by tool/model turnaround. The 6.401 s and 8.522 s values are times at which completion was observed, not exact completion durations. The screenshots demonstrate delayed replacement, but do not by themselves prove that all mouse/keyboard input was blocked during the entire interval.

## 2. Source trace from click to paint

```text
ShellViewModel.NavigateAsync
  → NavigationService.NavigateAsync
    → factory(): create a fresh destination view-model
    → CurrentViewModel / CurrentPageId assigned
    → Navigated event raised synchronously
      → ShellViewModel.OnNavigated
        → selected navigation item updated
        → CurrentContent assigned
        → ActivatePageCommand.Execute
          → ActivatePageAsync
            → DatabaseLifecycle.RunSharedAsync
              → ImportCenterViewModel.ActivateAsync
                → RefreshStateAsync
                → ResumePendingImportAsync
    → previous view-model disposed
```

Source anchors:

- [NavigationService.NavigateAsync](../../dotnet/src/Pencil2.App/Navigation/Navigation.cs): fresh `factory()` call, synchronous event invocation, and disposal of the previous view-model.
- [ShellViewModel.OnNavigated / ActivatePageAsync](../../dotnet/src/Pencil2.App/Shell/ShellViewModel.cs): selection/content assignment followed immediately by activation command execution. Activation awaits preserve the UI context.
- [PageViewModel.RunGuardedAsync](../../dotnet/src/Pencil2.App/Common/Mvvm/PageViewModel.cs): the command wrapper calls its delegate directly; marking a command busy does not schedule its work on another thread.
- [DatabaseLifecycle](../../dotnet/src/Pencil2.App/Services/DatabaseLifecycle.cs): the shared database gate governs access; it is not a worker-thread dispatcher.
- [ShellWindow.RegisterPageTemplates](../../dotnet/src/Pencil2.App/Shell/ShellWindow.xaml.cs): implicit templates construct page views. A content-property assignment is not a completed render.

An `async` method executes inline until it reaches an await whose operation is actually incomplete. `ConfigureAwait(false)` in a repository does not move already-synchronous work onto a worker thread. Likewise, `CurrentContent = ...` queues binding/layout/render consequences; it does not force a frame to be presented before the next statement.

## 3. Import Center work performed on entry

[ImportCenterViewModel.ActivateAsync](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs) always calls `RefreshStateAsync`, then checks for a pending import to resume. The ordinary no-pending-import route already performs the following work:

1. Read school identity and active school year; build destination context.
2. Count students for that destination.
3. Load the year's teachers and count ministry-source teachers.
4. Read saved timetable JSON and parse it for card counts.
5. Load subject mappings: resolve destination, read timetable again, parse JSON, read subject aliases and teachers, categorize the catalog, and construct subject rows.
6. Load unresolved teacher mappings: resolve destination, read/parse timetable again, load teachers and aliases when unresolved keys exist, then build resolutions and candidate lists.
7. Count grades and absences when the corresponding services are available.
8. Update card availability and load recent import audit entries; potentially query undo eligibility.

Sources: [ImportCenterViewModel.RefreshStateAsync / RefreshCardsAndCountsAsync / LoadRecentImportsAsync](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs), [RefreshTeacherAndTimetableCardsAsync / RefreshFetMappingsAsync](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.Fet.cs), [FetSubjectMappingService.GetAllAsync](../../dotnet/src/Pencil2.Application/ImportCenter/Fet/FetSubjectMappingService.cs), and [FetTeacherMappingService.GetUnresolvedAsync](../../dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTeacherMappingService.cs).

The mapping work is requested even with `openWhenUnresolved: false`. That flag controls whether the mapping panel opens; it does not skip loading or constructing mapping rows. Audit history is also loaded during activation even when its expander is closed.

There are three identifiable timetable reads/parses on the populated FET path: card counts, subject mappings, and teacher mappings. These are confirmed duplicated work, but their absolute cost on the live database is not measured.

There is also notification amplification: the Import Center view-model's `OnPropertyChanged` override invalidates many commands for every view-model property change. Mapping/audit rows are added to observable collections individually. Both add UI-side work; neither has been demonstrated to dominate the delay.

## 4. Why Home and Student List behave differently

### Home

[DashboardViewModel.RefreshAsync](../../dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs) reads the active year/cycle, then runs its main snapshot query inside `Task.Run`. It returns to the UI context to apply the snapshot. This provides an actual asynchronous boundary, allowing the loading state to render while the main query runs.

[StudentDashboardQuery.GetSnapshotAsync](../../dotnet/src/Pencil2.App/Dashboard/StudentDashboardQuery.cs) loads student records and movement statistics, then computes summary and age/risk distributions. Navigation creates a new VM and reruns this work. There is therefore a data-refresh cost even when the UI remains responsive. No live operation-level timing proves that its roster query or projection is the dominant Home delay.

### Student List

[StudentsListViewModel.LoadAsync](../../dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs) restores filters and loads the **whole matching roster** plus filter options on a worker task, then applies filters/pagination on the UI context. Displaying 25 rows does not mean only 25 records were loaded. With the observed dataset, the page reported 877 students.

The current implementation trades a full reload on navigation for in-memory filtering/paging afterward. Filter-file I/O, bound-state application, and view creation still have UI-side costs. These are source-backed contributors, not individually timed live hotspots.

## 5. New controlled experiment: connection cost and synchronous completion

A disposable fixture used the production `SqliteConnectionFactory.ApplyKeyAndPragmasAsync` and production SQLCipher provider. It created a one-row database with a randomly generated key, performed 20 sequential logical opens plus count queries in three passes, then compared 20 queries on a retained connection. It did not read the user's database or credential files. Fixture databases were removed after the run; the diagnostic source is retained at [.scratch/navigation-perf-diagnostic/Program.cs](../../.scratch/navigation-perf-diagnostic/Program.cs).

| Mode | Pass 1, 20 opens + queries | Pass 2 | Pass 3 | Setup tasks already completed on return |
|---|---:|---:|---:|---:|
| Plaintext | 4.7 ms | 1.1 ms | 1.0 ms | 20/20 in every pass |
| Encrypted, pooled | 3.9 ms | 4.5 ms | 4.2 ms | 20/20 in every pass |

Twenty queries after retaining an initialized connection took 0.4 ms for plaintext and 0.3 ms for encrypted mode.

**What this establishes:** pooled encrypted connection setup alone does not inherently cost seconds; an `Async` setup method can finish synchronously and provide no UI scheduling boundary.

**What this does not establish:** live EF query time, live mapping time, physical-connection creation cost, live lock contention, or exact dispatcher stall duration. The pool was warmed by fixture creation, and the fixture is much smaller than the user's data.

Re-run against the current built app dependencies:

```powershell
dotnet exec --runtimeconfig dotnet/src/Pencil2.App/bin/Debug/net10.0-windows/Pencil2.App.runtimeconfig.json --depsfile dotnet/src/Pencil2.App/bin/Debug/net10.0-windows/Pencil2.App.deps.json dotnet/src/Pencil2.App/bin/Debug/net10.0-windows/NavigationDiagnostic.dll
```

The diagnostic assembly was compiled directly with the installed SDK against the existing production binaries after normal project restore failed in this environment. The command requires that diagnostic assembly to remain in the build output. No production source was changed to run it.

## 6. Historical workspace evidence, not a new live measurement

An existing [NavPerf diagnosis](../../.scratch/navperf/diagnosis.md) and [probe results](../../.scratch/navperf/harness/results-probe.md) were discovered during this investigation. They describe a standalone production-DI/WPF harness with synthetic data and an earlier working-tree copy. They must not be presented as timings from today's 877-student session.

The saved probe report records Import Center warm activations around 2.5–2.8 s, versus layout around 0.13–0.16 s, and attributes the long interval to the synchronous prefix of activation. Its direct-service checks are much shorter, and its own conclusion explicitly leaves the internal multi-second hotspot unresolved. The saved reports also contain markedly different immediate-repeat results. That discrepancy prevents assigning all of the delay to SQL queries or one-time initialization based on those artifacts alone.

Historical cached-swap measurements skip fresh construction/activation work. They demonstrate the speed of reuse in that experiment; they do not prove that caching alone preserves correct freshness or removes the cost when activation is rerun.

## 7. Page coverage and limits

The [page registry](../../dotnet/src/Pencil2.App/Navigation/PageRegistrations.cs) currently contains 30 registrations, including setup. Its comment saying 25 shipped views is stale. The following accounts for every registration; this is not a claim that every workflow was exercised in the live UI.

| Registered page(s) | Evidence in this investigation |
|---|---|
| `index` | Live navigation/loading observations; source trace of background snapshot load |
| `students-list` | Live loading and repeat-return observations; source trace of full roster/filter load |
| `settings-imports` | Reproduced stale-content transition through two entry points; detailed activation trace |
| `students-files`, `students-movement`, `absence-daily`, `absence-analytics` | Live destination snapshots in the earlier pass; no exact dispatcher timing |
| `students-register`, `students-status`, `student-profile-prototype` | Registration verified; exhaustive live timing not performed |
| `absence-students`, `absence-weekly`, `absence-correspondence` | Registration verified; exhaustive live timing not performed |
| `grades-sheets`, `grades-results` | Registration verified; exhaustive live timing not performed |
| `exams-schedule`, `exams-rooms`, `exams-proctors` | Registration verified; exhaustive live timing not performed |
| `teachers-list`, `inspectors`, `staff-attendance`, `compensation-tracking`, `staff-daily-report`, `tracking-teachers-performance` | Registration verified; exhaustive live timing not performed |
| `timetable`, `reports-forms` | Registration verified; availability depends on required ports; live timing not performed |
| `settings-school`, `settings-users`, `settings-defaults` | Registration verified; earlier synthetic measurements exist for some, but no current exhaustive live timing |
| `setup` | First-run window observed earlier; outside signed-in navigation timing scope |

## 8. Remediation plan and acceptance checks

1. **Separate reads/calculations from bound UI updates.** For Import Center, build a destination/card/mapping snapshot on a worker task, using independent short-lived contexts. Apply the finished snapshot on the dispatcher. Do not wrap the entire existing activation in `Task.Run`: it mutates bound collections and properties.
2. **Reduce entry work.** Share one timetable snapshot and teacher directory within a refresh; load mapping details and history when needed. Keep card totals fresh without rebuilding every hidden detail.
3. **Make notification invalidation specific.** Invalidate commands only when their dependencies change; replace large bound collections in batches where practical.
4. **Evaluate reuse after measuring.** Cache safe read snapshots or page instances with explicit invalidation for school-year/cycle/session changes and imports. Respect cancellation, unsaved edits, disposal, and memory usage. Caching is not a substitute for keeping work off the dispatcher.
5. **Retain Home/List responsiveness while reducing reload cost.** Reuse appropriately invalidated roster/snapshot data or use more focused queries if operation-level measurements justify it.

Suggested acceptance targets, not measured outcomes: navigation command returns within 100 ms on warm routes; no dispatcher stall above 100 ms; destination/loading state appears promptly; final card counts, roster, and dashboard values remain correct. Compare the same database, context, route order, window size, and first/repeat visits before and after a change.

The remaining profiling task is precise: record one correlation ID per navigation and time VM construction, gate wait, context reads, counts, each FET mapping service, collection application, and first render. Capture dispatcher latency and CPU stacks during the reproduced Home → Import Center route. This will distinguish synchronous database/initialization work from mapping CPU and UI notifications without guessing from method names.

## Conclusion and confidence

- **Confirmed observation:** repeat delayed replacement when opening Import Center from both Home and Student List.
- **Confirmed source defect:** page activation can execute synchronously on the dispatcher inside the navigation event before paint; Import Center has no worker boundary for its refresh.
- **Confirmed repeated work:** fresh VMs on each navigation, repeated refresh, duplicated FET reads/parses, and eager hidden mapping/history preparation.
- **Measured control:** warm pooled SQLCipher setup is inexpensive in the fixture and completed synchronously.
- **Still unknown:** which individual operation dominates the live multi-second activation, and complete live timings for all registered pages.

The UI-blocking activation path is the defensible source cause of the freeze mechanism. A fully quantified root cause for the elapsed seconds requires the targeted live trace above. The report deliberately does not promote an unmeasured operation to a proven bottleneck.

## Implementation follow-up

The findings above describe the original investigation. Page activation now yields
to the WPF dispatcher before starting, and Import Center performs its destination,
count, and FET reads off the dispatcher before applying bound state. FET mapping
services share the timetable and teacher snapshot; mapping details and import
history are loaded on demand. Hidden detail panels are also created on demand.

Live profiling and verification of the suggested dispatcher-stall target remain
outstanding. Home and Student List snapshot caching was not added without the
operation-level evidence and invalidation design described in the plan.
