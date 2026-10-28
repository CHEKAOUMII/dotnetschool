# Discovery decisions log (Phase 0)

Dated entries; G0 approval pending. Numbers D-001… are discovery-local.

| ID | Date | Decision | Basis |
|---|---|---|---|
| D-001 | 2026-10-08 | Real page count ≈ 47 + shells (timetable_body.html is a fragment; license/sync pages dropped) | inventory/pages.md |
| D-002 | 2026-10-08 | DROP ≈ 29 IPC channels (sync, licensing, ownerTelemetry, updater); ~19 pending G0 (diagnostics, appAdmin, supportSessions, systemTags) | inventory/channels.md |
| D-003 | 2026-10-08 | Timetable DB (`timetable_data`) is SSOT over localStorage | inventory/state.md |
| D-004 | 2026-10-08 | Soft-delete classes assigned (core/ref/transient/drop); users disable-never-delete; notifications/login_attempts re-implemented, not ported | inventory/soft-delete.md |
| D-005 | 2026-10-08 | Re-creating soft-deleted unique keys becomes allowed (partial uniques) — behavioral change, owner-visible | inventory/soft-delete.md |
| D-006 | 2026-10-08 | Timestamp conversion table adopted for F10 (UTC text / epoch-ms / datetime('now') / rejects) | inventory/timestamps.md |
| D-007 | 2026-10-08 | `subjectCoefficientMappings:v1` ignored on import (rollback-only) | inventory/state.md, plan §7 |
| D-008 | 2026-10-08 | schema.final.sql is RECONSTRUCTED (static extraction), not a live dump; live dump owed during F10 | mapping.md + file header |
| D-009 | 2026-10-08 | Table verdicts: ~45 KEEP, ~20 DROP, 2 MERGE pairs, renames (see mapping.md) | mapping.md |
| D-010 | 2026-10-08 | Medical-cert range expansion unlocated; absence entry UI unlocated — M2 spike required, no default set | rules/absence.md |
| D-011 | 2026-10-08 | Scrypt params verified: N=16384, r=8, p=1, 16B salt, 64B key, `scrypt$salt$hash` | inventory/auth.md |
| D-012 | 2026-10-08 | §5 module order confirmed; §9.2 defaults restated + D1–D6 for G0 | risks.md, questions.md |

## G0 checklist (owner sign-off)

- [ ] Inventory reviewed (pages/channels/mapping/schema/risks/questions/decisions).
- [ ] Legal gate P0.14 outcome recorded (→ legal.md, other package).
- [ ] §9.2 + D1–D6 answered or defaulted.
- [ ] `electron-spec-baseline` tag created (→ inventory/freeze.md).

## Earlier review-fix pass decisions (D-ERF*)

- D-ERF1: Repositories/stores are **transient** (they only hold the singleton `IDbContextFactory`); the WPF host has no
  request scope, so scoped registrations would silently become singletons.
- D-ERF2: Ports without an adapter are bound to `UnavailablePort<T>` (fail closed, never fake data) instead of being left
  unregistered, so a missing adapter cannot crash DI resolution at navigation time.
- D-ERF3: Data folder (DB, key file, backups) is derived from `DbPath`, not hard-coded to `%LOCALAPPDATA%`.
- D-ERF4: `VACUUM INTO` from a keyed SQLCipher DB already yields an encrypted copy; the backup service only rekeys when a
  provider produced plaintext (previously it always rekeyed and failed). Probe connections no longer stay pooled
  (they locked the backup file).
- D-ERF5: Importer NULL coercion for NOT NULL target columns is counted per table and reported; relaxing the model per
  field is an open decision.
- D-ERF6: `System.Security.Cryptography.ProtectedData` is an explicit package reference (DPAPI slot); `EF.Design` is
  `PrivateAssets=all`.

## Hardening pass decisions (D-HP*)

- D-HP1: Changing the admin password or regenerating the recovery key **rotates the DB key** (`keys.json` v2, Pending
  slots, crash-safe promote). Old passwords/keys.json copies no longer open the live DB. Backups remain readable with
  the key sidecar captured at backup time (restore re-keys them to the current key). v2 wraps a stable random master
  key; because the recovery secret is never kept in memory, a password change cannot rewrap the recovery slot, so the
  master is stable. Consequence: an old keys.json plus the old password reveals the master, but not the current data
  key; opening the live DB still requires the current key file. Documented in `threat-model.md`.
- D-HP2: Restore falls back to the `*.keys.json` sidecar captured with the backup. The sidecar is read-only and
  unlocked through its DPAPI slot (pending keys included), never promoted; the staged copy is rekeyed to the current
  live key before the swap, so the live `keys.json` is unchanged. A missing/tampered sidecar is a clean validation
  failure. Restore also refuses a backup whose newest migration id is newer than the newest migration compiled into
  the app (ordinal id comparison); a backup with no `__EFMigrationsHistory` is treated as unknown and allowed.
  Threat model: `threat-model.md`.
- D-HP3: The audit interceptor owns the write transaction for audited changes and saves twice: entities first, then
  audit rows built from post-save values. A `Created` row therefore carries the database-generated key (and the
  `AfterJson` id) instead of EF's temporary value; a failure in the second save rolls the first one back, while an
  existing external transaction is joined and never committed by the interceptor. Saves with no audited changes keep
  the normal single-save path. `ICurrentUser.UserId` and `AuditLogEntry.ActorUserId` are `long?` (user ids are
  `long`); `SessionCurrentUser` is verified as the production registration. `0001_Baseline` was regenerated with the
  new audit actor type (id `20261021023935_0001_Baseline`).
- D-HP4: Identity, access and settings tables are audited: `UserAccount`, `UserCycleAccessRow`, `SettingRow`,
  `SchoolIdentityRow` and `PageRoleAccessRow` implement `IAudited`. Composite keys are written in metadata order as
  `UserId|CycleCode` and `PageKey|Role`. `UserAccount.PasswordHash` is marked with the Infrastructure-only EF
  annotation `Audit:Redacted`; Before/After store `"***"`, never the hash, and Domain stays annotation-free.
  `LoginAttemptRow` is deliberately not audited (high-frequency lockout state, not an administrative identity change),
  while `TouchLastLoginAsync` does appear as a `UserAccount` update. Committed import runs write exactly one `Imported`
  row: the Electron database importer inserts it in `SqliteImportTarget.CommitAsync` inside the import transaction
  (`EntityId = "ElectronDb"`, counts summary in `AfterJson`), and the Import Center pipeline writes one through
  `IImportAuditSink`/`EfImportAuditSink` after the committer returns (`EntityId` = import kind). Preview/dry runs and
  no-op Import Center runs write none. The Import Center event is not yet atomic with its committer; a unit of work
  (Task 10) can fold it into the same transaction.
- D-HP5: Soft-deletable rule rows are no longer hard-deleted. `Reset*ToOfficialAsync` and the `RuleProvisioner`
  retire paths use tracked `Remove`, so the interceptor writes `deleted_at` and the rows survive as history;
  `rule_change_log` rows and the reported inserted/updated/deleted counts are unchanged. The natural-key UNIQUE
  indexes on `subject_coefficients`, `exam_count_rules` and `subject_weight_rules` are now partial
  (`deleted_at IS NULL`), so a reset custom value can be re-added under the same key. Official rows already
  soft-deleted are still never resurrected (existing policy): a key retired by one seed that reappears in a later
  seed for the same year stays inactive; the next school year builds a fresh set from the current seed. A
  source-scan test rejects any non-allowlisted `ExecuteDelete`/`ExecuteUpdate` in Infrastructure. Baseline
  regenerated as `20261021034657_0001_Baseline`.
