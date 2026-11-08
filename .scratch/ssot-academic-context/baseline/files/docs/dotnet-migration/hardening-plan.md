# Pencil2 .NET — Architecture Hardening Plan (pre-module-port)

Status: APPROVED FOR IMPLEMENTATION (2026-10-21). Scope: the five high-impact findings of the system-design review.
Breaking changes allowed (nothing is deployed): ports, entity bases, ID types and `0001_Baseline` may change.
MVVM direction: CommunityToolkit.Mvvm.

Paths below are relative to `dotnet/` unless they start with `docs/`.

## Problem statement
The layering, build discipline, rule engines and encryption design are sound. How the layers work together is not:
1. Authorization is opt-in. `StudentCommandService` checks roles and cycles, but `AbsenceService`, `TeacherService`,
   `ProfileTabService`, `IGradeStore` and others take raw `cycleCode` strings and check nothing. Three separate
   "non-viewer" implementations exist.
2. There is no unit of work. Every repository call opens its own `DbContext`, so multi-entity atomicity exists only in
   comments (`SoftDeleteByYearAsync`, `AddMovementAsync`, `IGradeStore.SaveManyAsync`).
   `AbsenceService.SaveBulk` resolves students through a second port, outside the absence transaction.
3. The audit log likely records temporary (negative) EntityIds for inserts. It covers only 5 entity types.
   `ActorUserId` is `int?` while user ids are `long`. Identity and access changes are not audited, and
   `ExecuteDeleteAsync` bypasses audit and soft delete.
4. Key management:
   - The SQLCipher provider is selected by static-constructor order, so the DB opens as plaintext if that order breaks.
   - Old password and recovery slots survive in `keys.json.bak` and in backup sidecars, and the DB key never rotates.
   - Key bytes end up in immutable hex strings and cloned buffers that are never zeroed.
   - Restore cannot use a backup's own key sidecar.
5. WPF layer:
   - Three ViewModel base classes and five or more command types with different error semantics.
   - `async void` and fire-and-forget calls with unobserved failures.
   - `DispatcherUnhandledException` always sets `Handled = true`.
   - Synchronous DB calls on the UI thread (absences).
   - A full encrypted backup runs synchronously on the UI thread in `OnExit`.

## Requirements
- R1: Every Application write operation enforces an authorization policy, without relying on the caller to opt in.
  A single implementation of each role rule. The cycle always comes from the session (`IActorProvider`), never
  from a parameter.
- R2: An `IUnitOfWork` in Application lets one operation span several repository calls atomically. Repositories
  join the ambient transaction automatically.
- R3: Audit rows carry the real EntityId and `long` actor ids. Identity and access tables are audited with secrets
  redacted. Each Electron import run writes one audit event. `ExecuteDelete`/`ExecuteUpdate` on soft-deletable or
  audited entities is forbidden unless allowlisted with a recorded decision.
- R4:
  - Startup fails closed when encryption is enabled and SQLCipher is not the active provider.
  - Changing the admin password or regenerating the recovery key rotates the DB key crash-safely, so old
    secrets stop opening the live DB.
  - No `keys.json.bak`.
  - Key material is passed to SQLCipher through zeroable buffers.
  - Restore can unlock a backup through its sidecar DPAPI slot and re-key it to the current key.
  - A threat model is documented.
- R5:
  - CommunityToolkit.Mvvm replaces every hand-rolled base class and command.
  - All async commands route failures to one error sink.
  - No `async void` (except allowlisted WPF event handlers that delegate to a guarded command) and no `_ = XAsync()`.
  - The global handler marks only recoverable exceptions as handled.
  - The exit backup no longer blocks the UI thread.
- Parity: role semantics must match Electron (`handleRead`/`handleWrite`, `permissions.js`). Every behavioral change
  (for example, viewers can no longer write absences) is recorded in `docs/dotnet-migration/decisions.md` as D-HP*.
- Every task ends with `dotnet build dotnet/Pencil2.sln -warnaserror` and `dotnet test dotnet/Pencil2.sln` green
  (or `pwsh dotnet/build.ps1`).

## Background (verified in code)
- `ActorContext` lives in `src/Pencil2.Application/Students/StudentPorts.cs`. `IActorProvider`/`IUserPrompts` are
  declared in `src/Pencil2.App/Students/StudentsListViewModel.cs`, and `ICycleProvider`/`ISchoolYearProvider`/
  `ISchoolYearActivationHooks` in `src/Pencil2.App/Navigation/Navigation.cs`. `AppSession`
  (`src/Pencil2.App/Services/Session.cs`) implements them.
