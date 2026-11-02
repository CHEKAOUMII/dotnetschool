# Data-layer audit — Pencil2 page-switch freezes

Scope: data layer reachable from page activation (Students list/card/profile, settings-school,
settings-users, settings-defaults, settings-imports, dashboard/index, teachers-list).
Read-only audit + throwaway measurement. **No production code was modified and no `dotnet build/run`
was executed**; the measurements load the app's already-built `bin/Debug` assemblies and its production
`e_sqlcipher.dll` directly (see `.scratch/navperf/bench/`).

Measurement environment: Windows x64, PowerShell 7.6.6 on .NET 10.0.12, SQLCipher **4.5.2 community**
(the exact native DLL the app ships), Microsoft.Data.Sqlite / EF Core **10.0.12** (the exact DLLs in
`dotnet/src/Pencil2.App/bin/Debug/net10.0-windows`), scratch encrypted DB ≈ **1.15 MB / 2 000 students**
plus users/identity/rules/audit/profile tables, and a 10k-row variant. Timings are medians of 5–10 runs.
Caveat: `bin/Debug` assemblies may differ from a Release build; fixed costs below are
Debug-build numbers and should be re-checked on a Release build by the harness owner.

---

## 1. Verdict (answer first)

**The data layer alone can NOT explain a whole-window freeze on EVERY switch once the process is warm.**
Measured steady-state costs are tiny: one repository read (lease → new `DbContext` → pooled connection
open → interceptor → query) is **~1.5–2.5 ms**; a simulated 11-operation activation is **~17 ms**;
the whole 2 000-row students roster is **~30–40 ms** (1 000 rows measured; data-dependent). Nothing in
the per-switch path re-derives the SQLCipher key or re-compiles EF query plans.

**But the data layer contains several genuine whole-window-freeze mechanisms with *fixed* (large) cost,
because page loading runs on the UI thread and the "async" EF/SQLite calls never yield:**

| Fixed cost (measured) | When it fires | On UI thread? |
|---|---|---|
| **~0.65–0.86 s** SQLCipher KDF when a **new physical connection** is opened (first page access) | first DB op after app start / after `SqliteConnection.ClearAllPools()` (lock-logout, backup, restore, rekey) / whenever the pool has to grow to a 2nd concurrent connection | **yes** for every page except the 3 that use `Task.Run` |
| **~0.7–1.0 s per *new EF query shape*** (first execution, Debug build; includes EF query compilation/JIT) | **first navigation to a page in a process** that uses that shape; settings-defaults ≈10–18 new shapes, settings-imports ≈9–10, student-profile ≈11, students-list/dashboard/teachers compile inside `Task.Run` so they don't freeze the UI | **yes** for settings-imports/settings-defaults/settings-school/student-profile/card |
| **~2.1–2.4 s** cold first query of the process (model build ~1.4–1.6 s + first-connection KDF + first plan compile) | startup/login — already paid before the shell is shown, not per switch | startup only |

So: **data layer explains long first-visit freezes and cold-pool freezes; it does not explain a
hundreds-of-ms freeze on every repeat switch.** For the every-switch symptom the remaining suspects are
UI-side (view/DataTemplate construction, layout/rendering) — page-analyst's domain — and the harness
should separate "data time" vs "UI time" on a warm repeat switch to confirm.

If the user's app actually opens a **new physical SQLCipher connection on each navigation** (e.g. pool
cleared between switches, a backup running, or queries issued concurrently), then the data layer *would*
produce a 0.65–0.86 s full-window freeze on every switch — this is the one hypothesis that would flip the
verdict, and it is measurable by the harness (count `SqlitePragmaInterceptor.ConnectionOpened` calls per
navigation / time `CreateDbContext` + first query).

---

## 2. Mechanism: the "async" data layer is synchronous on the calling thread

1. `ShellViewModel.OnNavigated` synchronously starts page activation on the UI thread:
   `NavigationService.NavigateAsync` constructs the VM **synchronously** (`Navigation.cs:287-317`,
   `factory()` at `:296`, returns `Task.FromResult`), then `NavigateCommand`/`OnNavigated`
   (`ShellViewModel.cs:568-582`) executes `ActivatePageCommand` (`ShellViewModel.cs:520-538`).
2. `DatabaseLifecycle.RunSharedAsync` takes the shared side; when uncontended, `SemaphoreSlim.WaitAsync`
   completes synchronously, so the page's `ActivateAsync` **continues on the UI thread**
   (`DatabaseLifecycle.cs:174-193`).
