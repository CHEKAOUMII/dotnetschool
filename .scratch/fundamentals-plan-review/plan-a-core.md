# Plan A core findings — independent verification (SF1–SF16)

Scope: `docs/software-fundamentals-fixes-plan.md` §1 inventory rows SF1–SF16 plus the Task/Decision
claims tied to them. Working tree as read on 2026-10-31; all line numbers below are **current working
tree** numbers. Method: static read/grep only (no build, no tests executed), plus one read-only IL
check of the pinned `CommunityToolkit.Mvvm` 8.4.0 package to settle the AsyncRelayCommand
cancellation semantics needed for SF13.

Verdict counts for the 16 core findings:

| Verdict | Count |
|---|---|
| CONFIRMED (location ±5 lines + substance) | 14 |
| CONFIRMED-SUBSTANCE (defect real; cited path/line wrong) | 1 (SF7) |
| PARTIAL | 1 (SF13) |
| FALSE | 0 |
| UNVERIFIABLE | 0 |

Line-number discipline in Plan A is very good: every cited .cs/.xaml line range I checked lands on
the described code within ±5 lines. The only location error is a wrong directory in SF7's second path.

## 1. Per-finding table

| ID | Claim (condensed) | Verdict | Evidence (path:line) | Note |
|---|---|---|---|---|
| SF1 | `SaveAsync` rebuilds a `GradeRecord` for every loaded row (no dirty flag); a save after an import rewrites stale values over every cell | CONFIRMED | `dotnet/src/Pencil2.App/Grades/GradesViewModels.cs:168-180` — `var records = new List<GradeRecord>(Rows.Count); foreach (var row in Rows) { var record = new GradeRecord { … Grade = row.Grade }`; `:15-30` `GradeRowViewModel` has only a `Grade` property (`set => SetProperty(ref grade, value);`), no `IsDirty`; store overwrites unconditionally: `dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeStore.cs:486` `current.Grade = record.Grade;` | Cited `:169` is the `foreach`. "No dirty flag" verified by absence in the whole file. |
| SF2 | Grade sheet never calls `MarkDirty()`, so the shell dirty guard never fires; daily-absences date change rebuilds the grid with no confirmation | CONFIRMED | `dotnet/src/Pencil2.App/Grades/GradesViewModels.cs:159-211` (no `MarkDirty` call anywhere in file — grep); `dotnet/src/Pencil2.App/Absences/DailyAbsencesViewModel.cs:330-346` Date setter ends in `RefreshCommand.Execute(null);` at `:342`; `OnSectionChanged` also `RefreshCommand.Execute(null)` at `:523`; guard: `dotnet/src/Pencil2.App/Navigation/Navigation.cs:273` `if (CurrentViewModel is IDirtyAware dirty && dirty.IsDirty)`; `dotnet/src/Pencil2.App/Common/Mvvm/PageViewModel.cs:47-57` `IsDirty`/`MarkDirty()` | `DailyAbsencesViewModel` also never calls `MarkDirty()` (row-level `DailyAbsenceStudentRow.IsDirty` exists but is never aggregated to the page, `:121-125`, `:189-200`). `NavigationGuardTests.cs` exists (test pattern claim true). |
| SF3 | Free-text school year saved unvalidated, `StudentValidationException` swallowed; session falls back to a computed year | CONFIRMED | `dotnet/src/Pencil2.App/Settings/SchoolIdentityViewModel.cs:160-166` saves `SchoolYear = SchoolYear` raw; `:169-176` `try { await _schoolYears.SetActiveAsync(SchoolYear.Trim(), ct); } catch (StudentValidationException) { // Free-form text permitted in identity store }`; toast at `:178`; `dotnet/src/Pencil2.App/Services/Session.cs:93-112` invalid stored year → `storedYear` stays null → `string fallback = ComputeCurrentAcademicYear(_clock);`; admin overwrite `:113-116` | Minor wording: the fallback is `_calendar.Snapshot.ResolveDefaultYear(...)` when a calendar is wired (`Session.cs:102-106`), computed year only otherwise. Substance unchanged. Toast + swallowed exception + later different active year all real. |
| SF4 | Age = UTC year − birth year, birthday not subtracted | CONFIRMED | `dotnet/src/Pencil2.App/Dashboard/StudentDashboardQuery.cs:47` `int currentYear = _clock.GetUtcNow().Year;`, `:50` `.GroupBy(s => currentYear - s.BirthDate!.Value.Year)` | Cited `:47-50` exact. Wording nit: over-counts by 1 for students whose birthday is still ahead **this year**, not "born after today's date"; the mechanism claim is exactly right. |
| SF5 | Rows with imported legacy hours can never become "not absent"; clearing saves but hours keep counting | CONFIRMED | `dotnet/src/Pencil2.App/Absences/DailyAbsencesViewModel.cs:687` `bool isAbsent = student.IsFullDay \|\| student.Slots.Any(s => s.IsChecked) \|\| student.HasLegacyHours;`; `:704-707` `hours = student.LegacyHours;`; `:115-117` `public double LegacyHours { get; init; }` / `HasLegacyHours => LegacyHours > 0`; `:613-617` legacy hours read from the stored day row; delete path only when `!isAbsent` `:723-728` | Unticking every slot still leaves `isAbsent == true`, so the row is re-saved with the legacy hours and never reaches `deleteCodes`. |
| SF6 | Monthly totals recomputed as read-modify-write in C#; daily save racing monthly import loses a delta | CONFIRMED | `dotnet/src/Pencil2.Application/Absences/AbsenceService.cs:290-294` reads stored totals (`GetByStudentCodesAsync`), `:323-351` computes absolute `newTotalHours/newTotalDays` from the stale read, `:376-379` writes absolutes via `ApplyMonthlyBatchAsync`; store writes absolutes: `dotnet/src/Pencil2.Infrastructure/Repositories/EfAbsenceRepository.cs:540-541` `primary.Days = write.Days; … primary.Hours = write.Hours;` | Last-writer-wins is real: no version column/token and no conditional SQL. (No runtime DB observation — static only, as instructed.) |
| SF7 | Grade upsert is check-then-insert; the partial unique index covers only new-key rows → concurrent legacy-cell writers can duplicate; index config cited at `…/Data/Lookups/LookupChildEntityConfigurations.cs:77-86` | CONFIRMED-SUBSTANCE | Check-then-insert: `dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeStore.cs:379-381` loads existing, `:433` / `:441` `context.Set<GradeRecord>().Add(record);`, `:452` `await context.SaveChangesAsync(ct)`; legacy key shape `:628-629` `StageKey.Legacy(record)`; index/filter **lines exact** in the real file `dotnet/src/Pencil2.Infrastructure/Data/LookupChildEntityConfigurations.cs:77-86` `.IsUnique().HasFilter("subject_code IS NOT NULL AND assessment IS NOT NULL");`; migration confirms only that index: `dotnet/src/Pencil2.Infrastructure/Migrations/20261025230951_0010_GradeAssessments.cs:115-120`; baseline grades indexes non-unique: `…/Migrations/20261021034657_0001_Baseline.cs:974-987` | **Path wrong**: cited `Data/Lookups/LookupChildEntityConfigurations.cs` does not exist; real path has no `Lookups/` segment. Defect (legacy key has no DB uniqueness) is real. |
| SF8 | UTF-8 decode never throws, so the encoding fallback is dead code; a 1256 Arabic CSV commits garbled names that overwrite clean ones | CONFIRMED | `dotnet/src/Pencil2.Infrastructure/ImportCenter/Readers/CsvReader.cs:95-102` `try { text = await File.ReadAllTextAsync(path, Encoding.UTF8, ct); } catch { text = await File.ReadAllTextAsync(path, Encoding.Default, ct); }` ; downstream overwrite `dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs:290` `existing.FullName = item.FullName;` | `Encoding.UTF8` uses replacement fallback, so invalid bytes never throw; on .NET, `Encoding.Default` is also UTF-8, so the fallback is doubly useless. No `U+FFFD` rejection anywhere in `dotnet/src` (grep `FFFD` → no matches). |
| SF9 | Re-import resets `RegistrationType` to "new", reverting the secretary's edit | CONFIRMED | `dotnet/src/Pencil2.Application/ImportCenter/StudentsCommitter.cs:95` `RegistrationType = "new"`; `dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs:314` `existing.RegistrationType = item.RegistrationType;` (unconditional; neighbours are guarded, `:297-300` level, `:302-305` school name) | Both cited lines exact. |
| SF10 | Static `Holidays` set is never written by anything; HOLIDAY validation never fires; certificate expansion records spring-break days | CONFIRMED | `dotnet/src/Pencil2.Domain/Absences/AbsenceRanges.cs:23` `public static readonly HashSet<DateOnly> Holidays = [];` — grep of `dotnet/` finds only readers (`AbsenceService.cs:67`, `AbsencesViewModel.cs:123`), no writer; `AbsenceService.cs:67` `_holidays = holidays ?? new ConfiguredHolidayProvider(AbsenceRanges.Holidays);`; `:189-192` HOLIDAY throw; provider snapshots at construction `dotnet/src/Pencil2.Application/Absences/IHolidayProvider.cs:21-24`; production registration `dotnet/src/Pencil2.App/Services/AppComposition.cs:110` `services.AddSingleton<IHolidayProvider, ConfiguredHolidayProvider>();` (parameterless → empty set) | HOLIDAY branch is unit-tested (`tests/Pencil2.Application.Tests/Absences/AbsenceValidationTests.cs:113`) but unreachable in app composition. |
| SF11 | Last-admin guard is a process-local semaphore over check-then-write; two app instances can both demote the last admin | CONFIRMED | `dotnet/src/Pencil2.Application/SettingsMin/UserAdmin.cs:97` `private static readonly SemaphoreSlim LastAdminGate = new(1, 1);`; `:170` `await LastAdminGate.WaitAsync(ct)`; `:176-183` check; `:179` `&& await CountActiveAdminsAsync(token).ConfigureAwait(false) <= 1)`; `:185` write; disable twin `:209-224`, check at `:218`; store has no conditional update: `dotnet/src/Pencil2.Infrastructure/Repositories/EfIdentityStores.cs:381-382` `SetRoleAsync(long id, string role, …) => MutateAsync(id, u => u.Role = role, ct)`; count from full list `UserAdmin.cs:236-240` | `static` semaphore protects one process only; no DB-level last-admin constraint. Cited lines exact. |
| SF12 | `GradeRecord` is neither audited nor soft-deletable; `DeleteAsync` hard-deletes | CONFIRMED | `dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeStore.cs:278-294` — `context.Set<GradeRecord>().Remove(row); await context.SaveChangesAsync(ct);` with the code's own comment `:289-291` `grades has no deleted_at column … GradeRecord is not IAudited, so the interceptor has no audit surface here`; `dotnet/src/Pencil2.Domain/Grading/StageRuleEntities.cs:91` `public sealed class GradeRecord` (no `IAudited`/`ISoftDeletable`; the interfaces exist in `dotnet/src/Pencil2.Domain/Common/AuditableEntity.cs:9,21`) | Note the stale class doc at `StageRuleEntities.cs:87` claims "soft-delete + audit per P0.18 policy" while the class implements neither — strengthens the finding. |
| SF13 | Roster loads have no cancellation and are not busy-gated; a fast section switch can repopulate the grid with the previous section's roster under the new header | **PARTIAL** | Real parts: `dotnet/src/Pencil2.App/Absences/DailyAbsencesViewModel.cs:548` `public async Task LoadRosterAsync(CancellationToken ct = default)` (already takes a token); no linked/supersede CTS, no load-version guard; `:276` `RefreshCommand = GuardedCommand(ct => LoadRosterAsync(ct));` has no `IsBusy` canExecute (contrast `:274` `GuardedCommand(SaveAsync, () => !IsBusy && CanSave)`); `SelectedSection`/`Date` are re-read across awaits (`:561`, `:564`, `:588`, `:602-605`). Contradiction 1: "no cancellation" — the command is an `AsyncRelayCommand` built with the cancelable-delegate ctor (`PageViewModel.cs:74-84`; `CommunityToolkit.Mvvm` 8.4.0 pinned at `dotnet/Directory.Packages.props:15`), and its `ExecuteAsync` cancels the previous execution's `CancellationTokenSource` before starting a new one (IL call edge to `CancellationTokenSource.Cancel` at IL offset 43; REA evidence `ev_1a4c5f8bc0f9d798c2f64148ab1f1563ca6324ad03d376f73ea3b8c1cdcd056d` on `CommunityToolkit.Mvvm.dll`, sha256 `7d7eb5c0…`). So a superseded load is normally cancelled at its next awaited service call. Contradiction 2: the claimed symptom "previous section's roster under the new header" is contradicted by `:602-605`, which filters `_allStudents` by the **live** `SelectedSection` immediately before populating — the roster list cannot be the previous section's. | Residual real defect: section/date are read repeatedly across awaits, so an in-flight load can apply the previous section's absence/session state to the new section's students; a load resumed after its last await (`:588`) is not token-checked before `Students.Clear()`/repopulate (`:607-662`); and no version guard makes ordering deterministic. The proposed remediation (explicit linked CTS + IsBusy gate) is only partly the fix: a supersede/version guard and post-await token check are what close the residual window (see §4). |
| SF14 | Bindings parse in en-US (no `Language` override anywhere); a French "15,5" never reaches the VM and saving persists the old grade with a success message | CONFIRMED | `dotnet/src/Pencil2.App/Grades/Views/GradesSheetsView.xaml:99-100` `Binding="{Binding Grade, UpdateSourceTrigger=PropertyChanged}"`; `dotnet/src/Pencil2.App/StageRules/Views/StageRulesView.xaml:436,443,450` bindings to `ActiveEdit.Value` (int, `StageRulesRows.cs:431`), `ExamWeightPercent`/`ActivityWeightPercent` (decimal, `:437,:443`); no `LanguageProperty` / `xml:lang` / `Language="` anywhere in `dotnet/` (grep → no matches), no thread culture override in App (grep → no matches); save-all path reports success over old VM values (`GradesViewModels.cs:191-202`) | WPF binding conversion uses `FrameworkElement.Language`, default en-US. Cited XAML lines exact. |
| SF15 | Read-path report silently seeds compensation rows with a `catch (Exception) { }`; failure invisible; labeled `[ReadOnlyOperation]` | CONFIRMED | `dotnet/src/Pencil2.Application/Staff/DailyReportService.cs:69-70` `[ReadOnlyOperation] public async Task<DailyReportDto> BuildAsync(`; `:156-157` calls `PersistAndReadCompensationAsync`; `:282-297` seeds (`SeedFromAttendanceAsync`) inside `try`, `catch (OperationCanceledException) { throw; }`, then `catch (Exception) { // Legacy warns and keeps rendering the report when the auto-save fails. }`; attribute semantics `dotnet/src/Pencil2.Application/Auth/ReadOnlyOperationAttribute.cs:3-7` (exempts marked methods from the write-by-default authorization scan) | Nit: the catch is not literally empty (it has a comment) and the seed is gated by `AccessPolicy.IsAllowed(… StaffWrite)` at `:283`; still silent and still a write in a method declared read-only. |
| SF16 | Accept/reject records `Environment.UserName` and no `AccessPolicy.Require`; a viewer could rewrite canonical mappings | CONFIRMED | `dotnet/src/Pencil2.App/UnresolvedWorklist/UnresolvedWorklistViewModel.cs:140` `Environment.UserName` (accept) and `:165` (reject); `dotnet/src/Pencil2.Infrastructure/Importer/LookupResolve/UnresolvedWorklistService.cs:33-57` ctor has no `IActorProvider`, whole file has no `AccessPolicy` call; `reviewedBy` only forwarded to `MarkReviewedAsync` (`:127-129`, `:138-140`); page absent from `dotnet/src/Pencil2.App/Navigation/PageRegistrations.cs:35-72` (35 entries, no worklist); only the service is registered (`AppComposition.cs:107`) | Cited lines exact; the "viewer could rewrite" is **latent** — the page is not registered, so no current shell path reaches it. Plan's D-SF14/Task 15 acknowledge this ("registered only after this lands"), so the claims are accurate; do not inflate severity. |