- `IAbsenceRepository` (`src/Pencil2.Application/Absences/IAbsenceRepository.cs`) is fully synchronous and has
  `RunInTransaction(Action)`. `EfAbsenceRepository` holds one context per instance; `EfAbsenceStudentResolver`
  opens its own, so the student lookup inside `SaveBulk` is outside the transaction.
- `AddPencil2Data` (`src/Pencil2.Infrastructure/Data/ServiceCollectionExtensions.cs`) registers `ICurrentUser` via
  `TryAddSingleton(SystemCurrentUser.Instance)`. The App registers `SessionCurrentUser` earlier
  (`AppComposition.AddPencil2Session`). `Pencil2DbContextFactory` builds options per `CreateDbContext()` and shares
  one `AuditSaveChangesInterceptor`.
- `AuditSaveChangesInterceptor.EntityIdOf` reads the PK in `SavingChanges`, which is before the INSERT.
- `DatabaseKeyManager.Save` uses `File.Replace(tmp, keys.json, keys.json.bak)`.
  `EncryptedBackupService.CopyKeyFileBesideBackup` writes `<backup>.keys.json`.
- `SqliteConnectionFactory.KeyPragma` builds `PRAGMA key = "x'HEX'"` strings.
- Hand-rolled MVVM types:
  - `src/Pencil2.App/Shell/ShellViewModel.cs` (`ViewModelBase`, `RelayCommand`)
  - `src/Pencil2.App/Shell/AsyncCommand.cs`
  - `src/Pencil2.App/Students/StudentsListViewModel.cs` (`ViewModelBase`, `AsyncRelayCommand`, nested
    `ParameterizedCommand`)
  - `src/Pencil2.App/Timetable/ViewModelKit.cs` (`ObservableObject`, `RelayCommand`, `AsyncRelayCommand`)
- Fire-and-forget and `async void` sites:
  - `ShellViewModel` (NavigateCommand, LoadSchoolYearsAsync, ActivatePageAsync)
  - `ShellWindow.xaml.cs` (two SelectionChanged handlers)
  - `ImportCenterViewModel` (ctor, PreviewAsync)
  - `StudentsListViewModel` (LoadAsync, debounce)
  - `TeachersViewModel`, `TeacherEditorViewModel`, `TeacherDetailViewModel`, `StudentProfileViewModel`
  - `StudentCardDialog.xaml.cs`, `LoginWindow.xaml.cs`, `App.OnStartup`

To verify during implementation (not confirmed while planning):
- The exact entity class names for `users`, `user_cycle_access`, `page_role_access`, `settings` and `school_identity`.
- Whether SQLitePCLRaw 2.1.11 exposes `raw.sqlite3_key(sqlite3, ReadOnlySpan<byte>)`.
- The current stable CommunityToolkit.Mvvm 8.x version on nuget.org (pin exactly).
- The temporary-key audit bug. Reproduce it with a failing test before fixing it.

## Proposed solution

### A. Authorization (Application)
- New `src/Pencil2.Application/Auth/` types:
  - `ActorContext` (moved; `UserId` is `long`)
  - `IActorProvider` (moved from App)
  - `Permission` enum: `Read`, `Write`, `Admin`, `RuleEdit`, `UserAdmin`, `ImportWrite`
  - `AccessPolicy` (static, pure): `Require(ActorContext, Permission)` and `RequireCycle(ActorContext)`.
    It uses `Roles.ResolveRole` and Ordinal comparison.
  - `AuthorizationException(Code)` with codes `AUTH_REQUIRED`, `FORBIDDEN` and `CYCLE_REQUIRED`.
- Permission semantics preserve current behavior:
  - Write means non-viewer (Electron `handleWrite`).
  - Admin keeps today's `RequireAdmin` behavior.
  - RuleEdit keeps today's `IRuleEditAuthorizer` behavior.
  - ImportWrite keeps today's `ImportContext.CanWrite` behavior.
- Application services inject `IActorProvider` and call `AccessPolicy` at the top of every public method.
  The `string cycleCode` parameters on service methods are removed. The cycle comes from `actor.RequireCycle()`.
