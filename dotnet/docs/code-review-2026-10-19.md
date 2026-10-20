# Pencil2 — Full Code Review

> Date: 2026-10-19. Scope: `dotnet/` solution — 4 src projects + 4 test projects
> (348 `.cs` files, ~56k lines C#, 41 `.xaml`, 1 039 tests).
> Method: file-by-file read of every source file, plus 4 parallel layer reviews
> (Domain/Application, Infrastructure, WPF App, Tests) and independent
> re-verification of every claim reported below.
> **Baseline: `dotnet build` → 0 warnings, 0 errors. `dotnet test` → 1 039 passed, 0 failed
> (App.Tests 7 m 51 s, Infrastructure.Tests 2 m 48 s, Application.Tests 745 ms, Domain.Tests 70 ms).**

Paths are relative to `dotnet/`.

> **Verification pass (2026-10-19, second review).** Every claim was re-checked against the
> working tree. Corrections are applied inline and marked **[Corrected]**, **[Downgraded]** or
> **[Refuted]**. Summary:
> * **Refuted / withdrawn:** C3 as written (downgraded to High, see below), M25, the
>   `StageRulesView` `IsEnabled` item in §4, and M20's "only 3 test methods" count.
> * **Narrowed:** C2, C4, H4, H5, H6, H12, H13, H14, H20, H21, H24, M3, M5, M8, M10, M11, M16,
>   M22, M30, M34, M37, M38, M39, and several §5 "verified correct" bullets.
> * **Latent, not live:** `IElectronDbImporter`, `SqliteImportTarget` and the backup restore path
>   have **no production caller** (see §4). C3, C4, H19, H20, H22-H25 are pre-ship blockers for
>   when the importer is wired up; they cannot affect a user today.
> * **Baseline re-run (2026-10-20, after the H13 fix):** `dotnet build` → 0 warnings, 0 errors;
>   **Domain.Tests 10 · Application.Tests 620 · Infrastructure.Tests 219 · App.Tests 192 = 1 041
>   passed, 0 failed** (App.Tests 6 m 08 s, Infrastructure.Tests 1 m 58 s). The earlier 1 039 figure
>   is superseded.
> * **Final re-run (2026-10-20, Steps 0-8):** `dotnet build` → 0 warnings, 0 errors;
>   **Domain.Tests 14 · Application.Tests 685 · Infrastructure.Tests 285 · App.Tests 237 =
>   1 221 passed, 0 failed** (App.Tests 5 m 34 s, Infrastructure.Tests 2 m 05 s).

**Totals (after verification): 3 Critical · 26 High · 38 Medium · ~24 Low/design.**

> **Executing the fixes?** Start at **§6 Execution plan**. It has the ground rules, the step
> order with a "done when" test per item, and the user decisions (D1-D6) that must be answered
> before the items marked ⚖.

The largest *live* risk is the **app's visible surface** (C1, H1, H2, H4, H17): several
shipped pages and menu entries do not work at all, and one page wipes data. The largest
*latent* risk is the **legacy Electron → .NET import path** (C4, H19-H25, former C3). It has
the widest blast radius, because it writes the whole school database, and the least coverage,
but nothing in the app calls it yet.

---

## 1. Critical

### C1 — Saving the school identity wipes it (data loss)
`src/Pencil2.App/Settings/SchoolIdentityViewModel.cs:106-119`

```csharp
var current = await _store.GetAsync(ct);
await _store.SaveAsync(current with
{
    Country = Country, Ministry = Ministry, Academy = Academy,
    Directorate = Directorate, SchoolName = SchoolName, SchoolCode = SchoolCode, ...
}, ct);
```

`SchoolIdentityViewModel` implements neither `IPageActivation` nor any load-on-construction, and
`Settings/Views/SchoolIdentityView.xaml:52` offers only a manual **Load** button. The form opens
with all 12 fields empty, so pressing **Save** overwrites the persisted school identity (name,
code, director, footer, school year) with empty strings. The class header even claims *"dirty
tracking drives the navigation guard"* — but it is not `IDirtyAware`, so the navigation guard does
not fire either.

**Fix:** load the identity in the constructor / `ActivateAsync`; disable Save until loaded; or
write only fields the user actually changed (track a loaded baseline and diff).

### C2 — The `permissions` golden fixture was edited to match the port
`fixtures/golden/permissions.json` (uncommitted working-tree change)

```diff
       "role": "principal",
       "page": "settings-defaults"
     },
-    "output": false
+    "output": true
```

The fixture is the reference encoding of the **legacy Electron** answer (`false` for
`principal`/`director`/`staff` on `settings-defaults`). The .NET port returns `true`
(`src/Pencil2.Application/Auth/PageAccess.cs:64` plus the `director`/`staff → principal` aliases
in `Roles.cs:48-50`). The fixture was rewritten to match the port, so
`tests/Pencil2.Application.Tests/Golden/permissionsParityTests.cs:36` now validates those cases
against the implementation itself. `fixtures/golden/manifest.json` still reports all 672 cases as
generated from the Electron baseline, and `GoldenManifestTests` never opens the fixture files, so
nothing would detect an edit.

**[Corrected]** The diff has **6 hunks**, not 1: three `canAccessPage` outputs flipped and
`settings-defaults` added to three `getAllowedPages` lists. The divergence **is** recorded, in a
comment at `permissionsParityTests.cs:11-13` ("Intentional divergence … product decision"), and
in Task 7 of `docs/reference-data-core-plan.md`. So this is a documented product decision, not a
hidden edit. What remains wrong: the decision lives inside the Electron-baseline fixture, and no
hash pins that fixture.

**Fix:** keep the fixture byte-identical to the generator output; move product decisions to a
separate `permissions.divergences.json`; pin a SHA-256 per fixture in `manifest.json` and fail CI
when a fixture changes without a manifest update.

### C3 — [Downgraded to High; scenario refuted] Neutral `''` coercion of FK columns can still abort the legacy import
`src/Pencil2.Infrastructure/Importer/SqliteImportTarget.cs:253-257,297-303`

```csharp
if (_notNullDefaults.TryGetValue(targetColumn, out string? neutral))
{
    _nullCoercions[table] = _nullCoercions.GetValueOrDefault(table) + 1;
    return neutral == "0" ? 0L : neutral;      // TEXT → string.Empty
}
…
neutral[name] = type.Contains("INT", …) || type.Contains("REAL", …) || type.Contains("NUM", …)
    ? "0" : string.Empty;                        // ← "" for every TEXT NOT NULL column
```

The target enforces FKs (`PRAGMA foreign_keys = ON` is on every connection,
`Encryption/SqliteConnectionFactory.cs:33`). The legacy schema makes **`sections.level_code`
nullable** (`docs/dotnet-migration/schema.final.sql`, `level_code TEXT`); the target makes it
`TEXT NOT NULL` with `FK_sections_education_levels_level_code_cycle_code` on
`(level_code, cycle_code)` → `education_levels`, `onDelete: Restrict`
(`Migrations/20261018152309_0001_Baseline.cs`, `FK_sections_education_levels_level_code_cycle_code`).

~~So a legacy `sections` row with `level_code IS NULL` is coerced to `''` → `FOREIGN KEY
constraint failed` … The backfill runs after the `sections` rows are inserted, so it can never
run.~~

**[Refuted as written]** That scenario does not happen. Two things get in the way:
* `SqliteImportTarget.WriteBatchAsync` runs `LookupImportProvenance.QuarantineRow` on every row
  **before** `ValueFor` (`SqliteImportTarget.cs:144-150`, the `LOOKUP-COERCION-2B` block).
  `level_code` is a NOT NULL lookup-bound column of `sections` (`LookupResolveTables.cs:59-64`).
  So a row where it is NULL is counted in `LookupQuarantinedRows["sections"]` and skipped. It
  never reaches the INSERT.
* The backfill *does* run. `OnTableCopiedAsync` fires right after the `sections` copy
  (`ElectronDbImporter.cs:241-245` → `LookupResolveStage.cs:152-163`). Then
  `TargetSectionsLevelWriter` re-writes the quarantined rows with `level_code` filled in, via the
  PK upsert. Rows it cannot match stay dropped and counted. It is skipped in dry runs.

**What remains (High):**
* `QuarantineRow` only tests `value is null`. A legacy `''`, or a non-NULL `level_code` that is
  missing from the target `education_levels` (e.g. the `TC`/`TCSF` code mismatch noted in
  `reference-data-core-plan.md`), goes straight to the INSERT. `sections` is a lookup-phase table
  and never passes through `ResolveRow`, so that row raises `FOREIGN KEY constraint failed` and
  aborts the whole run (see H23).
* NOT NULL FK columns that are **not** in `BoundColumns` still get the neutral `''`/`0` coercion,
  with the same outcome.
* `LookupQuarantinedRows["sections"]` is not decremented when the backfill re-inserts a row, so
  the report over-counts drops.

**Fix:** (a) never neutral-coerce a column that participates in an FK: detect FK columns from
`PRAGMA foreign_key_list` and quarantine the row instead; (b) extend `QuarantineRow` to treat
`''` and codes absent from the target catalog as quarantine-worthy; (c) surface a per-row reject
instead of letting `SqliteException` abort the batch (H23); (d) decrement the quarantine counter
for rows the backfill recovers.

### C4 — The default lookup policy makes every legacy subject alias inert, silently dropping grade rows
`src/Pencil2.Infrastructure/Importer/LookupResolve/LookupResolvePolicy.cs:23,37-38` +
`Importer/LookupResolve/SqliteLookupCatalogLoader.cs:388-392` +
`Importer/LookupResolve/AliasMigration.cs:612-616`

```csharp
public static LookupResolvePolicy Default { get; } = new LookupResolvePolicy();
…
public IReadOnlyDictionary<string, IReadOnlyList<string>> SubjectAliasCycles { get; init; } =
    new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
```

`SubjectAliasCycles` ships **empty**. The legacy `subject_aliases` table is global (no
`cycle_code`), so *every* legacy subject alias takes this branch:

```csharp
if (!policy.SubjectAliasCycles.TryGetValue(key, out IReadOnlyList<string>? cycles) || cycles.Count == 0)
{
    reviewedSubjects.Add($"'{raw}' → {subject}");
    continue;                                   // alias NEVER loaded into the catalog
}
```

The alias never enters the catalog, so any `grades.subject` that is an alias (rather than a
canonical `subject_code`) fails to resolve — and `subject` is declared **fact-critical**
(`Importer/LookupResolve/LookupResolveTables.cs:75`) → the row is **quarantined and dropped**.

`SubjectUsageAnalyzer` (`Importer/LookupResolve/AliasMigration.cs:1006`) computes exactly the map
needed, but it has **no call site anywhere in `src/`** — the policy has to be hand-authored into a
file that does not exist.

**Why it matters:** grades are lost and the import still "succeeds".

**[Corrected]** The loss is not silent, and not every alias row is lost:
* `LookupValueResolver.Resolve` (`:75-97`) still tries the exact canonical code, the subject
  labels, and a normalized match. Only alias spellings that match none of these are quarantined.
* Each dropped row becomes an `ImportReject` with provenance, is counted in `TotalRejectedRows` and
  `import-report.md`, and gets an `unresolved_reference` row.
* Unused aliases are logged as `subject-alias unused: …` (`LookupResolveStage.cs:126-130`).

The defect stands: the loss is reported, but it should fail the import.

**Fix:** wire `SubjectUsageAnalyzer.AnalyzeAsync` into the stage and derive `SubjectAliasCycles`
from it (or make the loader fall back to the usage map when the policy is empty); treat "N subject
aliases unused" as a hard failure rather than a silent skip.

---

## 2. High

### H1 — 23 of 47 sidebar pages navigate to nothing, silently
`src/Pencil2.App/Navigation/PageRegistrations.cs:17-44` registers **25** page factories;
`src/Pencil2.App/Shell/SidebarMenu.cs:16-38` lists **47** sidebar page ids (46 section ids plus
the `index` home id); the remaining page
ids live in the role matrix (`src/Pencil2.App/Navigation/Navigation.cs:142-199`) so they render
and are clickable. `NavigationService.NavigateAsync` returns `false` for an unregistered id
(`Navigation.cs:311-314`) and the shell discards the result:

```csharp
// src/Pencil2.App/Shell/ShellViewModel.cs:436-445
await _navigation.NavigateAsync(pageId, ct).ConfigureAwait(true);   // bool dropped
```

Unreachable ids: `students-orientation, student-support, timetable-teachers, timetable-students,
timetable-rooms, timetable-redistribution, teachers-schedule, exams-tests, exam-papers, results-hub,
staff-daily-report, teachers-absence, teachers-performance, tracking-teachers-performance,
compensation-tracking, inspectors, analytics, reports-certificates, reports-semester, settings-sync,
settings-license, settings-logs, app-admin`.

**Fix:** filter the sidebar by the registered set, register stubs, or toast when `NavigateAsync`
returns `false`.

### H2 — Five shipped pages are permanently empty
`src/Pencil2.App/Absences/AbsencesViewModel.cs:49`, `Absences/AbsenceAnalyticsViewModel.cs:47`,
`Correspondence/CorrespondenceViewModel.cs:49`, `Absences/AbsenceWeeklyViewModel.cs:71`,
`Staff/StaffViewModel.cs:47,108`

None of these VMs implements `IPageActivation`; none of the views
(`Absences/Views/AbsencesView.xaml`, `AbsenceWeeklyView.xaml`, `AbsenceAnalyticsView.xaml`,
`Correspondence/Views/CorrespondenceView.xaml`, `Staff/Views/StaffView.xaml`) contains a single
`Command=` binding or a `Loaded` handler. `AbsencesViewModel.Refresh()` is called only *after* a
save/delete; `StaffViewModel.RefreshAttendanceAsync` has **exactly one occurrence in the whole
repo — its own definition**. The pages render an empty grid with no error and no way to load.

**Fix:** implement `IPageActivation` on each and move the synchronous DB reads off the UI thread.

### H3 — The student card never computes a general average
`src/Pencil2.Application/Students/StudentCardQuery.cs:123-128`

```csharp
GradingContextInput context = new()
{
    CycleCode = cycle, SchoolYear = year, StreamCode = branch,
};
```

`context.RuleSet` is never set, so `StudentAverages.ComputeWeightedGeneralAverage` always takes
the `payload is not { HasActiveSet: true }` branch (`Grades/StudentAverages.cs:116-121`) and
returns `RulesUnavailable`. The general average is therefore always `null` and the card always
flags the student incomplete. `SubjectAveraging.ComputeOfficialSubjectAverage` needs the same rule
set whenever a subject has both exams and activities (`SubjectAveraging.cs:109-113`), so mixed
subjects show no average either. The only place in the codebase that sets `RuleSet` is
`src/Pencil2.App/Grades/GradesViewModels.cs:262`.

**Fix:** inject `IStageRuleSetStore` into `StudentCardQuery`, load the active set for
(year, cycle) and set `RuleSet` on the context.

### H4 — Import Center cards cannot be selected
`src/Pencil2.App/ImportCenter/Views/ImportCenterView.xaml:60`

```xml
Command="{Binding DataContext.SelectCardCommand, RelativeSource={RelativeSource AncestorType=UserControl}}"
```

`ImportCenterViewModel` has no `SelectCardCommand`; selection only happens through the
`SelectedCard` setter, which nothing calls. `ImportCenterViewModel.cs:327` sets
`SelectedCard = Cards.FirstOrDefault()` (MassarStudents), so **Grades, Absences, StudentStatus,
PprTeachers, FetTimetable and Orientation imports are unreachable**.

**[Corrected — impact narrower]** Only **StudentStatus** is actually lost to this bug. PprTeachers
(`:274`), FetTimetable (`:286`) and Orientation (`:322`) are hard-coded `IsEnabled = false`.
Grades and Absences have no registered committer (`AppComposition.cs` registers only
`StudentsCommitter` and `StudentStatusCommitter`), so `ApplyCommitterAvailability` disables them
anyway.

**Fix:** add `SelectCardCommand` (or handle `MouseLeftButtonUp` on the card).

### H5 — The `page_role_access` override table is never enforced
`src/Pencil2.App/Navigation/Navigation.cs:93-140`

`GetEffectiveRoles` (sync) never touches `_store`; only `GetEffectiveRolesAsync` does, and its
only caller is `CanAccessAsync` — **which has zero call sites in the entire solution.** The shell
uses the sync `GetAllowedPages` (`Shell/ShellViewModel.cs:396,502`) and `CanAccess`
(`:438`). Rows in `page_role_access` — imported from the legacy DB via
`src/Pencil2.Infrastructure/Importer/ImportTables.cs:31` — therefore have **zero effect**; the
hard-coded matrix in `PageAccess.cs` always wins. An imported legacy DB with tightened permissions
silently gets *more* access than the legacy app granted. `InvalidateOverrideCache` is dead too.

**[Corrected]** No `src` code calls `PageAccess.*`. The matrix that always wins is
`PageRegistry.BuildDefaults` (`Navigation.cs:142-199`), not `PageAccess.cs`.

**Fix:** make the access check async, or load the override rows into the cache at startup.

### H6 — Bound state is mutated off the UI thread
Verified instances (continuation resumes on a thread-pool thread because of
`ConfigureAwait(false)` after a `Task.Run`):

| File:line | Effect |
|---|---|
| `src/Pencil2.App/Teachers/TeachersViewModel.cs:163-170` | `OnPropertyChanged(nameof(Stats))` + `ApplyFilters()` reassign `PagedRows` (the `DataGrid.ItemsSource`) off-thread |
| `src/Pencil2.App/UnresolvedWorklist/UnresolvedWorklistViewModel.cs:95-108` | `Items.Clear(); Items.Add(…)` on a bound `ObservableCollection` → hard WPF crash |
| `src/Pencil2.App/Students/StudentsListViewModel.cs:538,547` | `Card = …` / `IsCardLoading = false` while the card overlay is bound |
| `src/Pencil2.App/Students/StudentsListViewModel.cs:572,598,613,629` | `IsBusy`, navigation, `profile.LoadAsync` |
| `src/Pencil2.App/Teachers/TeacherDetailViewModel.cs:202,213,266,276,311,317,366,389` | property updates |
| `src/Pencil2.App/StudentProfile/StudentProfileViewModel.cs:85,114,147,222` | property updates |
| `src/Pencil2.App/Staff/StaffViewModel.cs:53,68,83,98,114,131` | `Attendance`, `Notifications` |
| `src/Pencil2.App/Teachers/TeacherEditorViewModel.cs:183,237` | property updates |

The correct pattern already exists in the same file — `StudentsListViewModel.cs:439-446` pushes the
*query* to the pool and resumes with `ConfigureAwait(true)`. Apply that consistently.

**[Corrected]** The `Task.Run` rows are confirmed: Teachers, Staff, TeacherEditor and
StudentProfile, plus most TeacherDetail lines. Some rows are weaker:
* `UnresolvedWorklistViewModel.cs:95-108` and `StudentsListViewModel.cs:538,547` have **no**
  `Task.Run`. They resume off-thread only if the awaited call really yields, and the codebase's
  own comment (`StudentsListViewModel.cs:430-432`) notes that Microsoft.Data.Sqlite async runs
  synchronously.
* `StudentsListViewModel.cs:613` and `:629` mutate nothing after the await, so they are not real
  instances.
* WPF marshals scalar `PropertyChanged` to the UI thread. The hard-crash risk applies to the
  `ObservableCollection` mutations.

### H7 — No backup before the EF migration runs
`src/Pencil2.App/Startup/StartupCoordinator.cs:107-111` → `src/Pencil2.App/App.xaml.cs:96`

`CreateBackupAsync` has exactly **one** production call site: `App.OnExit`
(`src/Pencil2.App/App.xaml.cs:159`). Migrations run at every startup on the live school database
with **no restore point**, and a backup exists only if the app exited cleanly. The first schema
change shipped to a school will run unguarded on real data.

**Fix:** when `GetPendingMigrationsAsync()` is non-empty and the DB already has applied
migrations, take a backup first and abort startup if it fails.

### H8 — `keys.json` is written non-atomically and is not copied with backups
`src/Pencil2.Infrastructure/Encryption/DatabaseKeyManager.cs:276-280`

```csharp
private void Save(KeyFile file)
{
    Directory.CreateDirectory(Path.GetDirectoryName(_keyFilePath)!);
    File.WriteAllText(_keyFilePath, JsonSerializer.Serialize(file));
}
```

A crash or power loss during a password change or recovery-key rotation leaves a truncated
`keys.json`. Because that file holds the wrapped DB key, **the database and every backup become
permanently unreadable** — a total-loss outcome. The file is also never copied next to the backups
it is needed to read.

**Fix:** write to `keys.json.tmp`, flush, then `File.Replace` (keeps a `.bak`); copy `keys.json`
next to each backup and rotate it with the backup.

### H9 — French decimal input is silently inflated 10× in the BM scoring engine
`src/Pencil2.Application/Profile/BmScoringEngine.cs:380-382`

```csharp
string s when double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out double parsed) => parsed,
```

`NumberStyles.Any` enables `AllowThousands`, and the invariant group separator is `,` — so the
comma is stripped and the digits concatenated. Measured on this machine:

| input | result |
|---|---|
| `"12,5"` | **125** (not 12.5) |
| `"0,5"` | **5** (not 0.5) |
| `"12,34"` | **1234** |
| `"1 234,56"` | parse fails → `NaN` |

Affected fields: `distance_km` (`:100`), `lit_avg`/`sci_avg` (`:331-332`), `alignment_score`
(`:323`), `mood`/`motivation`/`confidence` (`:219-222`), `calls_count`/`meetings_count`
(`:255-256`). A Moroccan `fr-FR` entry of "12,5" km is recorded as 125 km and skews the risk
score — silently, with no error.

**[Corrected — example]** The parse defect is real for all listed fields, but the km example is
wrong. `ComputeEconomic` only tests `km > 10` (`:102-105`), so 12.5 and 125 both score the same.
It also stores points, not km. A real skew needs a value that crosses the threshold, e.g.
`"1,5"` → 15 (5 points instead of 0). `motivation`/`confidence` are scored at `:230`/`:238`, not
`:219-222`.

**Fix:** normalise the decimal separator first (replace `,` with `.`), strip grouping separators
(NBSP / U+202F / spaces), then parse with `NumberStyles.Float`.

### H10 — An explicit "active" status can never re-activate a student
`src/Pencil2.Application/Students/StudentCommands.cs:68,82,97-99` +
`src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs:250-253`

```csharp
var statusesProvided = new List<bool>(items.Count);   // collected …
statusesProvided.Add(request.Status is not null);      // … and never used
…
Status = request.Status is null ? StudentStatus.Active : StudentStatusCodes.Parse(request.Status),
```

```csharp
if (item.Status != StudentStatus.Active || existing.Status == StudentStatus.Active)
{
    existing.Status = item.Status;
}
```

Because the domain's `Status` is non-nullable, a null request status is coerced to `Active` and
becomes indistinguishable from an explicit `"active"`. The repository then has to guess. Net
effect: **item `Active` + existing `Dropout` → the status is not applied**, so a dropped student
can never be re-activated through `addBulk` / import. The rule that stops a Massar re-import from
resurrecting dropped students works only by coincidence of the `Active` sentinel.

**Fix:** carry the status as `string?` on the upsert item and write it only when non-null; delete
the dead `statusesProvided` list.

### H11 — A cancelled import commit is reported as a rollback
`src/Pencil2.Application/ImportCenter/ImportPipeline.cs:339-349`

```csharp
try   { var result = await committer.CommitAsync(validRows, review, context, ct).ConfigureAwait(false); return (result, null); }
catch (Exception ex)
{     return (null, new ImportFailure(ImportErrorCodes.ImportRollback, ImportSaveState.NoneSaved, …)); }
```

The preview path gets this right twice (`:215-218`, `:282-285`); the commit path does not. A
cancelled commit surfaces to the user as *"the import was rolled back"*, and the caller's
`CancellationToken` is swallowed.

**Fix:** add `catch (OperationCanceledException) { throw; }` before the catch-all.

### H12 — The raw-SQL import bypasses every EF value converter
`src/Pencil2.Infrastructure/Importer/ImportTables.cs:135-152` +
`src/Pencil2.Infrastructure/Importer/SqliteImportTarget.cs:226-260`

The model converts `DateTime` → `yyyy-MM-ddTHH:mm:ss.fffZ` TEXT
(`src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs:36-39`,
`Data/UtcTextValueConverter.cs:29-30` — a **strict** `DateTime.ParseExact`), and converts
`Student.Status`, `Absence.AbsenceType`, `StudentMovement.MovementType` and lookup `Source` to
codes. `SqliteImportTarget` writes raw parameter values, so **none of those converters apply.**

The importer does normalise timestamps — but only for the three column names in the allow-list:

```csharp
["*"] = new HashSet<string>(StringComparer.Ordinal) { "created_at", "updated_at", "deleted_at" },
```

The target model has three other `DateTime` columns that are **not** covered: `users.last_login_at`
(`Identity/IdentityRecords.cs:16`), `rule_change_log.changed_at`, and
`unresolved_references.reviewed_at`. `users` and `students` are both in
`ImportTables.OrderedTables`, so their raw values are written. `students.birth_date` is a
`DateOnly?` with the same problem.

A legacy `users.last_login_at` of `CURRENT_TIMESTAMP` ("2025-09-01 08:00:00") or epoch-ms is
written verbatim into a TEXT column that EF later parses with `ParseExact(..., "yyyy-MM-ddTHH:mm:ss.fffZ")`
→ **`FormatException` on every read of that user row**.

**[Corrected]** `rule_change_log` and `unresolved_references` are **not** in `OrderedTables`, so
the importer never writes them, and listing them here is moot. The confirmed exposures are
`users.last_login_at` (strict converter) and `students.birth_date`. Whether a given legacy
`birth_date` text fails on read depends on EF's default SQLite `DateOnly` parse, which was not
verified.

**Fix:** derive the timestamp allow-list from the EF model (all `DateTime`/`DateOnly` columns),
not a hand-written list of three names; and normalise `DateOnly` values to `yyyy-MM-dd`.

### H13 — A test provisions a real admin account with a published password
`tests/Pencil2.App.Tests/AccountProvisioning.cs:28-31,50,77`

```csharp
string dataDir = Path.Combine(localAppData, "Pencil2");
string dbPath = Path.Combine(dataDir, "pencil2.db");
…
await setup.CreateInitialAdminAsync("admin", "admin@pencil2.local", "AdminPassword123!");
```

This test bypasses `TestHost` (which allocates a unique temp dir) and targets the developer's
**real** `%LocalAppData%\Pencil2`, creating a live `admin`/`teacher` with published passwords and
never cleaning up. It also branches on pre-existing machine state (`if (startup.KeyFileMissing)`)
and asserts `login.LoginAsync("admin", "AdminPassword123!")` succeeds. It can modify a real
school database: it runs `MigrateAsync` on it.

**[Corrected]** "Fails on any machine whose DB already exists" is too strong. The `else` branch
(`:55-59`) unlocks, migrates and logs in, which passes if this same test created the DB. It fails
when the existing admin password differs or unlock needs a prompt. It is an active `[Fact]` and
runs on every `build.ps1` (`dotnet test Pencil2.sln`, no filter).

**Fix:** move the flow to `dotnet/tools/` as a script, or point it at a temp dir via `TestHost`
and delete it afterwards.

### H14 — The student-averages golden parity never exercises a computed average
`fixtures/golden/student-averages.json` + `tests/Pencil2.Application.Tests/Golden/student-averagesParityTests.cs:44`

```csharp
StudentAveragesResult actual = StudentAverages.ComputeStudentAverages(grades, branch, null);
```

`context` is `null`, so every case returns `RulesUnavailable` and **every expected value in the
fixture is `null`** (verified: all 16 cases). The parity test therefore pins only the fail-closed
metadata shape, never a single averaged number — the highest-consequence numeric path in the app
(the Moroccan baccalaureate average) is unsubstantiated.

The test also runs **both** branches (`null` and `"sciences"`) against each case's single
expectation (`student-averagesParityTests.cs:41-46`), while `golden-gen.js:157-161` emits one case
per `(gradeSet, branch)` pair — so a port that ignored `branch` entirely would pass.

**[Corrected]** Not every expected value is `null`. Of the 16 cases:
* 10 are averages cases. All of them have `term1`/`term2`/`general = null`.
* 6 are `round2` cases with numeric outputs (`1.005→1`, `2.675→2.68`, …).

Empty-term cases also report status `complete`, not `RulesUnavailable`. The central point holds:
no *computed average* is ever asserted.

**Fix:** extend `golden-gen.js` to supply a coefficient table; record the branch per case; assert
each case exactly once.

### H15 — The unsaved-changes guard fires for 1 of 5 dirty-tracking view-models
`src/Pencil2.App/Navigation/Navigation.cs:299`

```csharp
if (CurrentViewModel is IDirtyAware dirty && dirty.IsDirty)
```

Only `StudentProfile/StudentProfileViewModel.cs:18` implements `IDirtyAware`. These track dirtiness
but do not implement the interface, so the guard is skipped and edits are lost silently on
navigation: `Students/StudentEditorViewModel.cs:14` (the file header at `:2-3` explicitly claims
*"dirty tracking drives the navigation guard"*), `Settings/SchoolIdentityViewModel.cs:14` (same
claim at `:2`), `Teachers/TeacherEditorViewModel.cs:21`, `StageRules/StageRulesViewModel.cs:18`.

**[Note]** `TeacherEditorViewModel` is not a registered navigation page, so the guard could not
reach it anyway. There are **two** unrelated `ViewModelBase` classes
(`Students/StudentsListViewModel.cs:29` and `Shell/ShellViewModel.cs:16`); the fix must target
the Students one.

**Fix:** make `ViewModelBase` implement `IDirtyAware` (add `DirtyMessageKey`), so every VM that
tracks dirtiness participates.

### H16 — A malicious/corrupt hash row can burn unbounded CPU
`src/Pencil2.Infrastructure/Auth/PasswordHasher.cs:92-111`

```csharp
if (!int.TryParse(iterationsText, out int iterations) || iterations <= 0) { return false; }
…
byte[] computed = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
```

Both the iteration count and the derived key length come from the stored hash string, with **no
upper bound**. A row `pbkdf2$2000000000$AAAA$AAAA` attempts a two-billion-iteration PBKDF2; a
huge `expectedHex` attempts a huge allocation. The DB is encrypted, but any imported or
tampered row reaches this path.

**Fix:** clamp `iterations` to a sane range and `expected.Length` to the expected key size
(32 bytes) before deriving.

### H17 — The teachers page never loads, and its failure is swallowed
`src/Pencil2.App/Teachers/TeachersViewModel.cs:155-176`

`TeachersViewModel` does not implement `IPageActivation` and `Teachers/Views/TeachersView.xaml.cs`
has no `Loaded` handler, so the page is empty on open. `RefreshAsync` has **no `catch`**, so the
`ModuleNotAvailableException` from the `UnavailablePort` (`Services/AppComposition.cs:116`) — or
the `ArgumentException` from an empty `SchoolYear` (`TeacherService.cs:82`) — escapes into the
fire-and-forget `_ = RefreshAsync()` (`:59`) and is swallowed by the global
`TaskScheduler.UnobservedTaskException` handler (`Services/AppHostFactory.cs:118`). `SchoolYear`
(`:76`) is never seeded from the session, so it is `""`.

**Fix:** implement `IPageActivation`, seed the year from `ISchoolYearProvider`, and surface
`StatusMessage` on failure.

### H18 — A student-status import with a cycle mismatch is not blocked
`src/Pencil2.Application/ImportCenter/ImportPreflight.cs:36-41,117`

```csharp
private static readonly HashSet<string> HighRiskActions = new(StringComparer.OrdinalIgnoreCase)
{
    "students", "grades", "absences", "student-status", "orientation",
    ImportKind.MassarStudents.ToString(), ImportKind.Grades.ToString()
};
…
string action = kind.ToString();
```

`action` is the enum name — `"StudentStatus"` — but the set contains `"student-status"` with a
hyphen, which never matches. (`"absences"`/`"orientation"` do match, the set being
`OrdinalIgnoreCase`.) So for `key == "cycle" && status == "mismatch"`
(`ImportPreflight.cs:81-86`) a student-status file belonging to another cycle is only a warning
and is imported into the active cycle.

**Fix:** build the set from `nameof(ImportKind.StudentStatus)` etc.

### H19 — A dry run writes to the live production database
`src/Pencil2.Infrastructure/Importer/ElectronDbImporter.cs:129-139` +
`Importer/LookupResolve/LookupResolveStage.cs:273-278` +
`Importer/LookupResolve/UnresolvedReferenceStore.cs:48-76`

```csharp
if (!options.DryRun) { await target.CommitAsync(ct).ConfigureAwait(false); }
…
// RESOLVE-2B-START (step 2b owns this block: flush unresolved rows +
// mapping report; runs in dry-run too).
if (ResolveStage is not null)
{
    await ResolveStage.CompleteAsync(options.ReportDirectory, ct).ConfigureAwait(false);
}
```

`ImportOptions.DryRun` is documented as *"validate + count only; no rows are written"*
(`Importer/IElectronDbImporter.cs:12-13`), and the table copy is correctly skipped. But
`CompleteAsync` is called **unconditionally** and writes the buffered unresolved rows through
`_sink.UpsertAsync` → `EfUnresolvedReferenceStore.UpsertAsync` → `ExecuteSqlRawAsync("INSERT INTO
unresolved_reference …")` on a fresh context from the **live** `IDbContextFactory`. A "dry run"
therefore mutates the school database.

**[Note — latent]** This is the outcome for a DI-resolved importer, which picks the
`(TimeProvider, ILookupResolveStage?)` constructor with the EF sink. Nothing in `src/` calls the
importer yet. The dry-run test passes only because it injects `InMemoryUnresolvedReferenceStore`
by hand.

**Fix:** pass `dryRun` into `CompleteAsync` and skip `_sink.UpsertAsync` (or route to an in-memory
sink) when it is set.

### H20 — A failed import leaves the write transaction open
`src/Pencil2.Infrastructure/Importer/ElectronDbImporter.cs:107-151` +
`Importer/SqliteImportTarget.cs:195-219`

`ImportAsync` has no `try`/`finally` and never disposes the target. The rollback lives in
`SqliteImportTarget.DisposeAsync` (`_tx.RollbackAsync()`), and `IImportTarget` is not
`IDisposable`. `SqliteImportTarget` is registered **transient**
(`Data/ServiceCollectionExtensions.cs:65`), so after a mid-run failure the write transaction — and
its RESERVED lock on the database — stays open until the root DI provider is disposed, i.e. until
app exit. Every other repository call in the meantime gets `SQLITE_BUSY`.

**[Corrected]** The missing `try`/`finally` and the never-disposed target are confirmed. The
lifetime consequence is hypothetical: no production code resolves `SqliteImportTarget` or
`IElectronDbImporter` (tests construct it with `new` inside `await using`). An open write
transaction blocks other **writers**. Readers are not blocked by a RESERVED lock; the journal
mode was not checked. Fix it before the importer is wired up.

**Fix:** `try { … } catch { await target.RollbackAsync(ct); throw; }` inside `ImportAsync`, and
add `RollbackAsync` to `IImportTarget` (or make the importer own the target's lifetime).

### H21 — The DB-key password slot is never re-wrapped when the admin password changes
`src/Pencil2.Infrastructure/Encryption/DatabaseKeyManager.cs:148-155` +
`Repositories/EfIdentityStores.cs:249-254`

```csharp
public void ChangePassword(byte[] dbKey, string newPassword)
{
    …
    Save(file with { Password = WrapWithPassword(dbKey, newPassword) });
}
```

`DatabaseKeyManager.ChangePassword` has **no call site anywhere in `src/`**. The DB key's password
slot is bound to the *first-run* admin password
(`src/Pencil2.App/Startup/StartupCoordinator.cs:259`, `_keys.Initialize(password)`), while the
app's login password is re-hashed independently by `EfUserAdminStore.ResetPasswordAsync`. After
any admin password reset, `UnlockWithPassword(newPassword)` fails, `StartupCoordinator.UnlockAsync`
falls back to the recovery key (`StartupCoordinator.cs:94-96`) — and if the user never saved the
recovery key, the database is **permanently unopenable**.

**[Corrected — scenario narrower]** Normal startup does **not** unlock with the login password.
`StartupCoordinator.UnlockAsync` (`:66-105`) tries `UnlockWithDpapi` first. It prompts only if
that throws, and the user then chooses Password or RecoveryKey mode. After a reset, the
**original first-run password still unlocks** the password slot. Data loss needs all three: DPAPI
fails (other Windows user or machine, restored profile), the first-run password is forgotten,
and the recovery key was never saved. The real defect is that the unlock password silently
drifts away from the admin's current login password.

**Fix:** call `DatabaseKeyManager.ChangePassword(currentDbKey, newPassword)` from the same place
that resets the login hash, and surface an explicit "the DB unlock password must be updated too"
flow.

### H22 — The upsert conflict target is the PK only, so alternate UNIQUE keys abort the import
`src/Pencil2.Infrastructure/Importer/SqliteImportTarget.cs:173-188`

```csharp
string conflict = $" ON CONFLICT ({string.Join(", ", pkColumns.Select(Quote))}) ";
```

The target has alternate unique keys the conflict target does not cover:
* `students` — partial UNIQUE `(code, school_year) WHERE deleted_at IS NULL`
  (`Data/StudentEntityConfiguration.cs:37`). The legacy `students.code` is **nullable**, and the
  legacy `UNIQUE(code, school_year)` treats NULLs as distinct
  (`docs/dotnet-migration/schema.final.sql`) — so a legacy DB can legitimately hold several
  students with `code IS NULL`; they all coerce to `''` and collide.
* `student_files` — partial UNIQUE `(student_id, doc_key, school_year)`
  (`Data/StudentFileEntityConfiguration.cs:26`); legacy `school_year` is nullable.

`ON CONFLICT (id)` does not intercept a violation of a *different* unique index →
`UNIQUE constraint failed` → the whole import aborts.

**Fix:** use `INSERT … ON CONFLICT DO UPDATE` without a conflict target, or pre-deduplicate by
natural key; and coalesce NULL codes to a deterministic surrogate instead of `''`.

### H23 — One transaction, no per-row error isolation, opaque failure
`src/Pencil2.Infrastructure/Importer/ElectronDbImporter.cs:152-243` +
`Importer/SqliteImportTarget.cs:152-164`

```csharp
await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);   // ← no try/catch, no row context
```

A single constraint violation (see the remaining C3 cases, H22, and the enum-converter issue below) aborts the entire
run, and the exception surfaced to the user is a bare `SqliteException` with **no table, no key,
no row number** — while the report machinery (`ImportReject`, `import-report.json`) exists
precisely to carry that context.

**Fix:** catch `SqliteException` per row, convert it to an `ImportReject(table, reason, legacyKey,
column)`, skip the row and continue; surface the skipped-row count in the report. Keep the single
transaction, but make it fault-tolerant.

### H24 — Raw text is written into columns with strict enum value converters
`src/Pencil2.Infrastructure/Importer/SqliteImportTarget.cs:226-259` (no validation) +
`Data/StudentEntityConfiguration.cs:30-31` + `Domain/Students/StudentMovement.cs:47-57`

```csharp
builder.Property(e => e.Status).HasColumnName("status")
    .HasConversion(v => StudentStatusCodes.ToCode(v), v => StudentStatusCodes.Parse(v));
```

`StudentStatusCodes.Parse` and `MovementTypeCodes.Parse` **throw** `StudentValidationException` on
any unknown code, and the importer copies the source text verbatim. A `NULL` legacy `status`
coerces to `''` → `Parse("")` throws → the whole `students` table becomes un-materialisable (the
home page, the search index and the audit trail all die). A legacy status outside
`{active, dropout, expelled, not_enrolled, transferred_in, inactive}` (e.g. `suspended`) does the same.

**[Corrected]** `Parse` also accepts `inactive`. The legacy `status` has `DEFAULT 'active'`, so
NULL appears only when it was explicitly stored. The legacy `movement_type` is NOT NULL, so only
the unknown-value path applies to movements. The downstream effects (home page, search index,
audit trail) were not verified.

**Fix:** validate converted columns against the converter's domain before writing; map unknown or
NULL values to a safe default with a provenance reject, or quarantine the row.

### H25 — The scope-blind normalized fallback can pick a lookup from the wrong cycle
`src/Pencil2.Infrastructure/Importer/LookupResolve/LookupValueResolver.cs:112-135`

`NameResolver` is built from `_catalog.Candidates(bound.Lookup)`, a **global, cycle-agnostic**
candidate list (`Importer/LookupResolve/LookupCatalog.cs:34-46`). The exact and alias lookups
correctly refuse to cross cycles; the normalized fallback does not. A `students.section` value
matching a section of *another* cycle is rewritten to that code, and the students→sections
composite FK then fails → `FOREIGN KEY constraint failed` → the import aborts. The scope itself is
empty when the source `students` table has no `cycle_code`.

**Fix:** filter the normalized candidates by the resolved cycle before auto-applying, and treat
"resolved code not in the target catalog for this cycle" as a reject instead of writing the code.

---

## 3. Medium

| # | Finding | Location |
|---|---|---|
| M1 | **The persisted theme is never applied, and the shell never repaints on toggle.** `ThemeManager` loads the theme but only `SetTheme` → `Apply` ever touches `Application.Current.Resources`, and `SetTheme` is only called by `Toggle()`. `ShellWindow.xaml` then uses `{StaticResource …}` for every token (lines 8-10, 18, 31, 40, 43, 53, 56-57, 65, 68, 159-160, 173-176, 201, 215) and has no `DynamicResource`, so tokens are resolved once at parse time. A saved `"theme": "dark"` is ignored on every launch. *(Re-verified: the only caller of the `ThemeManager` API is `ShellViewModel.cs:183` → `Toggle()`.)* | `src/Pencil2.App/Theming/ThemeManager.cs:57-75`; `Shell/ShellWindow.xaml` |
| M2 | **Cycle authorisation fails open when the authorised set is null.** `authorizedCodes is null` (i.e. "rows not loaded") grants every cycle, while an empty set fails closed. The dangerous state is the one that occurs on a partial load. | `src/Pencil2.Application/Auth/CycleAccess.cs:68-75` |
| M3 | **Student dates are parsed with the current culture.** `DateOnly.TryParseExact(normalized, "yyyy-M-d", out var date)` (no provider) uses `CurrentCulture`, while dates are written with `InvariantCulture`, so the round-trip is culture-dependent. **[Corrected]** The invariant write is in `StudentDtos.cs:93`, not the same file. On "ar-SA" (UmAlQura calendar, ~1318–1500 AH), a Gregorian year like 2024 is out of range, so the date is **rejected** as invalid. It is not silently shifted. A shift happens only for year values inside the Hijri range. | `src/Pencil2.Application/Students/StudentValidation.cs:70-71` |
| M4 | **Preflight compares a school *name* against the institution *code*.** `NormalizeSchoolName(context.InstitutionCode)` vs `NormalizeSchoolName(fileMetadata.SchoolName)` — a code ("MA123456") can never equal a name, so every import carrying a school name produces a bogus "the institution in the file differs" warning. | `src/Pencil2.Application/ImportCenter/ImportPreflight.cs:179-181` |
| M5 | **The institution code is written into `Student.SchoolName` on import**, so imported students carry a code in their school-name field, which then surfaces in lists, reports and letterheads. **[Corrected]** This happens only as a fallback, for rows whose `school_name` is blank. | `src/Pencil2.Application/ImportCenter/StudentsCommitter.cs:70-74,86` |
| M6 | **French thousands separators make the import number parser drop the value.** `Replace(',', '.')` then a strict `^-?(?:\d+)(?:\.\d+)?$` rejects `"1 234,56"` and `"1,234.56"` → the value is treated as *absent*, not as an error. | `src/Pencil2.Application/ImportCenter/ImportNormalizer.cs:272-273` |
| M7 | **`ImportSaveState.PartiallySaved` is never produced.** A batch that applied 3 of 10 rows is reported `FullySaved`. | `src/Pencil2.Application/ImportCenter/StudentsCommitter.cs:103-111` |
| M8 | **The data directory is resolved five times independently of `Pencil2Options.DataDir`**, contradicting decision D-RF3. Most visibly, `Pencil2Options.LogPath()` uses the hard-coded `%LOCALAPPDATA%\Pencil2`, so **logs can end up in a different folder than the database** (and may contain student data in error messages). Also: `RememberedLogin.cs:13`, `StudentListFilterStore.cs:30`, `ThemeManager.cs:52`, `AppHostFactory.cs:40`. **[Corrected]** There are 4 independent `LocalAppData` resolutions (5 sites counting `AppHostFactory.cs:40`). With the default `DbPath`, logs and DB land in the **same** folder. They diverge only when `DbPath` is overridden. | `src/Pencil2.App/Services/AppHostFactory.cs:28-33,40` |
| M9 | **No CI, no version stamping, no `app.manifest`, no publish profile.** `Directory.Build.props` sets no `Version`, so the backup manifest's `AppVersion` is always the default assembly version and a backup cannot be tied to an app build. `global.json` uses `rollForward: "latestMajor"`. `build.ps1` exists but nothing invokes it. | `dotnet/Directory.Build.props`, `dotnet/global.json` |
| M10 | **9 hand-written `ICommand` implementations across 6 files, 3 INPC base classes, and 7 `async void Execute` methods.** **[Corrected: 9, not 10.]** None of the 7 `async void` commands has a `catch`. 4 have no re-entrancy guard (e.g. `StageRulesViewModel.cs:1197`, both `GradesViewModels` commands, `UnresolvedWorklistViewModel`). The `AsyncRelayCommand`s in `ViewModelKit.cs` and `StudentsListViewModel.cs`, and `ParameterizedCommand`, do guard with `_running`. In all 7, an escaping exception reaches the dispatcher and the global handler marks it handled — the user only ever sees a generic toast. | `src/Pencil2.App/Students/StudentsListViewModel.cs:63,865`, `Timetable/ViewModelKit.cs:32,58`, `StageRules/StageRulesViewModel.cs:1182`, `Grades/GradesViewModels.cs:174,319`, `UnresolvedWorklist/UnresolvedWorklistViewModel.cs:216`, `Shell/ShellViewModel.cs:106` |
| M11 | **`WpfMessageService.ConfirmAsync` can hang forever.** The `TaskCompletionSource` is only completed from `dialog.Closed`. `RunOnUi` also uses a blocking `dispatcher.Invoke`. **[Corrected]** `ConfirmAsync` is not `async`, so an exception from `BuildDialog`/`ShowDialog` comes back to the caller synchronously instead of hanging. The remaining risk is the blocking `Invoke` and a TCS that depends solely on `Closed`. Severity is closer to Low. | `src/Pencil2.App/Services/Messaging.cs:93-124,246` |
| M12 | **The global handler marks *every* unhandled UI exception as handled** (`e.Handled = true`), so a crash in a view-model leaves the app running in a half-state with only a generic toast. `TaskScheduler.UnobservedTaskException` is likewise `SetObserved()`ed. | `src/Pencil2.App/Services/AppHostFactory.cs:108-122` |
| M13 | **`SingleInstanceService.TryAcquire` is never called** — the service is registered but unused, so two instances can open the same database. | `src/Pencil2.App/Services/SingleInstanceService.cs:27`, `AppHostFactory.cs:83` |
| M14 | **A grades-sheet save is a partial, non-atomic write.** Rows are persisted one at a time; the first invalid row aborts the loop, leaving earlier rows already written with no summary and `actor: null` (no audit attribution). | `src/Pencil2.App/Grades/GradesViewModels.cs:133-150` |
| M15 | **Bulk status change can never be enabled** — `SelectedIds` is never populated by the view or the VM, so `ApplyStatusCommand` is permanently disabled. The export path is a free-text box with no file dialog. | `src/Pencil2.App/Students/StudentsStatusViewModel.cs:30,66` |
| M16 | **French localisation is largely unavailable.** 27 `Nav.*` keys are missing from `Strings.fr.resx` (166 keys in the Arabic base `Strings.resx` vs 139 FR; there is no `Strings.en.resx`), so those sidebar titles fall back to the Arabic base resource. More broadly, **874 hard-coded Arabic UI strings** bypass `Strings.resx` entirely (620 in XAML, 254 in C#) against only 58 `GetString(` call sites — the "Arabic-first with French secondary" requirement is not met. *(166/139/27/58 re-verified; the 874/620/254 counts were not re-verified.)* | `src/Pencil2.App/Resources/Strings.fr.resx`; `Shell/ShellViewModel.cs:522` |
| M17 | **The new-password field in the users admin screen is a plain `TextBox`**, not a `PasswordBox` (the setup wizard gets this right), and the value is kept in a `string` field that is only cleared on success. | `src/Pencil2.App/Settings/Views/UsersAdminView.xaml:43` |
| M18 | **`StudentProfileViewModel.StudentCode/SchoolYear/CycleCode` do not raise `PropertyChanged`** — they are set *after* navigation, so the bound TextBoxes stay empty. | `src/Pencil2.App/StudentProfile/StudentProfileViewModel.cs:36-38`; `Students/StudentsListViewModel.cs:608-610` |
| M19 | **Tautological assertion.** `Assert.Equal(LookupNormalizer.Normalize(input), LookupNormalizer.Normalize(input))` — the intended idempotence check compares an expression to itself, so a non-idempotent normalizer would pass. | `tests/Pencil2.Application.Tests/Lookups/NormalizerCorpusTests.cs:138-140` |
| M20 | **Half the DB tests build the schema from the model, not the migration.** **[Refuted: "only 3 test methods".]** At least ~24 test methods run `MigrateAsync`: ≥14 directly in Infrastructure.Tests (`RepositoryRoundTripTests`, `StudentsCommitterTests`, `ElectronImportEndToEndTests`), and ≥10 in App.Tests via first-run setup / `StartupCoordinator.MigrateAsync`. The remaining point stands. 25 `EnsureCreated(Async)` calls in 12 files (FkMatrix, LookupPlumbing, RuleProvisioner, RuleChangeLogSchema, …) build the schema from the model, so migration/model drift is invisible to those suites. `RuleChangeLogSchemaTests` asserts the design-time model, not the migrated schema. Severity is closer to Low. | `tests/Pencil2.Infrastructure.Tests/**` |
| M21 | **16 test files call the process-wide `SqliteConnection.ClearAllPools()`** while xUnit runs classes in parallel by default (no `xunit.runner.json`). One class tearing down its DB can pull a connection out from under another — an intermittent "database is locked" / "no such table". `RuleChangeLogSchemaTests.cs:302-307` already documents the correct scoped pattern. | `tests/Pencil2.Infrastructure.Tests/**`, `tests/Pencil2.App.Tests/TestHost.cs` |
| M22 | **`DatabaseKeyManager` error paths escape uncaught.** `Unwrap` computes `new byte[combined.Length - TagBytes]` → `OverflowException` on a truncated key file, and `Load()`'s `JsonSerializer.Deserialize` throws `JsonException` — neither is a `CryptographicException`/`FormatException`, so neither is converted to `KeyUnlockException` and both escape the unlock prompt as raw exceptions. **[Corrected]** This applies to `UnlockWithPassword`/`UnlockWithRecoveryKey`, where `Load()` runs outside the filtered catch. `UnlockWithDpapi` (`:83-90`) converts every non-`KeyUnlockException`. `SqliteConnectionFactory.Rekey` is not on the unlock path and throws by design, so it is removed from this finding. | `src/Pencil2.Infrastructure/Encryption/DatabaseKeyManager.cs:238-250,264-274` |
| M23 | **PBKDF2 iteration counts are below current OWASP guidance** (600 000 for PBKDF2-HMAC-SHA256): 210 000 for user passwords and 310 000 for the DB-key KEK. | `src/Pencil2.Infrastructure/Auth/PasswordHasher.cs:19`; `Encryption/EncryptionOptions.cs:16` |
| M24 | **`DateTime.UtcNow` is used directly** in four production services despite `TimeProvider` being registered and used elsewhere — those paths cannot be time-tested. | `Teachers/TeacherService.cs:129,171`, `Teachers/StaffService.cs:168`, `Domain/Identity/IdentityRecords.cs:17`, `Infrastructure/Repositories/EfIdentityStores.cs:213` |
| M25 | ~~**The DI composition root is order-dependent.**~~ **[Refuted]** `AddPencil2Session` registers `ICurrentUser` with a plain `AddSingleton` (`AppComposition.cs:36`). `AddPencil2Data` uses `TryAddSingleton` (`ServiceCollectionExtensions.cs:36`), and the context factory resolves via `GetService<ICurrentUser>()`, which returns the **last** registration. In either order, `SessionCurrentUser` wins. Only the misleading comment at `AppComposition.cs:32` needs fixing. It would become order-dependent only if `AddPencil2Session` switched to `TryAdd`. | `src/Pencil2.App/Services/AppComposition.cs:32,36` |
| M26 | **Restore overwrites the live database in place, not atomically.** A crash between the `File.Copy` and the end leaves a truncated DB; the sidecars are deleted *after* the copy, a window in which a stray connection could recreate a `-wal` against the new file. | `src/Pencil2.Infrastructure/Backup/EncryptedBackupService.cs:142-161` |
| M27 | **Accepting a worklist suggestion never updates the entity row.** `UnresolvedWorklistService` is registered with a `null` re-resolve callback, so `_reResolve` is always null → `AcceptSuggestionAsync` creates the alias and marks the row `accepted`, but the entity's lookup column stays NULL (until a later re-import resolves it through the new alias) — the worklist reports success on an unresolved problem. | `src/Pencil2.Infrastructure/Importer/LookupResolve/UnresolvedWorklistService.cs:59-101`; `Data/ServiceCollectionExtensions.cs:63` |
| M28 | **`section` can be set to a value with no `sections` row → FK violation.** `EnsureSectionsAsync` is only called from `InsertAsync`/`UpsertBulkAsync`, not from `UpdateFieldsAsync` or `AddMovementAsync`, so editing a student's section to a non-existent class throws `DbUpdateException` at `SaveChanges` instead of raising a validation message. | `src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs:584-587,799-801` |
| M29 | **The login lookup is case-sensitive and assumes lower-cased e-mails.** `u.Name == name` uses the raw input, and `u.Email == lowered` only matches a stored e-mail that is already lower-case — true for accounts created through `UserAdmin.cs:107`, which lower-cases before calling `EfUserAdminStore.CreateAsync`; **not** guaranteed for accounts imported from the legacy DB (the legacy casing was not verified). | `src/Pencil2.Infrastructure/Repositories/EfIdentityStores.cs:97-100` |
| M30 | **The lookup seeder wipes `label_fr` on adoption and on every seed-version bump.** Every `ApplySeed` call passes `labelFr: null`, and the Cycle/Level/Subject overloads assign it (`:189,199,209`). **[Corrected: not every run.]** `ApplySeedCore` (`:156-182`) applies an update only when a legacy row is first adopted as Official, or when an active Official row's `seed_version` is below `LookupSeedData.SeedVersion` (2). Custom, soft-deleted and inactive rows are never touched. The `StreamMaster` overload ignores `labelFr`. | `src/Pencil2.Infrastructure/Data/Lookups/LookupSeeder.cs:44,186-191` ✅ fixed — `labelFr ?? row.LabelFr` preserves translations; asserted in `LookupPlumbingTests.SeedVersionGateAndPolicies`. |
| M31 | **`Rotate()` only deletes backups that have a readable manifest**, so a `.db` whose manifest is missing or corrupt is never rotated → unbounded growth of the backup folder. And `entries.Skip(_options.KeepCount)` with `KeepCount <= 0` deletes **every** backup, including the one just created. | `src/Pencil2.Infrastructure/Backup/EncryptedBackupService.cs:245-252` |
| M32 | **The backup file name has 1-second resolution**, so two backups in the same second collide and `VACUUM INTO` fails with "output file already exists". | `src/Pencil2.Infrastructure/Backup/EncryptedBackupService.cs:42-44` |
| M33 | **`DatabaseKeySource.Key` returns the internal buffer, not a copy** — a caller could mutate the live key. | `src/Pencil2.Infrastructure/Encryption/DatabaseKeySource.cs:14-22` |
| M34 | **The `LookupSeeder` issues 80 `SingleOrDefaultAsync` round-trips on every app start** (one per seed row: 3 cycles + 9 levels + 50 subjects + 18 streams). **[Corrected: 80, not ~112.]** The version gate decides only whether to update, not whether to query. The seeder runs from `App.xaml.cs:97` → `StartupCoordinator.SeedLookupsAsync`. | `src/Pencil2.Infrastructure/Data/Lookups/LookupSeeder.cs:25-146` |
| M35 | **N+1 writes in the bulk paths.** `UpsertBulkAsync` issues one `SELECT` per student (up to 5 000 per batch), `UpdateStatusBulkAsync` one per item, `UpsertFilesBulkAsync` **two** per item — all before a single `SaveChanges`. | `src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs:216-218,499-508,677-692` |
| M36 | **Unbounded load + client-side filtering where SQL is available.** `GetByStatusAsync` materialises the whole year and filters in memory, even though a `(school_year, cycle_code, status)` index exists explicitly "to serve GetByStatus". | `src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs:451-492`; `Data/LookupIndexConfigurations.cs:25` |
| M37 | **One `DbContext` and one connection per unresolved row**, so a large import can perform tens of thousands of single-row transactions. **[Corrected]** `MaxMappingEntries` (200 000) caps only the mapping-report list (`_entries`). The unresolved-row `_buffer` has **no** bound at all. | `src/Pencil2.Infrastructure/Importer/LookupResolve/LookupResolveStage.cs:275-278`; `UnresolvedReferenceStore.cs:50` |
| M38 | **Unescaped identifiers interpolated from the untrusted source database.** `ElectronDbImporter.cs:170` embeds the source's column names in double quotes **without** doubling embedded `"`. **[Corrected]** It is not the only outlier: `PRAGMA table_info("{table}")` (~`:301`, same file) is also unescaped, though its table name comes from the hard-coded `OrderedTables` whitelist. Other sites use correct `Quote`/`Q` helpers. Impact is limited (the injection runs on the read-only source connection) but it is a real injection from untrusted input. | `src/Pencil2.Infrastructure/Importer/ElectronDbImporter.cs:170` |
| M39 | **The audit reader assumes every soft-deletable entity has an `int Id` named `Id`.** `Absence`/`CorrespondenceLetter` use `long Id`. **[Corrected]** It parses with `int.TryParse` (`:97`) and filters with `EF.Property<int>` (`:115`). Ids above `int.MaxValue` cannot be restored, and EF may throw on the type mismatch (not verified at runtime). "Wrong row" is unsupported: an in-range id addresses the same row. | `src/Pencil2.Infrastructure/Audit/AuditReader.cs` (reflection over `EF.Property<int>(e, "Id")`) |

---

## 4. Low / design

* **Unstable sort vs the stable legacy sort** — `List<T>.Sort` is unstable; JS `Array.prototype.sort` is stable. Rows with equal keys can reorder between renders and in printed reports. `src/Pencil2.Application/Students/StudentListQuery.cs:198-203` ✅ fixed — stable `OrderBy`/`ThenBy`; `StudentListQueryTests.SortIsStableForEqualKeys`.
* **`GradeValues.Round2`'s doc comment is wrong** — it says "half away from zero"; the implementation is half-up (towards +∞), which *is* the correct JS `Math.round` parity. Three different rounding helpers exist across the codebase. `src/Pencil2.Domain/Grading/GradeValues.cs:44` ✅ comment corrected to half-up / JS `Math.round`.
* **Two "canonical" normalizers with different whitespace semantics** — `ImportNormalizer.NormalizeKey` (drops spaces) vs `LookupNormalizer.Normalize` (collapses to one space). Consistent today, but a trap. `ImportCenter/ImportNormalizer.cs:74` vs `Domain/Lookups/LookupNormalizer.cs:90` ✅ documented at both methods: they are different keys by design.
* **Gender classification can count one teacher as male *and* female** — `IsMale`/`IsFemale` both use `Contains`, so `"12"` satisfies both and `Male + Female` can exceed `Total`. `src/Pencil2.Application/Teachers/TeacherService.cs:264-274` ✅ fixed — the first recognized digit decides; `TeachersClockTests.GenderClassificationIsExclusive`.
* **Risk thresholds mix `>` and `>=`**, and the catalog-size divisor is not clamped to ≥ 1 on two of three axes (a zero `EconomicCatalogSize` yields `NaN`/`Infinity` into the composite). `src/Pencil2.Application/Profile/StudentRiskEngine.cs:52-54,95-97,221,279` ✅ fixed — critical threshold is inclusive and catalog divisors clamp to ≥ 1; `RiskThresholdTests`.
* **`AbsenceMonth.Canonicalize` accepts months that `Validate` rejects** (`"2024-13"` → `"13"`), and the canonical month is the key of the replace-by-year coverage guard. `src/Pencil2.Domain/Absences/AbsenceMonth.cs:66-71` ✅ fixed — out-of-range months return the trimmed raw value; `ValueNormalizationTests`.
* ~~**`StageRulesView` buttons override `CanExecute` with `IsEnabled="{Binding CanEdit}"`**, so they look enabled and silently do nothing.~~ **[Refuted]** WPF's `ButtonBase.IsEnabledCore` ANDs the local `IsEnabled` with `Command.CanExecute`, so a button cannot look enabled while `CanExecute` is false. The binding is at most redundant (also at `:435`). `src/Pencil2.App/StageRules/Views/StageRulesView.xaml:125,184,188,227,231,268,272,311,435`
* **RTL defect** — the dashboard risk bar grows left→right inside an RTL page. `src/Pencil2.App/Dashboard/Views/DashboardView.xaml:92-95` ✅ fixed — `FlowDirection` follows the page.
* **`Clipboard.SetText` is unguarded** and copies a report containing student codes and names. `src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs:782` ✅ fixed — the copy is guarded and reports a toast instead of crashing.
* **Two live "canonical" role vocabularies** — `SettingsMin/UserAdmin.cs:14-41` duplicates `Auth/Roles.cs:7-27`. `UserAdminService.SetRoleAsync` has no "keep at least one admin" guard, so the last admin can lock everyone out. ✅ fixed — one vocabulary (`Auth.Roles`), last-admin role/disable guards; `UserAdminGuardTests`.
* **Role comparisons are case-sensitive** in `ActorContext.RequireWriteRole` (`StudentPorts.cs:36-42`) and `ImportContext.CanWrite` (`ImportPipeline.cs:31-33`). They use `Roles.Contains("viewer")`, so the comparison follows the set's comparer (default = ordinal). A stored `"Viewer"` bypasses the viewer-only guard (latent — slugs are stored lowercase today). ✅ fixed — ordinal-ignore-case comparisons; `UserAdminGuardTests.ViewerChecksIgnoreCase`.
* **Dead code** — `Common/PageScaffold.xaml`, `StatCard.xaml`, `StatCardRow.xaml`, `DetailDrawer.xaml`, `PagerControl.xaml` are referenced by no shipped view; `TeacherEditorView`/`TeacherDetailView`/`StudentCardDialog`/`UnresolvedWorklist` are not in `PageRegistrations`; `Application/Staff/CsvExporter.cs` has no production caller; `QuestPDF` and `Argon2` are pinned in `Directory.Packages.props` but referenced by no project. **[Partly fixed]** both unused package pins removed; the unused XAML/views/`CsvExporter` are kept for now (deferred cleanup).
* **`PageViewModelFactory.RequiresCycleCode` keys off the parameter *name* `cycleCode`** — renaming it silently stops the cycle being injected and the page fails to construct. `src/Pencil2.App/Navigation/PageViewModelFactory.cs:25-27` ✅ fixed — `[CycleCode]` marks the parameter (name kept as a fallback); `PageViewModelFactoryTests`.
* **`ValidateBackupAsync` mutates the artifact it validates** (it opens the backup with pragmas), so validation is not side-effect-free and would fail on a read-only medium. `src/Pencil2.Infrastructure/Backup/EncryptedBackupService.cs:83-125` ✅ fixed — validates a temporary copy (including `-wal`/`-shm`); `EncryptedBackupServiceRotationTests.ValidationProbesATemporaryCopyAndLeavesNoSidecars`.
* **`SqliteConnectionFactory.TryValidateKey` clears the pool in the wrong order** — `ClearPool(connection)` runs in the inner `finally`, i.e. **before** the `using var connection` is disposed, so the leased probe connection is returned to the pool afterwards. *(The ordering is confirmed. The consequence is unverified: Microsoft.Data.Sqlite's `ClearPool` is believed to also discard connections that are checked out when they come back, which would make this harmless.)* `src/Pencil2.Infrastructure/Encryption/SqliteConnectionFactory.cs:86-106` ✅ fixed — the probe is disposed before `ClearPool`; `SqliteConnectionFactoryTests.TryValidateKeyLeavesNoPooledHandleBehind`.
* **`Rekey` does not `wal_checkpoint(TRUNCATE)` first** — on a WAL database the sidecar can still be encrypted with the old key. The backup service checkpoints before `VACUUM INTO`, but `Rekey` itself is unsafe on a live WAL DB. `src/Pencil2.Infrastructure/Encryption/SqliteConnectionFactory.cs:113-153` ✅ fixed — `wal_checkpoint(TRUNCATE)` before `PRAGMA rekey`; `SqliteConnectionFactoryTests.RekeyCheckpointsTheWalSoCommittedRowsSurvive`.
* **`EfAliasWriter.InsertAsync` can emit `INSERT INTO "t" () VALUES ()`** when no column matches, which is a syntax error. `src/Pencil2.Infrastructure/Importer/LookupResolve/AliasMigration.cs:218-228` ✅ fixed — a no-column row is skipped (defensive; the conflict target normally guarantees columns).
* **`BoundColumns["sections"]` is dead configuration** — `sections` is a lookup-phase table, so `ResolveRow` returns early and those bindings never run. `src/Pencil2.Infrastructure/Importer/LookupResolve/LookupResolveTables.cs:59-64` **[Refuted in practice]** the bindings are used on the write side by `LookupImportProvenance.QuarantineRow`; removing them lets NULL `sections.level_code` reach the FK (full-import test fails with `FOREIGN KEY constraint failed`). Kept.
* **Two scrypt implementations** — `Encryption/ScryptKdf.cs` (test-only) and `Auth/Scrypt.cs` (production) — with duplicated parameter validation. Both are RFC 7914-correct (verified against the vector test), but they should be one. `src/Pencil2.Infrastructure/Encryption/ScryptKdf.cs`; `Auth/Scrypt.cs` ✅ fixed — `Auth.Scrypt` delegates to `ScryptKdf`; vector tests still cover both call paths.
* **`ImportTables.OrderedTables` is a hand-maintained list of ~60 table names** that must stay in sync with `LookupResolveTables.LookupPhaseTables` and `BoundColumns`. Three tables in three files describe the same import order, and **no test asserts "every FK parent precedes its child in `OrderedTables`"**. `src/Pencil2.Infrastructure/Importer/ImportTables.cs:16-81` ✅ fixed — `ImportTablesOrderTests` asserts the parent/child pairs and that every lookup-phase table is present.
* **`SqliteImportTarget` is a stateful, order-dependent object** — `_targetTable`, `_writeColumns`, `_sourceByTarget` are instance fields mutated by `BeginTableAsync`; any caller that interleaves two tables corrupts the write. `src/Pencil2.Infrastructure/Importer/SqliteImportTarget.cs:22-34`
* **`LookupResolveStage` is a god object** — catalog loading, alias migration, section backfill, per-row resolution, buffering and reporting in one 380-line class with 15 mutable fields. `src/Pencil2.Infrastructure/Importer/LookupResolve/LookupResolveStage.cs`
* **The `Backup` service is not reachable from the app** — `EncryptedBackupService.RestoreBackupAsync`/`ValidateBackupAsync`/`ListBackups` and `IElectronDbImporter` are never invoked from production code (the import centre uses a different pipeline), so the restore path has no production coverage at all.
* **Non-standard FNV-1a offset basis** *(added in verification)* — `ElectronDbImporter.cs:160` and `LookupResolveStage.cs:373` use `1469598103934665603`, which is missing the final digit of the standard FNV-1a-64 basis `14695981039346656037` (`0xcbf29ce484222325`). The hash is still deterministic and reproducible within Pencil2, but it will not match any external FNV-1a implementation. Fix it once, before any checksum is persisted or compared across tools.
* **Exception messages mix Arabic and English**, and some are developer-facing (`"USER_NOT_FOUND"` from `EfUserAdminStore.MutateAsync` surfaces as a crash dialog).

---

## 5. Verified correct (checked, no action)

* **Fail-closed design is real, not aspirational.** `SubjectAveraging.ComputeOfficialSubjectAverage` refuses to guess the legacy 75/25 split; `StudentAverages.ComputeWeightedGeneralAverage` never returns a value when a coefficient is missing; `ImportPipeline` produces a typed failure for every failure mode (though cancellation gets the wrong type, H11, and partial commits are reported as full, M7); `UnavailablePort` faults every call rather than returning fake data.
* **Transaction safety in the import — mechanism only.** `SqliteImportTarget` runs the whole import in one transaction; disposing without committing rolls back. `EfAbsenceRepository.RunInTransaction` does the same. **[Qualified]** `ElectronDbImporter.ImportAsync` never disposes the target (H20), so the importer's rollback is never actually triggered on the failure path. There is a real rollback test using a `DbCommandInterceptor` (`tests/Pencil2.Infrastructure.Tests/StageRules/RuleProvisionerTests.cs:606-648`).
* **SQL injection is not reachable in the value path.** Every raw-SQL *value* is a parameter, every identifier goes through a `Quote`/`Q` helper that doubles embedded quotes, `PRAGMA key`/`rekey` take a hex literal built from `Convert.ToHexString` (no user input), there is no `ATTACH` anywhere, and the `VACUUM INTO` path escapes the file name as a SQL string literal. The one exception is the *column list* interpolated from the untrusted source database (M38).
* **`GradeValues.Round2` reproduces the legacy JS bit-for-bit**, including the asymmetric `1.005 → 1.00` vs `2.675 → 2.68` case a naive banker's-rounding port gets wrong.
* **`StudentAverages` semantics are right** — dedup by `subject||semester`, strict partition on semester 1/2, `RULES_UNAVAILABLE` winning over `MISSING_RULE`, general nulled outside 0-20.
* **`StageRuleResolver` coefficient precedence** (exact → level+`*` → `*`+stream → `*`+`*`, custom beating official inside a step) is correct and well tested.
* **Crypto hygiene is good** — AES-GCM, `ZeroMemory`, `FixedTimeEquals`, a forced SQLCipher provider in a static constructor, key-first connection setup, and a rekey that validates the old key first and the new key after.
* **Login is mostly sound** — identical message and code for an unknown user and a wrong password, rehash-on-login, expired attempts cleared before the failed-attempt increment (`LoginService.cs:78-123`). **[Qualified]** Two enumeration channels remain. An unknown user returns before any hash verify (timing), and only existing accounts can ever reach `LOCKED_OUT` (`:91-94`). The escalating windows in `LockoutPolicy` were not re-verified.
* **The year-switch ordering is correct** — activation handlers (stage-rule provisioning) are awaited *before* `ActiveYearChanged` is raised, so the shell's re-navigation sees the new year's rules.
* **XAML hygiene is better than average** — zero missing `ElementName` targets, zero `RelativeSource FindAncestor` misuses, and `AutomationProperties` used consistently on the students-list and stage-rules grids.
* **No vulnerable packages** in any of the 8 projects (`dotnet list package --vulnerable --include-transitive`). *(Not re-run in verification; needs network access.)*
* **The FK-matrix suite is genuinely rigorous** — 44 tests: a happy path with `foreign_key_check`, 11 `*RejectDanglingReferences` methods (~20 rejection assertions), `Restrict` delete behaviour, `CHECK` sentinels, `NOT NULL` and per-cycle `UNIQUE` scopes.
* **Real encryption everywhere in the tests** — no `InMemory` provider for repository work, and a `[ModuleInitializer]` in both test assemblies pins the native provider before any thread starts.
* **`SqliteProviderInit`** (both test assemblies) is a subtle and correct piece of engineering that prevents a native-AV crash mode.
* **The scrypt implementation is correct.** `Encryption/ScryptKdf.cs` (PBKDF2-SHA256 single iteration → ROMix → BlockMix → Salsa20/8) is byte-for-byte right against the RFC 7914 vector, including the `x10` row update and the canonical `x12..x15` ordering; `Auth/Scrypt.cs` is guarded by the same vector test.
* **`RecoveryKey.Format`/`TryParse` round-trips exactly** — 160 bits over 32 Crockford base-32 characters in 8 groups of 4, alphabet free of ambiguous characters, no padding ambiguity. **[Qualified]** This was confirmed by reading the code only. **No test** calls `Format`/`TryParse` or unlocks with a recovery key. Add one, because this is the last-resort unlock path (H21).
* **Key material is zeroed properly.** The DB key, the recovery key and the derived KEK are all zeroed in `finally` blocks; the key comparison is fixed-time; `DatabaseKeySource.ProvisionFrom` zeroes the caller's buffer so the retained copy is the only live copy.
* **`TimestampNormalizer` is sound** — SQLite `CURRENT_TIMESTAMP` (UTC by definition), ISO-8601 with offsets, epoch-ms integers and epoch-ms-as-text, with a 2000–2100 sanity window and an explicit reject rather than a guess.
* **`LookupResolveStage` / `LookupValueResolver` get the lookup semantics right** — exact → alias → normalized auto-apply, fuzzy never auto-applies (suggestion only), ambiguity always quarantined rather than first-match-wins, and empty-is-NULL respected.
* **`UnresolvedReferenceStore`'s upsert is status-preserving** — inserts land `pending`, refreshes only happen while `pending`, and reviewed/withdrawn rows are frozen.
* **`RuleProvisioner` is well built** — one explicit transaction, the "imported set has no `seed_version` ⇒ never synced" guard that prevents mass hard-deletes of imported rules, `CreateOnly` mode for non-persisted years, and one `rule_change_log` row per touched or retired key.
* **Soft-delete plumbing is correct** — every non-ownership FK is `Restrict`, every `ISoftDeletable` entity gets a `DeletedAt == null` filter, and `AuditSaveChangesInterceptor` converts hard deletes on soft-deletable entities into `DeletedAt` updates with the audit row in the same transaction.
* **`ReferenceDataLoader` fails loudly and never skips a row** — strict CSV parsing with quoted fields, a mandatory header check, duplicate-key detection, cross-file validation (level/stream/subject existence, the qualifiant stream↔level prefix rule) and a weights sum check (`exam + activity = 10000`).
* **`ElectronDbImporter` treats the source correctly** — opened `ReadOnly` and never mutated, `integrity_check` and the `schema_migrations` version gate run before any write (note: `GetSchemaVersionAsync` returns 0 when the table is missing), and the checksum is reproducible across runs. **[Qualified]** The checksum uses a non-standard FNV-1a offset basis (see §4). It is computed **after** timestamp normalisation (`:180-197`), so it is "pristine" only relative to lookup resolution, not to the raw source bytes.

---

## 6. Execution plan

> Written for the agent executing the fixes. Every item ID refers to a finding above. Read the
> finding **including its [Corrected]/[Refuted] notes** before changing code; the notes override
> the original text.

### 6.1 Ground rules

1. **Branch first.** Work on a new branch. Do not commit to `master`, and do not commit or push
   without the user's approval.
2. **One item, one change.** Fix only what the finding describes. No drive-by refactors, no
   framework swaps (CommunityToolkit.Mvvm etc.), no new dependencies without approval.
3. **Every fix gets a regression test** that fails before the fix and passes after it. If a test
   is genuinely impossible (e.g. pure XAML), say so in the change description.
4. **Verify after every item:** `dotnet build Pencil2.sln` must stay at 0 warnings / 0 errors,
   and the affected test project must pass. Run the full suite at the end of each step.
5. **Do not run `Pencil2.App.Tests` until step 0.3 is done.** It currently writes to the
   developer's real `%LocalAppData%\Pencil2` database.
6. **Items marked ⚖ need a user decision** (see 6.3). Stop and ask; do not pick an answer.
7. **Track progress in this file:** append `✅ fixed (<branch/commit>)` or `⏸ blocked: <reason>`
   to the item's line in the step lists below.

### 6.2 Steps

#### Step 0 — Safe baseline (blocks everything else)

| Item | Work | Done when |
|---|---|---|
| 0.1 | Ask the user to commit or branch the current working tree. The review was done against ~70 modified and many untracked files, none committed. | The working tree is on a branch and `git status` is clean, or the user has explicitly said to work on top of it. ✅ fixed (`code-review-2026-10-19-fixes`, checkpoint `fa883ca`) |
| 0.2 ⚖ D1 | **Migration baseline was replaced.** `HEAD` has `20261008223126_0001_Baseline`; the working tree deletes it and adds `20261018152309_0001_Baseline`. A DB that recorded the old ID in `__EFMigrationsHistory` will try to apply the new baseline on the next `MigrateAsync`, which most likely fails with "table already exists" (not tested). A dev DB exists at `%LocalAppData%\Pencil2\pencil2.db` (2.4 MB, last written 2026-10-19); which baseline it is on was not checked (it is encrypted). | D1 is decided and recorded in `src/Pencil2.Infrastructure/Migrations/README.md`. If "recreate": the steps to reset a dev DB are written down. If "keep": a bridging step exists and is tested against a DB created from the old baseline. ✅ fixed — D1 = recreate; reset steps recorded in `Migrations/README.md` |
| 0.3 | **H13.** Make `AccountProvisioning` use a temp data dir through `TestHost`, or move it to `dotnet/tools/` as a script. | No test references `SpecialFolder.LocalApplicationData` outside `TestHost`. A full `dotnet test Pencil2.sln` leaves the `LastWriteTime` of `%LocalAppData%\Pencil2\pencil2.db` and `keys.json` unchanged. ✅ fixed — verified timestamps unchanged (db 13:47:07, keys 15:37:26) |
| 0.4 | Run the full suite and record the real baseline (counts and durations per project). | The header of this file shows measured numbers instead of the unconfirmed "1 039 passed". ✅ fixed — 1 041 passed / 0 failed recorded in the header |

#### Step 1 — Data safety

| Item | Work | Done when (test) |
|---|---|---|
| H8 | Write `keys.json` atomically: temp file, flush, then `File.Replace` or `File.Move(overwrite: true)`. Copy `keys.json` next to each backup and rotate it with the backup. | A test shows `Save` never leaves a partial `keys.json` (old content stays intact if the write throws). A backup run produces a key-file copy beside the `.db`. ✅ fixed — `DatabaseKeyManagerAtomicSaveTests`, `EncryptedBackupServiceKeyCopyTests` |
| H7 | Before `MigrateAsync`, if `GetPendingMigrationsAsync()` is non-empty **and** the DB already has applied migrations, create a backup; abort startup if that fails. | Test: pending migration on an existing DB → backup file exists before migration runs. Fresh DB → no backup. Backup failure → startup aborts with a clear message. ✅ fixed — `PreMigrationBackupTests` (3) |
| C1 | `SchoolIdentityViewModel`: load on activation (`IPageActivation`), keep Save disabled until loaded, and implement `IDirtyAware`. | Test: activation loads the stored values. Save is not executable before load. Saving after editing one field leaves the other 11 unchanged. ✅ fixed — `SchoolIdentityViewModelTests` (+ guard in `NavigationGuardTests`) |

#### Step 2 — Visible surface

| Item | Work | Done when (test) |
|---|---|---|
| H1 ⚖ D6 | Unregistered page ids: hide them, show them as "coming soon", or toast when `NavigateAsync` returns `false`. | Test: for every role, every sidebar id is either registered or explicitly marked unavailable. A `false` from navigation produces user feedback. ✅ fixed — D6 = hide; `SidebarTests` (3 roles test + 23 hidden ids) |
| H2, H17 | Implement `IPageActivation` on Absences, AbsenceAnalytics, AbsenceWeekly, Correspondence, Staff and Teachers. Seed `SchoolYear` from `ISchoolYearProvider`. Teachers: catch errors in `RefreshAsync` and set `StatusMessage`. Keep DB reads off the UI thread, resuming with `ConfigureAwait(true)`. | Test per VM: `ActivateAsync` populates the page. Teachers: an `UnavailablePort` or empty year shows a message instead of an unobserved exception. ✅ fixed — `PageActivationTests` (4), `StaffViewModelActivationTests` (2), `TeachersViewModelListTests` (+2) |
| H4 | Add `SelectCardCommand` to `ImportCenterViewModel`; ignore disabled cards. | Test: executing it with the StudentStatus card selects it; executing it with a disabled card does nothing. ✅ fixed — `ImportCenterViewModelTests` (+2) |
| H15 | Make the **Students** `ViewModelBase` (`StudentsListViewModel.cs:29`, not the Shell one) implement `IDirtyAware`. | Test: navigating away from a dirty StudentEditor, SchoolIdentity or StageRules page triggers the confirm guard. ✅ fixed — `NavigationGuardTests` (3) |
| H3 | `StudentCardQuery` loads the active rule set for (year, cycle) and sets `RuleSet`. | Test: a student with grades and an active rule set gets a non-null general average. ✅ fixed — `StudentCardQueryTests` (+2) |

#### Step 3 — Key and auth hardening

| Item | Work | Done when (test) |
|---|---|---|
| H21 ⚖ D3 | Re-wrap the DB-key password slot when the relevant password changes. | D3 decided. Test: after the reset, `UnlockWithPassword(newPassword)` succeeds and the old password fails. ✅ fixed — D3 = first-run admin owns the slot (id stored in `keys.json`); owner resets re-wrap before the hash write, other admins get a warning. `UserAdminPasswordResetTests` (6), `DatabaseKeyManagerHardeningTests` (+2) |
| H16 | Clamp PBKDF2 iterations (e.g. ≤ 2 000 000) and expected key length (== 32) before deriving. | Test: `pbkdf2$2000000000$…` returns `false` quickly; a huge hex length returns `false`. ✅ fixed — `PasswordHasherTests` (4) |
| M22 | Convert `JsonException` from `Load()` and `OverflowException`/bad lengths from `Unwrap` into `KeyUnlockException` on the password and recovery paths. | Test: truncated or invalid `keys.json` → `KeyUnlockException` from both unlock paths. ✅ fixed — `DatabaseKeyManagerHardeningTests` (3 corrupt-file cases) |
| RecoveryKey | Add the missing tests. | Test: `Format`→`TryParse` round-trips random keys; unlocking with a recovery key works end to end. ✅ fixed — `RecoveryKeyTests` (5) |
| M23 ⚖ D4 | Raise PBKDF2 iterations only after the decision. | D4 decided; existing hashes still verify and get rehashed on login. ✅ fixed — D4 = 600 000 for user hashes and the DB-key KEK; `PasswordHasherTests` pins both |

#### Step 4 — Access rules

| Item | Work | Done when (test) |
|---|---|---|
| H18 | Build `HighRiskActions` from `nameof(ImportKind.…)`; drop the hyphenated strings. | Test: a StudentStatus cycle mismatch is `Block`, not a warning. ✅ fixed — `ImportPreflightPolicyTests` (+1) |
| M2 | Make `authorizedCodes is null` fail closed for restricted roles; check callers still pass a loaded set. | Test: restricted role + null set → Forbidden; full-access roles unaffected. ✅ fixed — `CycleAccessTests` (6) |
| H5 ⚖ D5 | Enforce `page_role_access` overrides only after the decision. Load the overrides into the cache at startup so the sync paths see them. | D5 decided. Test: an override row changes `GetAllowedPages`/`CanAccess`. ✅ fixed — D5 = enforce fully; `PageRegistry.LoadOverridesAsync` runs before login, bulk query added. `PageOverrideTests` (4) |

#### Step 5 — Correctness cluster (one change per line)

- H10 — carry the upsert status as `string?`; delete `statusesProvided`. Test: explicit `"active"` re-activates a Dropout; null leaves it unchanged. ✅ fixed — `RepositoryRoundTripTests` (+ status round-trips)
- H11 — `catch (OperationCanceledException) { throw; }` in the commit path. Test: a cancelled commit throws OCE and is not reported as a rollback. ✅ fixed — `ImportPipelineTests` (+2)
- H9 — normalise the decimal separator in `BmScoringEngine.ToDouble`. Test: `"1,5"` → 1.5; `"12.5"` → 12.5. ✅ fixed — `BmScoringEngineTests` (+4)
- M3 — pass `CultureInfo.InvariantCulture` to `TryParseExact`. Test under `ar-SA` and `fr-FR` current culture. ✅ fixed — `StudentValidationTests` (+3)
- M4, M5 — compare names with names; do not fall back to the institution code for `SchoolName`. ✅ fixed — `ImportPreflightPolicyTests`, `StudentsCommitterTests`
- M6 — accept French grouping (`"1 234,56"`), or reject it as an error rather than treating it as absent. Test both forms. ✅ fixed — `ImportNormalizerTests` (+2)
- M7, M14 — report `PartiallySaved`; make the grades-sheet save atomic or report the saved/failed counts, and pass the actor. ✅ fixed — `StudentsCommitterTests` (+2), `GradesSheetsViewModelTests` (+5)
- H14 — extended `golden-gen.js` with a coefficient/weight table and a per-case branch, loading `cc-rules.js` into the Node global context so `computeStudentAverages` no longer returns `MISSING_AVERAGE_ENGINE`; the parity test now builds the same `RuleSetPayload` and asserts each case exactly once. ✅ fixed — `student-averagesParityTests` (18 fixture cases, incl. branch-dependent 11.0 vs 11.8 and the 75/25 exam+activity split); `GoldenManifestTests` (1,128 cases). Baseline remains `unpinned` because `electron-freeze-baseline` is absent from the checkout.

#### Step 6 — Threading (targeted, no framework swap)

- H6 — move the `ObservableCollection` mutations and the `PagedRows` reassignment back to the UI thread (`ConfigureAwait(true)` after `Task.Run`). Scalar property sets are lower priority. ✅ fixed — `StaffViewModelActivationTests` (+2)
- M10 — add a `catch` (log and show a message) and a re-entrancy guard to the 4 unguarded `async void` commands. ✅ fixed — `AsyncCommandTests` (5)
- M12 — keep the global handler, but log the full exception and show its message; do not change `Handled` semantics without asking. ✅ fixed — `AppHostFactoryTests` (+1)
- M11 — optional. ⏭ skipped (optional; remaining risk is low).

#### Step 7 — Test-harness integrity

- C2 ⚖ D2 — restore `permissions.json` to the generator output, move the `settings-defaults` decision into `permissions.divergences.json`, and pin a SHA-256 per fixture in `manifest.json` checked by `GoldenManifestTests`. ✅ fixed — D2 recorded; `GoldenManifestTests`/`PermissionsParityTests`, 409/409 golden+normalizer tests.
- M19 — compare `Normalize(Normalize(x))` with `Normalize(x)`. ✅ fixed — `NormalizerCorpusTests` idempotence assertion.
- M21 — replace `ClearAllPools()` with scoped `ClearPool`, or disable parallelisation for the affected collections. ✅ fixed — all 22 test sites use `TestDb.ClearPool`/`ClearPoolsIn`.
- M20 — optional: one test that migrates an empty DB and compares it with the `EnsureCreated` schema. ⏭ skipped (optional).

#### Step 8 — Hygiene (any order, low risk)

M1, M8, M9, M13, M15, M16, M17, M18, M24, M25 (comment only), M26-M29, M31-M36, M39, and the §4
items. Skip the §4 items marked [Refuted].

✅ **Step 8 completed (2026-10-20).**
- **M1** — the saved theme is applied on startup and the shell repaints on toggle (`DynamicResource`). `ThemeManagerTests`.
- **M8** — logs, theme, filter and remembered-login files follow `Pencil2Options.DataDir`; log folder is created. `AppHostFactoryTests`.
- **M9** — version `0.1.0`, `app.manifest`, `win-x64.pubxml`, Windows CI, `latestFeature` roll-forward; unused `QuestPDF`/`Argon2` pins removed. `PackagingTests`.
- **M13** — single-instance mutex acquired before the host opens the DB and released in `OnExit`. `SingleInstanceServiceTests`.
- **M15** — `TryValidateKey` clears the pool after the probe is disposed. `SqliteConnectionFactoryTests`.
- **M16** — all 27 missing `Nav.*` French keys added; key-set/empty-value parity test. `LocalizationParityTests`.
- **M17** — the users-admin new-password field is a `PasswordBox`; the view model receives the entered value on save. `UsersAdminViewXamlTests`.
- **Alias edge** — `EfAliasWriter` skips a row when no column matches (no `INSERT ... () VALUES ()`).
- **M18** — profile key changes raise notifications. `StudentProfileViewModelTests` (+2).
- **M24** — `TeacherService`/`SmallDomainService` take `TimeProvider`; `UserAccount.CreatedAt` is stamped by the context. `TeachersClockTests`, `ClockStampingTests`.
- **M25** — **[Refuted]** the DI order was harmless; the misleading `AppComposition` comment now says why.
- **M26 / M31 / M32** — staged restore, complete rotation, unique zero-padded backup names. `EncryptedBackupServiceRotationTests` (5).
- **M27** — accepted canonical values are written back to the bound entity column before the status flips; unbound columns are rejected. `UnresolvedWorklistTests`.
- **M28** — section rows are created/restored before an edit or internal movement hits the FK. `RepositoryRoundTripTests`.
- **M29** — name/email login lookup is case-insensitive at SQL level (`NOCASE`). `EfUserCredentialStoreTests`.
- **M30** — a seed update preserves an existing `label_fr`. `LookupPlumbingTests.SeedVersionGateAndPolicies`.
- **M33** — DB-key copies are defensive (never the live buffer). `DatabaseKeyManagerHardeningTests`, key-copy tests.
- **M34** — each lookup catalog is read once (4 SELECTs on a fresh DB). `LookupSeederQueryCountTests`.
- **M35** — bulk student/status/file lookups batch in chunks of 500. Existing bulk suites.
- **M36** — status summary is grouped in SQL and only filtered rows are materialized. `RepositoryRoundTripTests`.
- **M39** — audit restore accepts `long` keys and resolves short/full entity names. `AuditReaderTests`.
- **§4 fixed** — stable student sort, Round2 comment, exclusive gender classification, inclusive risk boundary + divisor clamp, invalid-month canonicalisation, RTL risk bar, guarded clipboard, case-insensitive roles + last-admin guard, backup validation on a temporary copy, WAL checkpoint before rekey, one scrypt implementation, FK-parent import-order test.
- **§4 [Refuted / kept]** — `BoundColumns["sections"]` is **not** dead: `LookupImportProvenance.QuarantineRow` uses it to stop NULL lookup columns from reaching the FK. `StageRulesView` `IsEnabled` remains refuted.
- **Deferred** — dead XAML/views and `CsvExporter` removal, `SqliteImportTarget`/`LookupResolveStage` refactors, optional M11/M20. The legacy-importer block is complete (below).

#### Gated — legacy importer (only before `IElectronDbImporter` gets a production caller)

The remaining C3 cases, C4, H12, H19, H20, H22, H23, H24, H25, M37, M38 and the FNV basis.
**Precondition:** an end-to-end test against a legacy fixture DB that contains NULL student
codes, `''` and unknown `level_code`, NULL `school_year` on `student_files`, an unknown `status`,
alias-only subjects, and a section name that exists only in another cycle. Every case must end
as a counted reject, never as an aborted transaction or a silent drop. Nothing in the app calls
the importer today, so do not start this block unless the user asks for it.

✅ **Completed (2026-10-20)** — implemented on request. The precondition is
`LegacyEdgeCaseImportTests.EveryLegacyEdgeCaseEndsAsACountedRowOrReject`: the fixture carries
every listed case plus a bad `birth_date`, a bad `users.last_login_at` and an unknown
`movement_type`; every row ends as imported or a counted reject and the target matches the
report.

- **C3 (remaining)** — a NULL/blank NOT NULL lookup-bound column quarantines the row (never `''`);
  a NOT NULL FK absent from the source rejects per row; a blank value in a nullable FK column is
  written as NULL (empty-is-NULL), so `sections.stream_code = ''` no longer trips the composite
  FK. The section backfill re-writes quarantined rows through the PK upsert; recovered rows come
  back as `RecoveredRowKeys`/`SectionBackfillRecoveredRowKeys` and are moved from rejects to
  imported, so `LookupQuarantinedRows` and the report counts agree with the DB.
- **C4** — `SubjectUsageAnalyzer` derives alias cycles from `grades`, falling back to
  `students.cycle_code`; explicit policy entries win (including an explicitly empty list) and
  unused aliases stay in the reviewed list instead of aborting. The alias-only grade resolves to
  `MATH`.
- **H12** — `TimestampNormalizer` accepts explicit date formats and offset-bearing ISO only;
  ambiguous text is a counted reject (`Unparseable date` / `Unparseable timestamp`).
- **H19** — dry run writes no unresolved rows to the EF sink; they stay in
  `stage.BufferedUnresolved` for inspection.
- **H20** — a failing import rolls back and releases the write lock.
  `LegacyEdgeCaseImportTests.FailedImportRollsBackAndReleasesTheWriteLock`.
- **H22** — alternate UNIQUE keys are pre-checked per row; NULL `students.code` gets a
  deterministic `LEGACY-{id}` surrogate; NULL `student_files.school_year` is a counted reject
  (never `''`).
- **H23** — `SqliteException` is caught per row and reported with table/key/column context; the
  run continues.
- **H24** — converted columns are validated against the model's provider domain, so an unknown
  `status` or `movement_type` rejects the row instead of breaking materialisation.
- **H25** — the normalized fallback verifies cycle scope; a section name that exists only in
  another cycle becomes unresolved/NULL with `normalized:cross-cycle` (and `normalized:no-scope`
  for missing scope) rather than a wrong-cycle code.
- **M37** — unresolved rows are capped at 200,000 and flushed in 500-row batches through
  `EfUnresolvedReferenceStore.UpsertBatchAsync` (one context + transaction).
- **M38** — every generated table/column identifier is quoted.
- **FNV basis** — row checksums use the standard FNV-1a 64 offset basis `14695981039346656037`.
  `ElectronImportEndToEndTests.RowChecksumUsesTheStandardFnv1aOffsetBasis`.

Tests: `LegacyEdgeCaseImportTests` (3), `ResolveStageTests`
(`DryRunNeverWritesUnresolvedRowsToTheEfSink`, `CompletingFlushesUnresolvedRowsThroughTheBatchedSink`,
`CrossCycleNormalizedFallbackIsRefusedNotApplied`, `MergeSubjectUsageKeepsExplicitPolicyEntries`),
`ElectronImportEndToEndTests`, `TimestampNormalizerTests`. Full suite: Domain 14 + Application 685
+ Infrastructure 299 + App 237 = 1,235 passed / 0 failed; build 0 warnings / 0 errors.

### 6.3 Decisions needed from the user

| ID | Question | Blocks |
|---|---|---|
| D1 | Migration baseline: recreate every existing dev DB (pre-release, simplest), or support DBs created on `20261008223126_0001_Baseline`? | Step 0.2, then everything |
| D2 | Is `settings-defaults` → principal a permanent product divergence from Electron? | C2 |
| D3 | Which password owns the DB-key slot: only the first-run admin's, or whichever admin last changed theirs? What should the UI do when another user resets that admin's password (the new password is known, but the re-wrap needs the unlocked key)? | H21 |
| D4 | Raise PBKDF2 to 600 000 (users) and re-wrap the KEK at 600 000? This costs login time on school PCs. | M23 |
| D5 | Should `page_role_access` rows from an imported legacy DB override the built-in matrix? This can grant **or** remove access. | H5 |
| D6 | Unbuilt pages in the sidebar: hide them, or show them as "coming soon"? | H1 |
s "coming soon"? | H1 |