## 2. FALSE / PARTIAL / CONFIRMED-SUBSTANCE claims in plain language

**CONFIRMED-SUBSTANCE — SF7 (partial unique index config).** The defect is real: the grade upsert
reads existing rows and then inserts (`EfGradeStore.cs:379-381`, `:433/:441`, `:452`), and the only
unique index on `grades` is the new-key one filtered `subject_code IS NOT NULL AND assessment IS NOT
NULL` (migration `0010_GradeAssessments.cs:115-120`), so legacy-key rows have no DB-level uniqueness.
But the cited path `dotnet/src/Pencil2.Infrastructure/Data/Lookups/LookupChildEntityConfigurations.cs`
does not exist. The real file is
`dotnet/src/Pencil2.Infrastructure/Data/LookupChildEntityConfigurations.cs`; its lines **77-86**
contain exactly the cited `.IsUnique().HasFilter(...)` block, so only the directory is wrong (same
error propagates to Task 7's "mirror `LookupChildEntityConfigurations.cs:77-86`", which is harmless
as a bare filename).

**PARTIAL — SF13 (roster load race).** Two of the three sub-claims are wrong or overstated:
1. *"no cancellation"* — `RefreshCommand` is an `AsyncRelayCommand` over a cancelable delegate
   (`PageViewModel.cs:74-84`; toolkit 8.4.0 pinned in `Directory.Packages.props:15`). Toolkit IL
   (verified on the installed `CommunityToolkit.Mvvm.dll`) shows `ExecuteAsync` cancels the previous
   execution's `CancellationTokenSource` before invoking the new delegate
   (`CancellationTokenSource.Cancel` call edge at IL offset 43). A superseded roster load therefore
   *is* cancelled at its next awaited service call, which sharpens the plan's premise.