- An architecture test enforces it. Every public class in `Pencil2.Application` with a public method whose name starts
  with Save/Add/Update/Delete/Remove/Replace/Set/Upsert/Apply/Restore/Commit/Import/Create must take `IActorProvider`
  in its constructor, unless allowlisted with a reason. Each service also gets "viewer is forbidden" tests.

### B. Unit of work
```mermaid
sequenceDiagram
  participant VM
  participant Svc as Application service
  participant UoW as IUnitOfWork (EfUnitOfWork)
  participant Scope as AmbientDbScope (AsyncLocal)
  participant Repo as Ef*Repository
  VM->>Svc: SaveBulkAsync(rows)
  Svc->>Svc: AccessPolicy.Require(actor, Write)
  Svc->>UoW: ExecuteAsync(work)
  UoW->>Scope: open context + BEGIN
  Svc->>Repo: ResolveAsync / UpsertAsync
  Repo->>Scope: Lease() → ambient context (non-owning)
  Repo-->>Svc: SaveChanges (audit rows join tx)
  UoW->>Scope: COMMIT (ROLLBACK on exception), dispose
```
- Application: `IUnitOfWork { Task ExecuteAsync(Func<CancellationToken, Task>, CancellationToken); Task<T> ExecuteAsync<T>(...) }`.
  Nested calls join the outer unit.
- Infrastructure:
  - `DbContextLease`/`IPencil2DbContextProvider.LeaseAsync(ct)` returns the ambient context when a unit is active
    (non-owning; disposing it is a no-op), otherwise a new owned context.
  - `EfUnitOfWork` creates the context and transaction and sets `AmbientDbScope`.
  - Repositories always obtain contexts through the lease.
- Orchestration moves into Application where ports exist:
  - absence save, bulk save and replace
  - student movement plus its student side-effects
  - year clear wrapped in a unit
  - user creation, with hashing done before the transaction

### C. Audit
- `ICurrentUser.UserId` and `AuditLogEntry.ActorUserId` become `long?`.
- The interceptor ensures a transaction:
  - In `SavingChanges`, if `CurrentTransaction` is null it begins one and marks itself as owner.
    It builds audit rows for Modified and Deleted entries immediately and defers rows for Added entries.
  - In `SavedChanges`, it adds the deferred rows with the real keys, saves again and commits if it is the owner.
  - In `SaveChangesFailed`, it rolls back if it is the owner.
- Redaction uses an EF annotation (`IsAuditRedacted()` extension, written as `"***"`) for password hashes and any
  secret columns.
- New `IAudited` entities: user, user cycle access, page role access, settings, school identity.
- `AuditAction.Imported`: `ElectronDbImporter` writes one audit row per committed run, inside the import
  transaction, with a counts summary in `AfterJson`.
- Every `ExecuteDelete`/`ExecuteUpdate` call is inventoried. Soft-deletable targets either convert to tracked
  removal (the interceptor turns it into a soft delete) and get partial unique indexes
  (`HasFilter("deleted_at IS NULL")`), or are allowlisted with a D-HP decision. A source-scan test enforces the allowlist.

### D. Encryption
- `SqliteConnectionFactory.AssertCipherProvider()` checks that `PRAGMA cipher_version` is not empty. It is called in
  `App.OnStartup` right after `EnsureInitialized()` and on the factory's first open when encryption is enabled.
  It throws `InvalidOperationException` otherwise.
- The key is applied through a zeroable buffer: the ASCII bytes of `x'HEX'` go into a `byte[]`, then
  `raw.sqlite3_key(handle, span)`, then `ZeroMemory`.
  - Fallback if the API is unavailable: keep the PRAGMA string, document the limitation and continue with the rest.
  - Zero every `_keyProvider()` clone in `finally` (interceptor, backup service, slot sync, rekey).
  - Clear all pools on logout/lock.
- `keys.json` v2 is crash-safe and supports DB key rotation:
  - `Save` uses `File.Replace(tmp, dst, null)` and deletes any leftover `keys.json.bak`.
  - `RotateDbKey(currentKey, password?, out newRecoveryKey?)`:
    1. Generate the new key.
    2. Write v2 with `Pending` slots (DPAPI + password + recovery) next to the current slots.
    3. Call `SqliteConnectionFactory.Rekey(live, old, new)` with pools cleared.
    4. Promote `Pending` to current and drop the old slots.
  - Unlock tries the current key first. If the DB doesn't open with it and `Pending` exists, it tries the pending key
    and promotes on success.
  - Password change and recovery-key regeneration both call `RotateDbKey`, after taking a pre-rotation backup.
  - The Version 1 file is still readable and is upgraded on the next save.
