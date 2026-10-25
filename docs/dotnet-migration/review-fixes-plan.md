# Pencil2 .NET — Review Fixes Plan

Status: APPROVED FOR IMPLEMENTATION (2026-10-24). The decisions below use the reviewer's recommended defaults.

Sources:
- `docs/reviews/architecture-review.md` (IDs P0.x, P1.x, P2.x)
- `docs/reviews/code-review-2026-10-24.md` (IDs N1–N20). Read both before starting.

Paths are relative to `dotnet/` unless they start with `docs/`. Decision IDs use the prefix `D-RF`.

## Ground rules (every task)

1. **Precondition.** The working tree is committed on a clean branch, and `pwsh dotnet/build.ps1` is green at 1,641 tests. If it is not green, stop and report.
2. **Test first.** Write the failing tests named in the task, confirm that they fail for the stated reason, then implement.
3. **Done means:**
   - `dotnet build dotnet/Pencil2.sln -warnaserror` passes with 0 warnings.
   - `dotnet test dotnet/Pencil2.sln` passes.
   - Run the focused tests (`--filter`) while iterating, and the full suite once at the end. The Infrastructure and App test projects take about 5 minutes each.
4. **Analyzers are strict.**
   - Test method names have no underscores (CA1707).
   - `if` statements always use braces (IDE0011).
   - Never suppress an analyzer globally. Fix the code, or add a justified local suppression.
5. **Behaviour changes are recorded.** Every behaviour change gets a `- D-RFn:` line in `docs/dotnet-migration/decisions.md`, in the same style as the D-HP and D-EH entries. Keep `docs/dotnet-migration/status.md` accurate.
6. **Scope stays tight.** Do not refactor beyond the task. Note anything else you find under "Follow-ups" at the end of this file.
7. **No schema surprises.** If a task changes the EF model, add a new migration. Do not regenerate `0001_Baseline`; earlier hardening tasks already did that, so assume a database may exist. The only exception is a task that explicitly says otherwise.

## Decisions (defaults chosen; record each in decisions.md when its task lands)

- **D-RF1 (P0.1), module availability.**
  - A page whose required ports resolve to `UnavailablePort` is hidden from the sidebar and refused by navigation, for every role.
  - Partially available pages stay visible, with the dead action disabled. Example: the Excel export on students-status.
  - Hiding instead of badging follows "never advertise what you can't do".

- **D-RF2 (P1.1), one capability model.** Application owns the role → capability matrix. Page visibility and service authorization both derive from it.
  - Unknown or empty role sets get no capabilities (fail closed). Mixed role sets get the union.
  - `admin` and `developer` get every capability.
  - Behaviour changes, all deliberate least privilege:
    - a) Student register, movement and status writes are limited to the register roles: principal, supervisor, external-guardian and admin-assistant. A teacher can no longer write these through the service.
    - b) `settings-users` becomes admin-only, so principal loses a page whose every action already failed.
    - c) `settings-school` is editable by admin and principal. External-guardian keeps a read-only view.
  - `page_role_access` overrides imported from Electron may narrow or widen *visibility* only. They never grant write capabilities.

- **D-RF3 (P1.2), backup portability.**
  - Backup sidecars carry the DPAPI slot plus the recovery-key slot. They never carry the password slot.
  - A backup is therefore restorable on another PC or Windows profile with the recovery key alone. The recovery key is 160-bit random, so it cannot be brute-forced offline. The password slot is excluded because passwords are low-entropy.
  - `threat-model.md` is updated: old backups open with the recovery key that was valid at backup time.

- **D-RF4 (P1.3), recovery key confirmation.** Regeneration writes the new recovery slot as *pending* only. Promotion and DB-key rotation happen on explicit "I saved it" confirmation. An unconfirmed pending recovery slot is discarded at the next unlock.

- **D-RF5 (N3), context switch order.** The shell asks "unsaved changes?" *before* changing cycle or year. If the user cancels, nothing changes, the session and the switcher included.

- **D-RF6 (N4), lock and logout.**
  - The shell gets a Lock command (Ctrl+L) and a Logout command.
  - Auto-lock after `autoLockMinutes` of no keyboard or mouse input. The default is 15; 0 disables it. It is a new settings key, admin-editable.
  - **Lock:**
    1. Ask about unsaved changes. Auto-lock never asks: it keeps the draft and locks.
    2. Wait for the in-flight database work to finish, through the D-RF8 gate.
    3. Sign out, dispose the page view-model, clear the DB key and pools, and show the login window.
  - **Re-login:** the database is re-unlocked through the existing DPAPI path (`StartupCoordinator.UnlockAsync`), and the shell is rebuilt for the user who signed in, whose role may differ.

- **D-RF7 (N5), must-change-password.** A login with `MustChangePassword = true` succeeds only into a change-password dialog. The shell does not open until the password is changed. The new password must differ from the old one and be at least 8 characters.

