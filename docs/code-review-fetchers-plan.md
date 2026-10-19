# Pencil2 Fetchers Review — Implementation Plan

**Status:** planned · **Date:** 2026-10-17 · **Source review:** `docs/code-review-fetchers.md`
**Head repo:** `dotnet/` · **Gate command:** `pwsh -File dotnet/build.ps1` (restore + build with `-warnaserror` + full test run)

---

## 0. Principles

1. **Behavior-preserving first.** Error codes, Arabic messages, ordering, and golden-parity outputs must not change. Every work package ends with `build.ps1` green.
2. **Follow the existing async pattern.** `EfStudentRepository` is the reference shape: `using Pencil2DbContext context = _factory.CreateDbContext();` + `ToListAsync(ct)` + `ConfigureAwait(false)` everywhere.
3. **No new public API surface outside what a work package needs.** Interfaces are internal to the solution; renaming to `*Async` is safe (blame on port consumers is small and enumerated).

---

## 1. Work package overview

| WP | Title | Priority | Risk | Depends on |
|----|-------|----------|------|------------|
| WP1 | Absence + correspondence module → async | P0 | Low | – |
| WP2 | SQL pushdown for fetch-then-filter hotspots | P0 | Medium | WP1 (absence stats methods) |
| WP3 | Shared Massar reader mapper | P1 | Low | – |
| WP4 | Shared ViewModel kit (commands + INPC) | P1 | Medium | – |
| WP5 | Silent-catch logging + shared JSON options | P1 | Low | – |
| WP6 | Hygiene backlog (documented, not scheduled) | P2 | – | – |

All file paths below are relative to `dotnet/`.

---

## 2. WP1 — Absence + correspondence module → async (P0)

**Goal:** no sync EF on the UI thread anywhere in the absence/correspondence path; the absence port matches the async student-port convention.

### 2.1 Port — `Pencil2.Application/Absences/IAbsenceRepository.cs`

Rename all methods to async equivalents with `CancellationToken ct = default`:

```
Task<IReadOnlyList<AbsenceDto>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default);
Task<IReadOnlyList<AbsenceDto>> GetByStudentIdAsync(long studentId, string schoolYear, string cycleCode, CancellationToken ct = default);
Task<IReadOnlyList<AbsenceDto>> GetByStudentCodeAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default);
Task<IReadOnlyList<AbsenceDto>> GetBySectionAsync(string section, string schoolYear, string cycleCode, CancellationToken ct = default);
Task<int> UpsertAsync(Absence row, CancellationToken ct = default);
Task<int> DeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default);
Task<int> DeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default);
Task<AbsenceStatsDto> GetStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default);
Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(string schoolYear, string cycleCode, CancellationToken ct = default);
Task<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>> DistinctKeysByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default);
Task ExecuteInTransactionAsync(Func<CancellationToken, Task> work, CancellationToken ct = default);
```

- Replace `void RunInTransaction(Action work)` with `Task ExecuteInTransactionAsync(Func<CancellationToken, Task>, ct)` backed by `context.Database.BeginTransactionAsync(ct)` / `CommitAsync(ct)`.
- Preserve the XML doc contract: `UpsertAsync` returns 1 (written) / 0 (skipped — foreign-cycle owner); throws `AbsenceValidationException` for unknown codes.

### 2.2 Adapter — `Pencil2.Infrastructure/Repositories/EfAbsenceRepository.cs`

- Drop `_context` field + `IDisposable`; build a context per operation (`using Pencil2DbContext context = _factory.CreateDbContext();`) — same as `EfStudentRepository`.
- Convert every `ToList()` → `ToListAsync(ct)`, `SaveChanges()` → `SaveChangesAsync(ct)`, `First()`-style lookups → `FirstOrDefaultAsync(ct)`, `BeginTransaction()` → `BeginTransactionAsync(ct)`.
- Keep `ResolveOwner` semantics undisturbed (resolve by `(code, school_year)` in any cycle; foreign cycle → null → row skipped; unknown code → `AbsenceValidationException` with the existing Arabic message).
- Keep `OwnerOf` id-first + code-fallback join helper as-is (that in-memory join is WP2 scope, not here).
- Registration stays transient in `Pencil2.Infrastructure/Data/ServiceCollectionExtensions.cs:49`; with no context held, disposal disappears naturally.

