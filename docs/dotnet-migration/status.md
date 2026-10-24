# Implementation status (what is real vs. not yet built)

Last updated with the "review fixes" pass. Source of truth for gate reviews; keep it honest.
Baseline before the hardening pass (2026-10-21): `pwsh dotnet/build.ps1` green, 1,235 tests (Domain 14, Application 685,
Infrastructure 299, App 237).

## Working end to end (covered by tests on a real SQLCipher file)

| Area | State | Evidence |
|---|---|---|
| Startup | unlock (DPAPI -> password/recovery fallback) -> `Migrate` -> first-run wizard -> login -> shell; encrypted backup on exit | `App.xaml.cs`, `Startup/*`, `StartupFlowTests` |
| First run | key hierarchy + recovery key + initial admin; second admin refused; short password refused before key material is written | `StartupFlowTests` |
| Login | scrypt (legacy) / PBKDF2 verify, lockout, rehash-on-login, last-login stamp | `EfUserCredentialStore`, `ElectronImportEndToEndTests` |
| Persistence (EF) | students, files, movements, absences, correspondence, users, cycle access, settings, school identity, page-role overrides, login attempts, audit log (`0001_Baseline`, 32 tables) | migration, `RepositoryRoundTripTests` |
| Audit | soft delete -> audit row with actor; identity/access/settings changes audited with the password hash redacted; one `Imported` row per committed import run | `AuditAndBackupTests`, `IdentityAuditTests` |
| Backup | atomic `.partial` -> `.db` `VACUUM INTO`, fsynced manifest, read-only hash/integrity validation, portable DPAPI+recovery sidecar, staged rekey restore with last three pre-restore copies | `AuditAndBackupTests`, `EncryptedBackupServiceAtomicityTests`, `EncryptedBackupServicePortabilityTests` |
| Database lifecycle | one App-owned writer-preferring gate (D-RF8/D-RF16): shared for units and page activation, exclusive for backup/restore; exit waits for the recorded backup, restore relaunches | `DatabaseLifecycleTests`, `ShutdownCoordinatorTests`, `AuditAndBackupTests` |
| Importer | read-only plaintext source -> encrypted target via `SqliteImportTarget`; timestamp normalization, rejects, NULL coercion, idempotent re-run, dry run | `ElectronImportEndToEndTests` |
| DI | every registered page view-model resolves from the production container | `CompositionTests` |
| Authorization | one Application-owned `RoleCapabilities` matrix drives page visibility and write capabilities; unknown/empty roles fail closed, mixed roles union, admin/developer bypass | `CapabilityMatrixTests`, `PageVisibilityParityTests`, `ApplicationAuthorizationArchitectureTests` |

## Fail-closed placeholders (`UnavailablePort<T>` -> `ModuleNotAvailableException`)

No persistence adapter yet for these twelve ports: `ITeacherRepository`, `IAffiliationRepository`,
`IStaffRecordsRepository`, `ISmallDomainRepository`, `IProfileRepository`, `IOrientationRepository`,
`IStageTransitionRepository`, `IGradeStore`, `ITimetableQuery`, `IExamScheduleService`, `IReportRenderer`,
`IStudentStatusExcelExporter`. `IStageRuleSetStore` and `IDashboardQuery` are wired and no longer placeholders.
Since D-RF1, a page whose required ports are all unavailable is hidden from the sidebar and refused by navigation
(student-profile, grades, exams schedule/rooms, teachers, staff, timetable, reports); a partially available page
stays visible with the dead action disabled (students-status export). `ImportPipeline` only has
readers/validators/committers for Massar students and student status.
Remove an entry in `AppComposition.AddPencil2Application` as each adapter lands.

## Known gaps vs. the plan

- Baseline migration covers 32 tables of ~55; `ImportTables.OrderedTables` names tables the target does not have
  yet (reported via `SqliteImportTarget.SkippedTables`, never silent). Regenerate `0001_Baseline` as modules land
  (nothing is deployed yet).
- Electron -> target NULL handling: target string columns are NOT NULL, Electron's are nullable. The importer coerces
  to a neutral value and counts it (`NullCoercions`); the entity model should be relaxed per field (decision needed).