- **D-RF8 (P2.4, N14), database lifecycle gate.**
  - A single `DatabaseLifecycle` service, registered as a singleton in App, owns:
    - an async reader/writer gate;
    - the state machine *Locked → Open → BackingUp → Restoring → Closing*.
  - Normal DB operations take the shared side of the gate. Backup, restore, rotate and lock take the exclusive side.
  - After a restore, the app restarts. It does not continue on the swapped file.

- **D-RF9 (P2.2), audit retention.**
  - Reuse the `systemLogsRetentionDays` setting. When unset, the default is 730 days, which covers two school years.
  - The purge runs once after startup, in the background, under the gate. It writes one `Purged` audit row with the deleted count.
  - `Modified` audit rows store only the changed columns in Before/After. Per-row audit is kept for imports.

- **D-RF10 (N11), login responses.**
  - An unknown user is verified against a constant dummy hash, so unknown and wrong-password responses take the same time.
  - The lockout counter is incremented atomically in the store.
  - A negative elapsed time (the clock went backwards) counts as expired.

- **D-RF11 (P1.6), error contract.**
  - Application never builds user-facing prose from exception text.
  - Exceptions shown to the user carry a stable `Code` and optional arguments. App resolves `Errors.{Code}` from resx.
  - Phase 1 (Task 7) covers authorization and import. Phase 2 (Task 26) moves the remaining hardcoded Arabic behind a ratchet test.

## Phase 1 — correctness and security (before production)

### Task 1: One write connection per unit (N1, part of N15)
- **Objective.** No Infrastructure write opens its own context while a unit is active. The Import Center clear goes through the Application service.
- **Changes:**
  - `EfUnresolvedReferenceStore` (`Infrastructure/Importer/LookupResolve/UnresolvedReferenceStore.cs`) takes `AmbientDbScope` and obtains contexts through `Lease()` for every method.
    - Add `WithdrawForOwnersAsync(string entityType, IReadOnlyCollection<long> ids, ct)`, a single set-based `UPDATE … WHERE entity_row_id IN (…)` chunked by 500.
    - `EfStudentRepository.SoftDeleteByYearAsync` calls it once.
  - Apply the same lease conversion to `EfUnresolvedEntityWriter`, `EfAliasWriter`, and any other `CreateDbContextAsync` / `CreateDbContext` call in `Infrastructure` outside these:
    - `AmbientDbScope`
    - the Electron importer target (it owns its own transaction by design)
    - design-time factories
  - `ImportCenterViewModel` clear (`:751`) calls `StudentCommandService.DeleteByYearAsync`. Remove `IStudentRepository` from that clear path.
- **Tests:**
  - Infrastructure: a year clear through `StudentCommandService` with `new EfStudentRepository(factory, new EfUnresolvedReferenceStore(factory, scope), scope)`. It succeeds in under 2 s, and the pending worklist rows become `withdrawn`. Write it first: it reproduces "database is locked".
  - Infrastructure source-scan test, next to `BulkWriteAllowlistTests`: `CreateDbContext(Async)` is only allowed in an allowlist of files, each with a reason.
  - App: the Import Center clear calls the service, verified with a fake service.
- **Done when:** the deadlock test passes and the scan allowlist holds only the justified files.

### Task 2: Student delete and lookup semantics (N7, P1.4, P2.7, bulk over-fetch)
- **Changes in `EfStudentRepository`:**
  - Extract `SoftDeleteCascadeAsync(context, IReadOnlyList<Student>)`, covering files, movements, absences, letters and the worklist withdraw. Both `SoftDeleteByIdAsync` and `SoftDeleteByYearAsync` use it.
  - Make `StudentCommandService.DeleteAsync` run inside `_unit.ExecuteAsync`.
  - Replace `ListCodesAnyCycleAsync` with `ListCodeCyclesAsync(schoolYear) → IReadOnlyDictionary<string, string>` (code → cycle). It returns live rows only (no `IgnoreQueryFilters`) and uses an `OrdinalIgnoreCase` comparer.
  - `StudentsValidator` rejects `CYCLE_MISMATCH` only when the code exists live in a *different* cycle.
  - Replace `EscapeLike` with a single backslash-escape helper, and pass `"\\"` as the escape argument to every `EF.Functions.Like`.
  - `UpsertBulkAsync` pre-load filters by `SchoolYear` as well as code.
- **Tests:**
  - Deleting one student soft-deletes its absences and letters, and the stats no longer count them.
  - Clear a year, then re-import the same roster: no `CYCLE_MISMATCH`, and the rows are restored as new live rows.
  - A code that is live in another cycle is still rejected.
  - Searching for `50%`, `a_b` and `[x` matches the literal text.
- **Decision:** D-RF line "single delete cascades like year clear".

### Task 3: Audited writes only (N8)
- **Changes:**
  - `EfUnresolvedEntityWriter.ApplyAsync` loads the tracked entity, live only, through the lease. It sets the bound property only if it is empty, then saves, so the interceptor writes the audit row and `updated_at`.
  - The apply step and `MarkReviewedAsync` run in one unit, from `UnresolvedWorklistService`.
  - Extend `BulkWriteAllowlistTests`, or add a sibling test, to flag `ExecuteSqlRaw`, `ExecuteSqlInterpolated` and `ExecuteSql` on any table mapped to an `IAudited` entity. Existing legitimate uses go in the allowlist, each with a D-RF reason.