2. *Symptom "previous section's roster under the new header"* — not reproducible from this code:
   the list that is repopulated is filtered by the live `SelectedSection` at
   `DailyAbsencesViewModel.cs:602-605`, so the roster always matches the current header.
   What *can* go stale is the absence/session state: `SelectedSection`/`Date` are re-read at
   `:561`, `:564`, `:588` across awaits, and a load that resumes after its last await `:588` runs
   `Students.Clear()` + repopulate (`:607-662`) without a token check, so it can apply the previous
   section's `dayRows`/`_previouslyAbsentCodes`/session-slot statuses to the new section's students.
   There is genuinely no load-version/supersede guard.
   The "not busy-gated" part is accurate for the explicit `canExecute` (`:276` vs `:274`), though the
   toolkit's default `CanExecute` already disables re-invocation while running; the UI still triggers
   overlapping loads because the Date/section setters call `RefreshCommand.Execute(null)` directly
   (`:342`, `:523`), bypassing `CanExecute`.
   Verdict: real residual race, but the mechanism and symptom as written are wrong enough that a fix
   built only on the stated premise would not close the actual window.

**SF16 caveat (not counted PARTIAL):** the described missing-authorization defect is real at the
service layer, but the page is not registered in `PageRegistrations.cs`, so "a viewer could rewrite
canonical mappings" is currently unreachable through the shell. The plan itself gates registration
on the fix (D-SF14), so the claim is consistent when read with that gate; severity should be treated
as latent, not live.