- Golden fixtures missing: stage-rule resolver, subject weights, exam counts, absence ranges, affiliations.
- G0 items needing the owner: legal gate (`legal.md` PENDING), answers to plan §9.2, Electron spec tag (P0.20),
  live `sqlite_master` dump (`schema.final.sql` is statically reconstructed).
- Not started: print/PDF renderer, bundled fonts (F3), packaging spike (F14), H-phase items, UI automation.
- `ImportTables` column/table names are unverified against a live Electron DB.

## Hardening pass (2026-10-21)

Tasks 1–18 of `hardening-plan.md` are complete, with the post-review fixes below. Full suite green at 1,435 tests
(Domain 14, Application 759, Infrastructure 352, App 310), run after the final rebuild.

- Task 1: baseline remeasured — 32 tables, 1,235 tests.
- Task 2: startup/design-time fail closed unless `PRAGMA cipher_version` proves SQLCipher is active.
- Task 3: keys go through `sqlite3_key`/`sqlite3_rekey` spans, never command text; buffers are zeroed and pools
  cleared on lock/logout.
- Task 4: `keys.json` v2 (stable master + sealed DB key), crash-safe `Pending` rotation, no `.bak`; password change
  and recovery regeneration rotate the DB key and provision the rotated key into the live source (D-HP1). The stable
  master itself is not rotated; a previously copied `keys.json` plus a known old password/recovery slot remains
  recoverable. This is recorded as a residual risk in `threat-model.md` (T4/T6/T11) and `risks.md`; full
  new-master/ECDH-style recovery-slot recovery is not implemented.
- Task 5: restore uses the backup's DPAPI-only key sidecar (password/recovery slots stripped, including pending
  slots), rekeys the staged copy, refuses newer schemas, and refuses a tampered sidecar cleanly (D-HP2). The sidecar
  mitigation only affects backups; it does not revoke an already copied live `keys.json`. Threat model:
  `threat-model.md`.
- Task 6: the audit interceptor owns the audited write transaction and defers `Created` rows until after the insert,
  so `EntityId`/`AfterJson` carry the real key; actor ids are `long?`; baseline regenerated (D-HP3).
- Task 7: users, cycle access, page role overrides, settings and school identity are audited; password hashes are
  redacted as `"***"`; composite keys are addressable; each committed import run writes one `Imported` row (D-HP4).
- Task 8: rule resets and seed retirements soft-delete through tracked removals; the rule natural-key, lookup alias,
  cycle-assignment and unresolved-reference unique indexes are partial (`deleted_at IS NULL`), so a soft-deleted
  value can be re-added; a source-scan test bans non-allowlisted EF bulk writes in Infrastructure; baseline
  regenerated and `SoftDeleteUniqueIndexes` applied (D-HP5). Raw SQLite upserts carry the matching partial-index
  `WHERE` predicate.
- Task 9: `AccessPolicy` is the only role-rule implementation; student read/write services resolve the actor from
  `IActorProvider` and no longer accept an `ActorContext`, so the VMs stopped passing one. A policy matrix, per-write
  viewer-forbidden tests, a UI toast test and a reflection architecture test guard the conversion; the remaining
  twelve write services are on the Task 12 allowlist (D-HP6).
- Task 10: `IUnitOfWork`/`EfUnitOfWork`/`AmbientDbScope` provide one context and transaction per async flow;
  students, identity, settings and the absence resolver lease that context (or their own short-lived one when no
  unit is active). Nested units join the outer one, audit rows roll back with it, and the user-admin multi-row
  writes now join a caller's unit instead of opening their own transaction (D-HP7).
- Task 11: absence and correspondence repositories/resolvers are async with cancellation and lease the ambient
  unit; `RunInTransaction` is gone. Both services take the cycle from `IActorProvider`, refuse viewers on every
  write, and run bulk/replace writes in one unit so a mid-batch failure leaves no partial rows. Bulk saves resolve
  students and upsert in batches (one save per batch); a 5,000-row `SaveBulkAsync` measured 2.44 s on an ad-hoc
  SQLCipher database (seeding excluded). The correspondence id fallback now resolves the actor cycle (not the school
  year), and the pages await the services (D-HP8).
