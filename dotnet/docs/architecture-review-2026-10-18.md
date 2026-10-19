# Pencil2: Architecture & Standards Review

> Review date: 2026-10-18. Scope: `dotnet/` solution (`Pencil2.sln`, 4 src + 4 test projects).
> Goal: bring the solution up to current .NET 10 / WPF development standards, with fixes a solo developer can carry.
> Method: source read file by file, plus `dotnet list package --vulnerable --include-transitive` and `dotnet list package --outdated` (2026-10-18). The build and the test suite were **not** executed as part of this review.
> Paths are relative to `dotnet/src/` unless they start with `dotnet/` or `tests/`.

---

## 1. Assumptions

**Context taken as given**

| Item | Assumption |
|---|---|
| Product | Pencil2 ("Gestion scolaire"), a Moroccan school-management desktop app: Massar student imports, teachers, absences, grades, stage rules. Arabic-first RTL UI with French secondary. Being migrated from an Electron app. |
| Team | One developer |
| Stage | Pre-release, not deployed yet |
| Data size | About 1,800 students and 90 teachers per school. The synthetic set is 2,000 students × 2 cycles and 100 teachers. A Massar export is one workbook with one sheet per class. |
| Distribution | Per-user install, single instance. Installer tech is undecided (Velopack vs MSIX). |
| Pain points | None reported. This review is a standards gap analysis, not a bug hunt. |

**Scope decisions**

- Nine areas are reviewed (see §2). Packages that are pinned in `dotnet/Directory.Packages.props` but referenced by no project are out of scope, and so is the spatial-index / text-measurement area. These packages appear only once, as a generic CPM-hygiene item (I-31).
- Data access is **hybrid**, not raw ADO.NET only:
  - EF Core 10 (`Pencil2DbContext`, `IDbContextFactory`, runtime migrations) handles the domain model.
  - Raw `Microsoft.Data.Sqlite` handles SQLCipher key and pragma setup, backups (`VACUUM INTO`) and the Electron import upserts.
  - Both are judged against their own documentation.
- `Pencil2.Infrastructure` targets `net10.0-windows` only because `Encryption/DatabaseKeyManager.cs` calls DPAPI (`ProtectedData`). `Pencil2.Domain` and `Pencil2.Application` are `net10.0`, and no WPF or Win32 types appear in them.
- Severity:
  - **High**: data loss or corruption, a crash/leak path, or a security gap that should be fixed before first deployment.
  - **Medium**: a clear standards deviation with real maintenance or reliability cost.
  - **Low**: hygiene or polish.

**Unverified or uncertain**

- **ClosedXML and locked files:** it isn't verified whether `new XLWorkbook(path)` (ClosedXML 0.105.1) can open a workbook that Excel currently has open. ClosedXML's internal `FileShare` mode was not checked. The fix in I-18 sidesteps the question by opening the stream ourselves.
- **DPI awareness:** without an `app.manifest`, WPF on .NET 10 is expected to run *system*-DPI-aware, which means bitmap scaling on secondary monitors with a different DPI. This has not been tested on a mixed-DPI setup.
- **`SingleInstanceService`:** confirmed **not invoked**. `TryAcquire` has no call site (I-22).
- **ExcelDataReader `VisibleState`:** I'm fairly but not fully sure ExcelDataReader 3.9 exposes `IExcelDataReader.VisibleState` for hidden sheets. Check before relying on it (I-20).
- **EF Core service-provider caching:** it isn't verified whether building `DbContextOptions` on every `CreateDbContext()` call (I-38) triggers EF's internal service-provider cache warnings. The model itself is cached per context type.
- **Patch release contents:** the security contents of the 10.0.13 patches (I-31) were not checked.

**Current dependency graph**

```mermaid
graph LR
  App[Pencil2.App<br/>net10.0-windows WPF] --> Application[Pencil2.Application<br/>net10.0]
  App --> Domain[Pencil2.Domain<br/>net10.0]
  App -. direct VM use of adapters .-> Infra[Pencil2.Infrastructure<br/>net10.0-windows]
  Infra --> Application
  Infra --> Domain
  Application --> Domain
```

---

## 2. Summary

The core layers are in good shape: a strict build baseline, a clean `net10.0` Domain/Application, a careful SQLCipher key hierarchy, and verified backups with rollback. The gaps sit in the App layer and in release engineering:

- Eight hand-rolled `ICommand` classes, with `async void` and no error handling.
- ViewModels that leave the UI thread and then touch bound state.
- A DbContext leak caused by resolving disposable transients from the root container.
- Three data-safety gaps: keys.json, no backup before migration, and CSV encoding.

**Verdict: not yet at standard, but close.** Six High issues should be fixed before the first school installs it. Most of them are a few hours each, and the biggest one (I-01/I-09, one MVVM kit) is a mechanical refactor. There is no CI, versioning, manifest or installer yet, so the project can't ship repeatably today.

| # | Area | Score /10 | Rationale |
|---|---|---|---|
| 1 | Solution & project structure | **7** | Strong `Directory.Build.props` / CPM baseline and a clean core, and the vulnerability scan is clean. ViewModels and startup still reach into Infrastructure (I-07), the SDK roll-forward is too loose (I-08), and there's some TFM/CPM hygiene left (I-29–I-31). |
| 2 | Hand-written MVVM | **4** | Navigation contracts are good. But there are 3 base classes, 8 command classes and about 14 hand-written INPC types (I-01, I-09). ViewModels open dialogs (I-10), and several are 500–1,000 lines (I-11). |
| 3 | DI & composition root | **5** | The Generic Host, the fail-closed ports and a testable `ConfigureServices` are all right. Root-resolved disposable transients leak DbContexts (I-02), the host config can switch encryption off (I-12), and there's no bootstrap logger (I-13). |
| 4 | Threading & responsiveness | **5** | `Task.Run` at the VM boundary is understood and documented (Dashboard). It's inconsistent elsewhere: collection updates off the UI thread (I-03), `ConfigureAwait(false)` in ViewModels (I-14), no activation cancellation (I-15), and a blocking exit (I-16). |
| 5 | SQLite / EF Core / SQLCipher | **6** | Pragmas, key-first open, rekey verification and backup validation are all well done. A key-file loss would destroy all data, including backups (I-04), migrations run with no prior backup (I-05), and backups stay on the same disk (I-17). |
| 6 | Excel / CSV import & export | **5** | Text-only reads protect Massar codes, and preflight checks and validators fail closed. But the CSV encoding is broken for ANSI files (I-06), there are no size or lock handling limits (I-18, I-19), the mapping is triplicated (I-20), and the report CSV is injectable (I-21). |
| 7 | Performance & resources | **7** | Paging (25 rows), DataGrid virtualisation that stays intact (bounded `MaxHeight`) and small data volumes all help. The real cost is the DbContext leak (I-02); the rest is minor allocation (I-37, I-40). |
| 8 | Code quality, error handling, security | **6** | Crypto hygiene is good (AES-GCM, `ZeroMemory`, `FixedTimeEquals`), SQL is parameterised and CSV export is hardened. Single-instance isn't enforced (I-22), the audit actor is wrong in one VM (I-23), and the PBKDF2 iteration counts are below OWASP guidance (I-24). |
| 9 | Testing, tooling, deployment, l10n, a11y, DPI | **4** | There are 551 `[Fact]`/`[Theory]` methods, golden parity tests and real-SQLCipher tests. But there's no CI (I-25), no version/manifest/publish/signing (I-26), no Excel fixtures (I-27), and about 880 hard-coded UI strings (I-28). |

---

## 3. Strengths