**SF4 wording nit:** "age distribution +1 for everyone born after today's date" is imprecise; the
over-count is for every student whose birthday has not yet occurred in the current calendar year.
The mechanism claim (UTC year − birth year) is exact.

**SF15 wording nit:** the catch is `catch (Exception) { /* comment */ }`, not a literally empty
`{ }`, and the seeding is role-gated by `AccessPolicy.IsAllowed(StaffWrite)`; it is still silent.

No core finding was FALSE or UNVERIFIABLE. The only runtime-dependent aspects (SF6/SF7 lost-update
outcomes under a real database, SF13 actual interleaving) were adjudicated from the static mechanism;
the plan's descriptions of those mechanisms are accurate apart from SF13.

## 3. Task/Decision claims tied to SF1–SF16 — cross-check

| Claim (plan §3/§4) | Verdict | Evidence |
|---|---|---|
| M14 whole-sheet validation rule still applies to grade-sheet save | CONFIRMED | `GradesViewModels.cs:166-168` `// M14: validate the whole sheet before writing. One invalid row must not leave the rows before it persisted.`; validation loop `:169-189`, `GradeEntryValidation.Validate` at `:181`; rule documented in `dotnet/tests/Pencil2.App.Tests/Grades/GradesSheetsViewModelTests.cs:12` |
| Shell dirty guard at `Navigation.cs:273` | CONFIRMED | `Navigation.cs:273` `if (CurrentViewModel is IDirtyAware dirty && dirty.IsDirty)`; `CanLeaveAsync` `:271-283`; callers `ShellViewModel.cs:375,555`, `ShellWindow.xaml.cs:61` |
| `IDirtyAware`/`CanLeaveAsync` pattern and an existing navigation test | CONFIRMED | `Navigation.cs:198-202` interface, `:223,:271` method; `PageViewModel.cs:17,47-57`; test exists: `dotnet/tests/Pencil2.App.Tests/Navigation/NavigationGuardTests.cs:123-138,172-178` |
| `DailyAbsenceStudentRow` dirty pattern to copy for `GradeRowViewModel` | CONFIRMED | `DailyAbsencesViewModel.cs:103-218`: `IsDirty` `:121-125`, `_suppressDirty`, slot-change watcher `:171-186`, `MarkClean()` `:189-200`; asserted in `DailyAbsencesViewModelTests.cs:312` |
| `TimeProvider.GetLocalNow` exists / is the target clock API | CONFIRMED | Already used: `AbsenceService.cs:183` `_timeProvider.GetLocalNow()`, `DailyAbsencesViewModel.cs:272`, `Session.cs:122,105` (`GetLocalNow`) |
| `StudentValidation.RequireSchoolYear` validator | CONFIRMED | `dotnet/src/Pencil2.Application/Students/StudentValidation.cs:36` `public static string RequireSchoolYear(string? value)`; throws `StudentValidationException(..., "INVALID_SCHOOL_YEAR")` |
| `CodePagesEncodingProvider` already registered in `XlsReader` | CONFIRMED | `dotnet/src/Pencil2.Infrastructure/ImportCenter/Readers/XlsReader.cs:13` `System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);` |
| Partial unique index config at `LookupChildEntityConfigurations.cs:77-86` | CONFIRMED-SUBSTANCE | Lines exact in `dotnet/src/Pencil2.Infrastructure/Data/LookupChildEntityConfigurations.cs:77-86`; plan's parent directory (`Data/Lookups/`) wrong |
| `[ReadOnlyOperation]` on the report build path | CONFIRMED | `DailyReportService.cs:69-70`; semantics in `ReadOnlyOperationAttribute.cs:3-7` |
| `GradeRecord` audit/soft-delete absence (Task 8 "implements IAudited + ISoftDeletable" as the change) | CONFIRMED | `StageRuleEntities.cs:91` plain class; store comment `EfGradeStore.cs:289-291`; interfaces at `AuditableEntity.cs:9,21` |
| `Environment.UserName` in worklist accept/reject, no `AccessPolicy.Require` | CONFIRMED | `UnresolvedWorklistViewModel.cs:140,165`; service `UnresolvedWorklistService.cs` has no actor/policy usage |
| "Page is registered only after this lands" → page currently NOT registered | CONFIRMED | `PageRegistrations.cs:35-72` `All` has 35 entries and no `UnresolvedWorklist`; only `AppComposition.cs:107` registers the service |
| Task 4 line ref: delete the `catch (StudentValidationException)` at `:170-174` | CONFIRMED (±5) | Actual catch at `SchoolIdentityViewModel.cs:173-176`; provider-side validator already exists at `Session.cs:223` (see §4.3) |
| Task 3 line refs: `LoadRosterAsync :548`, legacy rows `:687`, `:704-707`, `deleteCodes :725-728`, linked-CTS pattern `GradesSheetsViewModel.LoadAsync:106-107` | CONFIRMED | All exact: `DailyAbsencesViewModel.cs:548,687,704-707,725-728`; `GradesViewModels.cs:106-107` `loadCts?.Cancel(); loadCts = CancellationTokenSource.CreateLinkedTokenSource(ct);` |
| Task 2 line refs: Date setter `:340-343`, `OnSectionChanged :523` | CONFIRMED | Date setter `DailyAbsencesViewModel.cs:330-346` (refresh at `:342`); `OnSectionChanged` `:519-524` (refresh at `:523`) |
| Task 12 line refs: `AbsenceRanges.cs:23`, `AbsenceService.cs:67`, `AppComposition.cs:110` | CONFIRMED | All exact, see SF10 row |

