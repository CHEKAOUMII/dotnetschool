# Pencil2: Architecture & Standards Review, Execution Plan (v2.1)

> **Purpose:** instructions for the agent that writes the review report.
> **Output:** `dotnet/docs/architecture-review.md`, a fresh v2 report. v1 is kept (see Task 0).
> **Goal:** get the Pencil2 WPF solution to **meet development standards** for .NET 10 / WPF, with fixes a solo developer can carry.
> **v2 changes:** baseline and output policy (Task 0); severity, score and ID rubrics (§4); package rule corrected (§2); build and test evidence required (Task 2); area 9 split into three areas (11 areas total); action items carry prerequisites, effort and "done when"; coverage gaps added; factual corrections to the v1 findings (§5).
> **v2.1 changes:** objective score rubric with no strengths bonus (§4.3); an Area column and multi-location issues (§4.4, §6); `dotnet publish` allowed, and runtime behaviour marked unverified unless measured (§7, Tasks 5–6); §5 declared a starting set, not a checklist; QuestPDF licence wording fixed; archive guard and status fingerprint (Task 0); licences read from `.nuspec`; the tests run in the background; a 400-line body budget; extra Task 9 checks.

## 1. Context

| Item | Value |
|---|---|
| App | Pencil2 ("Gestion scolaire"), a Moroccan school-management desktop app: Massar student imports, teachers, absences, grades, stage rules. Arabic-first RTL UI with French secondary. Being migrated from an Electron app. |
| Solution | `dotnet/Pencil2.sln`: `src/Pencil2.Domain` (net10.0), `src/Pencil2.Application` (net10.0), `src/Pencil2.Infrastructure` (net10.0-windows, because of DPAPI), `src/Pencil2.App` (net10.0-windows, WPF). Plus 4 test projects, all net10.0-windows. |
| Real stack | WPF + hand-written MVVM; Generic Host + `Microsoft.Extensions.DependencyInjection`; Serilog; EF Core 10 Sqlite **plus** raw `Microsoft.Data.Sqlite` ADO.NET; SQLCipher (`SQLitePCLRaw.bundle_e_sqlcipher`); DPAPI (`ProtectedData`); ClosedXML (.xlsx read); ExcelDataReader (.xls read); xUnit |
| Data size | About 1,800 students and 90 teachers per school. The synthetic test set is 2,000 students × 2 cycles and 100 teachers. |
| Performance budgets | From `dotnet-migration-plan.md` (repo root): cold start ≤ 3 s, list ≤ 300 ms, paging ≤ 50 ms, memory ≤ 300 MB. No import budget is defined; the review records what it measures or states that it did not measure. |
| Distribution | Not decided (Velopack vs MSIX). Per-user install, single instance. |
| Team | Solo developer |
| Stage | Pre-release, not deployed, migration from Electron in progress |
| Pain points | None reported. The goal is standards compliance. |
| Settled decisions | `docs/dotnet-migration/decisions.md` (repo root, outside `dotnet/`): D-001…D-012 and D-RF1…D-RF6 |

## 2. Scope

Review these **11 areas**:

1. Solution and project structure (TFM split, dependency direction, csproj hygiene, NuGet health and licences)
2. Hand-written MVVM quality
3. DI, composition root and configuration
4. Threading and responsiveness
5. SQLite / EF Core / SQLCipher data access (including query hygiene)
6. Excel / CSV import and export
7. Performance and resource management (against the budgets in §1)
8. Code quality, error handling, observability and security
9. Testing (coverage of risky paths, fixtures, determinism, fixture regeneration)
10. Tooling, CI, versioning, packaging and release
11. UX standards: localisation, accessibility, high-DPI, RTL

**Out of scope**

- **The spatial-index / text-measurement area.** Don't review it, and don't recommend changes to ClosedXML's transitive dependencies (it brings in a spatial-index, a font-measurement, a formula-parser and the OpenXML SDK package). Mention them only when a package choice depends on them, such as the ClosedXML vs ExcelDataReader trade-off.
- **Unfinished features.** Pages or ports that are stubbed, `UnavailablePort`-bound or listed as not started in `docs/dotnet-migration/status.md` are not findings for missing functionality. Report only standards deviations in code that exists.

**In scope as NuGet health (area 1):** central pins no project references (`QuestPDF`, `Konscious.Security.Cryptography.Argon2`), duplicate native providers, pin/version mismatches, available updates, vulnerabilities and licence terms. Name the packages so each finding can be acted on.

## 3. Standards baseline

In each issue's "Why it matters" column, name the standard it is judged against:

- Microsoft .NET design guidelines and .NET 10 / C# 14 language guidance
- WPF threading model and data-binding guidance (Dispatcher, `ObservableCollection` thread affinity, `ICommand`)
- CA rules active under `AnalysisMode=Recommended` (give the CA ID where one applies)
- The repo's `dotnet/.editorconfig` and `dotnet/Directory.Build.props`
- EF Core / Microsoft.Data.Sqlite documentation (connection handling, migrations, async behaviour, tracking)
- OWASP guidance for security items (password storage, file upload / zip bombs, CSV injection, logging)