3. Every repository call is an EF Core async call (`ToListAsync`, `FirstOrDefaultAsync`, `CountAsync`).
   Microsoft.Data.Sqlite executes ADO.NET "async" methods **synchronously** and returns an
   already-completed task, so each `await` does not yield: the whole query runs on the UI thread.
   Measured proof from the production binaries:
   - `SqliteConnection.OpenAsync()` returned `IsCompleted == true` on return.
   - `SqliteCommand.ExecuteScalarAsync()` returned `IsCompleted == true` (call took 7.4 ms; the DB work
     had already happened synchronously).
   The codebase already knows this: `DashboardViewModel.cs:144-146` and
   `StudentsListViewModel.cs:374-377` carry comments saying exactly this and wrap the heavy queries in
   `Task.Run`. Only **3** page data paths do that: Dashboard (`DashboardViewModel.cs:149`),
   Students list (`StudentsListViewModel.cs:382-389`), Teachers list (`TeachersViewModel.cs:376`;
   detail/editor at `TeacherDetailViewModel.cs:311`, `TeacherEditorViewModel.cs:184`). **No `Task.Run`
   exists on the settings pages, student-profile or student-card paths** (verified by a whole-tree grep:
   remaining `Task.Run` uses are startup/shutdown/import-reader/password-slot only).
4. Every EF connection open re-runs `SqlitePragmaInterceptor.ConnectionOpened`
   (`Pencil2DbContextFactory.cs:29-39`, sync path `:41-55`; async path `:57-72`) →
   `SqliteConnectionFactory.ApplyKeyAndPragmas` (`SqliteConnectionFactory.cs:75-86`):
   `sqlite3_key` (`:114-131`) → 5 pragmas (`:133-138`, const at `:58-63`) →
   `SELECT count(*) FROM sqlite_master` validation (`:289-294`). All of it runs on the calling thread.

**Consequence:** each awaited EF call is a UI-thread block for its entire ADO.NET + EF duration.
The question is therefore purely "how much fixed + data work does one activation do?" — answered below.

---

## 3. Measured costs (throwaway bench, production native DLL + production assemblies)

Artifacts: `.scratch/navperf/bench/bench-results.txt`, `pool-results.txt`,
`ef-context-results.txt`, `ef-shape-results.txt` (scripts in same folder).

### 3.1 SQLCipher fixed cost per **new physical connection**
| Measurement | Median |
|---|---|
| new file connection: open + `sqlite3_key` + validate (first page access = KDF) | **676 ms** (min 605, max 731) |
| same with pragmas, no data query | **641 ms** |
| **plaintext** equivalent cycle (open + pragmas + validate + 2k roster) | **5.0 ms** → the 640–680 ms is crypto KDF, not SQLite open |
| `sqlite3_key` called **again on an already-keyed live handle** | **0.13 ms** (no KDF re-derivation) |
| first op after `SqliteConnection.ClearAllPools()` | **860.6 ms** (KDF re-paid) |

The key is a 32-byte random DB key (`DatabaseKeyManager.cs:46` `DbKeyBytes = 32`; tests pass 32 random
bytes to `ApplyKeyAndPragmas`, `SqlCipherProviderTests.cs:28`) handed to `raw.sqlite3_key(handle, key)`
(`SqliteConnectionFactory.cs:126`). SQLCipher treats it as a passphrase and runs its PBKDF2 KDF
(≈0.65–0.86 s on this machine; SQLCipher 4 defaults). It is therefore paid **once per new native handle**,
not per call (`0.13 ms` when re-applied to a keyed handle).

### 3.2 Connection pooling — proven to work (this is the crux)
Using the app's own Microsoft.Data.Sqlite 10.0.12 + provider + native DLL, with the **exact interceptor
sequence** (`sqlite3_key` → pragmas → `SELECT count(*) FROM sqlite_master` → query):
| op | time |
|---|---|
| op 0 (new physical connection) | **852.7 ms** |
| op 1…7 (same connection string, sequential) | **1.0–1.3 ms** each |
| after `ClearAllPools()`, next op | **860.6 ms** |
| warm pooled full op median | **0.80 ms** |

`SqliteConnectionStringBuilder.Pooling` default is **True** for the production binary (probe printed
`pooling_default=True`), and `SqliteConnectionFactory.BuildConnectionString` only sets `DataSource`
(`SqliteConnectionFactory.cs:65-69`), so it is not disabled.
`ClearPool/ClearAllPools` appear in the tree only in:
`DatabaseKeySource.Clear` (lock/logout; `DatabaseKeySource.cs:91-105`),
`SqliteConnectionFactory.TryValidateKey` (unlock/key validation; `:141-163`, clear at `:161`),
`Rekey` (`:242`, `:273`), and `EncryptedBackupService` (backup/restore; lines 85, 108, 181, 226, 252,
265, 490). **No page/navigation path clears a pool.** Startup backup only runs when migrations are
pending (`StartupCoordinator.cs:151-182`); otherwise not.

**Conclusion:** on the normal warm path the pool reuses one physical handle and the KDF is a
**once-per-process/after-clear** cost, not a per-navigation cost.