**Build and solution baseline**
- **`dotnet/Directory.Build.props`:** `Nullable`, `ImplicitUsings`, `TreatWarningsAsErrors`, `AnalysisMode=Recommended`, `EnforceCodeStyleInBuild` and `Deterministic`. This is stricter than most production WPF codebases.
- **`dotnet/Directory.Packages.props`:** Central Package Management with `CentralPackageTransitivePinningEnabled` and documented CVE pins (`SQLitePCLRaw.lib.e_sqlite3`, `System.Security.Cryptography.Xml`). `dotnet list package --vulnerable --include-transitive` reports **no vulnerable packages** in any of the 8 projects.
- **`dotnet/.editorconfig`:** enforced in the build (file-scoped namespaces, braces, CRLF), with the EF `Migrations/` folder correctly marked as generated code.
- **Clean core:** `Pencil2.Domain` and `Pencil2.Application` are `net10.0` with **zero package references**, so the business rules are portable and testable without WPF.
- **Fail-closed ports:** `Services/AppComposition.cs` binds every port that has no adapter yet to `UnavailablePort.Create<T>()`, so unfinished modules fail closed instead of silently no-oping.

**Data and security**
- **`Infrastructure/Encryption/SqliteConnectionFactory.cs`:**
  - The SQLCipher provider is forced in a static constructor, so a transitively restored stock provider can't win.
  - The key goes first, then `journal_mode=WAL; foreign_keys=ON; busy_timeout=5000; synchronous=NORMAL`, then a validation read.
  - `Rekey` validates the old key, clears pools and verifies the new key.
- **`Infrastructure/Encryption/DatabaseKeyManager.cs`:** a random 256-bit DB key wrapped three ways (DPAPI, password and recovery key), with AES-GCM and `CryptographicOperations.ZeroMemory`/`FixedTimeEquals` throughout. `DatabaseKeySource` stores defensive copies and zeroes replaced keys.
- **`Infrastructure/Backup/EncryptedBackupService.cs`:**
  - Backup: WAL checkpoint, `VACUUM INTO`, a SHA-256 manifest and rotation.
  - Restore: validates the hash, the key and `integrity_check`, then takes a safety copy and rolls back if the post-swap validation fails.
- **`Infrastructure/Repositories/EfStudentRepository.cs`, `EfCorrespondenceRepository.cs` and `Data/StageRules/EfStageRuleSetStore.cs`:** each opens a short-lived context per operation through `IDbContextFactory`, which is the EF Core guidance for desktop apps.
- **`Infrastructure/Importer/SqliteImportTarget.cs`:** row values are always parameters (`$p0..$pn`), identifiers go through `Quote()`, and the whole run is one transaction.
- **`Application/Staff/CsvExporter.cs`:** guards against formula injection (`= + - @ \t \r`) and writes a UTF-8 BOM.
- **`TimeProvider`:** registered and used in the backup, session and import-target code.

**MVVM and navigation**
- **`Navigation/Navigation.cs`:**
  - The `IDirtyAware` guard blocks navigation away from unsaved edits.
  - `IPageActivation` is documented with the exact WPF reason it exists: view reuse means `Loaded` doesn't fire for a new ViewModel of the same type.
  - The previous ViewModel is disposed on navigation.
- **`Shell/ShellViewModel.cs`:** unsubscribes `Navigated`, `ToastRaised` and `ActiveYearChanged` in `Dispose`. `ActivatePageAsync` catches and logs.
- **`Dashboard/DashboardViewModel.cs`:** the reference pattern for the rest of the app. It has busy, error and empty states, a `Task.Run` boundary with a comment explaining that Microsoft.Data.Sqlite async runs synchronously, and an `ObservableCollection` refill back on the UI thread.

**Import**
- Every reader converts cell values to text, which protects Massar codes from number coercion. `ImportPipeline` fails closed when the year or cycle context is missing, and when a validator can't reach its data.
- **`Infrastructure/ImportCenter/Readers/XlsReader.cs`:** streams through ExcelDataReader with `FileShare.ReadWrite` and registers `CodePagesEncodingProvider`.

**UX and tests**
- RTL is handled deliberately: `FlowDirection` per region, `MessageBoxOptions.RtlReading`, and RTL code-built dialogs in `Services/Messaging.cs`. `AutomationProperties` appears about 88 times, for example on the `StudentsListView` grid and the pager buttons.
- Large lists are paged (students list: 25 per page), and the ImportCenter DataGrids have bounded `MaxHeight`, so row virtualisation survives the surrounding `ScrollViewer`.
- **Tests:** 551 test methods across 4 projects. They include golden parity fixtures from the Electron engines (`dotnet/fixtures/golden`), a real-SQLCipher provider test, and temp-file / in-memory SQLite integration tests.

---

## 4. Issues found

Sorted by severity, then by area (1–9). "Std" names the standard each issue is judged against.

### High

| ID | Issue | Location (file/class) | Why it matters (Std) | Severity | Suggested fix |
|---|---|---|---|---|---|
| I-01 | Every async command is `async void Execute` with no exception handling and no real cancellation. `AsyncRelayCommand` hard-codes a 5-minute CTS, Students passes `CancellationToken.None`, Grades/StageRules can't cancel at all, and `CanExecute` mixes `CommandManager.RequerySuggested` with manual raising. | `Timetable/ViewModelKit.cs` `AsyncRelayCommand`; `Students/StudentsListViewModel.cs` `AsyncRelayCommand`, `ParameterizedCommand`; `Grades/GradesViewModels.cs` 2× private `RelayCommand`; `StageRules/StageRulesViewModel.cs` `AsyncCommand`; `UnresolvedWorklist/UnresolvedWorklistViewModel.cs` `RelayCommand` | Microsoft async guidance allows `async void` only as an event-handler-style entry point that handles its own exceptions (WPF `ICommand` contract). Today, failures bypass the ViewModel's error state and surface as the generic toast from `DispatcherUnhandledException`. | High | One `Mvvm/AsyncRelayCommand` (plus a `<T>` variant) with try/catch, an `onError` callback, `Cancel()`, `IsRunning` and a single `CanExecuteChanged` strategy. Migrate every ViewModel to it (§7.1). |
| I-02 | Disposable transient `EfAbsenceRepository` creates a `DbContext` in its constructor (the comment says "scoped", but it is registered transient). Page ViewModels are built with `ActivatorUtilities.CreateInstance(rootProvider, ...)`, so the root container tracks each instance until app exit. Every visit to the absence pages leaks a context and its tracked entities, because `Base()` queries with tracking. | `Infrastructure/Repositories/EfAbsenceRepository.cs`; `Infrastructure/Data/ServiceCollectionExtensions.cs`; `Navigation/PageViewModelFactory.cs`; `Navigation/Navigation.cs` `NavigationService` | MS DI guidelines: IDisposable transients resolved from the root are kept until the root is disposed, which is a memory leak. EF Core: a DbContext is a short-lived unit of work. This also threatens the 300 MB memory budget. | High | Create an `IServiceScope` per page in `NavigationService` and dispose it with the page (§7.2). Also switch `EfAbsenceRepository` to context-per-operation like `EfStudentRepository`, using `AsNoTracking` for reads. |
| I-03 | `ObservableCollection` is mutated after `ConfigureAwait(false)` (`Items.Clear()`/`Items.Add` in `RefreshCoreAsync`), so the continuation may run on the thread pool. It works today only because Microsoft.Data.Sqlite async calls complete synchronously. The page isn't registered yet, so the bug is latent. | `UnresolvedWorklist/UnresolvedWorklistViewModel.cs` (`RefreshCoreAsync`, command lambdas, `RelayCommand.Execute`) | WPF threading: `CollectionView` rejects changes from a non-Dispatcher thread (`NotSupportedException`). | High | Use `ConfigureAwait(true)` (or none) everywhere in ViewModels. Adopt the I-01 kit and the I-14 rule. |
| I-04 | `keys.json` (all three wrapped-key slots) is written with `File.WriteAllText` (no temp file, no atomic replace, no flush) and is **not** copied with backups. A crash during password change or recovery-key rotation, or a lost or corrupt file, makes the database **and every backup** unreadable, because the recovery key unwraps the DB key stored in this file. | `Infrastructure/Encryption/DatabaseKeyManager.cs` `Save`; `Infrastructure/Backup/EncryptedBackupService.cs` `CreateBackupAsync` | .NET file IO guidance: `File.Replace`/`File.Move` for atomic replacement, and `FileOptions.WriteThrough`/`Flush(true)` for durability. This is a data-integrity risk with a total-loss outcome. | High | Write to `keys.json.tmp`, flush to disk, then `File.Replace` (which keeps a `.bak`). Copy `keys.json` next to each backup (it holds only wrapped keys) and rotate it with the backup (§7.3). |
| I-05 | EF migrations run at every startup with **no backup first**. Today there is a single baseline migration, but the first schema change shipped to schools will run unguarded on real data. | `Startup/StartupCoordinator.cs` `MigrateAsync`; `App.xaml.cs` `StartSessionAsync`; `Startup/StartupCoordinator.cs` `FirstRunSetupService` | EF Core migrations docs warn about applying migrations at runtime. For a desktop SQLite app runtime migration is the pragmatic choice, but it needs a restore point. | High | When `GetPendingMigrationsAsync()` returns anything and the DB already has applied migrations, call `IBackupService.CreateBackupAsync` before `MigrateAsync`, and abort startup if the backup fails (§7.4). |
| I-06 | The CSV encoding fallback never fires. `Encoding.UTF8` replaces invalid bytes with U+FFFD instead of throwing, and on .NET `Encoding.Default` is UTF-8 anyway. A Windows-1256 CSV (Excel "CSV (comma delimited)" on Arabic Windows) is imported with silently corrupted names. The bare `catch` also swallows IO errors and re-reads the same file. | `Infrastructure/ImportCenter/Readers/CsvReader.cs` `ParseCsvFileAsync` | .NET encoding docs: on .NET Core, `Encoding.Default` always returns UTF-8, and the default decoder fallback is replacement, not exception. Silent data corruption violates the fail-closed import design. | High | Decode with `new UTF8Encoding(false, throwOnInvalidBytes: true)` and fall back to code page 1256 on `DecoderFallbackException`. Register `CodePagesEncodingProvider` once at startup and remove the bare `catch` (§7.5). |