**Settled decisions:** a recorded decision in `docs/dotnet-migration/decisions.md` explains a choice. It does not rule out a finding about that choice's consequences. Example: D-RF1 makes repositories transient, which is fine, but root-container tracking of disposable transients is still a finding. Cite the decision ID whenever it applies.

## 4. Rubrics (apply exactly; Task 9 checks against them)

### 4.1 Severity, relative to the first school install

| Severity | Definition |
|---|---|
| High | Data loss or corruption, a security gap, a crash or leak on a normal user path, or something that blocks deployment. **Blocks deployment** means the app cannot be installed, started or updated safely on a school PC. Examples: no way to produce an installable build; an upgrade that would destroy the DB or keys; a native-library load failure in the published output. Missing CI or a missing version number is **not** High on its own. |
| Medium | A clear standards deviation with an ongoing reliability or maintenance cost |
| Low | Hygiene, polish, or something that only matters at a scale the app won't reach |

### 4.2 Issue type

- **Defect:** wrong behaviour today, or latent behaviour that will go wrong once a stub is wired.
- **Standard:** works, but deviates from a named standard.
- **Hygiene:** cleanup with no behavioural effect.

### 4.3 Area score (0–10)

Counts use each issue's **primary area** only (§4.4). Apply the **lowest** band whose condition matches. Print the High/Medium/Low counts next to every score.

| Score | Condition |
|---|---|
| 10 | No High or Medium, and area-specific direct evidence (see below) |
| 9 | No High, at most 2 Medium, and area-specific direct evidence |
| 8 | No High, and at most 2 Medium |
| 7 | No High, and 3 or more Medium |
| 6 | 1 High |
| 5 | 2 High |
| 4 | 3 High, or systemic duplication across the area (the same concern implemented 3 or more times) |
| 3 | 4 or more High |
| 1–2 | A data-loss or security gap on the main user path that has no workaround. Use 1 if there are two or more such gaps. |

- There is no strengths bonus; every score follows from the counts and conditions alone.
- **Area-specific direct evidence** is a command, test or measurement whose result is about that area. For example: build and analyzers (area 1), a test that exercises the area's code (areas 2–6, 9), a recorded measurement (area 7), a scan or checklist run (area 8), a publish output (area 10), or a checklist run against the running UI (area 11). The global green build counts as evidence for area 1 only.

### 4.4 Issue IDs

- `I-01`, `I-02` and so on, assigned once and **never renumbered**. If an issue is dropped, mark it "withdrawn" and keep the ID.
- Every row has an ID, a primary **Area** (1–11), a Type, a location, a standard, a severity and a suggested fix.
- **Area:** one primary area per issue, which is the only one counted in §4.3. Secondary areas may be listed as tags, for example `2 (+4)`.
- **Location:** `path:line`, or `path` plus a type/member name when no single line fits. Cross-cutting issues may list several locations, with the primary one first. If there are more than 5, list the first 3 and add "and N more (see §1 coverage inventory)".
- **Every High** also has a "Done when" check: a test, a command, or an observable result.

## 5. Verified findings (re-read the file before citing; corrections from the v1 review are applied)

**This section is a starting set, not a checklist.** The review must also report issues not listed here. If a claim here no longer holds, correct it in report §1 rather than repeating it.

Paths are relative to `dotnet/src/` unless stated otherwise.

**Baseline evidence (planning-pass values, 2026-10-18)**

Re-run every command in Task 2 and record your own results. Do not copy these numbers as evidence; note any difference in report §1.

- HEAD is `1e5e864` (2026-10-11), with 150 dirty or untracked paths. The v1 plan and report are untracked.
- `dotnet build Pencil2.sln -c Release -warnaserror`: succeeded, 0 warnings, 0 errors.
- `dotnet test Pencil2.sln -c Release --no-build`: 1,031 test cases passed, 0 failed (Domain 10, Application 620, Infrastructure 211, App 190). This takes about 15 minutes, mostly App.Tests.
- The failure recorded in `.workflow/build-errors.txt` (CA1827/CA1859, 2026-10-08) no longer reproduces.
- `dotnet list package --vulnerable --include-transitive`: no vulnerable packages.
- `dotnet list package --outdated`: patch updates are available for Microsoft.Extensions.Hosting, both EF Core packages and ProtectedData (10.0.12 → 10.0.13), Microsoft.NET.Test.Sdk (18.10.1 → 18.11.0) and xunit.runner.visualstudio (4.0.0 → 4.0.1).

**Structure / NuGet / DI**