### 3.3 EF per-context / per-query costs (production `Pencil2DbContextFactory`, `EfSettingsStore`, …)
| Measurement | Result |
|---|---|
| first `CreateDbContext()` in process | **197–231 ms** (EF internal service-provider setup) |
| warm `CreateDbContext()` ×10 | **0.15 ms** median (options hash + cached provider/model) |
| model instance re-used across contexts | **yes** (`ReferenceEquals` true across 3 contexts) → model built once per process |
| first-ever query in process (cold: model build + first connection KDF + plan) | **2.14–2.40 s** (startup pays this before the shell) |
| warm repository read (`EfSettingsStore.GetAsync`: lease+context+open+interceptor+query) | **1.95 ms** median |
| warm `EfSchoolIdentityStore.GetAsync` (15-row table) | **0.94–2.3 ms** |
| simulated 11-op activation through EF | **16.7 ms** median |
| same 11 ops at raw ADO.NET level | **4.9 ms** → EF adds ≈1.1 ms/op |
| 100 sequential warm `EfSettingsStore.GetAsync` reads | **0.70 ms** median, **one 712.9 ms outlier** (>50 ms) — likely a new physical connection (KDF) or host CPU contention; see §9 residual unknowns |

### 3.4 First execution of a **new EF query shape** (plan compilation)
| Measurement (warm pool, so not KDF) | Result |
|---|---|
| first-ever `EfSchoolIdentityStore.GetAsync` (`ToDictionaryAsync`) | **846–1 059 ms**; same shape warm = **1.4–1.8 ms** |
| first-ever `EfUserAdminStore.ListAsync` (2 new shapes) | **661–1 641 ms**; same warm = **1.6–2.4 ms** |
| first-ever `EfStudentRepository.ListByYearAsync` (new shape) | **927–1 047 ms**; same warm 1 000 rows = **29–39 ms** |
| cached shape after `ClearAllPools` | **665–758 ms** (that one is the KDF) |

So in this **Debug** build, first execution of a page's query shape costs **~0.7–1.0 s**. EF caches plans
process-wide (model identical, warm calls 1.4–2.4 ms across brand-new contexts), so this hits **the first
navigation to each page**, not every switch. (Release builds should be materially cheaper; harness should
re-measure.)

### 3.5 Data-dependent query costs (raw SQL over encrypted DB, warm handle)
2k-row roster select = 2.2 ms; count = 0.07 ms; student-by-code = 0.4 ms; `school_identity` all = 0.02 ms;
users all = 0.03 ms; recent audit (`IN 4 types ORDER BY utc_at DESC LIMIT 15`) = 0.59 ms; active rule set =
0.04 ms; coefficients = 0.03 ms; profile tabs = 0.03 ms; **10k-row roster = 61 ms**; 10k count = 0.25 ms.
Even with EF materialisation: 1 000-row roster warm ≈ 30–40 ms (Debug).
→ At the user's ~3.4 MB DB, query work itself is **single-digit-to-low-tens of ms**; it only becomes
noticeable as data grows (see §7).

---

## 4. Connection / context / DI facts (Lead's questions)

- `IDbContextFactory<Pencil2DbContext>` is **singleton** (`ServiceCollectionExtensions.cs:44-54`);
  `AmbientDbScope` singleton (`:55-56`); `IUnitOfWork` **transient** (`:57`) but the App decorates it with
  `GatedUnitOfWork` (`AppHostFactory.cs:145-147`); **repositories are transient** (`:61-99`) as is
  `ISchoolIdentityStore` (`:87`); `EfStageRuleSetStore` is a **singleton** (`AppComposition.cs:212`),
  `ImportStageStore` singleton (`:177`), page VMs transient.
- **Every repository operation outside a unit of work creates its own `DbContext`**:
  `AmbientDbScope.Lease()` returns `_factory.CreateDbContext()` when no ambient unit
  (`AmbientDbScope.cs:31-37`), disposed via `DbContextLease` (`DbContextLease.cs:25-45`). Inside
  `EfUnitOfWork` all repositories share one context + one transaction (`EfUnitOfWork.cs:22-55`), but
  **page loads are read-only and use no unit of work** → one context per repository call.
- `Pencil2DbContextFactory.CreateDbContext()` builds **fresh `DbContextOptions` + a fresh
  `SqlitePragmaInterceptor` instance per context** (`Pencil2DbContextFactory.cs:125-138`). Measured cost:
  warm 0.15 ms; EF's internal service provider and model are cached (same model reference across
  contexts), so **there is no model rebuild per context**.
- No `IModelCacheKeyFactory` override and no `UseModel` in `Pencil2DbContext.OnConfiguring`
  (`Pencil2DbContext.cs` has no `OnConfiguring`; `OnModelCreating` at `:46-53`).