### 2.3 Service — `Pencil2.Application/Absences/AbsenceService.cs`

- All methods become async and forward ct.
- `SaveOneAsync`: `await ExecuteInTransactionAsync(ct => UpsertInnerAsync(...), ct)` — validate + resolve **before** entering the transaction (same order as today).
- `SaveBulkAsync`: transaction body becomes an async lambda; per-row `Resolve` (sync resolver — see note below) then `UpsertAsync`.
- `ReplaceByYearAsync`: coverage check unchanged; write loop inside the async transaction; `DeleteByYearAsync` result deleted count unchanged; error codes `SCHOOL_YEAR_MISMATCH` / `CYCLE_SCOPE_MISMATCH` / `INCOMPLETE_COVERAGE` and batch-cap check first, as today.
- Note (kept sync on purpose): `IAbsenceStudentResolver.Resolve` is a single keyed lookup; converting it is optional. If converted, update `EfAbsenceStudentResolver` (`Pencil2.Infrastructure/Repositories/EfIdentityStores.cs:287`) and every fake resolver in tests. Recommended: convert (it is used inside bulk loops that must not block); falls within WP1.

### 2.4 Consumers

- `Pencil2.Application/Students/StudentCardQuery.cs:171–184` — `await _absences.GetByStudentCodeAsync(...)`; keep try/catch → `absencesAvailable=false` graceful degradation (test: `StudentCardQueryTests.BuildAsyncAbsenceFailureDegradesGracefully`).
- `Pencil2.App/Absences/AbsencesViewModel.cs` — add `Task RefreshAsync(CancellationToken), Task SaveSingleAsync(Absence row, CancellationToken), Task DeleteAsync(long id, CancellationToken)`; add `IsBusy` guard; keep status messages byte-identical (`تم الحفظ` / `تم التجاوز (سلك مختلف)`).
- `Pencil2.App/Absences/AbsenceAnalyticsViewModel.cs` — `RefreshAsync` runs `GetStatsAsync` + `GetSummaryByStudentAsync` (sequential, like today; they hit the same context family and SQLite file lock).
- `Pencil2.App/Students/StudentsListViewModel.cs:142–154` — no signature change; ctor param type is port-typed so nothing edits here beyond recompile.
- `Pencil2.App/Navigation/PageRegistrations.cs` — unchanged (ctor-injected).

### 2.5 Same conversion for correspondence (same file family)

- `Pencil2.Application/Absences/ICorrespondenceRepository.cs` → `ListByYearAsync`, `ListByStudentAsync`, `MarkPrintedAsync`.
- `Pencil2.Application/Absences/CorrespondenceService.cs` + `Pencil2.Infrastructure/Repositories/EfCorrespondenceRepository.cs` — per-call context + async; keep the (code, id) in-memory resolution maps (WP2e scope for SQL).

### 2.6 Test fakes to update (mechanical)

- `tests/Pencil2.Application.Tests/Students/StudentCardQueryTests.cs` — `FakeAbsenceRepository` (~line 199), `ThrowingAbsenceRepository` (~line 225): rename methods, wrap results in `Task.FromResult`.
- `tests/Pencil2.Application.Tests/Golden/QuirkVerificationTests.cs` — `FakeAbsenceRepository` (~line 246); golden assertions stay identical.
- `tests/Pencil2.App.Tests/Benchmarks/LookupBenchmarks.cs:43` — await the resolved methods.
- Add one new round-trip coverage assertion in `tests/Pencil2.Infrastructure.Tests` (`RepositoryRoundTripTests`): async upsert → re-read → soft-delete excluded by global filter (parity with the old sync path).

### 2.7 Acceptance

- [ ] `grep -r "IAbsenceRepository" dotnet/` shows no remaining sync member usage.
- [ ] `pwsh -File dotnet/build.ps1` green (build + all 4 test projects).
- [ ] Golden parity tests untouched-output (`QuirkVerificationTests` values identical).
- [ ] No `Task.Run` needed anywhere to call `AbsenceService`.

---

## 3. WP2 — SQL pushdown for fetch-then-filter hotspots (P0)

**Goal:** whole-year loads become aggregate/filter queries. Ordered from lowest to highest risk.