- **Tests:**
  - Applying a suggestion produces one `Modified` audit row with the actor.
  - It does not touch a soft-deleted student.
  - A failure in `MarkReviewed` rolls back the entity change.

### Task 4: Capability model (P1.1, D-RF2)
- **New in `Application/Auth`:**
  - A `Capability` enum:
    `StudentsWrite`, `StudentFilesWrite`, `AbsencesWrite`, `CorrespondenceWrite`, `GradesWrite`, `TeachersWrite`, `TeachersDelete`, `StaffWrite`, `ProfileWrite`, `OrientationWrite`, `ImportWrite`, `SchoolSettingsWrite`, `UserAdmin`, `RuleEdit`, plus `PageView(pageId)`.
  - Page visibility is modelled as data: `RoleCapabilities.CanViewPage(role, pageId)`.
  - A `RoleCapabilities` static matrix. Write capabilities are derived from today's page lists in `PageRegistry.BuildDefaults` (role lists minus `viewer`), with these exceptions:

    | Capability | Roles |
    |---|---|
    | `StudentsWrite` | register roles |
    | `StudentFilesWrite`, `AbsencesWrite`, `ProfileWrite` | all non-viewer staff |
    | `CorrespondenceWrite` | correspond roles |
    | `GradesWrite` | grades roles minus viewer |
    | `TeachersWrite` | teachers-list roles minus viewer |
    | `StaffWrite` | staff-attendance roles minus viewer |
    | `OrientationWrite` | students-orientation roles minus viewer |
    | `ImportWrite` | settings-imports roles |
    | `SchoolSettingsWrite` | admin, principal |
    | `UserAdmin`, `TeachersDelete` | admin |
    | `RuleEdit` | admin, principal |

  - `AccessPolicy.Require(actor, Capability)` replaces `Permission`. Delete `HasWriteRole`, so unknown roles fail closed.
  - Move the alias table into `Roles` only (trimmed, `OrdinalIgnoreCase`). Delete `PageRegistry.RoleAliases`.
- **App changes:**
  - Move the page role lists out of `PageRegistry.BuildDefaults` into Application. `PageRegistry` reads them from `RoleCapabilities`.
  - `settings-users` becomes admin-only.
  - VMs expose `CanWrite` from the capability, and write buttons bind `IsEnabled` to it. Start with SchoolIdentity, which is read-only for external-guardian.
  - `SessionRuleEditAuthorizer` and `EfReferenceDataService` use `Capability.RuleEdit`.
- **Tests:**
  - A matrix test over every role (including an unknown role and a mixed set) × every capability. The expected values are a frozen table in the test.
  - A parity test: page visibility for every role × page equals today's lists, except `settings-users`.
  - A teacher calling `StudentCommandService.CreateAsync` is forbidden.
  - Update `ApplicationAuthorizationArchitectureTests` so every write method requires a specific `Capability`, not a generic `Write`.
- **Decisions:** D-RF2a, D-RF2b, D-RF2c.

### Task 5: Module availability (P0.1, D-RF1)
- **Changes:**
  - Extend `PageViewEntry` with `IReadOnlyList<Type> RequiredPorts`, filled in for the dead pages:

    | Page | Required ports |
    |---|---|
    | student-profile | `IProfileRepository` |
    | grades-sheets, grades-results | `IGradeStore` |
    | exams-schedule, exams-rooms | `IExamScheduleService` |
    | teachers-list | `ITeacherRepository`, `IAffiliationRepository` |
    | staff-attendance | `IStaffRecordsRepository`, `ISmallDomainRepository` |
    | timetable | `ITimetableQuery` |
    | reports-forms | `IReportRenderer` |

  - Add `IModuleAvailability.IsAvailable(Type port)` in App. It resolves the service and checks `is UnavailablePort` (the `DispatchProxy` type derives from it).
  - `ShellViewModel.RebuildSidebar` and `NavigateHomeAsync` filter out unavailable pages. `NavigateAsync` refuses them with `Nav.PageUnavailable`.
  - `StudentsStatusViewModel` disables export when `IStudentStatusExcelExporter` is unavailable.
- **Tests:**
  - A reflection test: for each page, walk the VM constructor parameters and one level of their constructor parameters. Every port bound to `UnavailablePort` in `AppComposition` must be listed in `RequiredPorts`. This catches drift when adapters land.
  - The shell hides those pages for admin and principal.
  - Navigating to one by id shows a toast.
  - Update `status.md`, where IDashboardQuery and IStageRuleSetStore are listed as unavailable but are wired.