- **The key provider is cheap**: the interceptor calls `_keyProvider()` per open (`:45`/`:61`), registered
  as `() => keySource.Key` (`AppHostFactory.cs:142`), which is a lock + 32-byte clone
  (`DatabaseKeySource.cs:14-24`) — sub-millisecond, not the expensive part; the expensive part is the
  SQLCipher KDF inside `sqlite3_key`/first page read.
- **No eagerly-created `DbContext` at VM construction.** VM constructors only store DI dependencies and
  build commands (e.g. `StudentsListViewModel.cs:65-120`, `StudentProfileViewModel.cs:61`,
  `ImportCenterViewModel.cs:93-189`, `StageRulesViewModel` ctor); repositories' constructors create only
  an `AmbientDbScope` (`EfIdentityStores.cs:55-63`, `EfStudentRepository.cs:24-32`,
  `EfStageRuleSetStore.cs:19-23`) — no connection. All DB work happens inside async service methods.
  (Note: because `NavigationService.NavigateAsync` runs `factory()` synchronously on the UI thread, any
  future ctor DB work would block — none found today.)
- **Lazy loading is not used anywhere** (grep for `LazyLoading|UseLazyLoadingProxies` = 0 hits), so no
  per-row hidden queries. **No N+1 pattern found** in the audited read paths (card/profile group rows in
  memory). There are, however, redundant reads (§5.4).

---

## 5. Per-page activation traces — which awaited EF calls run on the UI thread, and how many opens

Every `await` below is a synchronous UI-thread block (see §2). "opens" = `DbContext` leases/EF connection
opens (= interceptor runs), each of which is ~1–2 ms warm and 0.65–0.86 s if it needs a **new physical
connection**.

### 5.1 settings-imports (`ImportCenterViewModel`, `IPageActivation`, runs on **every** switch)
`ImportCenterViewModel.cs:192-196` → `RefreshStateAsync` (`:597-621`):
| # | call | file:line | opens |
|---|---|---|---|
| 1 | `_schoolIdentityStore.GetAsync` (whole `school_identity`) | `EfIdentityStores.cs:65-72` | 1 |
| 2 | `_schoolYearProvider.GetActiveAsync` → `AppSession` → identity store again | `Session.cs:184-218` | 1 |
| 3 | `_studentRepo.CountTotalAsync` | `EfStudentRepository.cs:166-172` | 1 |
| 4 | `_teacherImportStore.ListByYearAsync` (whole year teachers) | `ImportCenterViewModel.Fet.cs:204` | 1 |
| 5 | `_timetableDataStore.GetAsync` | `ImportCenterViewModel.Fet.cs:222` | 1 |
| 6 | `FetTeacherMappingService.GetUnresolvedAsync`: year-provider identity read + **2nd timetable read** + teacher-directory read | `FetTeacherMappingService.cs:107-133` (`:157`, `:116`, `:130`) | 3 |
| 7 | `_gradeService.CountAsync` | `EfGradeStore.cs:84-90` | 1 |
| 8 | `_absenceService.CountAsync` | `EfAbsenceRepository.cs:587-595` | 1 |
| 9 | `_auditReader.ListAsync(["Student","Grade","Absence","ImportRun"], 15)` | `ImportCenterViewModel.cs:753-757`; `AuditReader.cs:149-152` | 1 |
| 10 | `_gradeUndo.ListUndoableAsync` (only when grade audit rows exist — typical) | `ImportCenterViewModel.cs:778-780` | 1–2 |
|  | **total** | | **≈12–14 opens / queries on the UI thread, every activation** |

Warm cost: 12–14 × ~1.5–2.5 ms ≈ **~20–35 ms**, all data ~1 ms each → UI hitch, not a seconds-long freeze.
First navigation in a process: new shapes (identity/user/audit/timetable/teacher/grade/absence + undo)
≈ 8–10 × 0.7–1.0 s = **several seconds freeze** (Debug build). Duplicated reads: school_identity ×2–3,
timetable ×2.

### 5.2 settings-defaults (`StageRulesViewModel`, `IPageActivation` — **first visit only**)
`StageRulesViewModel.cs:398-399` guards on `IsInitialized`; repeat switches do **0 DB ops**.
First visit `LoadAsync` (`:401-462`):
- `schoolYears.GetActiveAsync` (`:410`) → identity read (`Session.cs:184-218`) = 1
- `referenceData.GetCatalogsAsync` (`:439`) → `EfReferenceDataService.cs:81-124` = **4 queries/opens**
- `LoadTabDataAsync` (`:725-733`): coefficients = 2 opens (`EfReferenceDataService.cs:128-…` FindActiveSet + rows),
  exam counts = 2, weights = 2, labels = 3 (`:430-450`), missing rules = 5–7 (`:296-329`: header + 3 queries +
  labels + contexts), change log = 1 (`:477-490`)