## 4. Plan-A internal inconsistencies observed in this scope

1. **SF13 vs Task 3 (substantive).** Task 3 says `LoadRosterAsync (:548)` "takes a
   `CancellationToken`" as a change — it already does (`:548`). More importantly, "no cancellation"
   is contradicted by the toolkit's automatic cancel-previous behavior for cancelable-delegate
   `AsyncRelayCommand`s (see §2). The remediation should keep the linked-CTS idea but add a
   load-generation/version guard and a `ct.ThrowIfCancellationRequested()` after the final await
   before mutating `Students`; otherwise the stated fix does not address the real mixed-state window.
2. **Task 2 "both pages implement IDirtyAware".** Both `GradesSheetsViewModel` and
   `DailyAbsencesViewModel` already implement `IDirtyAware` by inheritance
   (`PageViewModel.cs:17`; `Navigation.cs:198-202`). The done-criterion is already satisfied before
   any work; the meaningful criterion is that `IsDirty` actually flips (call `MarkDirty()` / propagate
   row dirty state). The finding text says this correctly ("Sheet never calls `MarkDirty()`"), but the
   task's change list and Done-when misstate the gap.
3. **Task 4 duplication.** `ISchoolYearProvider.SetActiveAsync` already validates with
   `StudentValidation.RequireSchoolYear` and throws (`Session.cs:221-224`); the identity save path
   already calls it (`SchoolIdentityViewModel.cs:169-176`) and merely swallows the exception. So
   "add the same validation in front of `_schoolYears.SetActiveAsync`" is redundant; the load-bearing
   change is only to stop swallowing/validate before the identity-store write. Harmless but the plan
   implies validation is absent.