- Task 12: every remaining Application write service injects `IActorProvider` and authorizes before validation or
  repository access (teacher delete stays admin-only; settings set stays admin-only; user admin needs `UserAdmin`;
  import commit needs `ImportWrite`; reference-data writes need `RuleEdit`). `ImportContext` no longer carries roles,
  the UI rule-edit authorizer only gates controls, and the architecture allowlist is down to the two import
  committers that run after the pipeline's own check. Per-service viewer-forbidden tests plus the profile
  `CYCLE_REQUIRED` case were added (D-HP9).
- Task 13: movement writes are orchestrated in `StudentCommandService` from repository primitives inside one unit
  (owner resolution, movement insert and section/status side-effect commit or roll back together); the year clear
  runs in a unit and its port requires future cascades to join it; user creation hashes before opening the unit;
  `LoginService` stamps last-login through `IUserCredentialStore`, and the App no longer resolves the concrete
  credential store. Application orchestration tests plus real-SQLCipher atomicity tests were added (D-HP10).
- Task 14: MVVM foundation — CommunityToolkit.Mvvm 8.4.0 pinned (App-only), `PageViewModel`/`GuardedCommand`/
  `ICommandErrorSink`/`Debouncer` in `Common/Mvvm`, `ExceptionTriage` (recoverable failures toast, anything else is a
  fatal dialog plus exit 1), session contracts moved to `Common/`, `INavigationService.CurrentViewModel`, the shell
  migrated to guarded commands with synchronous `SelectionChanged` delegation, the dead `SingleInstanceService` DI
  registration removed, the shell `RelayCommand` kept as a shim in `AsyncCommand.cs` until Task 17, and source-scan
  architecture tests with D-HP11 allowlists for the Tasks 15–17 offenders (D-HP11).
- Task 15: Students (+ Settings) VMs are `PageViewModel`s with guarded commands; the Students `ViewModelBase`/
  `AsyncRelayCommand`/`ParameterizedCommand` are deleted, the list debounce is the shared `Debouncer` (with `Cancel`),
  ctor fallbacks are replaced by DI (`IStudentCardQuery`/`IStudentListPrintService` newly registered), the Students
  arch-allowlist entries are removed, and failure-path tests cover service-throws → toast + busy reset (D-HP12).
- Task 16: Absences trio, Correspondence, Teachers trio, Staff, StudentProfile, both Grades VMs and the unresolved
  worklist are `PageViewModel`s with guarded commands and `BeginBusy` busy handling (`Task.Run` kept only around
  the synchronous teacher/staff/profile services); grades/worklist command failures now reach the error sink, the
  teachers debounce is the shared `Debouncer`, only the ImportCenter arch-allowlist entries remain, and 17 new tests
  cover load/save/failure/busy for the four absence/correspondence VMs (D-HP13).
- Task 17: Dashboard, ImportCenter, Exams trio, Timetable, StageRules and Reports (also on the Timetable kit) are
  `PageViewModel`s with guarded commands; ImportCenter loads through `IPageActivation` and the Timetable kit plus
  `Shell/AsyncCommand.cs` are deleted, so the command/fire-and-forget allowlists are empty. The architecture
  allowlist has four `async void` entries: three WPF handlers (`Login_Click`, `OnDataContextChanged`, `OnClosing`)
  plus the `OnStartup` override. `LoginWindow` delegates to a new `LoginViewModel.LoginCommand` and
  `StudentCardDialog` awaits the card's guarded `LoadCommand`; page-by-page contract tests cover
  exams/timetable/reports/login and import-center activation (D-HP14).
- Task 18: `ShutdownCoordinator` runs the exit backup off the UI thread behind a «جارٍ إنشاء نسخة احتياطية» overlay
  (bound to the new `ShellViewModel.IsShutdownBusy`); the first `Closing` is cancelled synchronously and the window
  re-closes after the backup, a failure is logged but still closes, a second close during the backup is ignored, and
  `OnExit` keeps only the no-window fallback. The `OnClosing` handler is permanently allowlisted; 6 new tests use a
  fake backup plus one STA test with a real window. `risks.md` records the retired shutdown-hang risk (D-HP15).

