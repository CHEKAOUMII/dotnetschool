# Pencil2 Code Review — Fetchers, Functionality & Best Practices

**Date:** 2026-10-17 · **Scope:** `dotnet/` (Pencil2 — offline WPF school-management app, .NET 10, encrypted SQLite) · **Companion plan:** `docs/code-review-fetchers-plan.md`

---

## Context

Pencil2 is an offline WPF desktop app (Arabic UI) over an encrypted SQLite (SQLCipher) database.
There are **no HTTP fetchers** — all data access is EF Core queries, Excel/CSV readers, and import
pipelines. Layering: `Pencil2.Domain → Pencil2.Application → Pencil2.Infrastructure → Pencil2.App`.

---

## ✅ Strengths (keep these)

| Area | What's good |
|---|---|
| Layering | Clean separation; ports in Application, adapters in Infrastructure |
| Context lifetime | Short-lived `DbContext` per operation via `IDbContextFactory` (`Pencil2DbContextFactory.cs`) — correct for a desktop host with no request scope |
| Cancellation | Application + Infrastructure thread `CancellationToken` consistently |
| Search | Sargable normalized-prefix search in `EfStudentRepository.ListAsync` (~lines 77–113) |
| Fail-closed design | 13 unimplemented ports registered as `UnavailablePort<T>` DispatchProxies that throw on call (`AppComposition.cs:130`) |
| Error modeling | Result records (`LoginResult`, `TeacherFailure`, `ImportFailure`…) for expected flows instead of exceptions |
| Testing | Golden parity tests (`fixtures/golden/`), production-container test host with `ValidateScopes=true`, encryption vectors |
| Security posture | DPAPI-based DB key handling (`DatabaseKeyManager`), per-connection SQLCipher pragmas (`SqlitePragmaInterceptor`), no hardcoded URLs/keys |

---

## 🔴 High-priority findings

### 1. Whole-table fetch-then-filter hotspots (performance)

- `src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs:456–459` — `GetByStatusAsync` loads the **entire year roster** into memory, then filters status/section/search in LINQ-to-objects. Push filtering into SQL.
- `EfStudentRepository.cs:543–556` — `GetMovementStatsAsync` loads all movement rows just to count 4 buckets → replace with SQL `GROUP BY movement_type`.
- `src/Pencil2.Infrastructure/Repositories/EfAbsenceRepository.cs:51–60` — `GetBySection` loads **all students + all absences** to filter by section (no FK between absences and students, so the join is in memory).
- `EfAbsenceRepository.cs:124–185` — `GetStats` / `GetSummaryByStudent` repeat the same in-memory aggregation pattern.
- `src/Pencil2.App/Dashboard/StudentDashboardQuery.cs:24` — dashboard loads the full roster for counts (`ListByYearAsync`).

### 2. N+1 and per-row write loops

- `EfStudentRepository.cs:501–516` — `UpdateStatusBulkAsync` runs one `ByIdAsync` query **per item** → single `WHERE id IN (…)` materialization, patch in memory, one `SaveChangesAsync`.
- `EfStudentRepository.cs:440–446` — `SoftDeleteByYearAsync` loops `WithdrawForOwnerAsync` per student (N separate writes).

### 3. Sync-over-async across the absence module

- `src/Pencil2.Application/Absences/IAbsenceRepository.cs` — the whole port is **synchronous** (28).
- `src/Pencil2.Application/Absences/AbsenceService.cs` — all service methods sync.
- `src/Pencil2.Infrastructure/Repositories/EfAbsenceRepository.cs` — entirely synchronous (all `ToList()` / `SaveChanges()`, no ct), holds one `DbContext` per instance with manual `Dispose()` — inconsistent with the student-side pattern (`CreateDbContext()` per call + ct + async).
- `src/Pencil2.App/Absences/AbsencesViewModel.cs:49–63` — `Refresh` / `SaveSingle` / `Delete` call the sync service **directly on the UI thread** → window freezes while SQLite reads/writes.
- `src/Pencil2.App/Absences/AbsenceAnalyticsViewModel.cs:47–54` — `Refresh()` runs two sync stacked calls (`GetStats` + `GetSummaryByStudent`) on the UI thread.
- Same pattern in correspondence: `CorrespondenceService` / `ICorrespondenceRepository` / `EfCorrespondenceRepository` are sync.
- Note: `AbsencesView.xaml` has no refresh binding yet — VM methods are invoked only if wired later; the sync-getters still run on whatever thread calls them.

### 4. Duplicated reader mapping (DRY violation, drift risk)

`MapCanonicalKeys` copy-pasted **3×**:
- `Infrastructure/ImportCenter/Readers/XlsxReader.cs:137`
- `Infrastructure/ImportCenter/Readers/XlsReader.cs:127`
- `Infrastructure/ImportCenter/Readers/CsvReader.cs:183`