4. **Task 13 "existing M14 validation already blocks it".** M14 validates the `GradeRecord`s built
   from current VM values (`GradesViewModels.cs:166-189`). A culture-parse failure leaves the old
   *valid* value in the VM, so the built record passes M14 and the save is **not** blocked without a
   new per-field invalid state. The parenthetical overstates what the existing rule buys; the planned
   `ValidatesOnExceptions`/`FormField.Error` work is required for blocking, not just "surface why."
5. **Task 2 "navigation test already exists for the pattern"** is accurate
   (`NavigationGuardTests.cs`), but it tests a fake `IDirtyAware`; there is no test proving either of
   these two pages' `IsDirty` flips — worth stating explicitly so Task 2's tests are new-work, not
   duplicate coverage.
6. **Minor:** Task 1 says `GradeRowViewModel` "set `IsDirty` on grade/assessment changes", but
   `GradeRowViewModel` has no assessment property (only `Grade`, `GradesViewModels.cs:15-30`) — the
   wording appears copied from the import model.
7. **Minor:** SF15's "bare `catch (Exception) { }`" is stylized; the actual catch has a comment and
   the seeding is capability-gated (`DailyReportService.cs:283,294-297`). Does not change the verdict.

## 5. Coverage / limitations

- All cited files for SF1–SF16 exist except the one wrong directory in SF7. Re-verified line ranges
  against the working tree on 2026-10-31; drift from the plan's stated snapshot was zero for the
  core findings.
- No build/tests were run (per instructions). Runtime/database outcomes for SF6/SF7 (lost update,
  duplicate insert) are inferred from the static read-modify-write / check-then-insert code and the
  absence of a covering constraint; they were not reproduced against SQLite.
- SF13's cancellation semantics were settled from the actual restored package
  (`CommunityToolkit.Mvvm` 8.4.0, `Directory.Packages.props:15`): read-only metadata/IL inspection of
  `CommunityToolkit.Mvvm.dll` (sha256 `7d7eb5c066cfe883b439b1200bf5dcb387b1e5319dd2edbdaa9e23adfe416452`),
  `AsyncRelayCommand.ExecuteAsync` MethodDef `0x060000c0` — call edge to
  `System.Threading.CancellationTokenSource.Cancel` at IL offset 43. This is the only non-static-source
  evidence used; no target code was executed and no repo state was modified.