- D-HP6: Authorization has one implementation, `AccessPolicy`, replacing the three role copies (`ActorContext`,
  `ImportContext.CanWrite`, `SettingsMinStores`). `Permission.Write`/`ImportWrite` keep Electron `handleWrite`
  parity: any non-empty role set writes except a viewer-only set; a mixed viewer+other set writes; an empty set is
  denied. `Admin`/`UserAdmin` require admin (case-insensitive); `RuleEdit` allows admin, principal or developer,
  including the `director`/`staff` aliases (case-insensitive). Failures throw `AuthorizationException` with stable
  codes `AUTH_REQUIRED`/`FORBIDDEN`/`CYCLE_REQUIRED` instead of `UnauthorizedAccessException` or
  `StudentValidationException`; the existing message texts are preserved, including the Arabic missing-cycle
  message. `ActorContext`/`IActorProvider` moved to `Pencil2.Application.Auth`; `StudentCommandService`,
  `StudentQueryService`, `StudentListQueryService` and `StudentCardQuery` resolve the actor from the injected
  provider, so their public methods no longer accept an actor or cycle from callers, and the student VMs no longer
  pass one. Every student write checks the role before repository access, and a denied write surfaces as a toast.
  A reflection architecture test requires public Application write services to inject `IActorProvider` or appear on
  a Task 12 allowlist (the twelve not-yet-converted services, including settings/user administration and the import
  pipeline, which keeps `ImportContext.CanWrite` until Task 12).
- D-HP7: `IUnitOfWork` (`Pencil2.Application.Data`) is the transaction boundary. `EfUnitOfWork` opens one context and
  one transaction and publishes them through the singleton `AmbientDbScope` (`AsyncLocal`, per async flow).
  Converted repositories/stores lease that context via `DbContextLease` instead of creating their own; outside a unit
  the lease owns a short-lived context, so standalone behavior and transient repository lifetimes are unchanged.
  Nested units join the outer unit without a savepoint or commit, so an inner failure propagates to the outer work.
  Audit rows share the unit transaction and roll back with it. `EfUserAdminStore.CreateAsync` and
  `SetCycleAccessAsync` now run through the unit instead of opening their own transaction, so a caller's unit includes
  them (Task 13 later moved password hashing outside the unit). `EfAbsenceStudentResolver` keeps its synchronous
  API until Task 11 but leases; `EfAbsenceRepository` keeps its own context/`RunInTransaction` until Task 11. Work
  inside one unit must stay sequential (one `DbContext` is not thread-safe).
- D-HP8: Absences and correspondence are fully async and actor-scoped. `IAbsenceRepository`,
  `ICorrespondenceRepository` and `IAbsenceStudentResolver` take a `CancellationToken`, lease the ambient
  unit-of-work context, and no longer expose `RunInTransaction`; read queries are `AsNoTracking`. `AbsenceService`
  and `CorrespondenceService` resolve the cycle from `IActorProvider` (never from caller input) and require
  `Permission.Write` on every write, so a viewer is refused with `FORBIDDEN` exactly like Electron `handleWrite`.
  `SaveOne`, `SaveBulk` and `ReplaceByYear` each run in one `IUnitOfWork`, so a mid-batch validation/upsert failure
  rolls back every prior row and `ReplaceByYear`'s delete is atomic with its upserts. A row's payload cycle is
  ignored: the resolved student owner stamps the authoritative cycle. The correspondence id fallback previously
  passed the school year into the resolver's cycle parameter; it now passes the actor cycle and enforces the same
  foreign-cycle check as the code path. The absence/analytics/correspondence VMs await the services and no longer
  take a cycle constructor argument; the weekly sheet keeps one for the roster query. Tests cover viewer-forbidden
  on every write, `CYCLE_REQUIRED`, actor-cycle stamping, and real-SQLCipher rollback of bulk/replace writes.


- D-HP9: The Task 12 conversion removes the remaining caller-supplied actors and role copies. Teacher, affiliation,
  staff-record, small-domain, profile, grade, orientation, stage-transition, settings, user-admin, import and
  reference-data write paths inject `IActorProvider` and call `AccessPolicy` before validation or repository access,
  so a denied write can never surface as a port/`UnavailablePort` failure. Mapping: teacher add/update -> `Write`,
  teacher delete -> `Admin` (Electron parity), affiliation/staff/small-domain/profile/grade/orientation/
  stage-transition -> `Write`, `SettingsMinService.SetAsync` -> `Admin`, `SetSchoolYearAsync` -> `Write`,
  `UserAdminService` (including reads) -> `UserAdmin`, `ImportPipeline.CommitAsync` -> `ImportWrite`, and
  `EfReferenceDataService` writes -> `RuleEdit`. `ProfileTabService.SaveTab` takes the cycle from the actor and
  requires it (`CYCLE_REQUIRED`); `CycleCode` was removed from `SaveTabRequest`/`SaveRiskSnapshotRequest`, and the
  risk snapshot stays year/student-scoped because its port has no cycle parameter. `ImportContext` keeps only the
  data a validator/committer needs (`SchoolYear`, `InstitutionCode`, `CycleCode`, `ActorUserId`, `LastImportUtc`,
  `InstitutionName`) and loses `Roles`/`CanWrite`; the pipeline authorizes, and the Import Center `CanWrite` getter
  fails closed before login. `IRuleEditAuthorizer` remains only as a UI-gating seam and delegates to `AccessPolicy`.
  The architecture allowlist is down to `StudentsCommitter` and `StudentStatusCommitter`, justified as
  pipeline-owned commit steps that run after the pipeline's `ImportWrite` check. New tests cover viewer-forbidden
  on every converted write method plus the profile `CYCLE_REQUIRED` case.

- D-HP10: Student movement orchestration moved from the repository into `StudentCommandService`. The student port now
  exposes `ExistsInAnyCycleAsync`, `InsertMovementAsync`, `UpdateSectionAsync` and `UpdateStatusAsync` instead of a
  combined write; the service resolves the owner with `GetByCodeAsync` (cycle-scoped) and distinguishes an unknown
  code (`StudentValidationException`) from a foreign-cycle owner (`UnauthorizedAccessException`) inside the same unit,
  then stamps `StudentId`/`CycleCode` and applies the internal-section or departure/arrival status side-effect.
  A side-effect failure rolls back the movement and vice versa; tests prove both directions on a real SQLCipher file.
  `DeleteByYearAsync` now runs its soft-delete inside `IUnitOfWork`, and the port documents that future module
  cascades must contribute to the same unit; a forced follow-up cascade failure leaves the year intact. Password
  hashing in `EfUserAdminStore.CreateAsync` now happens before the unit opens (scrypt/PBKDF2 never holds the SQLite
  write lock), verified with a hasher that records whether it ran while a tracking unit was active. `LoginService`
  stamps last-login through `IUserCredentialStore.TouchLastLoginAsync` after a successful verify/rehash, so the App
  composition root no longer resolves the concrete `EfUserCredentialStore`; failed logins never touch the timestamp.