### 2a. Movement stats + dashboard counters (safe)

- `EfStudentRepository.GetMovementStatsAsync` → single grouped query:
  `GroupBy(m => m.MovementType).Select(g => new { g.Key, Count = g.Count() })` mapped into `MovementStats`.
- `Pencil2.App/Dashboard/StudentDashboardQuery.cs` — add `IStudentRepository.GetJourneyStatsAsync(schoolYear, cycleCode, ct)` returning `(Total, Dropout, NotEnrolled, Expelled, Sections, Levels)` as grouped counts + `GetAgeBucketsAsync` using SQLite `strftime('%%Y', birth_date)`. Dashboard no longer materializes the roster. Keep `IsMale` string logic as a SQL `CASE` (it is a fixed string comparison set).
- Acceptance: dashboard snapshot values unchanged on a synthetic DB (`tools/SyntheticDb`) before/after; `DashboardSnapshot` record untouched.

### 2b. `GetByStatusAsync` (filters → SQL)

- Push into SQL: status (`StudentStatusCodes.Parse` applied in SQL via enum int + `IsNonActive` set), section (`==`), and infix search via `EF.Functions.Like` with escaped wildcards (SQLite `LIKE` is case-insensitive for A–Z; Arabic has no case, so semantics match the current `Contains(OrdinalIgnoreCase)`).
- Summary counts become a separate aggregate query (`GroupBy(s => s.Status)`); no full-roster load remains except the filtered page itself.
- Late-evidence join (`LatestEvidenceAsync`) unchanged — it is already keyed by the filtered list.
- Risk: ordering parity (`OrderBy(Section).ThenBy(FullName)`) must stay in SQL with the same key order.
- Acceptance: equivalence test comparing old in-memory result vs new SQL result over synthetic fixtures (same rows in same order).

### 2c. N+1 + per-row writes in `EfStudentRepository`

- `UpdateStatusBulkAsync` → one `WHERE Id IN (...) AND CycleCode == @cycle` materialization, patch entities, single `SaveChangesAsync`; validate statuses before querying; keep the returned `updated` count semantics (only valid ids in db counted).
- `SoftDeleteByYearAsync` → add `EfUnresolvedReferenceStore.WithdrawForOwnersAsync("students", IReadOnlyList<int> ids, ct)` (chunked `IN` batches of 500, raw-SQL path preserved); replaces the per-student loop. Check `Pencil2.Infrastructure/Importer/LookupResolve/UnresolvedReferenceStore.cs` current SQL shape first.

### 2e. Absence SQL aggregates (careful — join semantics)

The absence↔student join is id-first with code fallback and **no FK**, so a plain SQL join can double-count when both keys resolve differently. Plan:

- **Step 1 (this WP):** keep the join in memory but shrink what is loaded — project only `(Id, Code, FullName, Section)` key columns instead of full `Student` entities, and only the absence columns needed by each DTO.
- **Step 2 (follow-up, optional):** attempt full SQL `LEFT JOIN` with the `CASE`-guarded id/code join + equivalence harness (old vs new over synthetic DBs). Only land if zero differences across synthetic fixtures and golden manifests.

Acceptance: `GetStats`, `GetSummaryByStudent`, `GetBySection` outputs byte-identical; `AbsenceAnalyticsViewModel` path covered by `QuirkVerificationTests`.

---

## 4. WP3 — Shared Massar reader mapper (P1)

- New `Pencil2.Infrastructure/ImportCenter/Readers/MassarRowMapper.cs` with:
  - `MapCanonicalKeys(Dictionary<string,string?>)` (the triplicated helper),
  - metadata fallback fill (section / level / schoolName / schoolYear block from `XlsxReader.cs:107–125`),
  - shared `NoData`-row skip + `ImportRow` materialization.
- Update `XlsxReader.cs`, `XlsReader.cs`, `CsvReader.cs` to call it; reader-specific work stays (cell extraction, ExcelDataReader schema).
- Acceptance: `ReadersTests` + `ImportDriftTest` unchanged and green; line-level diff shows readers only delegating.

---

## 5. WP4 — Shared ViewModel kit (P1)