- **total ≈ 19–22 opens/queries on the UI thread**. Counting the distinct LINQ expressions (catalogs 4,
coefficient header+rows 2, exam header+rows 1 new, weight header+rows 1 new, labels 3, missing-rules
header+rows+labels+contexts 5–6, change log 1) gives roughly **10–18 distinct new query shapes** on the
first visit. At the measured 0.7–1.0 s per new shape this is a multi-second (worst case >10 s) UI-thread
freeze on first visit in the Debug build, plan-compile dominated; an exact number should be measured by the
harness. Warm equivalent ≈ 40–55 ms. This page is the single largest data-layer first-visit hazard.

### 5.3 settings-school (`SchoolIdentityViewModel`, every switch)
`SchoolIdentityViewModel.cs:111` → `LoadAsync` (`:129-151`): `_store.GetAsync` = **1 open/query**, warm
~1–2 ms; shape already compiled at login (`AppSession.InitializeAfterLoginAsync` reads identity,
`Session.cs:87-92`).

### 5.4 settings-users (`UsersAdminViewModel`)
**No `IPageActivation`** (`UsersAdminViewModel.cs:12`) and no view `Loaded` hook (whole-tree check) →
**0 DB work on navigation**. `LoadCommand` (button, `UsersAdminViewModel.cs:60-65`) → `UserAdminService.ListAsync`
(`UserAdmin.cs:121-125`) → `EfUserAdminStore.ListAsync` (`EfIdentityStores.cs:327-335`): **2 opens**
(all users + all `user_cycle_access`, whole-table loads, tiny rows). First button press pays 2 shape
compiles; navigation itself does nothing.

### 5.5 students-list (`StudentsListViewModel`, every switch)
`StudentsListViewModel.cs:352-353` → `LoadAsync` (`:363-428`):
- `_yearProvider.GetActiveAsync` (`:370`) → identity read = **1 UI-thread open** (warm ~1–2 ms).
- everything else is inside `Task.Run` (`:382-389`): `ListAllAsync` (roster + sections-derived levels:
  `StudentListQuery.cs:448-453`, `496-509` → `EfStudentRepository.ListByYearAsync` +
  `SectionLevelProvider.cs:21-32`) **and** `GetFilterOptionsAsync` which reloads the roster **again**
  (`StudentListQuery.cs:455-467` + `:482-494`) → 4 queries, but on the thread pool (UI stays responsive;
  page just takes longer to appear). In-memory filter/sort/page runs on the UI thread afterwards
  (`:630-664`) but over ≤ a few thousand rows (~1–3 ms).
→ **UI-thread data cost per switch ≈ 1 open ≈ 2 ms.** Data layer is not the students-list freeze cause.

### 5.6 student-profile (`StudentProfileViewModel`, every switch)
`StudentProfileViewModel.cs:187-212` then `LoadAsync` (`:310-385`):
| # | call | file:line | opens |
|---|---|---|---|
| 1 | `_schoolYears.GetActiveAsync` → identity read | `Session.cs:184-218` | 1 |
| 2 | `_students.ListByYearAsync` — **whole year roster just to fill the picker** | `StudentProfileViewModel.cs:198-202`; `EfStudentRepository.cs:48-57` | 1 (2k rows ≈ 30–40 ms) |
| 3 | `_profileQuery.BuildAsync`: student by code | `StudentProfileQuery.cs:45` | 1 |
| 4 | enrollments by code | `:56` | 1 |
| 5 | grades by student | `:80` (`EfGradeStore.ListByStudentAsync`) | 1 |
| 6 | `rules.GetActiveAsync` (`IStageRuleSetStore`, **4 queries on one lease**) | `StudentProfileQuery.cs:87`; `EfStageRuleSetStore.cs:29-86` | 4 |
| 7 | absences by student | `StudentProfileQuery.cs:122` | 1 |
| 8 | profile tabs (`ProfileTabService.GetAllTabsAsync`) | `ProfileService.cs:169-186` | 1 |
|  | **total** | | **≈11 opens/queries on the UI thread + whole roster** |

Warm cost ≈ 11 × ~2 ms + 30–40 ms roster ≈ **~55–70 ms** UI block (Debug, 1k rows; ~2k rows ≈ 80–100 ms).
First visit: ~10 new shapes ≈ **several seconds**. This is the "Students page" that most plausibly has a
*data-layer* first-visit freeze; repeat switches are only a sub-100 ms hitch.

### 5.7 student card dialog (opened from students-list; runs when the dialog opens)
`StudentsListViewModel.cs:470-498` → `StudentCardQuery.BuildAsync` (`StudentCardQuery.cs:76-168`):
absences (`:187-219`) 1 + grades (`:94-95`) 1 + `rules.GetActiveAsync` (`:170-185`,
`EfStageRuleSetStore.cs:29-86`) **4** = **≈6 UI-thread opens/query** plus in-memory grouping; warm ~10–15 ms,
first use pays 6 shape compiles.