- D-HP11: MVVM foundation. `CommunityToolkit.Mvvm` 8.4.0 is pinned in `Directory.Packages.props` and referenced from
  `Pencil2.App` only. `Common/Mvvm` holds `PageViewModel` (`ObservableObject` + `IDirtyAware`, ref-counted `IsBusy`,
  `IsDirty`/`MarkDirty`/`MarkClean`), `GuardedCommand`/`GuardedCommand<T>` (failures go to `ICommandErrorSink`,
  `OperationCanceledException` is ignored, the command is re-executable), `CommandErrorSink` (Serilog plus an error
  toast) and `Debouncer` (coalesced actions, observed exceptions). `ExceptionTriage.IsRecoverable` keeps the shell
  alive with a toast only for `ModuleNotAvailableException`, `AuthorizationException`, the student/absence validation
  exceptions, `CycleAccessException` and cancellation; any other UI-thread exception shows a fatal dialog and shuts
  down with exit code 1 (previously every unhandled exception was marked handled and toasted). `ICycleProvider`,
  `ISchoolYearProvider` and `ISchoolYearActivationHooks` moved to `Common/Session`, `IUserPrompts` to `Common`.
  `INavigationService.CurrentViewModel` replaces the `is NavigationService` cast. `ShellViewModel` is a
  `PageViewModel` whose navigation/cycle/year/activation/refresh work runs through guarded commands, and the shell
  `SelectionChanged` handlers are synchronous delegations to those commands, so shell failures toast instead of going
  unobserved. The dead `SingleInstanceService` DI registration is gone (`App` constructs it directly). The
  hand-written shell `RelayCommand` moved verbatim to `Shell/AsyncCommand.cs` as a shim for its remaining consumers
  (ImportCenter, Teachers, StudentProfile, StudentsStatus) until Task 17; the shell `ViewModelBase` is gone because
  only the shell used it. Source-scan architecture tests ban new hand-written `ICommand` types, `async void` outside
  WPF event handlers, and `_ = XAsync()` fire-and-forget, with D-HP11 allowlists for the Tasks 15–17 offenders.
- D-HP12: Students MVVM migration. `StudentsListViewModel`, `StudentCardViewModel`, `StudentEditorViewModel`,
  `StudentsStatusViewModel`, `StudentMovementsViewModel` and `StudentFilesViewModel` are now `PageViewModel`s with
  guarded commands, and the Students `ViewModelBase`/`AsyncRelayCommand`/`ParameterizedCommand` are deleted. The
  Settings VMs (`SchoolIdentity`, `Setup`, `UsersAdmin`) consumed the Students kit, so they migrated in this task too
  even though the plan did not list them. Failures that escape a Students/Settings command body now reach the error
  sink (toast) instead of dying in `async void` handlers; method-level toasts, busy handling and XAML bindings are
  unchanged. The list debounce is the shared `Debouncer` (same 300 ms, `Cancel` added for the immediate-search paths),
  the `SchoolYear` reload goes through the guarded load command (a reload requested mid-load is now dropped instead of
  overlapping), and the list VM is `IDisposable` so navigation cancels a pending search. Constructor fallbacks are
  gone: `IStudentCardQuery` and `IStudentListPrintService` are registered in DI (`IStudentListQueryService` and
  `IStudentListFilterStore` already were), resolving the same implementations the fallbacks constructed, so production
  behavior is identical. The profile jump reads `INavigationService.CurrentViewModel` without a cast. The Students
  architecture-test allowlist entries are removed; failure-path tests cover service-throws → toast + busy reset on
  the list (delete/print/card/navigation), card, editor and status VMs.
- D-HP13: Absences/Correspondence/Teachers/Staff/Profile/Grades/Worklist MVVM migration. `AbsencesViewModel`,
  `AbsenceWeeklyViewModel`, `AbsenceAnalyticsViewModel`, `CorrespondenceViewModel`, `TeachersViewModel`,
  `TeacherDetailViewModel`, `TeacherEditorViewModel`, `StaffViewModel`, `StudentProfileViewModel`,
  `GradesSheetsViewModel`, `GradesResultsViewModel` and `UnresolvedWorklistViewModel` are now `PageViewModel`s with
  `BeginBusy` busy handling. The command-less VMs gained guarded commands for their load paths (`RefreshCommand`)
  plus typed commands for single-parameter writes (absence save/delete, correspondence save/mark-printed, staff
  notification refresh); multi-parameter flows stay methods. Absence/correspondence/analytics/weekly methods keep
  propagating failures (busy always resets) and the command path reports them to the error sink. Grades/worklist
  command failures now reach the sink (log + toast) instead of the `AsyncCommand` error callback that only set
  `StatusMessage`. `Task.Run` stays around the synchronous teacher/staff/profile services with UI-thread
  continuations; the async absence/correspondence/grade/worklist services are awaited directly. Command predicates
  are preserved and refreshed through an `OnPropertyChanged` override (busy/selection/page changes), replacing the
  shim's `CommandManager.RequerySuggested` behavior; the teachers search debounce is the shared `Debouncer` (150 ms)
  and the list VM is `IDisposable`. `StudentProfileViewModel` mirrors `HasUnsavedChanges` into the base `IsDirty` for
  the navigation guard, and `GradeRowViewModel` is a toolkit `ObservableObject`. Architecture-test allowlists now
  retain only the ImportCenter fire-and-forget entries for Task 17. New tests cover load/save/failure/busy for the
  four absence/correspondence VMs; existing teacher/staff/profile/grades tests pass after adding the error-sink
  argument.
- D-HP14: Dashboard/ImportCenter/Exams/Timetable/StageRules migration and old-kit removal. `DashboardViewModel`,
  `ExamsScheduleViewModel`, `ExamsRoomsViewModel`, `ProctorsViewModel`, `TimetableViewModel`, `ReportsViewModel`
  (also on the Timetable kit, migrated though unlisted), `ImportCenterViewModel`, `ImportTypeCardViewModel`,
  `DepartedStudentItem` and `StageRulesViewModel` are now toolkit-based with guarded commands; `Timetable/
  ViewModelKit.cs` and `Shell/AsyncCommand.cs` (shim plus async command) are deleted with their tests. ImportCenter
  loads through `IPageActivation` instead of a constructor fire-and-forget and reports busy during refresh; its card
  selection command is a guarded command and predicate refresh runs through a blanket `OnPropertyChanged` override
  (same for the 14 StageRules commands). StageRules failures that escape a command now reach the error sink instead
  of only setting `StatusMessage`. `LoginWindow` delegates to a new `LoginViewModel.LoginCommand` (password travels
  as a `LoginRequest` parameter because `PasswordBox` cannot bind; unexpected failures keep showing the generic error
  text since the pre-shell window has no toast surface), and `StudentCardDialog` awaits the card's guarded
  `LoadCommand`, so the only remaining `async void` methods are the three permanently allowlisted WPF handlers plus
  the application startup override. Page-by-page contract tests cover exams/timetable/reports/login and import-center
  activation.
- D-HP15: `ShutdownCoordinator` owns the exit backup. The first `ShellWindow.Closing` is cancelled synchronously
  (cancelling after the backup await would let the window close first), a «جارٍ إنشاء نسخة احتياطية» overlay binds
  to the new `ShellViewModel.IsShutdownBusy`, `CreateBackupAsync` runs on a pool thread, and the window is closed
  again afterwards — the re-entrant close proceeds via a synchronous `IsCompleted` fast path. A backup failure is
  logged but still closes; a second close while the backup runs is ignored. `OnExit` keeps only the no-window
  fallback (exits that never showed the shell); it does not retry a failed coordinator backup. The new `async void`
  `OnClosing` handler is permanently allowlisted as a WPF event handler. Tests use a fake backup plus one STA test
  with a real window (no `Application` instance, so a shut-down one from another test cannot break it).
- D-HP16: post-review security/correctness fixes. Key changes return the rotated DB key and the password-slot sync
  plus first-run recovery generation provision it into `DatabaseKeySource` before zeroing their copies, so a second
  rotation cannot verify against a stale buffer; backup sidecars are DPAPI-only (password/recovery slots, including
  pending slots, are stripped) and restore accepts that shape. Import audit rows join the import's
  `IUnitOfWork`/ambient transaction and an audit sink without a unit now fails closed at construction. Actor ids are
  `long` end to end for import/notifications/exams. Soft-delete conversion stamps `UpdatedAt`, seven unique indexes
  are partial on `deleted_at IS NULL`, raw SQLite upserts carry the matching conflict predicate, and a migration test
  applies the change to a baseline database as well as a fresh one. Absence bulk and year-replacement writes batch the
  upsert in the same unit (owner resolution stays per-row there); the 5,000-row bulk path measured 2.44 s. The stable-master residual remains D-HP1 in the threat model; full new-master/ECDH
  recovery-slot recovery is not implemented.