- Restore: if the current key fails on the staged copy, unlock the backup's `.keys.json` DPAPI slot, re-key the staged
  copy to the current key, validate, then swap. Restore also rejects a manifest `SchemaVersion` newer than the app's
  latest migration.
- `docs/dotnet-migration/threat-model.md` states what is protected (disk theft, other OS users, a lost laptop with a
  powered-off session) and what is not (same-user malware through DPAPI, a live unlocked session). It also covers the
  key slots, rotation semantics and backup sidecar semantics: old backups remain readable with the secrets valid at
  backup time.

### E. MVVM (CommunityToolkit.Mvvm)
- Pin the package in `Directory.Packages.props` and reference it from `Pencil2.App` only.
- `src/Pencil2.App/Common/Mvvm/`:
  - `PageViewModel : ObservableObject, IDirtyAware`, with `IsBusy`, `IsDirty`, `MarkDirty`/`MarkClean` and
    `DirtyMessageKey`.
  - Factory `protected IAsyncRelayCommand GuardedCommand(Func<CancellationToken, Task>, Func<bool>?)` (plus a `<T>`
    overload). It wraps the body in try/catch and calls `ICommandErrorSink.Report(ex)`, which logs through
    `ILogger`/Serilog and shows a toast through `IMessageService`. `OperationCanceledException` is ignored.
  - `Debouncer` helper with observed exceptions.
- `ExceptionTriage.IsRecoverable(Exception)` (pure) returns true for `ModuleNotAvailableException`,
  `AuthorizationException`, the validation exceptions, `CycleAccessException` and `OperationCanceledException`.
  `DispatcherUnhandledException` sets `Handled = true` only for those. Anything else is logged as fatal, shown in an
  error dialog, and followed by `Shutdown(1)`.
- Session interfaces move to `src/Pencil2.App/Common/Session/` (`ICycleProvider`, `ISchoolYearProvider`,
  `ISchoolYearActivationHooks`) and `Common/IUserPrompts.cs`.
- `INavigationService.CurrentViewModel` is added, which removes the `is NavigationService` cast.
- Architecture tests (source scan of `src/Pencil2.App/**/*.cs`) fail on:
  - any type implementing `ICommand` outside the toolkit
  - `async void` outside an allowlist of event handlers
  - `_ = ` followed by an `...Async(` call

  The allowlist starts with the current offenders and must be empty at the end (except event handlers).
- `ShutdownCoordinator`: the `ShellWindow.Closing` handler cancels the close, shows a busy overlay
  («جارٍ إنشاء نسخة احتياطية»), awaits `CreateBackupAsync` off the UI thread, then closes. `OnExit` keeps only a
  no-window fallback.

## Task breakdown
Each task is test-first: write the failing tests, implement, then build and test until green.
After each task, add a D-HP decision line for every behavioral change and keep `status.md` accurate.