### Medium

| ID | Issue | Location (file/class) | Why it matters (Std) | Severity | Suggested fix |
|---|---|---|---|---|---|
| I-07 | The App layer depends on Infrastructure concretes outside the composition root. `UnresolvedWorklistViewModel` takes `Infrastructure.Importer.LookupResolve.UnresolvedWorklistService`, `App.xaml.cs` resolves `EfUserCredentialStore.TouchLastLoginAsync`, and `StartupCoordinator` uses `Pencil2DbContext`, `LookupSeeder` and `RuleProvisioner` directly. | `UnresolvedWorklist/UnresolvedWorklistViewModel.cs`; `App.xaml.cs`; `Startup/StartupCoordinator.cs` | .NET architecture guidance (dependency inversion): the UI depends on Application ports and only the composition root knows adapters. As it stands, adapters can't be swapped or faked in ViewModel tests. | Medium | Add ports to Application: `IUnresolvedWorklist`; `TouchLastLoginAsync` on `IUserCredentialStore`, called from `LoginService`; and an `IDatabaseInitializer` implemented in Infrastructure. Allow `Pencil2.Infrastructure` usings only in `Services/AppHostFactory.cs`, `Services/AppComposition.cs` and `App.xaml.cs`, enforced by a reflection test in `tests/Pencil2.App.Tests`. |
| I-08 | `global.json` uses `"rollForward": "latestMajor"` together with `LangVersion=latest` and `TreatWarningsAsErrors`. Any machine with a newer major SDK builds with a new compiler and new analyzers, so builds can break or change without a code change. | `dotnet/global.json`; `dotnet/Directory.Build.props` | global.json docs; it also undercuts the stated `Deterministic` intent of the props. | Medium | Use `"rollForward": "latestFeature"` (or `latestPatch`) on SDK 10.0.x. Raise the SDK deliberately. |
| I-09 | MVVM plumbing is duplicated:<br>• Three base classes: `Timetable.ObservableObject`, `Shell.ViewModelBase`, `Students.ViewModelBase`.<br>• About 14 ViewModels hand-implement `INotifyPropertyChanged`.<br>• Eight `ICommand` classes.<br>• Public name collisions: two `RelayCommand`s, two `AsyncRelayCommand`s and two `ViewModelBase`s.<br>• `Dashboard` and `ImportCenter` import the *Timetable* namespace to get their base class.<br>• `IUserPrompts` and `IActorProvider` are declared inside `StudentsListViewModel.cs`. | `Timetable/ViewModelKit.cs`; `Shell/ShellViewModel.cs`; `Students/StudentsListViewModel.cs`; `Absences/*`, `Correspondence/*`, `Grades/*`, `Staff/*`, `StudentProfile/*`, `StageRules/*`, `Teachers/*`, `UnresolvedWorklist/*` | .NET design guidelines: avoid identical type names in namespaces used together, and keep one implementation per concept. Every fix to command or notification behaviour currently has to be made in up to 8 places. | Medium | Create `Pencil2.App/Mvvm/` with `ObservableObject` (`SetProperty`, `OnPropertyChanged`), `RelayCommand`/`RelayCommand<T>` and `AsyncRelayCommand`/`AsyncRelayCommand<T>`. Move `IUserPrompts` and `IActorProvider` to `Services/`. Migrate one feature folder at a time, then delete the old kits. |
| I-10 | `ImportCenterViewModel` constructs `OpenFileDialog` and `SaveFileDialog` itself and writes the report file synchronously on the UI thread. | `ImportCenter/ImportCenterViewModel.cs` `PickFile`, `ExportReport` | MVVM separation: no UI types in ViewModels. As written, the logic can't be unit-tested without real dialogs. | Medium | Add `IFileDialogService` (`PickOpenFile(filter)`, `PickSaveFile(name, filter)`) with a `WpfFileDialogService` in `Services/`, and inject it. |
| I-11 | Oversized ViewModels: `StageRulesViewModel` (~1,044 lines), `StudentsListViewModel` (~802, which also hosts shared infrastructure types), `ImportCenterViewModel` (~694) and `ShellViewModel` (~498, which also hosts a base class and a command). | `StageRules/StageRulesViewModel.cs`; `Students/StudentsListViewModel.cs`; `ImportCenter/ImportCenterViewModel.cs`; `Shell/ShellViewModel.cs` | Single-responsibility principle / class-size guidance. These are the files most likely to regress. | Medium | Extract child ViewModels per panel: StageRules (rules grid / edit / history), ImportCenter (cards / preview / departed-students / history), StudentsList (filters / pager). Do it once the I-09 kit exists. |
| I-12 | Host configuration can override security settings:<br>• `Host.CreateDefaultBuilder(args)` sets the content root to the **current working directory**, so `appsettings.json` resolves relative to how the app was launched.<br>• `appsettings.json` is added a second time with `reloadOnChange`.<br>• Command-line args and environment variables can set `DbPath` and `Encryption:Enabled=false`, the dev-only switch, in a production build. | `Services/AppHostFactory.cs` `Create`, `Pencil2Options.FromConfiguration` | Generic Host docs (default builder sources and content root); secure-by-default configuration. | Medium | Use `Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory })`, don't feed raw `args` into configuration, and honour `Encryption:Enabled=false` only under `#if DEBUG`. |
| I-13 | Startup failures before the host is built aren't logged to file. `Log.Fatal` in `OnStartup` runs against Serilog's default silent logger when `AppHostFactory.Create` throws, and the global handlers are attached only after the host is built. | `App.xaml.cs` `OnStartup`; `Services/AppHostFactory.cs` `AttachGlobalHandlers` | Serilog.Extensions.Hosting two-stage initialisation (`CreateBootstrapLogger`). Field diagnostics matter a lot for a solo developer. | Medium | Create a bootstrap file logger as the first line of `OnStartup`, then attach `AppDomain` and `TaskScheduler` handlers before building the host. Leave the Dispatcher handler where it is, since it needs `IMessageService`. |
| I-14 | ViewModels leave the UI thread and then update state. After `await Task.Run(...).ConfigureAwait(false)` they assign properties, raise `PropertyChanged` and call `RebuildOptions()`. Most of these hit `UnavailablePort` today, so the bug is latent. | `Staff/StaffViewModel.cs`; `Teachers/TeachersViewModel.cs`, `TeacherDetailViewModel.cs`, `TeacherEditorViewModel.cs`; `StudentProfile/StudentProfileViewModel.cs` | WPF threading model. WPF marshals scalar `PropertyChanged`, but not collection changes or command requery, and ViewModel fields race. `ConfigureAwait(false)` is library guidance, not UI guidance. | Medium | Rule: ViewModels use `ConfigureAwait(true)` (or none). `Task.Run` wraps only the synchronous data call, as in `DashboardViewModel`, and the continuation stays on the UI thread. |
| I-15 | Page activation can't be cancelled:<br>• `ShellViewModel.ActivatePageAsync` calls `page.ActivateAsync()` without a token, so the `OperationCanceledException` branch is dead code.<br>• Rapid navigation leaves earlier loads running against disposed pages.<br>• `ImportCenterViewModel` starts `_ = RefreshStateAsync()` in its constructor instead of implementing `IPageActivation`, contrary to the contract in `Navigation.cs`. | `Shell/ShellViewModel.cs` `OnNavigated`/`ActivatePageAsync`; `ImportCenter/ImportCenterViewModel.cs` constructor | Cooperative cancellation guidance (pass and observe tokens), and the project's own `IPageActivation` contract. | Medium | `NavigationService` owns a `CancellationTokenSource` per page, cancels it before disposing the page and its scope (I-02), and passes it to `ActivateAsync`. Move the ImportCenter load into `ActivateAsync`. |
| I-16 | `OnExit` blocks the UI thread on `Task.Run(() => backup.CreateBackupAsync()).GetAwaiter().GetResult()` (checkpoint, `VACUUM INTO` and SHA-256) and on `_host.StopAsync()`. The user gets no feedback. Windows logoff can kill the process mid-backup, and backups are taken *only* at exit. | `App.xaml.cs` `OnExit`, `BackupOnExit` | Async guidance (avoid sync-over-async, especially on the UI thread). | Medium | Run the backup from `ShellWindow.Closing` (cancel the close, await the backup with a busy overlay, then close). Keep `OnExit` to a bounded host stop. Skip and log on `SessionEnding`. Optionally add a daily backup at login (§7.4). |
| I-17 | Backups live only in `%LOCALAPPDATA%\Pencil2\backups`, on the same disk and Windows profile as the live DB, with no export to removable or network media. `VACUUM INTO` writes straight to the final file name, so a killed backup leaves an orphan `.db` (it's ignored, because there's no manifest, but never cleaned up). | `Infrastructure/Backup/EncryptedBackupService.cs`; `Services/AppHostFactory.cs` `Pencil2Options` | Backup practice: at least one copy off the machine. School PCs are often reimaged. | Medium | Add an "export backup to…" action that copies the `.db`, its manifest and `keys.json` (I-04). `VACUUM INTO` a `.tmp` name and rename after hashing. Clean up orphans in `Rotate()`. |
| I-18 | `XlsxReader` problems:<br>• It loads the whole workbook by path (`new XLWorkbook(path)`), so locked-file behaviour is unverified.<br>• It walks the full `RangeUsed()` rectangle cell by cell with `worksheet.Cell(r, c)`.<br>• It has no file-size, row-count or zip-entry limits. A stray value at a far cell or a crafted package inflates memory and time. | `Infrastructure/ImportCenter/Readers/XlsxReader.cs` `ReadCore` | OWASP file-upload / zip-bomb guidance. For iteration, ClosedXML's `RowsUsed()`/`CellsUsed()` avoid touching empty cells. | Medium | Open the file with `FileShare.ReadWrite` and pass the stream to `XLWorkbook`. Cap the file size (e.g. 25 MB) and sum the declared uncompressed entry sizes with BCL `System.IO.Compression.ZipArchive` before loading. Iterate `RowsUsed()` with `CellsUsed()`, padding gaps so header offsets stay intact, and cap rows per sheet. Trade-off: ExcelDataReader also reads `.xlsx` and streams with lower memory, but ClosedXML's typed `DataType`/`GetFormattedString` handling is what keeps Massar dates and numbers right today. Keep ClosedXML at Massar sizes and switch only if the limits are hit. |
| I-19 | `ImportPipeline` turns every reader exception into `FileReadError` with the raw `ex.Message`, so "file open in Excel", "corrupt file" and "file too large" look the same, and the user sees technical English text. | `Application/ImportCenter/ImportPipeline.cs` (reader `catch (Exception ex)`); `Application/ImportCenter/ImportErrorCodes.cs` | Actionable error reporting. Exception classification follows the documented types: `IOException` HResult 32/33 means a sharing or lock violation; `InvalidDataException` and `XmlException` mean a corrupt package. | Medium | Add `FileLocked`, `FileCorrupt` and `FileTooLarge` codes with localized messages ("close the file in Excel and retry"). Log the exception; don't show `ex.Message`. |
| I-20 | The three readers duplicate about 60 lines of row mapping and `MapCanonicalKeys` (including no-op lines such as `values["code"] = c;`). Behaviour has already drifted: `XlsxReader` skips hidden sheets and `XlsReader` doesn't, and `XlsReader` formats numbers via `object.ToString()`, which is culture-dependent. `CodePagesEncodingProvider` is registered only in `XlsReader`'s static constructor. | `Infrastructure/ImportCenter/Readers/XlsxReader.cs`, `XlsReader.cs`, `CsvReader.cs` | DRY; CA1305 intent (culture-explicit formatting). | Medium | Add one `ImportRowMapper` in `Application/ImportCenter` (next to `MassarTemplateMatcher`) that takes raw rows plus the sheet name. Readers then only produce `IReadOnlyList<string?>` rows. Use `Convert.ToString(val, CultureInfo.InvariantCulture)`, skip hidden `.xls` sheets (check `VisibleState`, see §1), and register code pages once at startup. |
| I-21 | `ExportReport` builds the reject-report CSV by hand. It has no formula-injection guard, even though `Detail` can carry cell text from the imported file. It also uses `File.WriteAllText` on the UI thread without `IOException` handling, and `DateTime.Now` instead of `TimeProvider`. | `ImportCenter/ImportCenterViewModel.cs` `ExportReport` | OWASP CSV-injection guidance. `CsvExporter` already implements it. | Medium | Build the file with `CsvExporter.BuildFile` and write it with `File.WriteAllBytesAsync` inside try/catch, via `IFileDialogService` (I-10). Take the time from the injected `TimeProvider`. |
| I-22 | Single instance isn't enforced. `SingleInstanceService` is registered, but `TryAcquire` is never called. Once enabled, the `Global\Pencil2_SingleInstance_v1` name would block *other Windows users* on the same PC, even though data is per-user. Two instances today means competing exit backups and a locked Serilog file (`shared: false`). | `Services/SingleInstanceService.cs`; `Services/AppHostFactory.cs`; `App.xaml.cs` | Named-mutex scoping (`Global\` = all sessions, `Local\` = this session). The plan requires a single instance. | Medium | Call `TryAcquire` first in `OnStartup` (before the host is built) with a `Local\` name, then exit or activate the existing window when it isn't the first instance. Dispose the service in `OnExit`. |
| I-23 | Accept/Reject pass `Environment.UserName` (the Windows account) as the actor instead of the logged-in Pencil2 user. Audit rows would name the wrong person. Status texts are hard-coded English. | `UnresolvedWorklist/UnresolvedWorklistViewModel.cs` `AcceptAsync`, `RejectAsync` | Audit integrity. Every other write path uses `IActorProvider`/`ICurrentUser`. | Medium | Inject `IActorProvider` and pass `Current.UserId`. Move the texts to resx. |
| I-24 | PBKDF2-HMAC-SHA256 iteration counts are below current OWASP guidance (600,000): 210,000 for login hashes and 310,000 for the key-file password slot. This matters more once `keys.json` is copied to external backups (I-04, I-17), because the password slot becomes an offline target. | `Infrastructure/Auth/PasswordHasher.cs`; `Infrastructure/Encryption/EncryptionOptions.cs` | OWASP Password Storage Cheat Sheet. CA5387 only flags counts below 100k, so analyzers won't catch this. | Medium | Raise both to ≥ 600,000. `PasswordHasher` already re-hashes on login when the iteration count differs. The key slot can be re-wrapped on the next successful password unlock. Measure the unlock time on the oldest target PC first. |
| I-25 | There's no CI. `build.ps1` is the documented "CI entry point", but nothing runs it, and the `ContinuousIntegrationBuild` condition in the props targets a GitHub Actions setup that doesn't exist. | `dotnet/build.ps1`; `dotnet/Directory.Build.props`; repo root (no `.github/`) | Standard practice: every push builds with `-warnaserror` and runs the tests. | Medium | Add `.github/workflows/build.yml` on `windows-latest`: `actions/setup-dotnet` reading `global.json`, then `pwsh dotnet/build.ps1`, then upload test results. That's about 20 lines. |
| I-26 | No release engineering:<br>• No `Version`/`FileVersion`/`InformationalVersion`, so the backup manifest's `AppVersion` is always the default assembly version.<br>• No `app.manifest`: no `PerMonitorV2` DPI awareness, no `supportedOS` entries.<br>• No icon.<br>• No publish profile: RID, self-contained and ReadyToRun aren't set.<br>• No signing.<br>• No installer decision yet. | `Pencil2.App/Pencil2.App.csproj`; `dotnet/Directory.Build.props` | .NET deployment docs and WPF high-DPI guidance. Backups can't be tied to an app version. | Medium | Set `Version` in `Directory.Build.props` (from CI). Add `app.manifest` with `<dpiAwareness>PerMonitorV2</dpiAwareness>` plus `ApplicationIcon`. Add a `win-x64` self-contained publish profile with `PublishReadyToRun=true`, and do **not** enable trimming (WPF and EF Core aren't trim-safe). Test single-file with `IncludeNativeLibrariesForSelfExtract` because of the native SQLCipher library. Installer trade-off: **Velopack** (a new NuGet package, justified because it supplies both installer and delta updates, needs no certificate trust store and installs per user) vs **MSIX** (a clean OS-managed install, but it needs a trusted signing certificate, and to my knowledge it redirects and **deletes AppData on uninstall**, which would remove the DB; verify before choosing). For a solo developer, Velopack plus an Authenticode-signed binary is the lighter path, as the spike note in `SingleInstanceService.cs` also concludes. |
| I-27 | There are no Excel fixture files. XLSX test data is generated by ClosedXML itself (round-trip bias), and there are no `.xls` files, no ANSI or UTF-8-BOM CSVs, and no real Massar layouts. | `tests/Pencil2.Infrastructure.Tests/ImportCenter/ReadersTests.cs`; `dotnet/fixtures/` | Test against representative inputs. I-06, I-18 and I-20 would all have been caught by fixtures. | Medium | Add `dotnet/fixtures/excel/` with anonymised real Massar `.xlsx`/`.xls` exports, a hidden sheet, a merged header, a far stray cell, a Windows-1256 CSV, a UTF-8-BOM CSV and a truncated/corrupt zip. Add one reader test per fixture. |
| I-28 | About 880 hard-coded Arabic literals in the App layer (254 in `.cs`, 627 in `.xaml`), compared with 166 resx entries. `Strings.fr.resx` exists, but nothing switches culture, and English literals appear in `UnresolvedWorklist`. | `Dashboard/DashboardViewModel.cs`, `App.xaml.cs`, `Startup/LoginWindow.xaml.cs`, `ImportCenter/ImportCenterViewModel.cs`, most `*.xaml` | .NET localisation guidance. The French scope can't be delivered as things stand. | Medium | Decide explicitly. **Arabic-only UI:** keep literals in XAML, but move ViewModel and code-behind messages to resx so they're consistent and testable. **ar/fr UI:** move everything to resx via `ILocalizer` and a `{loc:Str Key}` markup extension. Start with ViewModels either way. |