- **Build baseline:** `dotnet/Directory.Build.props` sets LangVersion latest, Nullable, ImplicitUsings, TreatWarningsAsErrors, AnalysisMode=Recommended, EnforceCodeStyleInBuild and Deterministic. `dotnet/Directory.Packages.props` uses CPM with transitive pinning and CVE pins. With the green build, this is a verified strength.
- **SDK roll-forward:** `dotnet/global.json` uses `rollForward: latestMajor`.
- **Package graph:**
  - `QuestPDF` and `Konscious.Security.Cryptography.Argon2` are pinned centrally but referenced by no project. QuestPDF uses a source-available Community License. It is not MIT or AGPL, and it is not OSI-approved. It is free for organisations under USD 1M annual gross revenue and paid above that, and public-sector entities are not eligible whatever their revenue. Sources: [LICENSE.md](https://raw.githubusercontent.com/QuestPDF/QuestPDF/main/LICENSE.md) and the [licence page](https://www.questpdf.com/license/). Read the licence of the pinned version from its `.nuspec` before citing it (Task 2).
  - ClosedXML 0.105.1 brings in `ClosedXML.Parser`, `DocumentFormat.OpenXml` 3.1.1, `RBush.Signed` and `SixLabors.Fonts` transitively. These are used.
  - Both `SQLitePCLRaw.bundle_e_sqlcipher` 2.1.11 (direct) and `SQLitePCLRaw.bundle_e_sqlite3` 2.1.12 (through EF Core Sqlite) are restored. That means two native providers ship. The CVE pin `lib.e_sqlite3` 2.1.13 sits next to `bundle_e_sqlite3` 2.1.12. `SqliteConnectionFactory` forces the SQLCipher provider in a static constructor.
- **Infrastructure TFM:** net10.0-windows only because of DPAPI (`Pencil2.Infrastructure/Encryption/DatabaseKeyManager.cs`).
- **Test TFMs:** only `Domain.Tests` and `Application.Tests` could be `net10.0`. `App.Tests` needs WPF, and `Infrastructure.Tests` references the Windows-only project.
- **App → Infrastructure leaks:**
  - `Pencil2.App/UnresolvedWorklist/UnresolvedWorklistViewModel.cs` uses `Pencil2.Infrastructure.Importer.LookupResolve`.
  - `Pencil2.App/App.xaml.cs` resolves `EfUserCredentialStore`.
  - `Pencil2.App/Startup/StartupCoordinator.cs` uses `Pencil2DbContext`, `LookupSeeder` and `RuleProvisioner`.
- **Composition:**
  - `Pencil2.App/App.xaml.cs:49` builds `ShellViewModel` with `new`.
  - Page ViewModels are created with `ActivatorUtilities.CreateInstance(rootProvider, ...)` in `Pencil2.App/Navigation/PageViewModelFactory.cs`, and a reflection lookup finds a constructor parameter named `cycleCode`.
- **Global handlers:** `Pencil2.App/Services/AppHostFactory.cs` attaches them after the host is built, and `Handled = true` is set at line 113. `Host.CreateDefaultBuilder(args)` lets args and env vars set `DbPath` and `Encryption:Enabled`.
- **Fail-closed ports:** 12 ports are bound with `AddUnavailable<T>` in `Pencil2.App/Services/AppComposition.cs` (lines 115–127). This is a strength (D-RF2).
- **Repositories:** transient per D-RF1. `Pencil2.Infrastructure/Repositories/EfAbsenceRepository.cs` is `IDisposable` and creates its DbContext in the constructor. Combined with root-provider resolution, this is a leak.

**MVVM / threading**

- **Duplicated MVVM kits:**
  - `Pencil2.App/Timetable/ViewModelKit.cs`: ObservableObject, RelayCommand, AsyncRelayCommand.
  - `Pencil2.App/Shell/ShellViewModel.cs`: ViewModelBase, RelayCommand.
  - `Pencil2.App/Students/StudentsListViewModel.cs`: ViewModelBase, AsyncRelayCommand, ParameterizedCommand.
  - Private commands in `Grades/GradesViewModels.cs` (×2), `StageRules/StageRulesViewModel.cs` and `UnresolvedWorklist/UnresolvedWorklistViewModel.cs`.
  - That's 8 `ICommand` classes in total. About 14 ViewModels implement INPC by hand.
- **Async commands:** every one uses `async void Execute` with no catch. `ViewModelKit.cs:85` hard-codes a 5-minute CTS.
- **Off-UI-thread updates:**
  - `UnresolvedWorklistViewModel` mutates an `ObservableCollection` after `ConfigureAwait(false)`. It's latent because the page isn't registered in `PageRegistrations.cs`.
  - Staff, Teachers*, and StudentProfile ViewModels set properties after `ConfigureAwait(false)`.
- **Code-behind `async void`:**
  - `App.OnStartup`.
  - The `ShellWindow.xaml.cs` selection handlers, which have no catch.
  - `StudentCardDialog.xaml.cs`, which has no catch.
  - `LoginWindow.xaml.cs` `Login_Click`, which is thin and guarded; the logic is in `LoginService`.
- **Blocking exit:** `App.OnExit` blocks on `Task.Run(...).GetAwaiter().GetResult()` for the backup and for `StopAsync`.
- **Templates in code-behind:** `ShellWindow.RegisterPageTemplates()` uses `FrameworkElementFactory`.
- **Dialogs from ViewModels:** `ImportCenter/ImportCenterViewModel.cs` opens `OpenFileDialog` and `SaveFileDialog`. Its `ExportReport` builds a CSV by hand without a formula guard. Its constructor fires `_ = RefreshStateAsync()` instead of implementing `IPageActivation`.
- **ViewModel size:** total lines (non-blank in brackets):

  | File | Lines |
  |---|---|
  | `StageRules/StageRulesViewModel.cs` | 1,201 (1,044) |
  | `Students/StudentsListViewModel.cs` | 913 (802) |
  | `ImportCenter/ImportCenterViewModel.cs` | 785 (694) |
  | `Shell/ShellViewModel.cs` | 588 (498) |

- **`Dashboard/DashboardViewModel.cs`:** the reference `Task.Run` pattern, with **11** manual backing fields and hard-coded Arabic strings.
- **`Navigation/Navigation.cs`:** the IDirtyAware guard, IPageActivation, and disposal of the previous ViewModel are strengths. `ShellViewModel.ActivatePageAsync` passes no token.

**Data**

- **`Pencil2.Infrastructure/Encryption/SqliteConnectionFactory.cs`:** applies the key first, then `journal_mode=WAL; foreign_keys=ON; busy_timeout=5000; synchronous=NORMAL; wal_autocheckpoint=1000`, then validates. Rekey verifies the new key and clears the pools.
- **`SqlitePragmaInterceptor`:** a type inside `Pencil2.Infrastructure/Data/Pencil2DbContextFactory.cs`. It runs on every connection open, and the factory rebuilds `DbContextOptions` on every call.
- **Migrations:** one baseline migration, applied at startup by `StartupCoordinator.MigrateAsync` with no prior backup.
- **`Pencil2.Infrastructure/Backup/EncryptedBackupService.cs`:** checkpoint, then `VACUUM INTO`, then **rekey only if the copy is plaintext (D-RF4)**, then SHA-256 manifest and rotation. Restore validates first and keeps a safety copy. It uses `GC.Collect()` before the swap. `keys.json` is not copied with backups.
- **`DatabaseKeyManager.Save`:** `File.WriteAllText`, with no atomic replace and no flush.
- **`Pencil2.Infrastructure/Importer/SqliteImportTarget.cs`:** a new parameterised command per row inside one transaction, with no reuse or `Prepare()`.
- **`Pencil2.Infrastructure/Repositories/EfAbsenceRepository.cs:197`:** synchronous `BeginTransaction`. Its reads are tracked and load the whole year, and it filters by section in memory.

**Excel / CSV**

- **`Pencil2.Infrastructure/ImportCenter/Readers/XlsxReader.cs`:** `new XLWorkbook(path)`, cell-by-cell `Cell(r, c)` over `RangeUsed()`, `row.Any(...)` per row, no limits, skips hidden sheets.
- **`Readers/XlsReader.cs`:** ExcelDataReader streaming with `FileShare.ReadWrite`. It registers `CodePagesEncodingProvider` in its static constructor, doesn't skip hidden sheets, and uses `val.ToString()`.
- **`Readers/CsvReader.cs`:** reads UTF-8 with a fallback to `Encoding.Default`. The fallback never fires (non-throwing decoder, and `Encoding.Default` is UTF-8 on .NET).
- **Shared mapping:** all three readers duplicate the row mapping and `MapCanonicalKeys`.
- **`Pencil2.Application/ImportCenter/ImportPipeline.cs`:** turns any reader exception into `FileReadError` carrying `ex.Message`.
- **`Pencil2.Application/Staff/CsvExporter.cs`:** guards against formula injection. This is a strength.

**Tooling / UX**

- **CI:** `dotnet/build.ps1` exists, but there is no `.github/` folder.
- **Release settings:** no `Version`, `app.manifest`, icon, publish profile or signing.
- **Fixtures:** none in `.xlsx`/`.xls`.
  - Golden fixtures are regenerated by `dotnet/tools/GoldenGen/golden-gen.js`, which `require`s the Electron JS modules from an external checkout set by `ELECTRON_REPO`.
  - `dotnet/tools/SyntheticDb/synthetic-db.js` builds the synthetic DB. It also needs `ELECTRON_REPO`, plus `better-sqlite3`.
  - Neither tool can run from this repo alone, which is a reproducibility risk.
- **Strings:**
  - `Pencil2.App/Resources/Strings.resx` has 166 entries, and `Strings.fr.resx` exists.
  - No `NeutralLanguage` is set and nothing switches culture.
  - Hard-coded Arabic literals in the App layer: about 254 in `.cs` and 627 in `.xaml`.
- **RTL and accessibility:** RTL is handled throughout. `AutomationProperties` appears 88 times; that is a count, not an accessibility assessment.
- **Single instance:** `Pencil2.App/Services/SingleInstanceService.cs` is registered, but `TryAcquire` has no call site, and its mutex name is `Global\`.
- **Source inventory:** 268 `.cs` files (4 are generated migrations) and 41 `.xaml` files under `dotnet/src`.

**Still unverified (say so in the report unless checked)**

- Whether ClosedXML 0.105.1 opens a file that Excel has open.
- Effective DPI awareness without a manifest on a mixed-DPI setup.
- Whether ExcelDataReader 3.9 exposes `VisibleState`.
- MSIX AppData behaviour on uninstall.
- Whether rebuilding `DbContextOptions` per call triggers EF service-provider cache warnings.

Production dependency graph (test projects omitted; arrows match the csproj references):

```mermaid
graph LR
  App[Pencil2.App<br/>net10.0-windows WPF] --> Application[Pencil2.Application<br/>net10.0]
  App --> Domain[Pencil2.Domain<br/>net10.0]
  App -. direct VM use of adapters .-> Infra[Pencil2.Infrastructure<br/>net10.0-windows]
  Infra --> Application
  Infra --> Domain
  Application --> Domain
```

## 6. Report output format (`dotnet/docs/architecture-review.md`)

**Header:** the date, `git rev-parse HEAD`, the dirty-path count and status fingerprint (Task 0), and "Paths are relative to `dotnet/src/` unless stated otherwise". Write the report in English; keep Arabic UI strings in code spans or code blocks, never bare in table cells (bidi reordering).

**Size budget:** the body (§0–§7, counting only lines outside fenced code blocks) is 400 lines at most. The checklists (Task 5, Task 6) and the coverage inventory go in appendices, which don't count towards the budget. Each code example is 40 lines or fewer and marked "illustrative, not compiled".

Sections:

0. **Do these first:** one page at most. The critical path: the High issues in dependency order, each with its ID and "Done when".
1. **Assumptions and evidence**
   - Context.
   - Scope decisions (§2).
   - The hybrid EF Core + raw ADO.NET setup.
   - The Infrastructure TFM reason.
   - Unverified items.
   - **Commands run** (command, date, outcome; if blocked or offline, say so rather than skipping).
   - **Coverage inventory** (Appendix B; summarise in §1): a table of files reviewed / skimmed / not read, by folder, with a reason for each not-read folder.
2. **Summary:** 3–5 sentences with an overall standards-readiness verdict. Then an 11-row table: Area | Score | High/Medium/Low counts | Rationale citing issue IDs. Scores must follow §4.3.
3. **Strengths:** specific and file-referenced. A strength that rests on a command (such as the green build) cites it.
4. **Issues found:** columns `ID | Area | Type | Issue | Location | Why it matters (Std) | Severity | Suggested fix | Done when`. "Done when" is required for every High. Sort by severity, then by area. IDs follow §4.4.
5. **Recommended solution structure:** only the parts of the tree that change, plus a target dependency-rule diagram. Include a short trade-off paragraph on keeping a hand-written MVVM kit versus adopting an MVVM toolkit (§7 rule).
6. **Prioritised action plan:** three buckets (quick wins under 1 day, short-term 1–2 weeks, long-term). Columns `# | Action | Issues | Prerequisites | Effort (S/M/L) | Done when`. Orderings to respect:
   - Unify the MVVM kit before splitting oversized ViewModels.
   - Make `keys.json` atomic before copying it into backups.
   - Add page-scoped DI before per-page cancellation.
   - Add Excel/CSV fixtures before refactoring the readers.
7. **Code examples:** before/after for the top 5 issues. Each "before" is quoted verbatim from the code, with `path:line`.

Appendices (outside the size budget): **A.** security, observability and accessibility checklists; **B.** coverage inventory.

## 7. Rules for the review agent

- Base every point on code you have read or a command you have run. Don't invent files, classes or code.
- **Read-only:** don't modify tracked or untracked source, project, config or docs files, apart from the two report files named in Task 0. Writing to `obj/`, `bin/` and OS temp is allowed. Delete temp files when done. Redact any secret, key material or personal data you come across.
- Use only libraries already in use, and don't suggest a UI library. Prefer no MVVM toolkit: the owner chose a hand-written kit. Report §5 must still weigh one shared in-house kit against a toolkit (dependency, learning and lock-in cost vs boilerplate saved) and give the reason for the recommendation. Suggest any other new NuGet package only when the benefit clearly outweighs the cost, and say why.
- Use modern C# / .NET 10 features where they genuinely help: the `field` keyword, collection expressions, `System.Threading.Lock`, `TimeProvider`. Recommend nothing that net10.0 / net10.0-windows doesn't support.
- Prefer practical fixes a solo developer can do over textbook ideals, and explain trade-offs whenever more than one valid approach exists.
- If you're unsure how a library behaves in a given version, say so.
- **Allowed commands (read-only on source):**
  - `git rev-parse HEAD`, `git status --porcelain`, `git log -1`
  - `dotnet build Pencil2.sln -c Release -warnaserror`
  - `dotnet test Pencil2.sln -c Release --no-build`. Run it as a background job (about 15 minutes). If it can't finish, record partial results as unverified.
  - `dotnet list package --vulnerable --include-transitive`, `dotnet list package --outdated`, `dotnet list package --include-transitive`
  - `dotnet nuget why <project|solution> <package>`
  - `dotnet publish src/Pencil2.App/Pencil2.App.csproj -c Release -r win-x64 --self-contained -p:PublishReadyToRun=true -o <OS temp folder>`, and the same with `-p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true` to a second temp folder. Inspect the output only (size, native SQLite/SQLCipher DLLs present). Don't launch it. Delete both folders afterwards.
  - Reading `.nuspec` files in the NuGet global packages folder (`dotnet nuget locals global-packages --list`).
  - All run from `dotnet/`. Record every command's outcome. A command that fails because of the environment (offline, sandbox) is reported as unverified, not as a project failure.
- **No app launch and no UI automation.** Runtime behaviour (startup time, page latency, memory, DPI rendering, keyboard navigation) is **unverified** unless an existing test or benchmark in `tests/` measures it, for example `tests/Pencil2.App.Tests/Benchmarks/`. Say so explicitly rather than estimating.
- **Don't commit.** Recommend committing the plan and report in the final message; the owner decides.

## 8. Tasks

### Task 0: Baseline, output policy and premise check

- **Objective:** freeze what is being reviewed, and preserve v1.
- **Steps:**
  - Record the date, `git rev-parse HEAD`, `git log -1 --format=%ci` and the `git status --porcelain` count, plus a SHA-256 of the sorted `git status --porcelain` output as a fingerprint. A count can stay the same while the contents change.
  - **Archive guard:** if `dotnet/docs/architecture-review-2026-10-18.md` already exists, **stop and ask the owner**. Don't overwrite it.
  - Otherwise, rename the existing `dotnet/docs/architecture-review.md` to `dotnet/docs/architecture-review-2026-10-18.md` (v1). The v2 report is written fresh at `dotnet/docs/architecture-review.md`. These are the only two files this run may create or rename.
  - Re-verify every §5 premise you intend to cite, and note any correction in report §1. §5 is a starting set: Tasks 2–6 must also look for issues it doesn't list.
- **Done when:** both files exist, the header values are recorded, and §1 lists premise corrections (or "none").

### Task 1: Scaffold and Assumptions

- **Objective:** create the v2 report with the section headings 0–7 and complete §1, except the coverage inventory (finished in Task 9).
- **Done when:** §1 has the context, scope decisions, hybrid data access, TFM reason, unverified items and the "Commands run" table.

### Task 2: Areas 1 and 3 (structure, NuGet, DI, configuration)

- **Read:** all 8 csproj files, `dotnet/Directory.Build.props`, `dotnet/Directory.Packages.props`, `dotnet/global.json`, `dotnet/.editorconfig`, `Pencil2.App/Services/AppHostFactory.cs`, `Pencil2.App/Services/AppComposition.cs`, `Pencil2.App/Navigation/PageViewModelFactory.cs` and `Pencil2.Infrastructure/Data/ServiceCollectionExtensions.cs`.
- **Run:**
  - The build and tests (record the outcomes; the tests take about 15 minutes).
  - `dotnet list package` with `--vulnerable --include-transitive`, `--outdated` and `--include-transitive`.
  - `dotnet nuget why Pencil2.sln SQLitePCLRaw.bundle_e_sqlite3`, and the same for `SQLitePCLRaw.lib.e_sqlite3`.
  - **Licences:** for each direct package and each unused pin, read `<license type="expression">` (or `<license type="file">` / `<licenseUrl>`) from its `.nuspec` in the global packages folder, and cite the SPDX expression or licence file. Don't infer licences from memory or the web; if a `.nuspec` isn't in the cache, mark it unverified.
- **Cover:**
  - The Infrastructure TFM trade-off.
  - App→Infrastructure leaks.
  - Test TFMs (Domain/Application only).
  - `ShellViewModel` built outside DI.
  - The `cycleCode` reflection lookup.
  - Root-resolved disposable transients (and D-RF1).
  - `UnavailablePort` as a strength (D-RF2).
  - The `.editorconfig` severities in effect.
  - The SDK roll-forward.
  - Unused pins, named.
  - Duplicate SQLite bundles and the pin mismatch.
  - Licence terms of every direct package and of the installer candidates.
  - Host configuration sources (content root, args/env overriding `Encryption:Enabled`).
- **Done when:** every row meets §4.4, the build/test/package outcomes are in §1, and each NuGet finding names its package.

### Task 3: Areas 2 and 4 (MVVM, threading)

- **Read:** `Pencil2.App/Timetable/ViewModelKit.cs`, `Shell/ShellViewModel.cs`, every `ICommand` implementer (grep `\bICommand\b` and `async void` across `Pencil2.App`, then inspect each hit, because a class may list several interfaces), `Navigation/Navigation.cs`, `Shell/ShellWindow.xaml.cs`, `Startup/LoginWindow.xaml.cs`, `Students/Views/StudentCardDialog.xaml.cs`, `Dashboard/DashboardViewModel.cs`, `ImportCenter/ImportCenterViewModel.cs`, and the ViewModels that use `ConfigureAwait(false)` (grep the App project).
- **Cover:**
  - Kit duplication and name collisions.
  - `async void` with no catch.
  - Missing cancellation and the activation token.
  - Dialogs opened from ViewModels.
  - Code-behind logic.
  - `FrameworkElementFactory`.
  - Oversized ViewModels (quote both line counts).
  - The `OnExit` sync-over-async.
  - Whether the `Task.Run` boundary is applied consistently.
  - The navigation strengths.
- **Done when:** every row meets §4.4, and each latent defect states why it is latent (for example, "page not registered").

### Task 4: Areas 5 and 6 (data access, import/export)

- **Read:** `Pencil2.Infrastructure/Encryption/SqliteConnectionFactory.cs`, `Encryption/DatabaseKeyManager.cs`, `Encryption/DatabaseKeySource.cs`, `Data/Pencil2DbContextFactory.cs` (including `SqlitePragmaInterceptor`), `Importer/SqliteImportTarget.cs`, `Backup/EncryptedBackupService.cs`, `Repositories/EfAbsenceRepository.cs`, `Repositories/EfStudentRepository.cs`, `Pencil2.App/Startup/StartupCoordinator.cs`, `ImportCenter/Readers/XlsxReader.cs`, `XlsReader.cs`, `CsvReader.cs`, `Pencil2.Application/ImportCenter/ImportPipeline.cs` and `ImportErrorCodes.cs`.
- **Cover, data:**
  - Migrating without a prior backup.
  - Key-file durability, and keys.json missing from backups.
  - Backup location and orphaned files.
  - Synchronous transactions.
  - **EF query hygiene:** `AsNoTracking` on reads, N+1, in-memory filtering, `Any()` vs `Count()`, indexes for the `(school_year, cycle_code)` partition.
- **Cover, import:**
  - Per-cell access vs `RowsUsed()`/`CellsUsed()`.
  - The ClosedXML vs ExcelDataReader trade-off for `.xlsx`.
  - Size, row and zip-bomb limits.
  - Telling locked files apart from corrupt ones.
  - The CSV encoding fallback.
  - The triplicated mapping and hidden-sheet drift.
  - The export formula guard: `Pencil2.Application/Staff/CsvExporter.cs` has it; `Pencil2.App/ImportCenter/ImportCenterViewModel.cs` `ExportReport` builds its CSV by hand without it.
- **Done when:** every row meets §4.4, and each data-loss issue has a "Done when" that can be tested.

### Task 5: Areas 7 and 8 (performance, quality, observability, security)

- **Performance:**
  - Check virtualisation in `Students/Views/StudentsListView.xaml`, `StageRules/Views/StageRulesView.xaml`, `Dashboard/Views/DashboardView.xaml` and `ImportCenter/Views/ImportCenterView.xaml`.
  - Check event subscriptions (`ActiveYearChanged`, `Navigated`, `ToastRaised`) for matching unsubscribes.
  - Check allocations in the import loops.
  - Compare code paths against the §1 budgets by inspection. Cite a number only if an existing test or benchmark in `tests/` produced it (§7). Label everything else "unmeasured".
- **Security checklist** (answer each line, even with "OK"):
  - DPAPI scope (CurrentUser vs LocalMachine).
  - `keys.json` ACL and atomic write.
  - PBKDF2 parameters against OWASP.
  - Key-material lifetime (zeroing, lock type).
  - SQL parameterisation and identifier quoting.
  - Restore-path handling (traversal, validation before swap).
  - Backup-manifest authenticity (a hash is not a signature).
  - CSV/formula injection.
  - The mutex scope (`Local\` vs `Global\`).
  - Configuration that can disable encryption.
- **Observability checklist:**
  - A bootstrap logger before the host is built.
  - Handler attachment order.
  - The `Handled = true` policy.
  - Log levels, rotation and retention.
  - Personal data or key material in log output (grep the `Log.` and `_logger` calls).
  - Raw `ex.Message` shown to users.
- **Also cover:** nullable usage and where the `field` keyword, collection expressions and `Lock` would cut boilerplate.
- **Done when:** both checklists appear in Appendix A and each failing line maps to an issue ID.

### Task 6: Areas 9, 10 and 11 (testing; tooling and release; UX standards)

- **Area 9, testing:**
  - Find which risky paths have tests: readers, backup/restore, migrations, key manager, navigation disposal.
  - Note the missing Excel/CSV fixtures.
  - Check determinism (temp-file cleanup, `TimeProvider` use, STA threads).
  - Describe how GoldenGen and SyntheticDb regenerate fixtures, whether that is documented, and the reproducibility risk of the external `ELECTRON_REPO` checkout (both tools) and the `better-sqlite3` dependency (SyntheticDb only).
  - The test count is evidence, not coverage; don't score on it.
- **Area 10, tooling and release:**
  - Cover `build.ps1`, the missing CI, `Version`, `app.manifest`, icon, publish profile, signing, and update/upgrade survival (DB and keys under `%LOCALAPPDATA%\Pencil2`).
  - Cover ReadyToRun (fine) vs trimming (WPF and EF Core aren't trim-safe).
  - Publish the self-contained ReadyToRun and single-file variants to temp folders (§7) and inspect them: output size, and whether the native SQLCipher library is present or extracted. Whether the published app actually starts and opens the encrypted DB stays unverified, because the app isn't launched.
  - Explain the Velopack vs MSIX trade-off, including licence and maintenance cost.
- **Area 11, UX standards:**
  - **Localisation:** first verify whether `ILocalizer` can switch culture at all (`NeutralLanguage`, `CurrentUICulture`, any switch UI). Then decide whether "move strings to resx" is the right fix or whether an explicit Arabic-only decision is.
  - **Accessibility checklist** (Appendix A), checked from XAML: keyboard tab order on the main pages, focus visuals, names on icon-only buttons, contrast, high-contrast theme behaviour, text scaling, RTL mirroring of icons and layout. Runtime behaviour is unverified (§7).
  - **High-DPI:** cover the manifest.
- **Done when:** each of the three areas has its own score and rationale.

### Task 7: Summary, scores, verdict and Strengths

- **Objective:** write report §0, §2 and §3 from the finished issues table.
- **Guidance:** compute each score with §4.3 and print the H/M/L counts. Write the overall verdict. List the critical path in §0 in dependency order. Strengths cite files or commands.
- **Done when:** every score can be recomputed from the counts and the rubric; §0 lists only High IDs with their "Done when".

### Task 8: Structure and action plan

- **Objective:** write report §5 and §6.
- **Guidance:**
  - Keep the changes small:
    - One `Pencil2.App/Mvvm/` kit.
    - `IFileDialogService` in `Pencil2.App/Services`.
    - Application ports for the leaked Infrastructure types, plus an architecture test.
    - An optional `Pencil2.Infrastructure.Windows` split, with its trade-off.
    - Page-scoped DI in `NavigationService`.
  - Every action item has Issues, Prerequisites, Effort and "Done when", and follows the orderings in §6.
- **Done when:** every High appears in exactly one action item, and no item depends on a later bucket.

### Task 9: Code examples and scripted verification

- **Objective:** write report §7, finish the coverage inventory, and validate the whole document.
- **Steps:** write before/after snippets for the top 5 issues, quoting each "before" verbatim with `path:line`. Then run a script that checks:
  - Every cited path exists (from `dotnet/src` or the stated root).
  - Every ID referenced in §0, §2, §6 and §7 exists in §4, and none is duplicated.
  - Every issue has a valid primary Area (1–11).
  - The §2 table has exactly 11 areas, each with a score and H/M/L counts. The counts equal the §4 rows per primary area, and each score matches §4.3 for those counts.
  - Every High has a "Done when".
  - No placeholder text remains (`TBD`, `TODO`, `???`, or an unmarked `...`). Ignore fenced code blocks for this check.
  - The out-of-scope area is not reviewed. Mentions of ClosedXML's transitive packages are allowed only inside the ClosedXML vs ExcelDataReader trade-off or the NuGet-health findings.
  - The body size budget (§6: 400 lines outside fenced code blocks, appendices excluded) is met.
  - The file is CRLF.
  - The mermaid blocks and tables render.
  - Delete any temp files afterwards.
- **Done when:** the script output is clean, and the final message gives the verdict, the 11 scores, the top 5 issues, and a recommendation to commit the plan and both reports.

## 9. Definition of done

- `dotnet/docs/architecture-review-2026-10-18.md` (v1, unchanged content) and `dotnet/docs/architecture-review.md` (v2) both exist.
- v2 has sections 0–7 and Appendices A–B, 11 scored areas that follow the rubric, the build/test/package/publish evidence recorded by this run, the coverage inventory, and the security, observability and accessibility checklists.
- Every issue meets §4.4, and every High has a "Done when".
- No other file was modified.