Plus duplicated Massar header/metadata fill logic in all three. A fix in one reader today silently won't apply to the others. Extract a shared `MassarRowMapper` / header-validation helper.

---

## 🟡 Medium-priority findings

5. **Duplicated command/VM plumbing (7 copies)** — `RelayCommand` / `AsyncRelayCommand` / INPC base re-implemented in:
   - `Shell/ShellViewModel.cs:106`
   - `Students/StudentsListViewModel.cs:29` and `:63`
   - `Timetable/ViewModelKit.cs:10 / :32 / :58`
   - `Grades/GradesViewModels.cs:106–319` (twice)
   - `UnresolvedWorklist/UnresolvedWorklistViewModel.cs:216`
   - `StageRules/StageRulesViewModel.cs:201`

   Copies diverge behaviorally: `StudentsListViewModel` passes `CancellationToken.None` while `ViewModelKit` cancels after 5 min. Consolidate into one `Common/` kit.

6. **`async void` commands & uncancellable UI ops** — `ViewModelKit.cs:74`, `GradesViewModels.cs:188/333`, `StageRulesViewModel.cs:216` use `async void Execute` (try/finally but no catch → exception goes straight to the global handler mid-flow). Commands don't thread the running task's ct.

7. **Silent swallowing catches (no logging)** — `Session.cs:110,178`, `ThemeManager.cs:131,151`, `StudentListFilterStore.cs:47,66`, `RememberedLogin.cs:38,65`, `ImportPipeline.cs:241`. Failures invisible forever → add Debug-level logging at minimum.

8. **Sync-over-async at shutdown** — `App.xaml.cs:132` `Task.Run(() => _host.StopAsync()).GetAwaiter().GetResult()` blocks the UI thread; the exit backup can keep the window dead.

9. **JSON serializer options not shared** — ~10 separate `JsonSerializerOptions` (`ElectronDbImporter`, `MappingReport`, `MassarTemplateMatcher` is case-insensitive while others aren't). Cache one shared options instance (source-gen / AOT-safe) to normalize behavior + perf.

10. **Options pattern only half-used** — `Pencil2Options.FromConfiguration` + manual `EncryptionOptions` binding (`AppHostFactory.cs:71–91`) instead of `IOptions<T>`; no validation/reload semantics.

11. **Implicit DI ordering dependency** — `AddPencil2Session` must run before `AddPencil2Data` (`AppComposition.cs:32`, relies on `TryAdd`). Make `AddPencil2Data` self-contained so composition changes can't silently break session wiring.

12. **Oversized files** — `AliasMigration.cs` (~1,100 lines), `StudentsListViewModel.cs` (~870), `EfStudentRepository.cs` (~570), `TeacherService.cs` (~460), `ImportPipeline.cs` (~500). Split `EfStudentRepository` by feature.

---

## 🟢 Low-priority / nits

- `AbsencesView.xaml` binds raw `AbsenceType` enum → shows English text in the Arabic UI.
- Validation convention mixed: `Domain/Students/Student.cs:133` throws `StudentValidationException` while Application uses Result types — pick one boundary convention.
- `EfAbsenceRepository` constructor creates its `DbContext` eagerly instead of lazily.
- BenchmarkDotNet files inside `tests/Pencil2.App.Tests/Benchmarks/` — keep, but run them via explicit harness, not `dotnet test`.

---

## Suggested priority order

1. **Fix absence-module async** (finding 3) — smallest blast radius, biggest UX win (UI freezes gone).
2. **Push aggregation into SQL** (findings 1–2) — dashboard/stats/status screens stay correct as data grows.
3. **Extract shared reader mapper** (finding 4) and **shared VM kit** (finding 5) — removes 10 duplication sites with no behavior change.
4. **Log silent catches** (7) + **share JSON options** (9).
5. File splitting / options pattern cleanup as background hygiene.

---

## Blast-radius notes for the async conversion (finding 3)

Consumers that must be updated together:
- `StudentCardQuery.cs:180` — calls `GetByStudentCode` (nullable dep, must keep graceful degradation).
- `StudentsListViewModel.cs:142–154` — passes `IAbsenceRepository?` into `StudentCardQuery`.
- `AbsencesViewModel` + `AbsenceAnalyticsViewModel` — the two `AbsenceService` consumers.
- Test fakes implementing `IAbsenceRepository`: `StudentCardQueryTests` (2), `QuirkVerificationTests` (1), plus `LookupBenchmarks.cs:43`.
- DI: `ServiceCollectionExtensions.cs:49` (`AddTransient<IAbsenceRepository, EfAbsenceRepository>`) — signature change only, lifetime stays transient.