- Promote `Pencil2.App/Timetable/ViewModelKit.cs` (INPC base + `RelayCommand` + `AsyncRelayCommand` with cancellable CTS) to `Pencil2.App/Common/ViewModelKit.cs`.
- Remove private copies in `ShellViewModel`, `StudentsListViewModel` (both), `GradesViewModels` (both), `UnresolvedWorklistViewModel`, `StageRulesViewModel`; point them at the shared kit.
- Unify cancellation: commands get a linked `CancellationTokenSource` (existing 5-min timeout becomes a configurable default, not a hard contract); `StudentsListViewModel`'s `CancellationToken.None` sites adopt the shared ct.
- Kill the `async void Execute` sites (`ViewModelKit` internal, `GradesViewModels.cs:188/333`, `StageRulesViewModel.cs:216`) — async commands route through the shared `AsyncRelayCommand` which both swallows + logs unexpected exceptions and surfaces `IsRunning`.
- Acceptance: app shell behavior unchanged; one public xUnit smoke test per command type (cancel, re-entrancy guard, exception surface).

---

## 6. WP5 — Silent-catch logging + shared JSON options (P1)

- Add `Log.Debug` (Serilog) with exception to: `App/Services/Session.cs:110,178`, `App/Theming/ThemeManager.cs:131,151`, `App/Students/StudentListFilterStore.cs:47,66` (paths verified at implementation), `RememberedLogin.cs:38/65`, `Infrastructure/…/ImportPipeline.cs:241`. No behavior change — swallow stays, but observable.
- Shared frozen options: `Pencil2.App/Common/Pencil2Json.cs` (`JsonSerializerOptions { PropertyNameCaseInsensitive = true }`, camelCase as needed, source-gen-friendly) consumed by `ThemeManager`, `RememberedLogin`, `StudentListFilterStore`, `DatabaseKeyManager`, `EncryptedBackupService`, `AuditSaveChangesInterceptor`, `ElectronDbImporter`, `MappingReport`, `MassarTemplateMatcher`.
- Acceptance: persisted-file round-trips green (`RepositoryRoundTripTests`, backup tests, filter-store tests).

---

## 7. WP6 — Hygiene backlog (documented, not scheduled here)

1. `App.xaml.cs:132` exit shutdown — async drain with a hard cap before `GetResult()`.
2. Options pattern (`IOptions<T>` + validation) for `Pencil2Options` / `EncryptionOptions`.
3. Make `AddPencil2Data` self-contained (remove `AddPencil2Session`-first ordering requirement).
4. Localize `AbsenceType`/enum bindings in `AbsencesView.xaml`.
5. File splits: `AliasMigration.cs`, `StudentsListViewModel.cs`, `EfStudentRepository.cs` by feature.
6. Unify validation conventions (exceptions vs Result records) per boundary.

---

## 8. Risks & mitigaions

| Risk | Impact | Mitigation |
|------|--------|------------|
| Async port rename ripples into 4 test fakes + benchmarks | Build breakage caught early | WP1 lists every consumer; do them in one commit |
| SQLite `LIKE`/`GROUP BY` collation differs from C# `StringComparer` | Wrong rows grouped/searched early | Equivalence tests on synthetic fixtures before switching callers (WP2b/2e) |
| Ordering parity (`OrderBy` chains) | Golden parity break | Keep identical key order in SQL; compare full row sequences in tests |
| Void→Task transaction conversion | Partial writes under failure | `ExecuteInTransactionAsync` awaits before `CommitAsync`; failure rolls back exactly as the sync path |
| Absence join double-count if pushed to SQL early | Wrong stats | Join stays in memory this WP; SQL pushdown is a separate verified step (WP2e step 2) |

---

## 9. Execution order

1. **WP1** (absence + correspondence async) → build gate.
2. **WP2a + WP2c** (safe aggregates, N+1, batched withdraw) → build gate.
3. **WP2b** (`GetByStatusAsync` SQL) with equivalence tests → build gate.
4. **WP2e step 1** (absence projections) → build gate.
5. **WP3 + WP5** (dedupe + logging/JSON) → build gate, single release-worthy checkpoint.
6. **WP4** (VM kit consolidation, touches 6 files) → final build gate + manual smoke of all pages.

Ping me with "start WP1" (or any WP id) to begin implementation.