### Low

| ID | Issue | Location (file/class) | Why it matters (Std) | Severity | Suggested fix |
|---|---|---|---|---|---|
| I-29 | All 4 test projects target `net10.0-windows`, even `Domain.Tests` and `Application.Tests`, whose subjects are `net10.0`. | `tests/*/*.csproj` | Keeps the core verifiably platform-neutral, and lets those tests run on cheaper Linux CI runners. | Low | Set `net10.0` for Domain.Tests and Application.Tests. |
| I-30 | Infrastructure is `net10.0-windows` only for DPAPI, which makes the whole data layer Windows-only. | `Pencil2.Infrastructure/Pencil2.Infrastructure.csproj`; `Encryption/DatabaseKeyManager.cs` | CA1416 platform-compatibility model. | Low | **Keep it as is for now.** The app is Windows-only by design. Option A: target `net10.0` and mark the DPAPI methods `[SupportedOSPlatform("windows")]`, so CA1416 guards callers. Option B: a small `Pencil2.Infrastructure.Windows` project for DPAPI. Each buys portability at the cost of one more seam; neither is worth it before release. |
| I-31 | CPM hygiene: two central `PackageVersion` entries are referenced by no project, and patch updates are available (`Microsoft.Extensions.Hosting`, both EF Core packages and `ProtectedData` 10.0.12 → 10.0.13; `Microsoft.NET.Test.Sdk` 18.10.1 → 18.11.0; `xunit.runner.visualstudio` 4.0.0 → 4.0.1). The vulnerability scan is clean. | `dotnet/Directory.Packages.props` | CPM hygiene: the props file should describe what actually ships. | Low | Remove unreferenced pins (re-add them when they're adopted). Apply the patch updates in one commit and let CI confirm. |
| I-32 | Page DataTemplates are built in code-behind with `FrameworkElementFactory`, which Microsoft documents as a deprecated way to create templates. | `Shell/ShellWindow.xaml.cs` `RegisterPageTemplates` | WPF docs (`FrameworkElementFactory` remarks). | Low | Move them to a `Shell/PageTemplates.xaml` ResourceDictionary with 25 `<DataTemplate DataType=...>` entries, or keep the code and accept it consciously. A unit test can check that it stays in sync with `PageRegistrations.All`. |
| I-33 | `DashboardViewModel`:<br>• 11 manual backing fields.<br>• Bar heights in device pixels (`MaxBarHeight = 142`) are computed in the ViewModel, coupled to the XAML.<br>• `ErrorMessage = ex.Message` shows raw exception text. | `Dashboard/DashboardViewModel.cs` | C# 14 `field` keyword; MVVM (view geometry belongs in the view). | Low | Use `get => field; private set => SetProperty(ref field, value);`. Expose ratios (0–1) and let a converter scale them. Map exceptions to a localized message. |
| I-34 | Code-behind `async void` handlers without try/catch: `ShellWindow` selection handlers (errors from `SwitchCycleAsync`/`SwitchSchoolYearAsync` go to the global handler) and `StudentCardDialog.OnDataContextChanged`. Login, unlock and setup windows have no ViewModel. `LoginWindow` is thin and well-guarded, so this is acceptable. | `Shell/ShellWindow.xaml.cs`; `Students/Views/StudentCardDialog.xaml.cs`; `Startup/LoginWindow.xaml.cs` | Async event-handler guidance (handle exceptions locally). | Low | Wrap them in try/catch with a toast, or bind `SelectedItem` to the ViewModel and run the switch through an `AsyncRelayCommand`. |
| I-35 | `ShellViewModel` is built with `new` in `App.xaml.cs`, outside DI. `PageViewModelFactory` finds a constructor parameter by the magic name `"cycleCode"` using reflection. | `App.xaml.cs`; `Navigation/PageViewModelFactory.cs` | DI guidance (the container builds object graphs). Magic strings break silently when a parameter is renamed. | Low | Register `ShellViewModel` as a singleton and resolve it. Replace the `cycleCode` parameter with an `IActiveCycle` service (or `ICycleProvider`) resolved normally. |
| I-36 | Data ports are a mix of sync and async. `IAbsenceRepository` and the Teacher/Staff ports are synchronous (`SaveChanges`, `BeginTransaction`, `ToList`) and wrapped in `Task.Run` by ViewModels, while `IStudentRepository` is async. `EfAbsenceRepository` loads a whole year and filters by section in memory. | `Infrastructure/Repositories/EfAbsenceRepository.cs`; `Application/Absences/*` | Microsoft.Data.Sqlite docs (async runs synchronously); consistency. | Low | Pick one convention. **Recommended:** async ports everywhere (the EF overhead is negligible at this size), with one `Task.Run` at the ViewModel boundary as in Dashboard. Alternative: keep sync ports and document that ViewModels must `Task.Run`. Push the section filter into SQL. |
| I-37 | `SqliteImportTarget.WriteBatchAsync` creates a new `DbCommand` with fresh parameters for every row. | `Infrastructure/Importer/SqliteImportTarget.cs` | Microsoft.Data.Sqlite bulk-insert guidance: reuse one command inside the transaction and update parameter values. | Low | Create the command once per table (and call `Prepare()`), then set `Parameters[i].Value` per row. The importer is a one-off, so this is only worth doing if it becomes slow. |
| I-38 | `SqlitePragmaInterceptor` runs the key, 5 pragmas and a validation query on **every** connection open, including pooled ones. `Pencil2DbContextFactory.CreateDbContext` rebuilds `DbContextOptions` and a new interceptor on every call. | `Infrastructure/Data/Pencil2DbContextFactory.cs` | EF Core performance guidance (reuse options); unnecessary round-trips. | Low | Build the `DbContextOptions` once in the factory constructor. Measure before changing pragma behaviour: the key must stay on every physical open, and the persistent `journal_mode` doesn't need repeating. |
| I-39 | Restore forces `GC.Collect()` and `GC.WaitForPendingFinalizers()` to release file handles. | `Infrastructure/Backup/EncryptedBackupService.cs` `RestoreBackupAsync` | .NET GC guidance (avoid induced collections). It signals undisposed connections somewhere. | Low | Keep it as a safety net, but find the undisposed `SqliteConnection` (I-02 is a likely source) and add a test that restores without the GC calls. |
| I-40 | `CsvReader` splits the whole file into lines just to read the first one, and uses LINQ `Any` per row and per cell. `XlsxReader` and `XlsReader` also use `row.Any(...)` per row. | `Infrastructure/ImportCenter/Readers/CsvReader.cs`, `XlsxReader.cs`, `XlsReader.cs` | Allocation hygiene in import loops. It doesn't matter at Massar sizes. | Low | Use `text.AsSpan()` with `IndexOfAny('\r', '\n')` for the first line, and a `for` loop for blank-row checks. Use collection expressions (`["\r\n", "\r", "\n"]`). Do this inside the I-20 refactor, not separately. |
| I-41 | `DispatcherUnhandledException` always sets `Handled = true` and logs at `Fatal`, so the app keeps running after any unexpected UI exception, whatever state it's in. | `Services/AppHostFactory.cs` `AttachGlobalHandlers` | WPF exception guidance: mark as handled only what you can recover from. Log-level semantics. | Low | Log as `Error`. On exceptions you can't recover from (`SqliteException` with a corrupt error code, `OutOfMemoryException`), offer "restart" and shut down cleanly. |
| I-42 | `DatabaseKeySource` locks on a plain `object`. Its `Key` getter returns the live buffer, which is zeroed in place when re-provisioned while a caller (the EF interceptor) may still hold it. The hex `PRAGMA key` string can't be zeroed, which is inherent to SQLCipher. | `Infrastructure/Encryption/DatabaseKeySource.cs`; `Encryption/SqliteConnectionFactory.cs` `KeyPragma` | .NET 9+ `System.Threading.Lock`; key-lifetime hygiene. | Low | `private readonly Lock _sync = new();`. Document that re-provisioning only happens while no connections are open (or hand out copies). Accept the PRAGMA-string limitation in a code comment. |

---

## 5. Recommended solution structure

The project split stays the same. Only the parts below change.

```text
dotnet/
├─ .github/workflows/build.yml          NEW  CI: build -warnaserror + tests on windows-latest (I-25)
├─ global.json                          CHG  rollForward latestFeature (I-08)
├─ Directory.Build.props                CHG  Version/FileVersion from CI (I-26)
├─ Directory.Packages.props             CHG  drop unreferenced pins, patch bumps (I-31)
├─ fixtures/excel/                      NEW  real Massar .xlsx/.xls, ANSI/BOM CSVs, corrupt zip (I-27)
├─ src/
│  ├─ Pencil2.App/
│  │  ├─ app.manifest                   NEW  PerMonitorV2, supportedOS (I-26)
│  │  ├─ Mvvm/                          NEW  the only MVVM kit (I-01, I-09)
│  │  │  ├─ ObservableObject.cs
│  │  │  ├─ RelayCommand.cs             (RelayCommand + RelayCommand<T>)
│  │  │  └─ AsyncRelayCommand.cs        (AsyncRelayCommand + AsyncRelayCommand<T>)
│  │  ├─ Services/
│  │  │  ├─ FileDialogService.cs        NEW  IFileDialogService + WpfFileDialogService (I-10)
│  │  │  └─ UserPrompts.cs              MOVED IUserPrompts, IActorProvider out of StudentsListViewModel.cs
│  │  ├─ Navigation/NavigationService   CHG  page IServiceScope + CancellationTokenSource (I-02, I-15)
│  │  ├─ Shell/PageTemplates.xaml       NEW  optional, replaces FrameworkElementFactory (I-32)
│  │  └─ Timetable/ViewModelKit.cs      DEL  after migration (base classes in Shell/, Students/ removed too)
│  ├─ Pencil2.Application/
│  │  ├─ ImportCenter/ImportRowMapper.cs     NEW  shared row mapping for all readers (I-20)
│  │  ├─ ImportCenter/ImportLimits.cs        NEW  size/row/zip caps (I-18)
│  │  ├─ ImportCenter/IUnresolvedWorklist.cs NEW  port for the worklist VM (I-07)
│  │  └─ Startup/IDatabaseInitializer.cs     NEW  migrate + seed + backup-before-migrate (I-05, I-07)
│  └─ Pencil2.Infrastructure/            (unchanged layout; optional DPAPI split only if needed, see I-30)
└─ tests/
   ├─ Pencil2.Domain.Tests              CHG  net10.0 (I-29)
   ├─ Pencil2.Application.Tests         CHG  net10.0 (I-29)
   └─ Pencil2.App.Tests/Architecture/   NEW  "ViewModels must not depend on Pencil2.Infrastructure" (I-07)
```

Target dependency rule (App → Infrastructure only through the composition root):

```mermaid
graph LR
  subgraph App[Pencil2.App]
    VMs[ViewModels / Views]
    Root[Composition root<br/>AppHostFactory · AppComposition · App.xaml.cs]
  end
  VMs --> Application[Pencil2.Application<br/>ports + services]
  VMs --> Domain[Pencil2.Domain]
  Root --> Infra[Pencil2.Infrastructure<br/>adapters]
  Root --> Application
  Infra --> Application
  Infra --> Domain
  Application --> Domain
```

---

## 6. Prioritised action plan

### Quick wins (each under 1 day)

| # | Action | Issues |
|---|---|---|
| Q1 | Atomic `keys.json` write (temp file, flush, `File.Replace`). Copy `keys.json` with each backup and rotate it with the backup. | I-04 |
| Q2 | `CsvReader`: strict UTF-8 with a 1256 fallback, no bare `catch`. Register `CodePagesEncodingProvider` once at startup. | I-06, I-20 (part) |
| Q3 | `UnresolvedWorklistViewModel`: `ConfigureAwait(true)` and `IActorProvider` instead of `Environment.UserName`. | I-03, I-23 |
| Q4 | `ExportReport`: use `CsvExporter.BuildFile` and an async write with `IOException` handling. | I-21 |
| Q5 | `global.json` `latestFeature`; remove unreferenced central pins; apply the patch updates. | I-08, I-31 |
| Q6 | Call `SingleInstanceService.TryAcquire` first in `OnStartup` with a `Local\` mutex name. | I-22 |
| Q7 | Bootstrap Serilog logger; attach the `AppDomain`/`TaskScheduler` handlers before the host is built; log handled UI exceptions as `Error`. | I-13, I-41 |
| Q8 | Host settings: `ContentRootPath = AppContext.BaseDirectory`, no raw args in configuration, `Encryption:Enabled=false` honoured only in DEBUG. | I-12 |
| Q9 | Add `.github/workflows/build.yml` running `build.ps1`. | I-25 |
| Q10 | `net10.0` for Domain.Tests and Application.Tests; `System.Threading.Lock` in `DatabaseKeySource`. | I-29, I-42 |
| Q11 | Raise the PBKDF2 iterations to ≥ 600k after timing them on the oldest target PC. | I-24 |

### Short-term (1–2 weeks)

| # | Action | Issues |
|---|---|---|
| S1 | Create `Pencil2.App/Mvvm/` and migrate every ViewModel folder to it, one commit per folder. Delete the old kits. Apply the "no `ConfigureAwait(false)` in ViewModels" rule as you go. | I-01, I-09, I-14, I-33 |
| S2 | Page-scoped DI and cancellation in `NavigationService`. Move ImportCenter loading into `IPageActivation`. Make `EfAbsenceRepository` context-per-operation. | I-02, I-15, I-36 (part) |
| S3 | Backup before migrations, and a non-blocking exit backup driven from `ShellWindow.Closing`. | I-05, I-16 |
| S4 | Import hardening: stream open with `FileShare.ReadWrite`, size/zip/row limits, `RowsUsed`/`CellsUsed`, `FileLocked`/`FileCorrupt`/`FileTooLarge` codes, shared `ImportRowMapper`, consistent hidden-sheet handling. | I-18, I-19, I-20, I-40 |
| S5 | Excel/CSV fixture set plus one reader test per fixture, written *before* S4 so the refactor is protected. | I-27 |
| S6 | `IFileDialogService`; move the leaked Infrastructure types behind Application ports; add the architecture test. | I-07, I-10 |
| S7 | `app.manifest` (PerMonitorV2), icon, `Version` from CI, a `win-x64` self-contained ReadyToRun publish profile (no trimming). | I-26 (part) |
| S8 | `ShellViewModel` resolved from DI; replace the `cycleCode` reflection; error handling in the code-behind handlers. | I-34, I-35 |

### Long-term

| # | Action | Issues |
|---|---|---|
| L1 | Split the oversized ViewModels into child ViewModels, starting with `StageRulesViewModel`. | I-11 |
| L2 | Localisation decision (Arabic-only vs ar/fr). Move ViewModel and code-behind strings to resx first, then XAML if French is confirmed. | I-28 |
| L3 | Installer and updates: settle Velopack vs MSIX (check MSIX AppData behaviour), Authenticode signing, update channel, uninstall/data-retention test. | I-26 (part) |
| L4 | External backup export (USB or network share) and a periodic in-session backup. | I-17 |
| L5 | Unify data ports on one sync/async convention; push in-memory filters into SQL. | I-36 |
| L6 | Performance polish once measured: cached `DbContextOptions`, pragma minimisation, reused import commands, remove the GC calls in restore. | I-37, I-38, I-39 |
| L7 | Revisit the Infrastructure TFM split only if a non-Windows host (CLI tool, Linux CI for Infrastructure tests) becomes a goal. | I-30 |
| L8 | `PageTemplates.xaml` in place of `FrameworkElementFactory`. | I-32 |

---

## 7. Code examples (top 5 issues)

### 7.1 I-01 / I-03: one async command, and staying on the UI thread

**Before** (`Timetable/ViewModelKit.cs`):

```csharp
public async void Execute(object? parameter)
{
    if (!CanExecute(parameter))
    {
        return;
    }

    try
    {
        _running = true;
        CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        await _execute(cts.Token).ConfigureAwait(true);
    }
    finally
    {
        _running = false;
        CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}
```

**Before** (`UnresolvedWorklist/UnresolvedWorklistViewModel.cs`):

```csharp
IReadOnlyList<UnresolvedWorklistItem> pending = await _service.PendingAsync(200).ConfigureAwait(false);
Items.Clear();
```

**After** (`Mvvm/AsyncRelayCommand.cs`, the only async command in the app):

```csharp
using System.Windows.Input;

namespace Pencil2.App.Mvvm;

/// <summary>Guarded, cancellable async command. The single audited async-void entry point.</summary>
public sealed class AsyncRelayCommand(
    Func<CancellationToken, Task> execute,
    Func<bool>? canExecute = null,
    Action<Exception>? onError = null) : ICommand
{
    private CancellationTokenSource? _cts;

    public event EventHandler? CanExecuteChanged;

    public bool IsRunning
    {
        get;
        private set
        {
            field = value;
            RaiseCanExecuteChanged();
        }
    }

    public bool CanExecute(object? parameter) => !IsRunning && (canExecute?.Invoke() ?? true);

    // ICommand forces void. Exceptions are handled in ExecuteAsync or, without onError,
    // flow to DispatcherUnhandledException on the UI thread (never lost).
    public async void Execute(object? parameter) => await ExecuteAsync().ConfigureAwait(true);

    public async Task ExecuteAsync()
    {
        if (!CanExecute(null))
        {
            return;
        }

        using CancellationTokenSource cts = new();
        _cts = cts;
        IsRunning = true;
        try
        {
            await execute(cts.Token).ConfigureAwait(true); // ViewModels stay on the UI thread
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // Cancelled by the user or by navigation: not an error.
        }
        catch (Exception ex) when (onError is not null)
        {
            onError(ex);
        }
        finally
        {
            _cts = null;
            IsRunning = false;
        }
    }

    public void Cancel() => _cts?.Cancel();

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
```

**After** (worklist ViewModel; the same rule applies to every ViewModel):

```csharp
RefreshCommand = new AsyncRelayCommand(_ => RefreshAsync(), onError: ex => StatusMessage = ex.Message);

IReadOnlyList<UnresolvedWorklistItem> pending = await _service.PendingAsync(200).ConfigureAwait(true);
Items.Clear(); // guaranteed UI thread
```

### 7.2 I-02: page-scoped DI so disposable repositories are actually disposed

**Before** (`Navigation/Navigation.cs` `NavigationService.NavigateAsync`, with `PageViewModelFactory` resolving from the root provider):

```csharp
object? previous = CurrentViewModel;
CurrentViewModel = factory();
CurrentPageId = id;
Navigated?.Invoke(this, id);

// The replaced page is unreachable from now on: release its pending
// loads / subscriptions instead of leaving them alive in the background.
if (previous is IDisposable disposable && !ReferenceEquals(previous, CurrentViewModel))
{
    disposable.Dispose();
}
```

```csharp
// Infrastructure/Repositories/EfAbsenceRepository.cs (registered transient, resolved from root)
public EfAbsenceRepository(IDbContextFactory<Pencil2DbContext> factory)
{
    ArgumentNullException.ThrowIfNull(factory);
    _context = factory.CreateDbContext();
}
```

**After** (`Navigation/Navigation.cs`; factories receive the page scope's provider):

```csharp
public sealed class NavigationService(
    IServiceScopeFactory scopes,
    Services.IMessageService messages,
    Services.ILocalizer localizer) : INavigationService
{
    private readonly Dictionary<string, Func<IServiceProvider, object>> _factories = new(StringComparer.OrdinalIgnoreCase);
    private IServiceScope? _pageScope;
    private CancellationTokenSource? _pageCts;

    public CancellationToken PageToken => _pageCts?.Token ?? CancellationToken.None; // passed to ActivateAsync (I-15)

    public void RegisterFactory(string pageId, Func<IServiceProvider, object> viewModelFactory) =>
        _factories[PageRegistry.NormalizePageId(pageId)] = viewModelFactory;

    public async Task<bool> NavigateAsync(string pageId, CancellationToken ct = default)
    {
        // ... unchanged dirty-page guard and factory lookup ...

        IServiceScope scope = scopes.CreateScope();
        object next;
        try
        {
            next = factory(scope.ServiceProvider);
        }
        catch
        {
            scope.Dispose();
            throw;
        }

        object? previous = CurrentViewModel;
        IServiceScope? previousScope = _pageScope;
        CancellationTokenSource? previousCts = _pageCts;

        (CurrentViewModel, _pageScope, _pageCts) = (next, scope, new CancellationTokenSource());
        CurrentPageId = id;
        Navigated?.Invoke(this, id);

        previousCts?.Cancel();                 // stop the old page's loads first
        (previous as IDisposable)?.Dispose();
        previousScope?.Dispose();              // disposes EfAbsenceRepository and its DbContext
        previousCts?.Dispose();
        return true;
    }
}

// App.xaml.cs: RegisterFactories now takes Func<IServiceProvider, Type, object>
PageRegistrations.RegisterFactories(navigation, (sp, vmType) => PageViewModelFactory.Create(sp, vmType));
```

Singletons (session, options, key source) are unaffected. Transients created for a page now live exactly as long as the page. Separately, make `EfAbsenceRepository` open a context per operation, as `EfStudentRepository` does, so it doesn't depend on this.

### 7.3 I-04: atomic key file, and back it up

**Before** (`Infrastructure/Encryption/DatabaseKeyManager.cs`):

```csharp
private void Save(KeyFile file)
{
    Directory.CreateDirectory(Path.GetDirectoryName(_keyFilePath)!);
    File.WriteAllText(_keyFilePath, JsonSerializer.Serialize(file));
}
```

**After**:

```csharp
private void Save(KeyFile file)
{
    string directory = Path.GetDirectoryName(_keyFilePath)!;
    Directory.CreateDirectory(directory);
    string temp = _keyFilePath + ".tmp";

    using (FileStream stream = new(temp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
    {
        JsonSerializer.Serialize(stream, file);
        stream.Flush(flushToDisk: true);
    }

    if (File.Exists(_keyFilePath))
    {
        // Atomic swap on NTFS; keeps the previous version as keys.json.bak.
        File.Replace(temp, _keyFilePath, _keyFilePath + ".bak", ignoreMetadataErrors: true);
    }
    else
    {
        File.Move(temp, _keyFilePath);
    }
}
```

```csharp
// Infrastructure/Backup/EncryptedBackupService.CreateBackupAsync, after the manifest is written.
// keys.json holds only wrapped keys (DPAPI / password / recovery slots), so it is safe to copy,
// and without it the recovery key cannot unwrap the DB key of this backup.
// New ctor inputs: the data directory (already a parameter) and EncryptionOptions.KeyFileName.
string keyFile = Path.Combine(_dataDirectory, _keyFileName);
if (File.Exists(keyFile))
{
    File.Copy(keyFile, path + ".keys.json", overwrite: true);
}
// Rotate(): also delete "<backup>.keys.json" for removed backups.
```

### 7.4 I-05 / I-16: backup before migrating, and don't block exit

**Before** (`Startup/StartupCoordinator.cs`):

```csharp
public async Task MigrateAsync()
{
    await using Pencil2DbContext db = await _factory.CreateDbContextAsync().ConfigureAwait(false);
    await db.Database.MigrateAsync().ConfigureAwait(false);
}
```

**Before** (`App.xaml.cs`):

```csharp
protected override void OnExit(ExitEventArgs e)
{
    if (_host is not null)
    {
        BackupOnExit(_host.Services);
        Task.Run(() => _host.StopAsync()).GetAwaiter().GetResult();
```

**After** (`StartupCoordinator`, with `IBackupService` injected):

```csharp
public async Task MigrateAsync(CancellationToken ct = default)
{
    await using Pencil2DbContext db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
    IEnumerable<string> pending = await db.Database.GetPendingMigrationsAsync(ct).ConfigureAwait(false);
    IEnumerable<string> applied = await db.Database.GetAppliedMigrationsAsync(ct).ConfigureAwait(false);

    if (pending.Any() && applied.Any())
    {
        // Existing data is about to change shape: take a verified restore point first.
        // If this throws, startup aborts and the database is untouched.
        BackupManifest manifest = await _backup.CreateBackupAsync(ct).ConfigureAwait(false);
        Log.Information("Pre-migration backup {File} before {Pending}", manifest.FileName, pending);
    }

    await db.Database.MigrateAsync(ct).ConfigureAwait(false);
}
```

**After** (`App.xaml.cs`: backup while the window still exists; `OnExit` only stops the host):

```csharp
private bool _exitBackupDone;

// In OnStartup, after creating the window:
window.Closing += OnShellClosing;

private async void OnShellClosing(object? sender, CancelEventArgs e)
{
    if (_exitBackupDone || _host is null || sender is not ShellWindow window)
    {
        return;
    }

    e.Cancel = true;                 // keep the window; don't block the dispatcher
    window.IsEnabled = false;        // ideally a busy overlay: "جارٍ حفظ نسخة احتياطية…"
    try
    {
        await RunExitBackupAsync(_host.Services).ConfigureAwait(true); // async version of BackupOnExit: logs, never throws
    }
    finally
    {
        _exitBackupDone = true;
        window.Close();              // second pass falls through
    }
}

protected override void OnExit(ExitEventArgs e)
{
    if (_host is not null)
    {
        // Bounded: no hosted services, so this is quick. Task.Run avoids a UI-context deadlock.
        using CancellationTokenSource stop = new(TimeSpan.FromSeconds(5));
        Task.Run(() => _host.StopAsync(stop.Token)).GetAwaiter().GetResult();
        _host.Dispose();
        _host = null;
    }

    Log.CloseAndFlush();
    base.OnExit(e);
}
```

`OnExit` is synchronous by contract, so a short, bounded stop is acceptable there. The long-running backup is what had to move. Handle `SessionEnding` by skipping the backup and logging it.

### 7.5 I-06: CSV encoding that actually falls back

**Before** (`Infrastructure/ImportCenter/Readers/CsvReader.cs`):

```csharp
// Try UTF8 first
string text;
try
{
    text = await File.ReadAllTextAsync(path, Encoding.UTF8, ct).ConfigureAwait(false);
}
catch
{
    text = await File.ReadAllTextAsync(path, Encoding.Default, ct).ConfigureAwait(false);
}
```

**After**:

```csharp
private const long MaxCsvBytes = 10 * 1024 * 1024;

// Throws DecoderFallbackException on invalid UTF-8 instead of silently inserting U+FFFD.
private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

private static async Task<string> ReadTextAsync(string path, CancellationToken ct)
{
    // FileShare.ReadWrite: Excel keeps open CSVs locked for writing.
    await using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, useAsync: true);
    if (stream.Length > MaxCsvBytes)
    {
        throw new ImportFileTooLargeException(stream.Length, MaxCsvBytes); // new type, mapped to FILE_TOO_LARGE (I-19)
    }

    byte[] bytes = new byte[stream.Length];
    await stream.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);

    try
    {
        string text = StrictUtf8.GetString(bytes);
        return text.Length > 0 && text[0] == '\uFEFF' ? text[1..] : text;
    }
    catch (DecoderFallbackException)
    {
        // Excel "CSV (comma delimited)" on Arabic Windows writes Windows-1256.
        // Needs CodePagesEncodingProvider registered once at startup (I-20).
        return Encoding.GetEncoding(1256).GetString(bytes);
    }
}
```

Trade-off: code page 1256 decodes any byte sequence, so a French ANSI (1252) file would be mis-decoded rather than rejected. Because Massar data is Arabic, 1256 is the right default. If French CSVs turn up, show the first decoded rows in the preview (the ImportCenter already has a preview step) and let the user switch encoding.