## Error-handling pass decisions (D-EH*)

- D-EH1: user-facing failures derive from `UserFacingException` (Domain.Common), establishing an explicit hierarchy
  for expected failures whose messages are written for end users and safe to show as-is. `UserFacingException` exposes
  an optional `virtual string? Code => null`. `BusinessRuleException` is a sealed subclass for business-rule refusals
  when no specific type fits. Existing expected types rebased to `UserFacingException`: `StudentValidationException`
  (Domain), `AuthorizationException` (Application), `CycleAccess.CycleAccessException` (Application),
  `AbsenceValidationException` (Application), and `ModuleNotAvailableException` (App, previously an
  `InvalidOperationException`, now carrying code `"MODULE_NOT_AVAILABLE"`). Reclassified throw sites:
  `AbsenceService.ValidateRow` now calls `AbsenceMonth.IsValid(month)` and throws `AbsenceValidationException` with
  code `"INVALID_MONTH"` (replacing `AbsenceMonth.Validate` which threw `ArgumentException` with parameter names);
  `StartupCoordinator.EnsurePreMigrationBackupAsync` wraps pre-migration backup failures in `BusinessRuleException`
  with code `"PRE_MIGRATION_BACKUP_FAILED"`; `FirstRunSetup.CreateInitialAdminAsync` throws `BusinessRuleException` for
  empty admin name, short password, and re-run refusal with code `"SETUP_ALREADY_DONE"`; `DashboardViewModel` throws
  `BusinessRuleException` when school year or cycle is empty. Invariant and unexpected exceptions (such as unopened
  database errors, key unlocks, reference data errors, and `AbsenceMonth.Validate`) remain standard system exceptions.
- D-EH2: `DbFailureClassifier` (Infrastructure.Data) classifies single SQLite/EF exceptions into `DbFailure` categories
  (Busy, ReadOnly, DiskFull, Damaged, Duplicate, RelatedRecord, InvalidData, ConcurrentChange) without walking the inner chain,
  using `SQLitePCL.raw` error codes with message-prefix fallback when `SqliteExtendedErrorCode` is unpopulated or equals
  generic `SQLITE_CONSTRAINT` (19). `ErrorClassifier` (App.Common.Errors) provides pure classification into `ErrorKind`
  (Cancelled, Expected, Known, Unexpected) with unwrapping for `AggregateException` (flattened; all-cancellations classified
  as Cancelled, otherwise first non-cancellation unwrapped) and `TargetInvocationException`. Known failures walk the exception
  chain and map DB failures to `KnownFailureKeys`, `UnauthorizedAccessException` to `Error.FileAccessDenied`, and Win32
  `IOException` sharing/lock violations (32/33) to `Error.FileInUse` and disk-full codes (39/112) to `Error.DiskFull`.
  `ExceptionTriage.IsRecoverable` delegates to `ErrorClassifier.Classify(exception).Kind is not ErrorKind.Unexpected`,
  treating Known failures as recoverable on the UI thread while preserving fatal invariant enforcement.
- D-EH3: UI failure toast and error presentation policy. Unified in `CommandErrorSink` (App.Common.Mvvm) and `ErrorPresenter`
  (App.Common.Errors). Cancellations (`ErrorKind.Cancelled`) are completely ignored (no toast, no log). Expected failures
  (`ErrorKind.Expected`, derived from `UserFacingException`) toast at `MessageSeverity.Warning` (previously `MessageSeverity.Error`)
  with the exception message as-is (falling back to `ErrorUnexpected` if blank) and log one `Information` event with the exception
  type name, machine code, and user message (no exception attached). Known failures (`ErrorKind.Known`) and Unexpected failures
  (`ErrorKind.Unexpected`) generate a short random reference ID (8 uppercase hex characters via `Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()`),
  log the full exception chain as `Error` with `ErrorId` and message key, and toast at `MessageSeverity.Error` with localized
  text plus `(رقم المرجع: {0})` / `(Référence : {0})`. Raw internal exception messages are no longer displayed to users for
  unexpected failures (superseding M12). `ICommandErrorSink` adds `Describe(Exception)` returning a `UserError` record for pages
  that render inline status without toasting, and `PageViewModel` exposes `ReportError`/`DescribeError` helpers.
- D-EH4: Bootstrap logging, unified fatal and startup messages, and AppDomain termination flush. `AppLogging` (App.Services)
  provides `CreateBootstrapLogger` (configuring `ReloadableLogger` with daily rolling file sink and debug output) called as the first
  statement of `App.OnStartup` (wrapped in try/catch to ensure logging failure never aborts startup), ensuring single-instance
  checks and startup failures before host build are recorded in the process daily log file. `AppHostFactory.Create` reuses
  `AppLogging.ConfigureFileSink` and `AppLogging.ResolveLogPath`, preventing host and bootstrap file sinks from drifting.
  `AttachGlobalHandlers` takes `ICommandErrorSink` instead of `IMessageService`: recoverable dispatcher exceptions are routed
  to `errors.Report(e.Exception)`, while fatal UI exceptions are described via `errors.Describe`, logged as Fatal with `ErrorId`,
  and displayed in an RTL MessageBox using `AppHostFactory.FatalMessage` (`Error.Fatal` + `ReferenceSuffix`) before `Shutdown(1)`.
  Terminating `AppDomain.UnhandledException` calls `Log.CloseAndFlush()`. The startup catch presents errors via `ErrorPresenter.Present`,
  logs Fatal with `ErrorId`, and shows `AppHostFactory.StartupFailureMessage` (`Error.StartupFailed` + newline + `error.Message`),
  removing the previous raw Arabic string and unhandled exception details (M12 deleted).
- D-EH5: Pre-shell modal dialog fallback and safe dialog owner resolution. `WpfMessageService` adds `EnableDialogFallback()`
  and `NoSurfaceFallback` action. In `Toast`, if there are no `ToastRaised` subscribers (e.g. before `ShellViewModel` is created),
  Warning and Error toasts invoke `NoSurfaceFallback` to show an RTL modal `DialogWindow` (configured with `Dialog.ErrorTitle` /
  `Dialog.WarningTitle`, `DialogSeverity.Danger` / `Warning`, and `DialogConfirmInfo`), while Info and Success toasts are logged at
  Debug level and dropped. Opt-in fallback is enabled in `App.OnStartup` after handlers are attached, preventing unit tests from
  accidentally popping modal dialogs. `CreateDialog` owner selection checks `Application.Current.Windows` for an active window,
  falling back to `MainWindow` only if `IsVisible`, and centers on screen if no valid owner exists (avoiding WPF crashes when
  setting a closed/closing setup or unlock window as owner).
- D-EH6: Guard every sync command. All commands are guarded, sync included. `PageViewModel` introduces `GuardedSyncCommand`
  (non-generic and generic overloads) returning `IRelayCommand` / `IRelayCommand<T>`, which catches exceptions and routes them
  to `_errorSink.Report(ex)` while ignoring `OperationCanceledException` (does not manage busy count, as sync commands are instantaneous).
  All 17 direct CommunityToolkit command constructions across `PageViewModel` subclasses (`ImportCenterViewModel`, `TeachersViewModel`,
  `TeacherEditorViewModel`, `TeacherDetailViewModel`, `StudentsStatusViewModel`, and `ShellViewModel`) are converted to `GuardedSyncCommand`.
  `MvvmArchitectureTests.NoDirectToolkitCommandConstruction` enforces with regex `\bnew\s+(?:[\w.]+\.)?(?:Async)?RelayCommand\b` that no direct
  toolkit command construction exists in `src/Pencil2.App` outside `PageViewModel.cs` (allowlisted with count 4 under D-EH6).