### 5.8 dashboard/index and teachers-list (the "fast" pages)
- Dashboard: `DashboardViewModel.cs:137-151` — 2 UI-thread reads (`_years.GetActiveAsync`,
  `_cycles.GetActiveAsync`; the latter in-memory) then **`Task.Run(_query.GetSnapshotAsync)`**. UI-thread
  data cost ≈ 1–2 ms; the multi-query snapshot runs off-thread.
- Teachers: `TeachersViewModel.cs:404-416` — 1 UI-thread `GetActiveAsync`, then
  `Task.Run(() => _teachers.List(year))` (`:376`) over the **synchronous** teacher repository
  (`EfTeacherRepository.cs:10` comment). UI-thread data cost ≈ 1–2 ms.
Both pages still pay the **first-visit shape compiles** (and Dashboard's multi-query snapshot can open more
than one physical connection if it runs queries concurrently → each new physical connection = 0.65–0.86 s
KDF, off-thread but delaying the page a lot on first visit).

### 5.9 Other students pages
`students-status`, `students-files`, `students-movements` are **not `IPageActivation`** (class declarations
in `StudentsStatusViewModel.cs:14`, `StudentFilesViewModel.cs:11`, `StudentMovementsViewModel.cs:11`) and no
view `Loaded` hook → **no DB work on navigation**; data loads only from their Load buttons
(`StudentsStatusViewModel.cs:34`, `StudentFilesViewModel.cs:25`, `StudentMovementsViewModel.cs:25`).

---

## 6. Whole-table loads, in-memory filtering, N+1, lazy loading

| Finding | Evidence | Cost class |
|---|---|---|
| Students roster loaded whole, then filtered/sorted/paged **in memory** on the UI thread | `StudentListQuery.cs:472-479` (`QuerySortedAsync`), `:496-509` (`LoadRosterAsync`), `StudentListFiltering.Apply/Sort/Page` `:147-219`; applied in `StudentsListViewModel.cs:630-664` | data-dependent (2k rows fine; becomes the dominant cost at 10k+) |
| Students roster loaded **twice** per students-list activation (list + filter options) | `StudentsListViewModel.cs:382-389` → `StudentListQuery.cs:448-453` and `:455-467`; both call `LoadRosterAsync` | fixed per activation (redundant) |
| Student-profile loads the whole year roster on the UI thread, only for the picker, even when a specific student was requested | `StudentProfileViewModel.cs:198-202` | data-dependent, UI thread |
| Users page loads whole `users` + whole `user_cycle_access` tables | `EfIdentityStores.cs:327-335` (`ListAsync`) | tiny today; grows with user count only |
| Stage-rules page loads all rule rows for cycle then filters in memory | `EfReferenceDataService.GetCoefficientsAsync` (`:128-…`), `StageRulesViewModel.cs:739-751` | data-dependent (rules are small) |
| N+1 queries | none found in these read paths; card/profile do in-memory grouping per subject (`StudentCardQuery.cs:105-159`, `StudentProfileQuery.cs:80-107`) | n/a |
| Lazy loading | not used anywhere (no `UseLazyLoadingProxies`); global soft-delete filters only (`Pencil2DbContext.cs:46-53`) | n/a |
| Redundant duplicate reads | school_identity read 2–3× per imports activation (§5.1), timetable read twice, roster twice (§5.5) | fixed per activation |
| Tracking | reads use `AsNoTracking` consistently in the audited stores (`EfIdentityStores.cs:33,69,331`, `EfStageRuleSetStore.cs:46,58,66,73`, etc.) | n/a |

**Sync `ToList()`/`SaveChanges()` wrapped in `Task.FromResult`:** not found in the audited page-load paths
(the legacy synchronous teacher/staff/profile service code that the status doc mentions has since been
wrapped in `Task.Run` by the VMs — `TeachersViewModel.cs:376`, `TeacherDetailViewModel.cs:311`,
`TeacherEditorViewModel.cs:184`; the absence repository is now genuinely async, `EfAbsenceRepository.cs:587-595`).

---

## 7. Index coverage (filtered/joined columns)

Indexes present (EF model config, matches migrations):
- `students`: unique partial `(code, school_year)` where `deleted_at IS NULL`
  (`StudentEntityConfiguration.cs:37`); `(school_year, cycle_code, normalized_full_name)` (`:40`);
  `(school_year, cycle_code, section)` (`LookupIndexConfigurations.cs:24`);
  `(school_year, cycle_code, status)` (`:25`).
- `grades`: unique `(school_year, student_code, subject_code, assessment, semester)` (covers the
  profile/card student lookups through the leading year+code) and `(school_year, cycle_code,
  subject_code, semester)` (`LookupChildEntityConfigurations.cs:77-88`).