### Post-review fixes (2026-10-21)

- Rotation: `ChangePassword`/`RegenerateRecoveryKey` now return the rotated DB key; the password-slot sync and
  first-run recovery generation provision it into `DatabaseKeySource` and zero their copies. A second rotation in the
  same session is covered by tests. The stable-master residual is still documented honestly (see Task 4).
- Backups: sidecars are DPAPI-only, including when a pending rotation is present; restore accepts that reduced shape.
  This removes the old-password/recovery slot from pre-rotation sidecars but does not revoke a copied live
  `keys.json`.
- Tests: WPF UI tests share a non-parallel collection; `LookupBenchmarks` runs scale 1 only (the benchmark still runs
  in a plain `dotnet test`, so a long run is not a deadlock). Domain 14, Application 759, Infrastructure 352 and App
  310 passed after the final rebuild.
- Actors: `ImportContext.ActorUserId`, notification actor ids and exam-schedule actor ids are `long`; import/profile
  writes no longer narrow a user id to `int`.
- Import audit: the `Imported` audit row joins the import transaction through `IUnitOfWork` and
  `AmbientDbScope`; an audit failure rolls back imported rows (`ImportAuditAtomicityTests`). An audit sink without a
  unit of work now fails closed at construction.
- Audit/indexes: soft-delete conversion stamps `UpdatedAt`; seven unique indexes are partial on
  `deleted_at IS NULL`, and raw SQLite upserts use the matching `WHERE` conflict target. The migration is exercised
  both on a fresh SQLCipher database and by migrating a baseline database forward.
- Absences: `SaveBulkAsync` resolves owners and upserts in batches; year replacement keeps per-row owner resolution
  but batches the upsert in the same unit. A 5,000-row `SaveBulkAsync` was measured at 2.44 s on an ad-hoc SQLCipher
  database (seeding excluded).

## Error-handling pass (D-EH*)

Baseline measured before starting the error-handling pass (2026-10-23): `pwsh dotnet/build.ps1` green, 1,546 tests
(Domain 14, Application 759, Infrastructure 352, App 421).

- Task 1: baseline recorded (1,546 tests: Domain 14, Application 759, Infrastructure 352, App 421).
- Task 2: `UserFacingException` and `BusinessRuleException` introduced in Domain.Common; `StudentValidationException`,
  `AuthorizationException`, `CycleAccessException`, `AbsenceValidationException` and `ModuleNotAvailableException`
  rebased to derive from `UserFacingException` with stable codes. Throw sites in AbsenceService (`INVALID_MONTH`),
  StartupCoordinator (admin name/password validation, `SETUP_ALREADY_DONE`, `PRE_MIGRATION_BACKUP_FAILED`), and
  DashboardViewModel reclassified to user-facing exceptions. Tests added for the hierarchy, codes, month validation,
  and updated startup/migration assertions (D-EH1).
- Task 3: `DbFailureClassifier` added in Infrastructure.Data; `KnownFailureKeys` and pure `ErrorClassifier` added in
  App.Common.Errors; `ExceptionTriage.IsRecoverable` rewritten to delegate to `ErrorClassifier.Classify(exception).Kind is not ErrorKind.Unexpected`.
  Tests added in `DbFailureClassifierTests` (real SQLite UNIQUE, FK, NOT NULL violations, constructed error codes, concurrency,
  and fallback matching) and `ErrorClassifierTests` (cancellation, user-facing subtypes, wrapped exceptions, known DB/file/concurrency
  failures, and unexpected failures), and `ExceptionTriageTests` updated to include `BusinessRuleException` and Known samples in
  recoverable and `KeyUnlockException` in fatal (D-EH2).
- Task 4: Unified error reporting policy in `CommandErrorSink` and `ErrorPresenter` (App); 15 localized resource keys added
  to `Strings.resx` and `Strings.fr.resx` with parity verified; `UserError` record and `ICommandErrorSink.Describe` added;
  `PageViewModel` gains `ReportError` and `DescribeError`; shared `RecordingErrorSink` test double replaces duplicate test
  fakes across 20 test files; comprehensive unit tests in `CommandErrorSinkTests` (D-EH3).