- D-EH7: Local catch block sweep and inline status failure policy. Every UI-reaching `catch (Exception ex)` block logs
  through the unified error policy and displays policy text instead of raw internal exception messages. 26 local catches
  across ViewModels (`StudentFilesViewModel`, `StudentEditorViewModel`, `StudentCardViewModel`, `StudentsStatusViewModel`,
  `StudentsListViewModel`, `StudentMovementsViewModel`, `UsersAdminViewModel`, `SetupViewModel`, `SchoolIdentityViewModel`)
  are routed to `ReportError(ex)` (`_errorSink.Report(ex)`), preserving existing busy reset and local state while
  toasting policy copy (Warning for expected exceptions, localized copy + reference ID for known/unexpected). 13 raw inline
  status sites (`ImportCenterViewModel`, `UnresolvedWorklistViewModel`, `StageRulesViewModel`, `StaffViewModel`,
  `PrintPreviewService`) call `DescribeError(ex)` and set `error.Message` (leaving status unchanged on `Cancelled`).
  Friendly-copy pages (`DashboardViewModel`, `TeachersViewModel`, `StudentsListViewModel`) append `error.ReferenceSuffix`
  (or display `error.Message` for expected failures), ensuring no failure is silent. Empty and bare catches in `Messaging.cs`,
  `ImportNormalizer`, `ImportPipeline`, and `MassarTemplateMatcher` are narrowed to the specific expected exceptions.
  Architecture test `MvvmArchitectureTests.NoRawExceptionMessagesInTheUi` enforces that `\b(?:ex|exception)\.Message\b`
  appears nowhere in `src/Pencil2.App` outside the single allowlisted unlock loop in `StartupCoordinator.cs` (count 1 under D-EH7).

## Review-fixes pass decisions (D-RF*)

- D-RF1: Module availability is fail-closed. A page whose required ports resolve to `UnavailablePort` is hidden from the
  sidebar and refused by navigation for every role (`Nav.PageUnavailable`); partially available pages stay visible with
  only the dead action disabled (students-status Excel export). `PageViewEntry.RequiredPorts` declares the gating ports and
  `ModuleAvailabilityDriftTests` reflects over each view-model constructor (plus one level of concrete services) so a port
  that lands or dies without a page-table update fails the suite. `IStudentStatusExcelExporter`, `IOrientationRepository`
  and `IStageTransitionRepository` are allowlisted as non-page-gating because they gate an action or have no shipped page.
- D-RF2: One capability model. `Capability` (a readonly record struct, so `PageView(pageId)` can carry data) and the
  `RoleCapabilities` matrix live in Application; page visibility and service authorization both read that table. Unknown or
  empty role sets get no capabilities (fail closed), mixed sets get the union, and `admin`/`developer` get everything.
  `Permission` and `HasWriteRole` are deleted; `AccessPolicy.Require(actor, Capability)` is the only entry point. The legacy
  `PageAccess` matrix remains only as the Electron-parity fixture for `PageVisibilityParityTests`.
- D-RF2a: Write capabilities are least privilege. `StudentsWrite` is limited to the register roles (principal, supervisor,
  external-guardian, admin-assistant), so a teacher can no longer write student register/movement/status through the
  service. `CorrespondenceWrite`, `GradesWrite`, `TeachersWrite`, `StaffWrite` and `OrientationWrite` follow their page's
  non-viewer role list, which is narrower than the old generic `Write` (any non-viewer) for several roles.
- D-RF2b: `settings-users` is admin-only. The principal loses a page whose every action already failed under the old matrix;
  `PageVisibilityParityTests` asserts every other role/page pair is unchanged.
- D-RF2c: `settings-school` is editable by admin and principal; external-guardian keeps a read-only view (`CanWrite`/
  `IsReadOnly` on the view-model, save button disabled, `SaveAsync` still requires `SchoolSettingsWrite`). Consequently
  `SettingsMinService.SetAsync` (previously admin-only) and `SetSchoolYearAsync` (previously any non-viewer) both require
  `SchoolSettingsWrite`.
- D-RF12: One write connection per unit. Infrastructure stores that still opened their own context (`EfUnresolvedReferenceStore`,
  `EfUnresolvedEntityWriter`, `EfAliasWriter`, `AuditReader` and the remaining stores) now lease through `AmbientDbScope`, so a
  unit owns exactly one connection. `WithdrawForOwnersAsync` withdraws worklist rows in one set-based statement chunked by
  500, and the Import Center year clear calls `IStudentYearClear.DeleteByYearAsync` instead of touching `IStudentRepository`.
  `DbContextLeaseAllowlistTests` is the source-scan guard.
- D-RF13: Single-student delete cascades exactly like a year clear. Both paths share `SoftDeleteCascadeAsync` (files,
  movements, absences, letters and worklist withdraw), `DeleteAsync` runs inside `IUnitOfWork`, and `ListCodeCyclesAsync`
  returns live rows only with an `OrdinalIgnoreCase` comparer. LIKE escaping uses one backslash helper with `"\\"` as the
  escape argument, and `UpsertBulkAsync` pre-loads by school year plus code.
- D-RF14: Worklist writes are audited. `EfUnresolvedEntityWriter.ApplyAsync` loads the tracked, live entity through the
  lease, fills only an empty bound property, and saves, so the audit interceptor records the `Modified` row with the actor;
  the apply and `MarkReviewedAsync` run in one unit and roll back together. A sibling source-scan test flags raw
  `ExecuteSql*` against tables mapped to `IAudited` entities, with justified allowlist entries.
- D-RF15: Unsaved changes are confirmed before leaving by every route. `INavigationService.CanLeaveAsync` owns the
  `IDirtyAware` prompt (navigation itself no longer asks); the shell calls it before sidebar navigation, cycle and
  school-year switches, and `ShellWindow.OnClosing` calls it before the exit backup. A refusal resets the switcher
  selection and leaves the session, the persisted identity year, the activation handlers and the current page untouched.
  `StudentProfileViewModel` marks tab edits dirty and stamps tab/risk saves with the actor id instead of null.
- D-RF16: A single App-owned `DatabaseLifecycle` singleton exposes a writer-preferring async reader/writer gate and the
  `Locked -> Open -> BackingUp -> Restoring -> Closing` state machine. `IUnitOfWork` is decorated in App
  (`GatedUnitOfWork`) and page activation runs through `RunSharedAsync`, so Infrastructure never sees App types and
  nested shared work in one async flow is re-entrant; `IBackupService` is decorated (`GatedBackupService`) so create
  (and the rotation inside it) and restore run exclusively. `ShutdownCoordinator` records the backup task when it
  starts, `OnExit`/`SessionEnding` wait for it with a 30 s bound instead of starting a second backup, and restore ends
  with a relaunch through the injectable `IAppRestart` after removing the forced `GC.Collect`/`WaitForPendingFinalizers`
  from restore.
- D-RF17: Login cannot skip a forced password change. `UserCredential` carries `MustChangePassword`; a correct password
  for such an account returns `PASSWORD_CHANGE_REQUIRED` with the user id, does not call `SessionContext.SignIn`, and does
  not stamp `last_login_at`. `LoginWindow` swaps to a change-password panel and raises `LoginSucceeded` only after
  `CompletePasswordChangeAsync` verifies the temporary password, rejects a reused or weak password, stores the new hash
  and stages/promotes the DB-key slot when the account owns it. Unknown users are verified once against a fixed PBKDF2
  dummy hash so timing and messaging match a wrong password. `IUserCredentialStore.RegisterFailedAttemptAsync` performs
  one `INSERT ... ON CONFLICT ... RETURNING` increment (lock scheduling only at the threshold), so concurrent failures
  both count, and `LockoutPolicy.IsAttemptRecordExpired` treats a backwards clock as stale so an old lock cannot outlive
  its window (N5/N11/D-RF7/D-RF10).