- `student_profile_data`: unique `(student_code, tab_key, school_year)` (`StudentProfileDataConfiguration.cs:27`).
- `student_risk_snapshot`: unique `(student_code, school_year)` (`:48`).
- `absences`: unique `(student_code, month, school_year, absence_type)` + `(school_year, cycle_code)`
  (`AbsenceEntityConfiguration.cs:32-33`).
- `users`: unique `(email)`, `(name)` (`IdentityEntityConfigurations.cs:26-27`); `user_cycle_access` PK
  `(user_id, cycle_code)` (`:31-41`).
- `stage_rule_sets` unique `(school_year, revision)`, `school_year` (`LookupChildEntityConfigurations.cs:301-303`);
  `subject_coefficients` `(ruleset_id, cycle_code, level_code, stream_code, subject_code, source)` (`:332`);
  `exam_count_rules` `(ruleset_id, cycle_code, level_code, subject_code, source)` (`:362`);
  `subject_weight_rules` `(ruleset_id, cycle_code, subject_code, source)` (`:394`).
- `rule_change_log`: `changed_at`, `table_name`, `rule_set_id` (`RuleChangeLogEntityConfiguration.cs:30-32`).
- `audit_log`: `(entity_type, entity_id)`, `utc_at` (`AuditEntityConfiguration.cs:26-27`) — the imports page's
  `IN 4 types ORDER BY utc_at DESC LIMIT 15` query is served by the `utc_at` index.
- `timetable_data` unique `(school_year, cycle_code)` (`TimetableDataRowEntityConfiguration.cs:24`);
  `teachers` `(ppr, school_year)` filtered + `school_year` (`TeacherEntityConfiguration.cs:55,58`);
  `student_files` unique `(student_id, doc_key, school_year)` partial; `student_movements`
  `(school_year, cycle_code)`.

Gaps that matter only at scale (none at 3.4 MB / ~2k rows):
1. `students` roster `ORDER BY section, full_name` uses `(school_year, cycle_code, section)` then sorts
   `full_name` inside each section. At 10k rows the query is ~61 ms raw (measured) and the whole-table
   transfer/EF materialisation grows linearly; at 50k–100k this becomes hundreds of ms even warm.
2. No covering index for `(school_year, cycle_code, section, full_name)`; adding it would remove the sort for
   the roster and for `GetActiveCodesAsync` (`EfStudentRepository.cs:59-68`).
3. `audit_log` will keep growing with imports; the imports page always fetches 15 recent audit rows — fine
   with the `utc_at` index, but the table size affects WAL/DB size, not these reads.
4. Everything else is keyed by small lookups or unique indexes; at 2k rows SQLite does a handful of page
   reads per query (measured 0.02–0.6 ms).
→ **Indexes are not a plausible cause of the current freeze.** They are a scale follow-up, not a fix now.

---

## 8. Ranked findings (what to fix / what to verify)

| # | Finding | Evidence | Cost | Freeze-capable? |
|---|---|---|---|---|
| F1 | **All settings/import/profile reads run on the UI thread** because Sqlite/EF async is fake and only 3 pages use `Task.Run`. Every awaited query blocks the window for its duration. | §2; `DashboardViewModel.cs:144-146`, `StudentsListViewModel.cs:374-377` comments; grep of `Task.Run` | fixed per call | **mechanism** — magnitude from F2/F3/F4 |
| F2 | **New physical SQLCipher connection costs ~0.65–0.86 s KDF**, synchronously on the intercepting thread. Pooling normally hides it, but it fires on first DB op after start/lock/backup/restore/rekey, and for **every extra concurrent connection**. | `SqliteConnectionFactory.cs:75-131`; measured 676/641/852/860 ms; pooling probe | **fixed, huge** | **YES** (0.65–0.86 s whole-window freeze) |
| F3 | **First execution of each new EF query shape costs ~0.7–1.0 s** (Debug build); settings-defaults needs ≈10–18 shapes (~19–22 opens), settings-imports ≈9–10 shapes (12–14 opens), student-profile ≈11 shapes (11 opens). Repeat switches are warm. | measured §3.4; per-page tables §5 | fixed, per shape, first visit | **YES on first visit** (multi-second) |
| F4 | **settings-imports redundantly re-reads school_identity 2–3× and timetable 2× on every activation** (12–14 opens vs ~9 needed). | §5.1; `Session.cs:184-218`, `FetTeacherMappingService.cs:107-133` | fixed per activation (~20–35 ms warm) | no (hitch) |
| F5 | **student-profile loads the whole year roster on the UI thread on every activation**, even when a student code is supplied; roster then also loaded sorted/paged in memory. | `StudentProfileViewModel.cs:198-202`; `EfStudentRepository.cs:48-57` | data-dependent (~30–40 ms/1k rows; 2× cold-ish EF cost) | borderline (~50–100 ms warm) |
| F6 | students-list loads roster **twice** per activation (list + filter options). Off-thread, so it delays the page but doesn't block UI. | `StudentListQuery.cs:448-467`, `496-509`; `StudentsListViewModel.cs:382-389` | fixed per activation | no UI block (Task.Run) |
| F7 | settings-school (1 op) / settings-users (0 ops on nav) / students-status/files/movements (0 ops on nav) — data layer is **not** involved in their switch cost. | §5.3, §5.4, §5.9 | ≈0 | no |
| F8 | Missing scale indexes (roster sort key, etc.) — not relevant at 2k rows. | §7 | data-dependent | no (current DB) |