- Task 5: Global exception handling and bootstrap logging. `AppLogging` added with `CreateBootstrapLogger`,
  `ConfigureFileSink`, `ResolveLogPath`, and `BootstrapConfiguration`; bootstrap logger initialized as the very first
  statement in `App.OnStartup`; `AppHostFactory.Create` reuses `ConfigureFileSink` and `ResolveLogPath`; `AttachGlobalHandlers`
  updated to take `ICommandErrorSink` and route recoverable exceptions to `Report` and fatal exceptions to `Describe` +
  `FatalMessage` + `Shutdown(1)`; terminating `AppDomain` unhandled exceptions flushed via `Log.CloseAndFlush()`; startup
  catch presents errors via `ErrorPresenter.Present` and displays `StartupFailureMessage` before exit; `UnhandledMessage`
  deleted; unit tests added in `AppHostFactoryTests` for path resolution, bootstrap config, fatal and startup messages for
  expected and unexpected failures (D-EH4).
- Task 6: Pre-shell toast loss prevention. Added `EnableDialogFallback` and `NoSurfaceFallback` to `WpfMessageService`;
  unsubscribed Warning and Error toasts trigger fallback modal dialog (`DialogWindow`) with localized title and confirm button,
  while Info and Success toasts are logged at Debug and dropped; safe dialog owner selection added (active window or visible
  MainWindow or centered); fallback enabled in `App.OnStartup`; unit tests added in `MessagingTests` covering subscriber,
  no-subscriber, and null-fallback behavior (D-EH5).
- Task 7: Guard every sync command. Added `GuardedSyncCommand` (non-generic and generic overloads) to `PageViewModel`
  reporting exceptions to `ICommandErrorSink` and ignoring cancellations. Converted all 17 direct CommunityToolkit command
  instantiations across `ImportCenterViewModel`, `TeachersViewModel`, `TeacherEditorViewModel`, `TeacherDetailViewModel`,
  `StudentsStatusViewModel`, and `ShellViewModel` to `GuardedSyncCommand`. Added architecture test `NoDirectToolkitCommandConstruction`
  banning unapproved toolkit RelayCommand instantiations with allowlist count 4 on `PageViewModel.cs`. Added unit tests in
  `PageViewModelTests` (throwing sync command, cancellation ignored, generic parameter passthrough) and `ImportCenterViewModelTests`
  (export report failure caught and reported to error sink rather than rethrown). Total tests: 1,638 passed (Domain 32, Application 763,
  Infrastructure 364, App 479) (D-EH6).
- Task 8: Sweep local catch blocks and inline failure presentation. 26 local catches across ViewModels (`StudentFilesViewModel`, `StudentEditorViewModel`, `StudentCardViewModel`, `StudentsStatusViewModel`, `StudentsListViewModel`, `StudentMovementsViewModel`, `UsersAdminViewModel`, `SetupViewModel`, `SchoolIdentityViewModel`) routed to `ReportError(ex)` (`_errorSink.Report(ex)`), preserving busy-reset and local state while toasting policy copy (Warning for expected exceptions, localized copy + reference ID for known/unexpected). 13 raw inline status sites (`ImportCenterViewModel`, `UnresolvedWorklistViewModel`, `StageRulesViewModel`, `StaffViewModel`, `PrintPreviewService`) call `DescribeError(ex)` and set `error.Message` (leaving status unchanged on `Cancelled`). Friendly-copy pages (`DashboardViewModel`, `TeachersViewModel`, `StudentsListViewModel`) append `error.ReferenceSuffix` (or display `error.Message` for expected failures). Narrowed bare and empty catches in `Messaging.cs`, `ImportNormalizer`, `ImportPipeline`, and `MassarTemplateMatcher` to expected exception types. Architecture test `NoRawExceptionMessagesInTheUi` enforces with regex `\b(?:ex|exception)\.Message\b` that raw exception text is not accessed in `src/Pencil2.App` outside the allowlisted unlock loop in `StartupCoordinator.cs` (count 1 under D-EH7). Added tests for `SetupViewModel` (short password reports `BusinessRuleException` to sink) and `DashboardViewModel` (load failure logs through `Describe` with reference suffix).
- Task 9: Close-out documentation and manual demo verification. Completed decision log `D-EH1` to `D-EH7` in `decisions.md`; added error-handling reference ID support risk to `risks.md`; linked `hardening-plan.md` out-of-scope item to `error-handling-plan.md`. Manual demo results:
  - Task 5 startup demo: simulated failure in `SingleInstanceService.TryAcquire` produces `Startup failed {ErrorId}` in `<DataDir>\logs\pencil2-.log` and the modal RTL dialog displays the matching 8-character hex ID; normal startup creates a single daily file without `_001`.
  - Task 6 pre-shell demo: entering a short (< 8 chars) password in first-run setup presents a modal Warning dialog with «كلمة المرور مطلوبة (8 أحرف على الأقل)».
  Final test count after the error-handling pass: 1,641 passed (Domain 32, Application 763, Infrastructure 364, App 482) across all 4 test suites, with 0 warnings and 0 errors (`pwsh dotnet/build.ps1` green).