- D-RF18: Password reset is atomic with the DB-key slot, and last-admin changes share one unit. `IUserAdminStore.ResetPasswordAsync`
  receives a precomputed hash (scrypt/PBKDF2 runs before the unit). `IDatabaseKeyPasswordSlot` replaces `RewrapAsync` with
  `StagePasswordAsync` (writes a `Staged` pending password slot without rekeying) and `PromoteStagedPasswordAsync` (rekeys
  and promotes after the commit with `CancellationToken.None`); a promotion failure leaves the pending slot for the next
  new-password unlock, while an old-password or DPAPI unlock never adopts a staged slot. `SetRoleAsync` and
  `SetDisabledAsync` run the last-admin count and the mutation in one `IUnitOfWork` under a process gate. A missing target
  throws `UserAdminException` with `USER_NOT_FOUND`, and user/settings validation throws `ApplicationValidationException`
  instead of the student-register exception (N6/Application F11).
- D-RF19: Recovery-key regeneration is two-phase. `StageRecoveryKey` writes a `Pending` record carrying only the new
  recovery slot (`Password`/`DataKey` are nullable in `PendingKey`; old files with the full shape still load), returns
  the formatted key and leaves the DB key and every current slot untouched. `ConfirmRecoveryKey` reuses that slot in the
  normal crash-safe rotation, rekeys the live DB and promotes. At unlock, a pending record with no `DataKey` is
  staged-only: a staged password slot keeps promoting (existing password-reset behavior), while a staged recovery slot
  is dropped and never used as an unlock secret; a pending record with a `DataKey` is a confirmed rotation and may adopt
  its recovery slot. `ConfirmRecoveryKeySavedAsync` takes a pre-rotation backup through `IBackupService` (the seam the
  Task 9 gate can wrap) and clears the in-memory key only after the rotation succeeds. First-run keys created by
  `Initialize` are already committed and only need acknowledgement; a later generate stages.
- D-RF20: Backups are portable and atomic. `VACUUM INTO` writes `<name>.db.partial`; the copy is normalized to a rollback
  journal, opened read-only for hash/integrity validation, and renamed to `.db` only after a fsynced manifest and
  portable sidecar exist, while any failure or cancellation removes the partial, final database and sidecars. The
  sidecar carries DPAPI plus the confirmed recovery slot through `DatabaseKeyManager.WriteBackupKeyFile`, never the
  password slot or an unconfirmed pending recovery slot. Restore stages and reads only one temp copy, prompts through
  `IRecoveryKeyPrompt` when the live key and DPAPI slot fail, rekeys the staged copy, swaps atomically, and keeps the
  last three pre-restore copies.
- D-RF21: Authorization failures carry typed codes and grades bind the session. `StudentCommandService.AddMovementAsync`,
  `EfStudentRepository.SetDocumentStatusAsync`, `AppSession.Current`/`SetActiveAsync` and `SessionRuleEditAuthorizer`
  now throw/catch `AuthorizationException` (`FORBIDDEN`, `AUTH_REQUIRED`, `CYCLE_REQUIRED`) instead of BCL
  `UnauthorizedAccessException`; the source scan `NoBclUnauthorizedAccessExceptions` bans `new UnauthorizedAccessException`
  in App/Application/Infrastructure. `GradeService` no longer accepts a caller-supplied actor or cycle: list queries
  overwrite `GradeFilter.CycleCode` (and `ListByStudentAsync` passes the actor cycle), writes stamp
  `GradeRecord.CycleCode` and the actor id from `IActorProvider`, and a record that names a different cycle is refused
  with `FORBIDDEN` rather than silently rewritten, so a view cannot borrow another cycle's data.
- D-RF22: Absence replacement resolves and writes in one unit. `AbsenceService.ReplaceByYearAsync` runs the coverage
  check and batch owner resolution inside `IUnitOfWork` (using `ResolveManyAsync`, which `EfAbsenceStudentResolver`
  implements with 500-key chunked `IN` queries), and `WithOwner` returns a copy instead of mutating the caller's rows, so
  a failed replace leaves both the stored year and the submitted objects untouched. `CorrespondenceService.SaveAsync`
  binds its letter the same way, and the id fallback now filters the student by the letter's school year.
- D-RF23 (Task 15, backfilled): Navigation cancellation and UI-thread affinity. The shell owns one
  `CancellationTokenSource` per navigation; `OnNavigated` cancels the superseded page's activation before the next one
  starts and passes the token into `ActivateAsync`, and a superseded page's late failure is swallowed instead of toasting.
  `ActivatePageCommand` is cancel-then-run instead of `AllowConcurrentExecutions`, `PageViewModel.PageToken` is cancelled
  on `Dispose`, `WpfMessageService.Toast` marshals through the dispatcher, and `PageRegistry._overrideCache` is a
  `ConcurrentDictionary` with `ConfigureAwait(true)` on the async lazy path (N12/N13).
- D-RF24 (Task 16, backfilled): DI validation is mandatory in every environment.
  `UseDefaultServiceProvider(ValidateOnBuild + ValidateScopes)` has no Debug/Release branch; singletons that need
  transient stores (`AppSession`, `RepositoryPageAccessStore`) take `Func<T>` factories, and the Electron importer creates
  its `SqliteImportTarget` through `ActivatorUtilities` and owns it with `await using` instead of a root registration.
  `CompositionTests` builds the production host with validation on and resolves every registered page view-model (N16).
- D-RF25 (Task 19, backfilled): Preview staging is server-side and one commit is allowed per token. `ImportStageStore`
  (singleton) holds the opaque `ImportStageToken`, source path plus SHA-256, rows, review, bound context, 30-minute
  expiry and status; the token never carries rows. `Claim` is atomic; a committed or committing token returns
  `ALREADY_COMMITTED`, an unknown/expired one `STAGE_EXPIRED`, a changed source `SOURCE_CHANGED`, and a failed commit
  releases the claim so the caller may retry. `CommitAsync(token)` re-checks the hash, re-runs the validator inside the
  commit unit and passes only rows the fresh review accepts. Readers stay `IReadOnlyList<ImportRow>` for now (plan
  follow-up note); the store's `MarkCommitted` was renamed `Complete` because the authorization architecture test
  classifies public `Mark*` methods as write services (N18).
- D-RF26 (Task 20, backfilled): Importer durability and throughput. Unresolved-reference rows are flushed on the target's
  own connection and transaction before `CommitAsync` (`IImportTarget.WriteUnresolvedAsync`), so a failed worklist flush
  rolls back the whole import. `BeginTableAsync` builds and `Prepare()`s one upsert plus one probe per natural key and
  per-row work only assigns parameters; timestamp rejects read the legacy key from the reader ordinal, and the source
  connection no longer uses `SqliteCacheMode.Shared`. The benchmark asserts on prepared-command counts, never elapsed
  time (N20).
- D-RF27 (Task 6, backfilled): The import pipeline boundary is explicit. `ImportPipeline` builds the effective context
  from `IActorProvider` (`RequireCycle` and `actor.UserId`) and refuses a caller-supplied value that differs with
  `AuthorizationException(Forbidden)`. Only expected failures are caught (`UserFacingException`, IO/format errors the
  readers normalize to `InvalidDataException`); `OperationCanceledException` and everything else propagate — database
  failures are classified in App through `DbFailureClassifier` on the presenter path. `StudentsCommitter` rejects a code
  that normalizes to empty with `CODE_REQUIRED` at the real `RowNumber`, which now flows through `StudentBulkUpsert`
  (P1.5/P2.8).