**Fast vs slow comparison:** the "fast" pages (Dashboard, Teachers) are fast *because they `Task.Run` their
heavy query sets*, not because they do less data work; the slow pages (settings-imports, settings-defaults,
student-profile) execute their 10–20 queries synchronously on the UI thread. students-list is in between:
it offloads its 4 roster queries but still does 1 identity read on the UI thread. settings-users,
students-status/files/movements do not touch the DB on navigation at all.

---

## 9. Bottom line for the Lead

- **Pooling is proven working** (Microsoft.Data.Sqlite 10.0.12, `Pooling=True` by default; measured
  852 ms first op → 1.0–1.3 ms warm ops; pool-clearing calls exist only in lock/logout/backup/rekey paths,
  none on navigation). So **the KDF is not paid per switch** on a warm app.
- **Per-activation context/open counts** (warm): settings-imports **12–14**; settings-defaults **19–22 (first
  visit only)**; settings-school **1**; settings-users **0 on nav / 2 on Load**; students-list **1 on UI +
  4 off-thread**; student-profile **11 + whole roster**; card dialog **6**; dashboard/teachers **1–2 + off-thread**.
- **Can any page plausibly freeze >300 ms from the data layer?** Yes, but only in these situations:
  1. **first navigation to settings-defaults / settings-imports / student-profile in a process** —
     several new query shapes × ~0.7–1.0 s compile (Debug), all on the UI thread → seconds;
  2. **any first DB operation on a new physical connection** — 0.65–0.86 s KDF (after lock/logout, backup,
     restore, rekey, or if the pool must open a 2nd concurrent connection);
  3. **any page while a backup/restore/import write holds the SQLite write lock** — the read waits on
     `busy_timeout=5000` on the UI thread (only if such a write is running).
  On a warm repeat switch the data layer contributes ≈ **2–35 ms** (≈50–100 ms for student-profile with a
  2k roster), so it cannot be the cause of a whole-window freeze on **every** switch.
- **Residual unknown worth closing:** among 100 warm sequential EF reads there was one **712.9 ms** outlier
  (≈ KDF/plan-compile magnitude) although the shape and pool were warm. Either the pool occasionally opens
  a new physical connection (KDF) or the sandbox host CPU was preempted. If it is the former, it explains
  sporadic 0.65–0.85 s UI freezes on otherwise-warm switches; the harness can distinguish by counting
  `SqlitePragmaInterceptor.ConnectionOpened` events per navigation on the target machine.
- **Recommended harness measurements to close the loop** (perf-harness owns builds):
  warm 10× `CreateDbContext + CountAsync`; `CreateDbContext` alone; `SqliteConnection.open +
  ApplyKeyAndPragmas`; and a stopwatch split on a repeat switch to settings-imports/students-profile:
  (a) page `ActivateAsync` body time, (b) `< 300 ms` UI/rendering time. If (a) is tens of ms on a warm
  switch, the every-switch freeze is UI-side, not data-side.

---

## 10. Artifacts / limitations

- Bench scripts + raw outputs: `.scratch/navperf/bench/` — `sqlcipher-bench.ps1`/`bench-results.txt`
  (KDF & query timings via the production native DLL), `md-sqlite-pool-bench.ps1`/`pool-results.txt`
  (Microsoft.Data.Sqlite pooling + fake-async proof), `ef-context-probe.ps1`/`ef-context-results.txt`
  (production `Pencil2DbContextFactory`, `EfSettingsStore`, `EfSchoolIdentityStore`), `ef-shape-probe.ps1`/
  `ef-shape-results.txt` (per-shape plan-compile vs KDF separation).
- Scratch DBs (`bench-encrypted.db`, `bench-encrypted-10k.db`, `bench-plain.db`) are generated copies only;
  the user's real 3.4 MB database was never touched.
- No production files were edited; no `dotnet build`/`dotnet run` was executed (assemblies were loaded from
  the existing `bin/Debug` output). Measurement host is not the user's machine; KDF/compile times vary with
  CPU. Debug-build numbers overstate JIT/compile cost; Release figures should be confirmed by the harness.