## Review-fixes pass (D-RF*)

- Task 8: Unsaved changes are confirmed through `INavigationService.CanLeaveAsync` before navigation, cycle/year
  switches and window close. A refused switch resets `SelectedCycle`/`SelectedSchoolYear` and leaves the session
  cycle/year, the persisted identity year, the activation handlers and the current page untouched; a refused close
  keeps the window open and starts no backup. `StudentProfileViewModel` marks tab edits dirty and stamps tab/risk
  saves with the actor id (D-RF15).
- Task 9 (D-RF8, D-RF16): one App-owned `DatabaseLifecycle` gate now serializes backup/restore against every unit and
  page activation. `GatedUnitOfWork` and `GatedBackupService` decorate the Infrastructure ports, so `IUnitOfWork` and
  `IBackupService` run on the correct side without Infrastructure referencing App. `ShutdownCoordinator` records the
  exit backup before awaiting it, `OnExit`/`SessionEnding` wait on that task with a 30 s bound, and a successful
  restore marks the lifecycle `Closing`, skips the pointless exit backup and relaunches through `IAppRestart`.
  Focused lifecycle, shutdown, startup and backup tests are green.
- Tasks 11-12 (D-RF17/D-RF18): login enforces a temporary password through a change-password step before signing in,
  verifies unknown users against a dummy hash, counts concurrent failures atomically and treats a backwards clock as
  an expired window. Password reset hashes before the unit, stages the DB-key password slot inside it and promotes
  only after commit (a failed promotion is recovered by the next new-password unlock); last-admin checks and
  mutations share one unit, unknown users raise `USER_NOT_FOUND`, and user/settings validation uses
  `ApplicationValidationException`. Focused suites green: Application 28, Infrastructure 25, App 19; solution build
  0 warnings/0 errors. A full Application run still reports the pre-existing `GoldenManifestTests` `risk.json` hash
  mismatch (untouched fixture).
- Task 13 (P1.3, D-RF4, D-RF19): recovery-key regeneration now stages a recovery-only pending slot; the DB key rotates,
  the slot is promoted and the in-memory key is cleared only after the operator confirms the key is saved, which first
  takes a pre-rotation backup. Unlock drops an unconfirmed recovery stage and never adopts it; staged password slots
  still promote as before. `PendingKey` now allows `Password`/`DataKey` to be absent (old full-shape files still load).
- Task 14 (D-RF3, D-RF20): backups are written to `<name>.db.partial`, validated read-only and renamed to `.db` only
  after a fsynced manifest and portable sidecar exist; failures remove every partial artifact. The sidecar carries
  the DPAPI slot plus the confirmed recovery slot (never the password slot or an unconfirmed staged slot), so another
  PC/profile can restore with the recovery key that was valid at backup time. Restore stages one temp copy, rekeys it
  to the current live key, swaps atomically and keeps the last three pre-restore copies.