- D-RF28 (Task 7, backfilled): Error contract, phase 1. `AuthorizationException` messages are empty; the resx keys
  `Errors.AUTH_REQUIRED`, `Errors.FORBIDDEN` and `Errors.CYCLE_REQUIRED` (Arabic and French) resolve through
  `ErrorPresenter` via `ILocalizer.TryGetString`, falling back to `Message` only when no key exists.
  `ImportFailure.Details` carries a localized reference to a logged error id and never exception text, and
  `NoRawExceptionMessagesInUserFacingRecords` scans App, Application and Infrastructure for `.Message` flowing into
  user-facing records (P1.6/D-RF11).
- D-RF29: The SQLCipher rekey runs inside the lifecycle gate. The promote path (pre-rotation backup, rekey, key-source
  provision) is wrapped by `GatedDatabaseKeySlot` on the exclusive side of `DatabaseLifecycle`, and
  `FirstRunSetupService.ConfirmRecoveryKeySavedAsync` holds one exclusive section across its backup and
  `ConfirmRecoveryKey`; the gated backup inside re-enters the held exclusive side inline. A concurrent page load can no
  longer race the rekey during an admin password reset or recovery-key confirmation (extends D-RF16/D-RF19).
- D-RF30 (Task 21): Audit retention and diff-only rows. `Modified` audit rows (including soft deletes and restores)
  store only the changed columns plus every key column in Before/After; `Created`/hard-`Deleted` rows keep the full
  snapshot. `AuditRetentionService` deletes `audit_log` rows older than the `systemLogsRetentionDays` cutoff (default
  730 days, unset or invalid falls back to 730) in 500-row chunks inside one transaction and records itself as exactly
  one `Purged` row carrying the deleted count — the one allowlisted bulk delete (`BulkWriteAllowlistTests`, D-RF9).
  App starts the purge once after startup on the shared side of the gate; a failure is logged and never blocks the app.
- D-RF31 (Task 22): Deterministic timing tests. `Debouncer` and `ShutdownCoordinator` take a `TimeProvider` (default
  `TimeProvider.System`; the shutdown timeout runs on `AwaitBoundedAsync` over `Task.Delay(timeout, provider)`), the
  two list view-models pass it to their debouncers and expose the pending debounce task, and
  `Microsoft.Extensions.TimeProvider.Testing` is pinned in `Directory.Packages.props` (10.0.0, the only 10.0-band
  release, matching the other `Microsoft.Extensions.*` pins). The real-time sleeps in the debounce, shutdown, lifecycle,
  dashboard and shell tests were replaced with `FakeTimeProvider.Advance`, exposed command tasks or start signals, and
  `TaskDelayAllowlistTests` bans literal-argument `Task.Delay(` in every test project (allowlist empty; P2.5).
- D-RF32: The Electron database importer runs `BackfillAbsenceDaysSql` as raw SQL after an import, the same idempotent
  `WHERE NOT EXISTS` backfill that migration 0012 uses (absence decision D2), so imported dated absences also appear in
  `absence_days`. It is the one raw-SQL allowance in `ElectronDbImporter` (`BulkWriteAllowlistTests`).

## Staff/students reconstruction decisions (D-A…D-E)

- D-A: Phase 1a adds `0003_TeachersStaff` instead of regenerating `0001_Baseline` as the plan's default M1
  suggested. `0002` already exists and dev databases are on it, so a regenerated baseline would force a reset for
  no benefit; the plan explicitly allows the additive variant (`0002_MasterData`/`0003_StaffTransactions`). `0003`
  creates only `teachers` and the additive chain stays open for the Phase 1b staff-transaction tables.
- D-B: Whether the staff module keeps a check-in/out view or models daily absence/late ownership (plan Q1) is an
  owner decision. It gates only the Milestone 2 `staff-attendance` rebuild; Phase 1a does not ship
  `staff_attendance`, `compensation_tracking`, `system_tags`, `support_sessions` or grades teacher identity.
- D-C: Affiliation cycle rules are asymmetric. `IsKnownCycle` accepts a soft-deleted cycle row
  (`IgnoreQueryFilters`), so historical affiliations whose cycle was retired stay addressable; `IsInstitutionCycle`
  requires an existing, active, non-deleted cycle row, so a new manual affiliation cannot target a deleted or
  inactive cycle. Imported ministry affiliations still pass through the same service contract.
- D-D: `Teacher` is audited and soft-deleted through the shared machinery: it derives from `AuditableEntity` and
  implements `IAudited`, the duplicate `Id`/`CreatedAt`/`UpdatedAt`/`DeletedAt` declarations are removed, the
  global filter excludes deleted rows and the interceptor stamps the `Deleted` audit row. Mapping:
  `FunctionCode` -> legacy `source_function_code`, `school_year` indexed, and a partial unique index on
  `(ppr, school_year)` filtered by `ppr IS NOT NULL AND ppr <> '' AND deleted_at IS NULL` so a re-added PPR does
  not collide with a soft-deleted teacher. Unmapped legacy columns (`diploma_*`, `seniority_*`,
  `echelon_date`, `titularization_date`, `total_hours`, `overtime_hours`, `num_classes`,
  `source_assignment_mode`, `source_cycle_code`, `source_updated_at`, `source_activity_json`) are reported as
  `DroppedColumns`; `is_assigned` is target-only. `TeacherCycleAffiliation` is intentionally not
  `ISoftDeletable`/`IAudited`: a manual removal is a real DELETE and `IAffiliationRepository.AuditAsync` writes one
  explicit `AuditLogEntry` (`EntityType = "TeacherCycleAffiliation"`, `Reason` = operation kind, both cycles in
  `AfterJson`, `Action = Updated`) inside the same unit. The affiliation port/service are async and take
  `IUnitOfWork`.
- D-E: A `0002` database can already hold `teacher_teaching_assignments`, `teacher_cycle_affiliations` and
  `teacher_aliases` rows whose `teacher_id` has no `teachers` row, because those FKs were deferred and not yet
  enforced. `0003` repairs them before adding the three Restrict FKs by inserting one placeholder teacher per
  orphan id (`full_name = 'أستاذ مستورد #<id>'`, newest available `school_year`); a later Electron import upserts
  the placeholder with real data. Without the repair SQLite's `foreign_key_check`/table rebuild would fail the
  migration on an existing database.

## Staff-section rebuild decisions (2026-10-25)

Recorded for `staff-section-rebuild-plan.md` (the six «تدبير الموظفين» pages). Defaults follow the governing
principle: preserve legacy behavior so counts match legacy/imported databases; fixes ship behind settings, off
by default, tested in both modes.

- **D-P (Q4 print):** the four printable pages (teachers grouped by specialty, compensation list, daily report with
  signature block, performance report) print through the existing FlowDocument `PrintPreviewService` path — native
  RTL, no new package. `IReportRenderer`/QuestPDF stays out of scope for this section.
- **Q1:** the old check-in/check-out `StaffView`/`StaffViewModel` is retired (deleted with its tests); the
  `staff-attendance` key is repointed to the new absence/late-records `StaffAttendanceView`.
- **Q2:** `teachers-absence` stays out of the sidebar (matches legacy).
- **Q3:** the interim read-only `timetable_data` store (one JSON copy per school year) feeds
  `JsonStaffTimetableReader` for pages 4–6 until the timetable module lands; the shared no-timetable banner
  (`Staff.NoTimetable`) makes the reduced output explicit.
- **Q5:** inspector and staff-attendance deletes are soft delete + audit (PF-1/PF-6), not legacy hard delete.
- **Q6:** teacher identity on grades = nullable `teacher_id`/`teacher_name` columns on `grades`, populated from the
  Electron import (legacy-faithful); deriving from teaching assignments was rejected as ambiguous.