### Task 1: Record a green baseline
- Objective: this plan is already saved at `docs/dotnet-migration/hardening-plan.md`. Confirm the build and tests
  pass and record the test counts. Fix the stale `status.md` statement "0001_Baseline, 12 tables" (and "12 tables of
  ~55") to the actual 32 tables.
- Guidance: run `pwsh dotnet/build.ps1`. If it fails, stop and report; don't fix unrelated breakage silently.
- Tests: none new.
- Demo: the baseline is green and status.md is correct.

### Task 2: Fail closed on the wrong SQLite provider
- Objective: add `AssertCipherProvider()` and call it at startup and on the factory's first encrypted open.
- Tests (Infrastructure.Tests): it passes with the SQLCipher provider. A factory test with an injected
  "cipher_version returns empty" probe throws. The check doesn't throw when encryption is disabled.
- Demo: the app starts normally. A forced bad provider stops startup with a clear fatal message.

### Task 3: Key material hygiene
- Objective: pass keys through `sqlite3_key` with a zeroed byte buffer, zero every key clone, and clear pools on
  logout/lock.
- Guidance: keep `PRAGMA rekey` for re-keying (SQLCipher has no span API there, so document that). Ship this as a
  focused change in `SqliteConnectionFactory`, `Pencil2DbContextFactory`, `EncryptedBackupService` and
  `DatabaseKeySlotPasswordSync`.
- Tests: the existing encryption and backup tests still pass. A new test opens an encrypted DB through the
  span-keyed path, and a wrong key still fails.
- Demo: same behavior; key strings no longer appear in CommandText (assert with an interceptor-captured command text
  in a test).

### Task 4: Crash-safe DB key rotation and no `.bak`
- Objective: implement keys.json v2 with `Pending` slots, `RotateDbKey`, and the unlock-time pending recovery path.
  Drop `.bak`. Password change and recovery regeneration rotate the key.
- Guidance:
  - Add an injectable failure hook (an internal `Action<string>? FaultInjection`) to simulate a crash after each step.
  - Take a backup before rotating.
  - Make the `RewrapAsync` path truly async: run PBKDF2 off the UI thread.
- Tests:
  - After a password change the old password fails and the new one opens the DB.
  - After a recovery regeneration the old recovery key fails.
  - A crash after step 2 or step 3 still unlocks, and the pending key is promoted.
  - A v1 file loads and upgrades.
  - No `.bak` file remains.
- Demo: change the admin password; the old password and an old `keys.json` copy no longer open the live DB.

### Task 5: Restore with the sidecar key, schema check, threat model
- Objective: restore falls back to the backup's sidecar DPAPI slot and re-keys the staged copy. Restore refuses a
  backup whose schema is newer than the app. Write `docs/dotnet-migration/threat-model.md`.
- Tests: a backup made before rotation restores after rotation and opens with the current key. Restore refuses a
  backup from a newer schema. A tampered sidecar is refused cleanly.
- Demo: rotate the key, restore an old backup, and the app opens on the restored data.

### Task 6: Audit identity correctness
- Objective: change `ICurrentUser.UserId` and `ActorUserId` to `long?`. Make the interceptor own a transaction and
  defer audit rows for Added entries so they carry the real EntityId. Regenerate `0001_Baseline`.
- Guidance:
  - First write a failing test showing the "Created" EntityId is not the inserted id.
  - Regenerate the baseline with `dotnet ef migrations remove` and `dotnet ef migrations add 0001_Baseline`, using the
    design-time factory. This is allowed because nothing is deployed.
  - Check that `SessionCurrentUser` is the registered `ICurrentUser` in production (composition test).
- Tests:
  - The Created audit row's EntityId equals the inserted Id, and the AfterJson Id matches.
  - A failure in the second save rolls back the entity insert.
  - Audit rows are written in the same transaction under an external transaction.
  - The actor is the logged-in user's id.
- Demo: add a student, and the audit viewer shows the correct id and actor.

### Task 7: Audit coverage for identity, access and settings, plus the import event
- Objective: mark the user, cycle access, page role access, settings and school identity entities `IAudited`. Add
  redaction. Add `AuditAction.Imported` and the per-run import audit row.
- Guidance:
  - Redaction lives in Infrastructure (EF annotation), so Domain stays clean.
  - Route `EfUserAdminStore.MutateAsync` and similar raw paths through tracked entities so they get audited.
- Tests:
  - A role change, password reset, cycle-access change, page-override change and settings change each produce an
    audit row.
  - The password hash is never present in Before or After.
  - An import run produces exactly one Imported row, and a dry run produces none.
- Demo: change a user's role, and the audit viewer shows who changed it and when, with no hash.

### Task 8: Eliminate unaudited bulk deletes
- Objective: inventory every `ExecuteDelete`/`ExecuteUpdate` in Infrastructure. Convert soft-deletable targets to
  tracked removals with partial unique indexes, or allowlist them with a D-HP reason. Regenerate the baseline if the
  indexes change.
- Guidance: start with `EfReferenceDataService` and `RuleProvisioner`. Keep `rule_change_log` behavior intact.
- Tests:
  - A source-scan test fails on any non-allowlisted `ExecuteDelete`/`ExecuteUpdate`.
  - Repository tests: deleting a lookup soft-deletes it, re-creating the same natural key succeeds, and the old row
    is still present with `DeletedAt` set.
- Demo: delete and re-add a lookup value. The old row is soft-deleted, not destroyed.

### Task 9: Authorization core and `StudentCommandService`
- Objective:
  - Add `AccessPolicy`, `Permission` and `AuthorizationException`.
  - Move `ActorContext` and `IActorProvider` to `Application/Auth`, with a `long` UserId.
  - Replace the three non-viewer copies (`ActorContext.RequireWriteRole`, `ImportContext.CanWrite`,
    `SettingsMinStores`).
  - Switch `StudentCommandService` and the student query services to an injected `IActorProvider` and remove the
    `cycleCode` parameters.
- Guidance: map `AuthorizationException` in the UI to a toast (and later to `ExceptionTriage`). Keep the error message
  texts.
- Tests:
  - A pure policy matrix test (all roles × permissions, aliases director/staff → principal) asserting parity with
    current behavior.
  - Student service viewer-forbidden tests.
  - The architecture test is added with an allowlist that lists the not-yet-converted services.
- Demo: as a viewer, editing a student is refused with the Arabic message. As a principal it works.

### Task 10: Unit of work infrastructure
- Objective: add `IUnitOfWork`, `EfUnitOfWork`, `AmbientDbScope` and context leasing. Convert `EfStudentRepository`,
  the identity stores, the settings stores and `EfAbsenceStudentResolver` to leases.
- Guidance:
  - Repositories stay transient.
  - Nested units join the outer one.
  - The lease must use the same `Pencil2DbContextFactory`, so the interceptors are unchanged.
  - Async disposal everywhere.
- Tests (real SQLCipher file):
  - When two repository writes run in one unit and the second throws, both roll back.
  - A nested unit joins the outer one.
  - Without a unit, behavior is unchanged.
  - Audit rows roll back with the unit.
- Demo: an integration test shows all-or-nothing behavior across two repositories.

### Task 11: Absences and correspondence: async, atomic, authorized
- Objective:
  - Make `IAbsenceRepository` and `IAbsenceStudentResolver` async with CancellationToken.
  - Remove `RunInTransaction`.
  - `AbsenceService` and `CorrespondenceService` use `IUnitOfWork` plus `IActorProvider`/`AccessPolicy`.
  - Update the absence and correspondence VMs to await the services (a minimal change; the full MVVM migration
    happens in Task 16).
- Guidance: record a D-HP entry saying viewers can no longer write absences or correspondence (parity with
  `handleWrite`).
- Tests:
  - Viewer-forbidden for every write.
  - A `SaveBulk` failure mid-batch leaves no partial rows.
  - `ReplaceByYear` is atomic across delete and upsert.
  - The cycle always comes from the actor.
  - The existing absence tests are ported to async.
- Demo: save and delete absences without UI freezes. A forced failure leaves the data unchanged.

### Task 12: Authorize the remaining services
- Objective: convert `TeacherService`, `AffiliationService`, `StaffRecordsService`, `SmallDomainService`,
  `ProfileTabService` (including `SaveRiskSnapshot`), the orientation and stage-transition services, the grade
  services, `SettingsMinService`, `UserAdminService`, `ImportPipeline` (`ImportContext.CanWrite` → `ImportWrite`) and
  `IRuleEditAuthorizer` (→ `RuleEdit`).
- Guidance:
  - Ports bound to `UnavailablePort<T>` still get policy checks in the service, so a check failure surfaces before
    `ModuleNotAvailableException`.
  - Empty the architecture-test allowlist, or justify each remaining entry.
- Tests: viewer-forbidden for each write method. The architecture test passes with an empty or justified allowlist.
- Demo: the architecture test proves every write path is guarded.

### Task 13: Move multi-entity orchestration into Application
- Objective:
  - `AddMovementAsync` splits into repository primitives (insert movement, update section/status) orchestrated by
    `StudentCommandService` inside a unit.
  - `SoftDeleteByYearAsync` is called inside a unit, with a doc note that future ported modules must contribute their
    own cascades through the unit.
  - `EfUserAdminStore.CreateAsync` hashes the password before the transaction.
  - `LoginService` touches last-login through its port; remove the App's concrete `EfUserCredentialStore` usage in
    `App.xaml.cs`.
- Tests: the movement side-effects are atomic (forced failure → no movement and no status change). Year-clear
  atomicity. User creation does not hold the write lock during hashing (assert the hash is called outside the unit
  via a fake).
- Demo: record a departure. The student status and the movement appear together, or neither does.

### Task 14: MVVM foundation and the shell
- Objective:
  - Add CommunityToolkit.Mvvm (exact pin).
  - Add `Common/Mvvm` (PageViewModel, GuardedCommand, `ICommandErrorSink`, Debouncer) and `ExceptionTriage`, and
    change the global handler in `AppHostFactory.AttachGlobalHandlers`.
  - Move the session and prompt interfaces to `Common/`.
  - Add `INavigationService.CurrentViewModel`.
  - Migrate `ShellViewModel` and `ShellWindow` (no fire-and-forget; SelectionChanged delegates to guarded commands).
  - Remove the dead `SingleInstanceService` DI registration.
  - Add the source-scan architecture tests with the current-offender allowlist.
- Guidance: if the toolkit's generators produce analyzer warnings under `TreatWarningsAsErrors`, fix the code, don't
  suppress the warnings globally.
- Tests:
  - A `GuardedCommand` failure reaches the sink and the command becomes re-executable.
  - The `ExceptionTriage` matrix.
  - Shell navigation failure produces a toast (fake navigation that throws).
  - The navigation leak is removed (fake `INavigationService` renders its VM).
- Demo: a navigation that throws shows an error toast instead of failing silently. An unknown fatal exception shuts
  down cleanly with a dialog.

### Task 15: Migrate the Students VMs
- Objective: move `StudentsListViewModel`, `StudentCardDialog`, `StudentEditor`, `StudentsStatus` and the related
  movements and files VMs to `PageViewModel` and `GuardedCommand`. Delete the Students `ViewModelBase`,
  `AsyncRelayCommand` and `ParameterizedCommand`. Replace the debounce with `Debouncer`. Remove constructor fallbacks
  such as `?? new StudentCardQuery(...)` and register the real implementations in DI.
- Tests: the existing Students VM tests pass after adaptation. Add failure-path tests (service throws → toast,
  IsBusy reset). The composition test still resolves every page.
- Demo: the students list works as before, and a forced service error shows a toast.

### Task 16: Migrate the Absences, Correspondence, Teachers, Staff, Profile and Grades VMs
- Objective: convert the plain-INPC VMs (AbsencesViewModel, AbsenceWeekly, AbsenceAnalytics, Correspondence,
  Teachers*, Staff, StudentProfile, Grades, UnresolvedWorklist) to `PageViewModel`, with commands, busy state and
  `IPageActivation` loading on the UI thread.
- Guidance: no `Task.Run` around service calls that raise INPC. Services are async now.
- Tests: new VM tests for AbsencesViewModel, AbsenceWeekly, AbsenceAnalytics and Correspondence (load, save,
  failure, busy). The existing tests pass.
- Demo: the absence pages load, save and delete with busy indicators and no freezes.

### Task 17: Migrate the Timetable-kit users and StageRules, then remove the old kits
- Objective: migrate the Dashboard, ImportCenter (move ctor loading into `ActivateAsync`), Exams, Timetable and
  StageRules VMs. Delete `Timetable/ViewModelKit.cs`, the Shell `ViewModelBase`/`RelayCommand` and
  `Shell/AsyncCommand.cs`. Reduce the source-scan allowlists to WPF event handlers only. `LoginWindow` and
  `StudentCardDialog` handlers must delegate to guarded commands.
- Tests: the existing VM tests (StageRules, ImportCenter, Dashboard) pass. The architecture tests pass with minimal
  allowlists.
- Demo: a grep for hand-rolled `ICommand` returns only toolkit types, and the full suite is green.

### Task 18: Exit backup off the UI thread and final docs
- Objective: implement `ShutdownCoordinator`: on ShellWindow Closing, a busy overlay is shown and the backup is
  awaited before close. `OnExit` keeps the no-window fallback only. Update `status.md`, `decisions.md` (all D-HP
  entries) and `risks.md`.
- Tests: with a fake backup service, Closing awaits the backup; a backup failure still lets the app close and is
  logged; a second Closing during the backup is ignored.
- Demo: closing the app shows a short "creating backup" overlay, the window stays responsive, and the app exits after
  the backup.

## Out of scope (tracked for a later pass)
- A unified `Result<T>` and error-code registry (partial progress in `error-handling-plan.md`, which standardizes UI error presentation and exception classification; the unified registry itself remains out of scope).
- Entity base and ID-type unification beyond the audit and actor ids.
- Localization (moving XAML literals to resx).
- Importer performance (prepared commands).
- Splitting the god classes beyond what the MVVM migration requires.
- Comment-marker cleanup.
- `LegacyWeights` removal.
- The `Round2` unification.