### Task 6: Import pipeline boundary (P1.5, P2.8, empty-code rows)
- **Changes:**
  - `ImportPipeline` builds the effective context from `IActorProvider`: `CycleCode` from `RequireCycle`, `ActorUserId` from `actor.UserId`. A caller-supplied value that differs throws `AuthorizationException(Forbidden)`.
  - Catch only the expected failures, and rethrow `OperationCanceledException` and everything else:
    - reader I/O and format errors (`IOException`, `InvalidDataException`, and the reader libraries' format exceptions; list them explicitly);
    - `UserFacingException` subclasses;
    - `DbUpdateException` and `SqliteException`, mapped through `Infrastructure/Data/DbFailureClassifier`, which the App reaches through the existing error presenter path.
  - `StudentsCommitter` emits `RowReject(row.RowNumber, "CODE_REQUIRED")` for codes that normalize to empty, and carries `RowNumber` through `StudentBulkUpsert` so cycle-mismatch rejects point at the real row.
- **Tests:**
  - A mismatched context is rejected.
  - An unexpected `InvalidOperationException` from a committer propagates.
  - A row whose code is only apostrophes is counted as a reject, and the state is `PartiallySaved`.

### Task 7: Error contract, phase 1 (P1.6, D-RF11)
- **Changes:**
  - `AuthorizationException` messages become resx keys `Errors.AUTH_REQUIRED`, `Errors.FORBIDDEN` and `Errors.CYCLE_REQUIRED` (Arabic, plus French if a French resx exists).
  - `ErrorPresenter` resolves the existing virtual `UserFacingException.Code` (`Domain/Common/UserFacingException.cs`) to `Errors.{Code}` through `ILocalizer`. It falls back to `Message` only when no key exists. `AuthorizationException` already overrides `Code`.
  - `ImportFailure.Details` never contains `ex.Message`. Log the exception with an error id and put the id in `Details`. The VM shows localized text plus the id.
  - Extend `NoRawExceptionMessagesInTheUi` (`tests/Pencil2.App.Tests/Architecture/MvvmArchitectureTests.cs:116,203`) to also scan `src/Pencil2.Application` and `src/Pencil2.Infrastructure` for `.Message` flowing into user-facing records (`ImportFailure`, `*Result`, `*Failure`).
- **Tests:**
  - A viewer write shows the localized Arabic text, not English.
  - An import commit failure shows no exception text.
  - The scan fails on an injected sample.

### Task 8: Unsaved-changes protocol (N2, N3, D-RF5)
- **Changes:**
  - Add `INavigationService.CanLeaveAsync(ct)`, which runs the dirty confirm. Remove that confirm from `NavigateAsync`: the shell now calls `CanLeaveAsync` before navigating.
  - `SwitchCycleAsync` and `SwitchSchoolYearAsync` call `CanLeaveAsync` first. On refusal, they reset `SelectedCycle` and `SelectedSchoolYear` to the current values and return without touching the session.
  - `ShellWindow.OnClosing` calls `CanLeaveAsync` before `ShutdownCoordinator.RequestCloseAsync`. On refusal, the close is cancelled.
  - Fix `StudentProfileViewModel`: call `MarkDirty()` on tab edits, and pass the actor id instead of `UpdatedBy: null`.
- **Tests:**
  - With a dirty page, a cancelled cycle switch leaves the session cycle, the session year and the persisted identity year unchanged, and no activation handler runs.
  - A confirmed switch behaves as today.
  - Closing with a dirty page and cancelling keeps the window open and starts no backup.

### Task 9: Database lifecycle gate (P2.4, N14 exit part, D-RF8)
- **Changes:**
  - Add `DatabaseLifecycle` in `App/Services`.
    - It exposes `Task<IAsyncDisposable> EnterSharedAsync(ct)` and `EnterExclusiveAsync(ct)`, implemented with a `SemaphoreSlim`-based async reader/writer lock. Writer-preferring, so a waiting backup is not starved.
    - It exposes `State`.
  - `IUnitOfWork.ExecuteAsync` and page activation take the shared side. Simplest route: wrap `EfUnitOfWork` in a decorator registered in App, so Infrastructure stays unaware of it.
  - `EncryptedBackupService` create, restore and rotate are called by App code under the exclusive side.
  - `ShutdownCoordinator`:
    - It records the backup `Task` as soon as it starts. `OnExit` awaits that task, with a 30 s timeout, instead of starting a second backup.
    - It handles `Application.SessionEnding` by running the same path with the timeout.
  - Restore ends with "restart required": the app relaunches itself and exits. Remove `GC.Collect()` from restore once the gate guarantees no open connections.
- **Tests:**
  - An exclusive entry waits for an in-flight shared entry.
  - Shared entries wait while exclusive is held.
  - `OnExit` during a running close-backup does not start a second one.
  - Restore under the gate succeeds with a concurrent reader blocked.

### Task 10: Lock, logout and idle auto-lock (N4, D-RF6)
- **Depends on:** Tasks 8 and 9.
- **Changes:**
  - Add `SessionController` in App with `LockAsync(reason)` and `LogoutAsync()`. It:
    1. calls `CanLeaveAsync`, unless the reason is idle;
    2. takes the gate exclusively;
    3. calls `SessionContext.SignOut()`, `DatabaseKeySource.Clear()` and `SqliteConnection.ClearAllPools()`;
    4. disposes the current VM;
    5. hides the shell and shows `LoginWindow`.

    On success it re-runs `StartupCoordinator.UnlockAsync` (DPAPI) and `AppSession.InitializeAfterLoginAsync`, then rebuilds `ShellViewModel` with the new role. A cancelled login closes the app.
  - Add an idle monitor: `InputManager.PreProcessInput` resets a `TimeProvider` timer, and expiry calls `LockAsync(Idle)`.
  - Add the `autoLockMinutes` key to `AllowedSettingsKeys`, with validation 0–240.
  - Session revalidation: `UserAdminService.SetRoleAsync` and `SetDisabledAsync` targeting the signed-in user trigger `LockAsync`.
- **Tests:**
  - After lock, `IActorProvider.Current` is anonymous, `DatabaseKeySource.IsProvisioned` is false, and the previous VM is disposed.
  - Re-login as a different role rebuilds the sidebar for that role.
  - The idle timer fires at the configured minutes (`FakeTimeProvider`).
  - `autoLockMinutes = 0` never fires.

### Task 11: Login hardening and must-change-password (N5, N11, D-RF7, D-RF10)
- **Changes:**
  - Add `MustChangePassword` to `UserCredential`, and add the `PasswordChangeRequired` result code to `LoginResult`.
  - `LoginService` returns that result without calling `SignIn` until `CompletePasswordChangeAsync(userId, oldPassword, newPassword)` succeeds. That method hashes, clears the flag, and rewraps the key slot when the user owns it (same ordering as Task 12).
  - `LoginWindow` shows a change-password step.
  - Dummy-hash verification for unknown users.
  - `IUserCredentialStore.RegisterFailedAttemptAsync(userId, nowMs)` performs the atomic `UPDATE … SET attempts = attempts + 1` and returns the new record.
  - Negative elapsed time counts as expired in `LockoutPolicy`.
- **Tests:**
  - A reset user cannot reach the shell without changing the password.
  - Reusing the same password is refused.
  - The unknown-user path calls the hasher once (spy).
  - Two concurrent failed attempts count as 2.
  - A clock moved back an hour does not keep the account locked.

### Task 12: Password reset and last-admin atomicity (N6, Application F11)
- **Changes:**
  - `ResetPasswordAsync`:
    1. Hash first, outside any transaction.
    2. Inside one `_unit.ExecuteAsync`, write the hash and stage the rewrapped password slot as *pending*. Do this through new `StagePasswordAsync` and `PromoteStagedPasswordAsync` methods on the existing `IDatabaseKeyPasswordSlot` port (`UserAdmin.cs:89`), which replace `RewrapAsync`.
    3. After the unit commits, call `PromoteStagedPasswordAsync` with `CancellationToken.None`.
    4. If promotion fails, log it. The existing `UnlockVia` pending-promotion path covers the next unlock.
  - `SetRoleAsync` and `SetDisabledAsync` do the last-admin check and the update in one unit.
  - Throw `UserNotFound` (a new `UserAdminException` code) when the target is null.
  - Replace `StudentValidationException` in `UserAdmin` and `SettingsMinStores` with a new `ApplicationValidationException(code, message)`.
- **Tests:**
  - Hash write fails → key slot unchanged and old password still unlocks.
  - Promotion fails → next unlock with the new password promotes it.
  - Two concurrent demotions of the last two admins leave one admin.
  - Unknown id → `UserNotFound`.

### Task 13: Recovery key confirm-before-commit (P1.3, D-RF4)
- **Changes:**
  - Split `DatabaseKeyManager.RegenerateRecoveryKey`:
    - `StageRecoveryKey(dbKey) → string formattedKey` writes `Pending` with the new recovery slot only. It does not touch the DB key or the current slots.
    - `ConfirmRecoveryKey(dbKey)` performs the existing `Rotate` with the pending recovery slot, then promotes.
    - At unlock, an unconfirmed pending recovery slot (one with no pending DataKey) is dropped.
  - `StartupCoordinator`: regenerate calls Stage. `ConfirmRecoveryKeySavedAsync` calls Confirm, takes a pre-rotation backup through the lifecycle gate, and only then clears memory.
- **Tests:**
  - Stage, then restart without confirming: the old recovery key still unlocks and the new one does not.
  - Stage, then confirm: the new key unlocks, the old one fails, and the DB key has rotated.
  - Crash injection at each `FaultInjection` step of confirm still unlocks.

### Task 14: Portable, atomic backups (P1.2, N14 backup part, D-RF3)
- **Changes in `EncryptedBackupService`:**
  - Write `VACUUM INTO` to `<name>.db.partial`.
  - Validate and hash the partial file, opened read-only. Do not switch it to WAL mode.
  - Write the manifest to a temp file, then `File.Move`. Rename `.partial` to `.db` last. On any failure, delete the partial file and its sidecars.
  - Write the sidecar with the DPAPI slot plus the recovery slot (`DatabaseKeyManager.WriteBackupKeyFile`). The password slot is never included.
  - Restore:
    - swap from the *validated* temp copy, re-hashing it against the manifest;
    - handle `-wal`/`-shm` the same way in validation and restore;
    - when neither the live key nor the DPAPI slot opens the backup, prompt for the recovery key through a new `IRecoveryKeyPrompt` port;
    - re-key the staged copy to the current key.
  - Prune pre-restore safety copies with the existing `Rotate()` policy (keep the last 3).
  - Update `docs/dotnet-migration/threat-model.md`.
- **Tests:**
  - A cancelled or failed backup leaves no `.db` or `.partial` file.
  - A truncated manifest is never produced.
  - A backup restores under a different DPAPI scope with the recovery key. Simulate this by replacing the DPAPI slot in the sidecar with garbage.
  - The password slot is absent from the sidecar JSON.
  - After four restores, three pre-restore copies remain.

## Phase 2 — robustness

### Task 15: Navigation cancellation and UI-thread affinity (N12, N13)
- **Changes:**
  - The shell owns a `CancellationTokenSource` per navigation. `OnNavigated` cancels the previous one before activating the next page, and passes its token to `ActivateAsync`.
  - `ActivatePageCommand` drops `AllowConcurrentExecutions` in favour of cancel-then-run.
  - `PageViewModel` gets a protected `PageToken` that is cancelled on `Dispose`.
  - `WpfMessageService.Toast` marshals through `RunOnUi`.
  - `PageRegistry._overrideCache` becomes a `ConcurrentDictionary`, and the async lazy path uses `ConfigureAwait(true)`.
  - `AppSession` uses `ConfigureAwait(true)`, or a lock around the year fields.
- **Tests:**
  - Navigating A → B cancels A's activation token, and A's late failure produces no toast.
  - `Toast` called from a thread-pool thread adds the item on the dispatcher thread (use the WPF test collection).

### Task 16: DI validation and lifetimes (N16)
- **Changes:**
  - In `AppHostFactory`, call `UseDefaultServiceProvider(o => { o.ValidateOnBuild = true; o.ValidateScopes = true; })` in all environments.
  - Singletons that capture transient repositories (`AppSession`, `RepositoryPageAccessStore`) take `Func<T>` factories instead.
  - The Electron importer creates `SqliteImportTarget` through `ActivatorUtilities` and owns it with `await using`. Remove its DI registration.
- **Tests:** a composition test builds the real host with validation on and resolves every registered page VM.

### Task 17: Authorization exception types and grade binding (N9, N10)
- **Changes:**
  - Replace `UnauthorizedAccessException` with `AuthorizationException(Forbidden or CycleNotAllowed)` in:
    - `StudentCommands.AddMovementAsync`
    - `AppSession.SetActiveAsync`
    - `SessionRuleEditAuthorizer`, along with its catch.
  - Add a source-scan test that bans `new UnauthorizedAccessException` in `src` outside IO code.
  - `GradeService` drops the `cycleCode` and `actor` parameters. It binds both from `IActorProvider`, overwrites `filter.CycleCode` and `record.CycleCode`, and rejects a mismatch.
  - Fix the header comment in `GradeStore.cs`.
- **Tests:**
  - Foreign-cycle movement → `AuthorizationException`.
  - A grade list with another cycle's filter returns only the actor's cycle.

### Task 18: Atomic absence replace (N19)
- **Changes:**
  - In `ReplaceByYearAsync`, move the coverage check and owner resolution inside `_unit.ExecuteAsync`, and use `ResolveManyAsync`.
  - Override `ResolveManyAsync` in `EfAbsenceStudentResolver` with chunked `IN` queries, and make the interface method abstract.
  - `WithOwner` returns a new `Absence` instead of mutating its input. Do the same in `CorrespondenceService.SaveAsync`.
  - `CorrespondenceService`'s id fallback checks the school year.
- **Tests:**
  - A student soft-deleted between staging and commit fails the replace atomically.
  - Resolving 2,000 rows issues at most 4 queries (command-counting interceptor).
  - The input objects are unchanged after a rollback.

### Task 19: Staged import token (N18)
- **Changes:**
  - `PreviewAsync` returns an `ImportStage` token: an opaque id, plus held server-side in a singleton `ImportStageStore`:
    - the rows;
    - a SHA-256 of the file;
    - the review;
    - the bound context;
    - an expiry of 30 minutes.
  - `CommitAsync(token)` re-checks the file hash, re-runs the validator inside the commit unit, commits, and marks the token as used.
  - A second commit with the same token returns `ALREADY_COMMITTED`.
  - Readers return `IAsyncEnumerable<ImportRow>` where the validator allows it. Otherwise this is a follow-up note.
- **Tests:**
  - Double commit → `ALREADY_COMMITTED` and one audit row.
  - File changed after preview → `SOURCE_CHANGED`.
  - Expired token → `STAGE_EXPIRED`.

### Task 20: Electron importer durability and throughput (N20)
- **Changes:**
  - Write the unresolved-reference rows on the target's connection and transaction before `CommitAsync`, the way `SectionLevelBackfill` uses `_target.CreateCommand()`.
  - Per table, build and `Prepare()` one upsert command and one probe command per natural key in `BeginTableAsync`, and only set parameter values per row.
  - Record the timestamp reject's legacy key from the reader ordinal.
  - Drop `SqliteCacheMode.Shared` for the source database.
- **Tests:**
  - A forced failure in the worklist flush rolls back the whole import.
  - The existing golden importer tests pass unchanged.
  - A benchmark in `tests/…/Benchmarks` shows at least 2× fewer statement compiles. Assert on command count, not on time.

### Task 21: Audit retention and diff-only rows (P2.2, D-RF9)
- **Changes:**
  - `AuditSaveChangesInterceptor` writes only modified properties into Before/After for `Modified` entries, and always includes the key.
  - Add an `AuditRetentionService` in Infrastructure: chunked deletes older than the cutoff, plus one `Purged` row. It is started from App after startup, under the gate.
  - This is the one allowlisted bulk delete. Record it in `BulkWriteAllowlistTests` with the D-RF9 reason.
- **Tests:**
  - Updating one field writes only that field in Before/After.
  - Purging with 730 days deletes older rows, keeps newer ones, and writes one `Purged` row.
  - An unset setting uses 730.

### Task 22: Deterministic timing tests (P2.5)
- **Changes:**
  - `Debouncer` and `ShutdownCoordinator` take a `TimeProvider`. The production default is `TimeProvider.System`.
  - Tests use `Microsoft.Extensions.TimeProvider.Testing.FakeTimeProvider`. Pin it exactly in `Directory.Packages.props`, at the version matching the other `Microsoft.Extensions.*` packages.
  - Replace the real-time waits in these tests:
    - `TeachersViewModelListTests.SearchAppliesAfterDebounce`
    - `StudentsListViewModelTests:196`
    - `ShutdownCoordinatorTests:31,86`
    - `ShellViewModelTests:382` (make the poll fail loudly)
    - `DashboardTests:79`
    - `DebouncerTests:62,88`

    Use `FakeTimeProvider.Advance` or exposed completion tasks.
  - Add a source-scan test that bans `Task.Delay(` with a literal argument in test projects outside an allowlist.
- **Done when:** the full suite passes 3 times in a row.

## Phase 3 — structure and hygiene

### Task 23: Typed student patch and port split (P2.1)
- Split `IStudentRepository` into `IStudentReadPort`, `IStudentWritePort`, `IStudentFilePort`, `IStudentMovementPort` and `IStudentStatsPort`. `EfStudentRepository` may implement them all.
- Replace `UpdateFieldsAsync(IReadOnlyDictionary<string, object?>)` with `UpdateAsync(StudentPatch)`, where `StudentPatch` uses `Optional<T>` fields.
  - Validate in `StudentCommandService`.
  - Delete `ApplyField` and `TouchesFullName`.
- **Tests:** each patch field round-trips. An invalid date or status is rejected in Application with a code.

### Task 24: ID type unification (N17)
- `AuditableEntity.Id`, every FK and every port parameter become `long`.
- Add a migration. INTEGER columns are unchanged, so it should be model-only. Verify with `dotnet ef migrations add` that it produces no DDL, or only a snapshot change.
- Remove every `(int)` narrowing cast at the boundaries.
- **Tests:** the existing suite passes. A source scan finds no `(int)` cast on an `Id` property.

### Task 25: Single page catalog (P2.6)
- **Depends on:** Tasks 4 and 5.
- Merge `PageRegistry` defaults, `PageRegistrations` and `SidebarMenu` sections into one `PageCatalog`. Each entry carries:
  - id
  - title key
  - section
  - cycle scope
  - VM type
  - view type
  - required ports
  - visibility source (from `RoleCapabilities`)
- Derive the registry, the sidebar and the factories from the catalog, and assert consistency at startup.
- **Tests:** a duplicate id or an unknown section fails at startup in a test host.

### Task 26: Error contract, phase 2 (hardcoded text)
- Add a ratchet test that counts Arabic-script string literals in `src/Pencil2.Application`, `src/Pencil2.App` (`.cs` and `.xaml`) and `src/Pencil2.UI`.
  - The current count becomes the allowlist ceiling.
  - Every change must keep the count at or below the ceiling.
- Move these to resx, through `ILocalizer` or `{x:Static}`:
  - the App VM status and toast strings;
  - `AbsenceAnalyticsView.xaml`;
  - `UiText.cs`;
  - the Application validation messages, as code plus arguments.
- Lower the ceiling as you go. The target is 0 outside the `Roles.Labels` and reference-data seeds.

### Task 27: Hygiene sweep (P3)
One commit per bullet:
- Unify `Round2` into `GradeValues.Round2` (JS `Math.round` parity). Fix the `StudentRiskEngine` comment. Add tests for negative values and `x.xx5` values.
- `ImportNormalizer`:
  - `NormalizeKey` calls `FoldArabic`;
  - use `[GeneratedRegex]` fields;
  - treat a comma as a decimal separator only for a single comma followed by 1–2 digits;
  - accept Excel serials ≥ 1 with a sane upper bound and document the window;
  - handle `float`.
- `SettingsMinService.SetAsync`: add per-key value validators (JSON schema for the maps, an int range for the retention and auto-lock keys).
- Single instance:
  - use a `Local\` mutex named by a hash of the full `DbPath`;
  - a second launch shows a localized message and activates the first window through a named-pipe ping;
  - remove the unused events.
- Delete `AttadbirImportService` and `FetXmlParser`, or move them to a `tools/` migration project.
- Move `Pencil2.UI/Gallery` into a separate DEBUG-only project.
- Write a root `README.md` runbook: prerequisites, build, test, run, data dir, backup and restore, key recovery. Link the docs.
- Reconcile `docs/dotnet-migration/status.md` with `AppComposition`. Add a test that fails when a port listed as unavailable in `status.md` is wired.

## Follow-ups
(Implementers append items found during the work here, with file:line.)

- Task 1/2 (`UnavailablePort.cs:49`): the generic `Task.FromException<T>` method is resolved with
  `MakeGenericMethod` on every proxied call. Cache the closed generic per result type if an unavailable port ever
  becomes hot.
- Task 2 (`EfStudentRepository.cs:243`): `UpsertBulkAsync` now pre-loads by school year plus code, which is correct but
  can over-fetch when a code exists in several years. A targeted `(year, code)` pair query would be cheaper for very
  large imports.
- Task 4 (`Auth/PageAccess.cs`): the legacy matrix is retained only for `PageVisibilityParityTests`; delete both once the
  parity fixture has served its purpose.
- Task 4 (`Settings/SchoolIdentityViewModel.cs:117`, `Services/ReferenceDataComposition.cs:43`): both pre-login
  `CanWrite` getters catch `AuthorizationException` because `IActorProvider.Current` throws before login. Add a
  non-throwing `TryGetCurrent` (or a `NullActor`) to remove the exception-driven control flow.
- Task 4 (`SmallDomainService`): all small-domain writes are gated by `StaffWrite` because the only shipped editor is the
  staff page. Split into finer capabilities if another page starts editing those tables.
- Task 5 (`ModuleAvailabilityDriftTests.cs:23`): the allowlist is keyed by port type only; if a second page later needs one
  of the allowlisted ports as a required port, the test will not object until the page declares it.
- Task 8 (`Students/StudentsListViewModel.cs:534,564`): both page-initiated navigations call
  `INavigationService.NavigateAsync` directly, so they bypass `CanLeaveAsync`. The list page is not `IDirtyAware` today,
  but route future dirty pages through the shell guard instead of navigating from a page view-model.
- Task 8 (`StudentProfile/StudentProfileViewModel.cs:72`): `EditTab` is the only path that marks tab edits dirty, and
  `StudentProfile/Views/StudentProfileView.xaml` has no tab editors yet. Wire the eventual editors to `EditTab` rather
  than mutating `TabJson` directly, which cannot raise the dirty flag.
- Task 9 (`EfIdentityStores.cs:206`): the `new EfUnitOfWork(...)` fallback inside Infrastructure bypasses the App gate when
  a caller does not inject `IUnitOfWork`. It is only a constructor default, but audit retention (Task 21) and lock/logout
  (Task 10) must resolve the decorated unit and run under the gate explicitly.
- Task 9 (`Services/AppHostFactory.cs:110`): `EncryptedBackupService` is also registered as a concrete singleton beside the
  decorated `IBackupService`. New code must resolve `IBackupService`; make the concrete registration private to the
  composition once Task 14 no longer needs to inspect it.
- Task 13 (`DatabaseKeyManager.cs:425`): a fault after the "promoted" step throws to a caller that is still running
  after the DB has been rekeyed, leaving its in-memory `DatabaseKeySource` stale. A real process crash restarts and
  unlocks normally; this only affects fault-injection/edge handling.
- Review pass (2026-10-25, five-agent review): two singletons still capture transient stores —
  `StartupCoordinator` holds `ISchoolIdentityStore` (`StartupCoordinator.cs:47`) and `FirstRunSetupService` holds
  `IUserAdminStore` (`StartupCoordinator.cs:269`). Benign today (both stores lease per call); convert to `Func<T>`
  alongside the Task 16 pattern when either is next touched.
- Review pass: the login dummy hash hard-codes PBKDF2 600000 iterations independently of
  `PasswordHasher.Pbkdf2Iterations` (`LoginService.cs:93`). Add a drift test or share the constant, so raising the
  real iteration count cannot silently degrade the unknown-user timing equalization.
- Review pass (Task 19): `ImportStageStore` purges expired stages only inside `Register`, so a *committed* stage's row
  set stays in memory until the next preview; `PurgeExpired` also runs without the store gate, so it can race a claim
  (a later claim would see `STAGE_EXPIRED` instead of `ALREADY_COMMITTED`). Cap or purge committed stages on a timer
  if long sessions with large previews show memory pressure.
- Review pass (Task 1): the converted stores take an optional `AmbientDbScope?` constructor parameter. DI always
  injects the shared singleton, but a future manual construction that omits the argument silently gets an isolated
  scope (a second connection inside a unit). Consider making the argument required, or asserting
  `ReferenceEquals` with the DI scope in a composition test.