- **Q7:** `support_sessions` is imported (removed from the drop list) as a read-only copy for the performance page.
- **Q8 (D1 charts):** custom chart controls in `Pencil2.UI` (bar, grouped bar, doughnut, radar) — no new NuGet
  dependency, full RTL/theme control.
- **Q9:** the performance page keeps legacy "no cycle filter" on teachers/tags/compensation (grades ARE
  cycle-scoped); revisit behind a setting if the owner asks.

Migration shape follows D-A (additive): `0004_Inspectors`, `0005_StaffOperations`, `0006_TimetableData`,
`0007_PerformanceInputs`, `0008_AssignmentReview`, `0009_GradeTeacherResolution`; column lists verified against
`schema.final.sql` (inspectors L236, staff_attendance L471, compensation_tracking L33, system_tags_v3 L844,
support_sessions L705, timetable_data L986, teacher_teaching_assignments L902).

- **D-AR1 (assignment review):** reuse the legacy decision columns (`decision_source`, `decided_by_user_id`,
  `decided_at`, `confidence`) added by `0008_AssignmentReview` instead of a new review table; managers
  (`admin`, `principal`, `developer`) confirm/reject/move, `decision_source` is `admin_decision` for admin and
  `principal_decision` otherwise, `is_active = confidence != rejected`, and non-managers see confirmed+active
  rows only. Unresolved grade identities are resolved through `0009_GradeTeacherResolution`
  (`grades.teacher_resolution`): matching rows get `teacher_id`/`teacher_name`/`resolved`, and manager-review
  assignment suggestions are created (`source='manager_review'`). The legacy `ensureTeacherAlias` write is not
  duplicated (aliases are owned by the import/alias writer, PQ-19). Check constraints are validated in the
  service rather than in SQLite (additive ALTER cannot add CHECK constraints without a table rebuild).

## PPR/FET import decisions (D3, D5, D6; 2026-10-26)

- **D3:** Institution-code mismatch or missing configured code is a visible review warning requiring explicit
  acknowledgement before commit, never a block. A PPR school-year mismatch is a warning only.
- **D5:** FET imports replace only the stored timetable for the imported `(school_year, cycle_code)` and require
  confirmation when that destination already exists. Re-imports are idempotent apart from import metadata.
- **D6:** `timetable_data` is unique by `(school_year, cycle_code)`. Migration `0011_TimetableDataCycle` backfills
  the configured active cycle when unambiguous; imports and readers use the session cycle, and other-cycle FET
  slots are skipped with a counted warning.

## Absence import & daily tracking decisions (D1, D2; 2026-10-28)

- **D1 (day save vs. monthly totals: delta rule):** When a day save changes the day rows for `(student, month, type)`:
  - Compute `newTotal = max(0, storedTotal − oldDaySum + newDaySum)`, separately for days and for hours.
  - Only process the types whose day sums actually changed. Never touch the other type.
  - If there is no stored row, `newTotal = newDaySum`.
  - If `newTotal` is 0/0, soft-delete the monthly row. Don't write a 0/0 row.
  - This keeps Massar-imported totals, and a later Massar import still overwrites the totals ("Massar wins").
- **D2 (migration 0012 backfill dedupe):** One `absence_days` row per `(student_code, absence_date, school_year)`:
  - `hours` = sum, capped at 11.
  - `is_full_day` = 1 if any source row has days ≥ 1.
  - `absence_type` = unjustified if any source row is unjustified, otherwise justified.
  - `reason` and `student_id` come from the lowest `id`.
  - Migration 0012 has not been released, so edit it in place. Dev DBs that already applied it will not re-run it; the backfill SQL is idempotent (`WHERE NOT EXISTS`) and reused by the Electron DB importer and startup seeder.

- D-SA12: Startup refuses any applied migration id not compiled into the current build before backup or migration,
  regardless of its timestamp. Backup restore retains the newer-schema refusal and also rejects unknown applied ids
  older than the newest known migration.
- D-SA10: QuestPDF 2026.9.1 passed the Arabic PDF spike (Task 5) under the Community License version 3.0 (owner CHEKAOUMI,
  < $1M gross annual revenue). Correct Arabic letter joining, Lam-Alef ligatures, diacritics/tashkeel, RTL tables, and
  Unicode isolates (\u2066 / \u2069) verified on A4 PDF and 300 DPI rasterized PNG. License basis recorded in legal.md;
  ready for Phase 4 adoption pending owner visual sign-off.
- D-SA1: School-year calendar and closing (owner decision 1). Additive migration 0013_SchoolYears introduces the
  `school_years` table (`id`, `school_year` unique filtered on active, `state`, `start_date`, `end_date`, `closed_at`,
  `reopened_by_user_id`, `reopened_at`, `reopen_until`, `reopen_reason`, audit columns). Default dates derived from name
  run from 1 September of start year through 31 July of end year. Pure `SchoolYearStateEvaluator` evaluates state
  (Preparing, Active, Closed, Reopened); clock rollback protection prevents reopening once `closed_at` is set; active
  reopen windows expire to Closed when `reopen_until` passes; August rollover rule defaults session to following year
  once the previous year closes. Writable states are Preparing, Active, and Reopened; Closed refuses writes with YEAR_CLOSED.
  Task 9 adds `SchoolCalendarService`: `ReopenYearAsync(year, reason, until)` and `CloseYearAsync(year)` under the new
  `YearReopen` capability (granted to principal; admin and developer hold it via `CapabilitiesFor`), plus
  `UpdateYearDatesAsync` under `SchoolSettingsWrite`. Reopen requires a reason, defaults `until` to 7 days, clamps it at
  30 days, and refuses a past `until`; close is idempotent and clears reopen fields; editing dates of a closed year is
  refused with `YEAR_DATES_LOCKED`. Expiry and natural close persist on every snapshot load and at sign-in.
- D-SA11: AcademicWriteGuard is the single gate for all school-data modifications (owner decision 11). Capability checks,
  actor cycle requirements, and calendar closed-year checks evaluate through `AcademicWriteGuard.Require` (throwing
  `BusinessRuleException` with `YEAR_CLOSED`) and `AcademicWriteGuard.Evaluate` (returning a read-only decision and localized
  reason for view models and import row previews).
- D-SA2: Academic data writes to a closed school year are refused. GradeService writes, GradeImportUndoService undo, and
  AbsenceService writes route through AcademicWriteGuard. In-flight import validators reject rows for closed years with
  `YEAR_CLOSED` in preview. GradesSheetsViewModel and DailyAbsencesViewModel surface read-only state and disable save commands
  when the year is closed. Task 8 extends the rule to the remaining services: StudentCommandService, CorrespondenceService,
  ProfileTabService, OrientationService, StageTransitionService, TeacherService, StaffRecordsService, CompensationService, and
  StaffAttendanceService route their year-scoped writes through the guard; ImportPipeline previews report `YEAR_CLOSED` as a
  blocking reject and commits refuse; BulkWriteAllowlistTests also covers direct ADO.NET `CommandText` writes. Id-only writes
  that cannot resolve a year (correspondence MarkPrintedAsync, compensation SetDoneAsync, staff attendance DeleteAsync, student
  status bulk) keep direct capability checks until the Task 9 backstop. Task 9 adds that backstop: both `SaveChanges`
  overrides call `ClosedYearBackstop`, which refuses Added, Modified (original and current year), and Deleted entries of
  every entity with a `SchoolYear` property when that year is closed, using the shared snapshot the DI factory wires in.
  A context without an accessor skips the check (tests, design-time); a wired accessor with no snapshot fails closed.
  Only `school_years` rows are type-allowlisted; audit rows carry no year, restore swaps files, the Electron importer
  uses direct ADO.NET, and setup seeds no year-scoped rows. The backstop is defense in depth, not a security boundary.
