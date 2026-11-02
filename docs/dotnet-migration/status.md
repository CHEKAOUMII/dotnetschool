# Implementation status (what is real vs. not yet built)

Last updated with the PPR/FET import pass (2026-10-26). Source of truth for gate reviews; keep it honest.
Baseline before the hardening pass (2026-10-21): `pwsh dotnet/build.ps1` green, 1,235 tests (Domain 14, Application 685,
Infrastructure 299, App 237).

## Working end to end (covered by tests on a real SQLCipher file)

| Area | State | Evidence |
|---|---|---|
| Startup | unlock (DPAPI -> password/recovery fallback) -> `Migrate` -> first-run wizard -> login -> shell; encrypted backup on exit | `App.xaml.cs`, `Startup/*`, `StartupFlowTests` |
| First run | key hierarchy + recovery key + initial admin; second admin refused; short password refused before key material is written | `StartupFlowTests` |
| Login | scrypt (legacy) / PBKDF2 verify, lockout, rehash-on-login, last-login stamp | `EfUserCredentialStore`, `ElectronImportEndToEndTests` |
| Persistence (EF) | students, files, movements, absences, correspondence, users, cycle access, settings, school identity, page-role overrides, login attempts, audit log, teachers, teacher assignments/affiliations/aliases (`0001_Baseline` + `0003_TeachersStaff`, 33 tables) | migrations, `RepositoryRoundTripTests`, `TeacherPersistenceTests`, `TeachersStaffMigrationTests` |
| Audit | soft delete -> audit row with actor; identity/access/settings changes audited with the password hash redacted; one `Imported` row per committed import run | `AuditAndBackupTests`, `IdentityAuditTests` |
| Backup | atomic `.partial` -> `.db` `VACUUM INTO`, fsynced manifest, read-only hash/integrity validation, portable DPAPI+recovery sidecar, staged rekey restore with last three pre-restore copies | `AuditAndBackupTests`, `EncryptedBackupServiceAtomicityTests`, `EncryptedBackupServicePortabilityTests` |
| Database lifecycle | one App-owned writer-preferring gate (D-RF8/D-RF16): shared for units and page activation, exclusive for backup/restore; exit waits for the recorded backup, restore relaunches | `DatabaseLifecycleTests`, `ShutdownCoordinatorTests`, `AuditAndBackupTests` |
| Importer | read-only plaintext source -> encrypted target via `SqliteImportTarget`; timestamp normalization, rejects, NULL coercion, idempotent re-run, dry run | `ElectronImportEndToEndTests` |
| DI | every registered page view-model resolves from the production container | `CompositionTests` |
| Authorization | one Application-owned `RoleCapabilities` matrix drives page visibility and write capabilities; unknown/empty roles fail closed, mixed roles union, admin/developer bypass | `CapabilityMatrixTests`, `PageVisibilityParityTests`, `ApplicationAuthorizationArchitectureTests` |

## Staff-section rebuild (2026-10-25) — `staff-section-rebuild-plan.md`

In flight on this branch; see `decisions.md` ("Staff-section rebuild decisions (2026-10-25)") and
`dotnet/docs/dotnet-migration/parity/staff-section.md`.

- **Data (done):** additive migrations `0004_Inspectors`, `0005_StaffOperations` (staff_attendance,
  compensation_tracking, system_tags v3), `0006_TimetableData`, `0007_PerformanceInputs`
  (grades.teacher_id/teacher_name, support_sessions); column lists verified against `schema.final.sql`;
  speculative types (`StaffAttendanceDay`, `CompensationEntry`, `TeacherPerformance`) retired with their
  sync ports trimmed (`IStaffRecordsRepository` keeps TeacherAbsence; `ISmallDomainRepository` keeps
  events/notifications); importer mappings added for the new tables.
- **Ports/adapters (done):** `IInspectorRepository`, `IStaffAttendanceRepository` (legacy conflict check
  in-repo), `ICompensationRepository` (idempotent seed + 60-day cap), `ITagNoteRepository`,
  `ISupportSessionReader`, `JsonStaffTimetableReader` (over `timetable_data`), `EfGradeStore` (full
  `IGradeStore` incl. `ListByYearAsync`) — all registered in DI, round-trip tests on real SQLCipher files.
- **Application services (done):** `StaffAttendanceService`, `CompensationService` (+ `CompensationMerge`),
  `InspectorService` (+ new `InspectorsWrite` capability), `TeacherPerformanceService` +
  `TeacherNameSanitizer`; contracts in `Application/Staff/StaffServiceContracts.cs`. Legacy parity settings
  live in `StaffOptions` (`CompensationOptions.HonorAbsencePeriod`, `DailyReportOptions.DedupeSessions`,
  both default off = preserve legacy).
- **Retired:** the old check-in/check-out `StaffView`/`StaffViewModel` (Q1) and the `staff-attendance`
  registration that pointed at it; `teachers-absence` left out of the sidebar (Q2); sidebar staff section
  reordered to the legacy menu order with `teachers-performance` moved to reports.
- **Shipped pages:** inspectors (`InspectorsViewModel` + `InspectorsView`, `InspectorService`, backend stats,
  specialty junk-name filter, soft delete + audit PF-1, `InspectorsWrite` role capability, PQ-6 search),
  staff-attendance (`StaffAttendanceViewModel` + `StaffAttendanceView` replacing the retired check-in page:
  type toggle, subject/teacher/period, date or range + day pill, legacy «شهادة طبية» reason option, late arrival
  and duration, month-scoped stat cards + year total PQ-A1, no-timetable banner, type/date-filtered registry
  with pager 20, edit updates one record, duplicates/partial saves reported from the service outcome, soft
  delete + audit PF-6, grid time column with merged schedule blocks) and compensation-tracking
  (`CompensationViewModel` + `CompensationView` + `FlowDocumentCompensationPrintService`: idempotent
  seed-on-activate/refresh/range-change with «تم توليد N حصة», merged consecutive slots with one mark-done/undo
  for the whole group, stats before the status filter, top-3 pending teachers/sections, default range
  today−30 → today, pending default status, pager 20, FlowDocument print of the displayed rows) and
  staff-daily-report (`DailyReportService` + `TagNoteService` + `MentionIndex` + `DailyReportViewModel` +
  `DailyReportView` + `FlowDocumentDailyReportPrintService`: absence dedupe by id/name+subject, weekday sessions
  and lost hours, affected sections, cycle-label fallback, administrative context skips seeding, done/total stat,
  18 tag types with contextual detail label, `note_group` edit/delete, @mention autocomplete with the legacy
  caps, screen-only sessions grid, FlowDocument print with the signature block).
  students-list is complete (count badge, client sort, card, print, filter persistence, page size 25).
- **tracking-teachers-performance (shipped):** `PerformanceViewModel` + `PerformanceView` over the
  golden-tested `TeacherPerformanceService` (19 formula tests) with the subject → semester → teacher cascade,
  4 KPI cards, ranking table (rating/trend badges, row selection reloads the teacher card), the four Q8 chart
  controls in `Pencil2.UI/Controls/Charts.cs` (distribution, sections, semester comparison, radar),
  compensation/support block, inspections/activities list, `ICsvExportSink` SaveFileDialog export and
  `FlowDocumentPerformancePrintService`.
- **teachers-list (shipped):** assignment review over `0008_AssignmentReview` (`AssignmentReviewService`:
  managers confirm/reject/move with legacy decision columns, review queue, drawer rows/actions; non-managers see
  confirmed+active only), unresolved grade-identity resolution over `0009_GradeTeacherResolution` (manager card
  groups unresolved raw names, writes `teacher_id`/`teacher_name`/`teacher_resolution='resolved'`, creates
  `manager_review` assignment suggestions), print grouped by specialty with signature column, Import Center
  shortcut, drawer administrative/professional/personal sections and the async unit-of-work `TeacherService`
  writes. Residual: resolving does not duplicate the legacy teacher-alias write (PQ-19).
- **Verification (grade-resolution pass):** `pwsh dotnet/build.ps1` green, 2,033 tests (Domain 32,
  Application 950, Infrastructure 437, App 614), 0 warnings/0 errors. The old wall-clock assertion in
  `StudentCommandAtomicityTests.YearClearWithPendingWorklistCompletesWithoutDatabaseLock` was replaced by a
  deterministic `IDbContextFactory` context count (exactly one context for the year clear), which removes the
  full-suite flake recorded in the previous status.

## Fail-closed placeholders (`UnavailablePort<T>` -> `ModuleNotAvailableException`)

No persistence adapter yet for these eight ports: `IProfileRepository`, `IOrientationRepository`,
`IStageTransitionRepository`, `ITimetableQuery`, `IExamScheduleService`, `IReportRenderer`,
`IStudentStatusExcelExporter` (and `IStaffRecordsRepository`/`ISmallDomainRepository` were retired with the
old StaffView — their remaining members have no page). `ITeacherRepository` and `IAffiliationRepository`
are wired (`EfTeacherRepository` / `EfAffiliationRepository`), and `IStageRuleSetStore` and `IDashboardQuery`
were already wired. Since D-RF1, a page whose required ports are all unavailable is hidden
from the sidebar and refused by navigation (student-profile, grades, exams schedule/rooms,
timetable, reports); a partially available page stays visible with the dead action disabled (students-status
export). `teachers-list`, `staff-attendance`, `compensation-tracking` and `staff-daily-report` now have their
required ports wired and are visible; the `تدبير الموظفين` sidebar group is restored.
`ImportPipeline` has readers/validators/committers for Massar students, student status, NotesCC grades, PPR teachers and FET timetables.
Remove an entry in `AppComposition.AddPencil2Application` as each adapter lands.

## Known gaps vs. the plan

- `0001_Baseline` + `0003_TeachersStaff` cover 33 tables of ~55; `ImportTables.OrderedTables` names tables the
  target does not have yet (reported via `SqliteImportTarget.SkippedTables`, never silent). New module tables land
  as additive migrations (D-A, `decisions.md`) instead of regenerating the baseline, because `0002` and dev
  databases already exist.
- Electron -> target NULL handling: target string columns are NOT NULL, Electron's are nullable. The importer coerces
  to a neutral value and counts it (`NullCoercions`); the entity model should be relaxed per field (decision needed).
- Golden fixtures missing: stage-rule resolver, subject weights, exam counts, absence ranges, affiliations.
- Holidays: holidays not configurable yet (injected as port dependency or empty set).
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
- Tasks 1-3 (D-RF12/D-RF13/D-RF14): every Infrastructure store leases through `AmbientDbScope` (one connection per
  unit, `DbContextLeaseAllowlistTests` guards the source), single-student delete shares the year-clear cascade, LIKE
  searches escape wildcards literally, and worklist suggestion applies run audited in one unit with `MarkReviewed`
  (`UnresolvedWorklistTests`, `StudentCommandAtomicityTests`, `RepositoryRoundTripTests`).
- Tasks 4-5 (D-RF2*, D-RF1): the Application-owned `RoleCapabilities` matrix drives page visibility and every write
  service; `settings-users` is admin-only. Pages whose required ports resolve to `UnavailablePort` are hidden from the
  sidebar and refused by navigation; partially available pages keep the dead action disabled.
- Tasks 6-7 (D-RF27/D-RF28, landed in the pre-pass checkpoint): the import pipeline binds its context from
  `IActorProvider`, catches only expected failures, and rejects empty-normalizing codes at the real row number;
  authorization failures resolve to localized `Errors.*` keys and `ImportFailure.Details` never carries exception text.
- Tasks 15-16 (D-RF23/D-RF24): superseded page activations are cancelled and their late failures produce no toast,
  toasts marshal to the dispatcher, and provider validation (`ValidateOnBuild`/`ValidateScopes`) is on in every
  environment with a composition test resolving every page VM.
- Tasks 17-18 (D-RF21/D-RF22): typed `AuthorizationException` codes replace BCL `UnauthorizedAccessException`, grades
  bind their cycle/actor from `IActorProvider`, and the absence year replace resolves and writes atomically.
- Tasks 19-20 (D-RF25/D-RF26): previews stage behind opaque one-commit tokens (`ALREADY_COMMITTED`/`SOURCE_CHANGED`/
  `STAGE_EXPIRED`), and the Electron importer flushes the worklist on its own transaction with prepared per-table
  commands (benchmark asserts command counts, not time).
- Rekey under the gate (D-RF29): the password-slot promote and the recovery-key confirm hold the lifecycle gate's
  exclusive side across backup + rekey, so a concurrent page load can no longer race the SQLCipher rekey.
- Task 21 (D-RF9, D-RF30): audit `Modified` rows store only changed columns plus the key; `AuditRetentionService`
  purges rows older than `systemLogsRetentionDays` (default 730) chunked under the gate after startup and records one
  `Purged` row.
- Task 22 (P2.5, D-RF31): `Debouncer`/`ShutdownCoordinator` and the two list view-models take a `TimeProvider`;
  real-time sleeps were replaced by `FakeTimeProvider.Advance`, exposed command tasks or start signals; the source
  scan `TaskDelayAllowlistTests` bans literal `Task.Delay(` in test projects.

**Not yet implemented from the review-fixes plan:** Task 10 (lock/logout/idle auto-lock; nothing half-landed except
the inert `DatabaseLifecycle.MarkLocked` stub) and Phase 3 (Tasks 23-27: typed student patch, long ids, page
catalog, Arabic ratchet, hygiene sweep). Task 26's phase-2 error-contract ratchet is likewise pending.

## Staff/students Phase 1a (2026-10-25)

Plan: `staff-students-pages-reconstruction-plan.md` Phase 1a, master-data layer only. Milestone 2 (the seven
rebuilt pages) landed its data/port/service layers in `d63cd05` and ships page by page; see the staff-section
section above for the current page status.

- `teachers` is real: `Teacher` derives from `AuditableEntity`/`IAudited`, maps `FunctionCode` to the legacy
  `source_function_code`, indexes `school_year`, and has a partial unique PPR index per year filtered by
  `ppr IS NOT NULL AND ppr <> '' AND deleted_at IS NULL`. Soft delete and audit use the shared global filter and
  interceptor (D-D).
- Additive `0003_TeachersStaff` (D-A) creates `teachers` and adds three Restrict FKs from
  `teacher_teaching_assignments`, `teacher_cycle_affiliations` and `teacher_aliases` (SQLite table rebuilds).
  Orphan child `teacher_id` rows inherited from a `0002` database get one placeholder teacher each before the FKs
  (D-E). The target is 33 tables; `0001_Baseline` is unchanged.
- `EfTeacherRepository` and `EfAffiliationRepository` replace the two `UnavailablePort` registrations.
  `IAffiliationRepository`/`AffiliationService` are async and take `IUnitOfWork`; manual add/remove writes an
  explicit `TeacherCycleAffiliation` audit row, and cycle checks follow D-C (known cycles include soft-deleted,
  institution cycles must be live and active).
- `teachers-list` declares no required ports and is visible; the `تدبير الموظفين` sidebar group is restored.
  `staff-attendance` remains hidden behind `IStaffRecordsRepository`/`ISmallDomainRepository`.
- Tests: `TeacherPersistenceTests` covers a real-SQLCipher teacher round-trip, soft delete + audit, the partial
  PPR index, manual affiliation audit/removal, ministry ownership and cycle rules; `TeachersStaffMigrationTests`
  covers `0002` -> `0003`, child-row preservation/placeholder repair, index/FK SQL and an empty `foreign_key_check`.
  Sidebar, drift, FK-matrix and lookup-plumbing tests were updated for the restored page and enforced FKs.
- Full suite: `pwsh dotnet/build.ps1` green, 1,810 tests (Domain 32, Application 814, Infrastructure 430,
  App 534), 0 warnings/0 errors.

## PPR/FET Import Center (2026-10-26)

Implemented per `ppr-fet-import-plan.md`. PPR teacher imports now parse, validate and upsert teacher identities,
aliases and ministry affiliations. FET imports support project and placement inputs, validation, cycle-scoped
replacement and manual teacher mapping. `timetable_data` is keyed by school year and cycle; the staff timetable
reader resolves only the requested cycle. Institution-code review and replacement require explicit confirmation;
year mismatch is advisory.

- Verification: `pwsh dotnet\build.ps1` passed (Domain 32, Application 1,239, Infrastructure 549,
  App 675; 2,495 total, 0 warnings/0 errors). Review-fix coverage includes sibling-field
  `_teachers.xml`, resolver placeholder order, PPR scope/affiliation safety, empty `LA_*`
  translation, Massar year shape, multi-set `students_all`, source-hash stability, explicit
  confirmation at commit, migration downgrade, and FET read-back/rollback.

## School architecture baseline (2026-10-28)

- Task 1: clean `school-architecture` branch baseline recorded. `pwsh dotnet/build.ps1` passed with
  2,574 tests (Domain 32, Application 1,266, Infrastructure 578, App 698), 0 warnings and 0 errors.
- Task 2: added a shared compiled-migration catalog; startup refuses unknown applied ids before backup/migration,
  and restore refuses unknown ids while retaining its newer-schema check. Focused migration/restore tests passed;
  full solution: 2,577 tests (Domain 32, Application 1,266, Infrastructure 579, App 700), 0 warnings/errors.
- Task 3: single-instance mutex scoped to SHA-256 hash of normalized data folder path (Global\\Pencil2_SingleInstance_v2_{hash});
  treats UnauthorizedAccessException as a second instance. App tests updated and passing (703 tests).
- Task 4: write-by-default authorization scanning implemented in ApplicationAuthorizationArchitectureTests. Read prefix allowlist (Get, List, Count, Find, Load, Preview, Validate, Search) + [ReadOnlyOperation] attribute. Verified that all Application write methods call AccessPolicy.Require, AcademicWriteGuard.Require, or allowed private helpers. Solution test suite: 2,596 passed (Domain 32, Application 1,282, Infrastructure 579, App 703).
- Task 5: Arabic PDF spike revised after owner feedback. Mixed runs, dates, rank, and grade display were corrected (D-SA13); the revised PDF and physical printout await owner sign-off before Phase 4.
- Task 6: School-year calendar data (D-SA1). Implemented `SchoolYearCalendar` domain record and pure `SchoolYearStateEvaluator` with August rollover rule, clock rollback lock, and reopen window expiry. Added additive migration `0013_SchoolYears` adding `school_years` table and `SchoolYearRow` entity configuration. Implemented `ISchoolYearCalendarRepository` / `EfSchoolYearCalendarRepository` and `ISchoolCalendar` snapshot ports. Migration upgrade and reversibility verified in `SchoolYearsMigrationTests`. Full domain evaluation tests passed in `SchoolYearStateEvaluatorTests`.
- Task 7: Write gate with the closed-year rule, on grades and absences (D-SA11, D-SA2). Implemented `IAcademicWriteGuard` / `AcademicWriteGuard` enforcing capabilities, actor cycle, and closed year (`YEAR_CLOSED`). Routed all writes in `GradeService`, `GradeImportUndoService`, and `AbsenceService` through `_guard.Require(...)`. Updated `GradesValidator` and `AbsencesValidator` to evaluate each row and reject closed-year rows in import previews. Updated `GradesSheetsViewModel` and `DailyAbsencesViewModel` to evaluate read-only state and disable saves on closed years. Verified with 2,639 tests green across all 4 projects (Domain 53, Application 1,295, Infrastructure 581, App 710), 0 warnings and 0 errors.
- Task 8: Closed-year rule in the remaining services and imports (D-SA2). Routed year-scoped writes in `StudentCommandService`, `CorrespondenceService`, `ProfileTabService`, `OrientationService`, `StageTransitionService`, `TeacherService`, `StaffRecordsService`, `CompensationService`, and `StaffAttendanceService` through `AcademicWriteGuard`. `ImportPipeline` previews report `YEAR_CLOSED` as a blocking reject and commits refuse. Extended `BulkWriteAllowlistTests` to direct ADO.NET `CommandText` writes. Verified with 2,697 tests green across all 4 projects (Domain 53, Application 1,345, Infrastructure 589, App 710), 0 warnings and 0 errors.
- Task 9: Backstop, close, reopen, and expiry (D-SA1, D-SA2). Both `SaveChanges` overrides call the new `ClosedYearBackstop`, refusing year-scoped writes to closed years with `YEAR_CLOSED` (fail closed with no snapshot; `school_years` allowlisted). New `SchoolCalendarService` with `ReopenYearAsync`/`CloseYearAsync` (`YearReopen`, granted to principal) and `UpdateYearDatesAsync` (`SchoolSettingsWrite`, `YEAR_DATES_LOCKED` on closed years). Snapshot loads and sign-in persist reopen expiry and natural close. Verified with 2,731 tests green across all 4 projects (Domain 53, Application 1,366, Infrastructure 601, App 711), 0 warnings and 0 errors.

## Fundamentals fixes (D-SF*) — 2026-11-01

Full execution of `docs/dotnet-migration/fundamentals-fixes-plan.md` (Tasks 1–24, decisions `D-SF1` through `D-SF21`):

- **Tasks 1–4: Backup ordering, tiered retention, bounded exit, and artifact cleanup (`D-SF1`, `D-SF2`).**
  - Added monotonic `Sequence` to `BackupManifest` and ordered rotation by `(Sequence desc, FileName desc)`.
  - Implemented tiered backup retention: 10 recent sets, 14 daily sets, and 3 pre-migration sets (`KeepDailyDays = 14`, `KeepPreMigration = 3`), bounded to <= 28 x DB size.
  - Added cancellation tokens to exit backups with 30s timeout.
  - Automated stale-file cleanup: `SweepStaleArtifacts()` sweeps `.db.partial`, `.tmp`, and orphan sidecars before backups; `SweepStaleRestoreStaging()` removes `.restore-*` at startup before DB open.
- **Task 5: Audit retention floor and range bounds (`D-SF3`).**
  - Added 365-day retention floor (`MinRetentionDays = 365`). Clamped imported/stored values in `1..364` to 365.
  - `SettingsMinService.SetAsync` validates `systemLogsRetentionDays` in `365..3650` with code `SETTING_OUT_OF_RANGE`.
- **Tasks 6, 7, 12: Observability, startup backfill retry, and first-login hardening (`D-SF4`, `D-SF8`).**
  - Importer backfill failures recorded in `ImportReport.PostCommitWarnings` by stable error code.
  - Absence days backfill extracted to `AbsenceDayBackfill.RunAsync` and executed idempotently at every startup.
  - Password slot promotion failures wired to `Serilog.Log.Error`.
  - `CompletePasswordChangeAsync` requires `user.MustChangePassword == true` and evaluates `LockoutPolicy.EvaluateLoginAttempt`.
- **Tasks 8 & 9: Optimistic concurrency tokens on profile tabs and editors (`D-SF5`).**
  - Configured `UpdatedAt` as `.IsConcurrencyToken()` on `StudentProfileData`, `Student`, and `Teacher`.
  - Stamped timestamps truncated to whole milliseconds in `AuditSaveChangesInterceptor` to align with SQLite `.fffZ` storage.
  - Added migration `0015_ConcurrencyTokens`.
  - Profile tabs track loaded `UpdatedAt` and detect conflicts, offering *Reload tab* or *Overwrite*.
  - Student and teacher editors detect conflicts and offer *Reload*.
- **Task 10: Absence cycle resolution and backfill (`D-SF6`).**
  - Added migration `0016_AbsenceCycleBackfill` backfilling missing `cycle_code` from active student records.
  - `SqliteImportTarget` resolves cycle from matching student enrollment or rejects with `CYCLE_UNRESOLVED`.
- **Task 11: One grade-band rule SSOT (`D-SF7`).**
  - Added `GradeBands` in `Pencil2.Domain.Grading` (`Classify` on `GradeValues.Round2(value)`). Text and colour badges agree on `9.996`.
  - `StudentGradeBands.Classify` and `TeacherPerformanceService.BuildDistribution` delegate to `GradeBands.Classify`.
- **Tasks 13–16, 18: UI data-loss prevention, dirty guards, student names, and clocks (`D-SF9`–`D-SF13`, `D-SF19`).**
  - `GradesSheetsViewModel` saves dirty rows only, validates batch atomicity, populates `StudentName`, and classifies errors through `DescribeError(ex)`.
  - In-page rebuilds and navigation guarded by `IDirtyAware` confirmation prompts in `GradesSheetsViewModel` and `DailyAbsencesViewModel`.
  - Daily absences clearable legacy hours (`ClearLegacyHours`) and generation-guarded roster loads (`_loadGeneration`).
  - School identity validates school year with `StudentValidation.RequireSchoolYear` before writing to identity store.
  - One domain age rule in `StudentAge.AgeAt` and one local clock injected into App ViewModels.
  - WPF numeric input bindings respect current UI culture decimal commas (`FrameworkElement.LanguageProperty`).
- **Task 17: Grade unique indexes, audit & soft-delete (`D-SF15`).**
  - Added migration `0017_GradesAuditAndLegacyUniqueness`.
  - `GradeRecord` implements `IAudited`, `ISoftDeletable`, `ICycleScoped` (`created_at`, `updated_at`, `deleted_at`).
  - Partial unique indexes filter `AND deleted_at IS NULL` on active new-key and legacy-key shapes.
  - `EfGradeStore.DeleteAsync` soft-deletes and writes `audit_log` entry with reason.
  - `GradeService.DeleteAsync` refuses foreign cycle deletions with `FORBIDDEN`.
  - `EfGradeStore.SaveCoreAsync` handles concurrent legacy-key insert collision by in-place reload and retry.
- **Tasks 19–21: Concurrency, encoding, and field preservation (`D-SF14`, `D-SF16`, `D-SF17`).**
  - Atomic monthly absence updates by holding SQLite write lock before reading totals.
  - CSV encoding detection with `Windows-1256` fallback and `\uFFFD` rejection.
  - Student re-import preserves existing `RegistrationType`.
- **Task 22: Persisted school holidays and worklist authorization (`D-SF18`, `D-SF20`).**
  - Added migration `0018_SchoolHolidays` creating `school_holidays` table (`SchoolHolidayRow`).
  - Implemented `DatabaseHolidayProvider` querying persisted holidays; removed mutable static `AbsenceRanges.Holidays`.
  - Enforced `Capability.ImportWrite` authorization and session actor username tracking in `UnresolvedWorklistService`.
- **Task 23: Correctness and observability batch (`D-SF21`).**
  - `UserAdminService` last-admin unit of work with `LAST_ADMIN` code.
  - `DailyReportService` compensation seed failure callback.
  - `StudentCommands.cs` validates `"status"` edits against `StudentStatusCodes.IsValid`, rejecting invalid with `INVALID_STATUS`.
  - `StaffRecordsService.DeleteAbsenceAsync` awaits active school year.
  - `StaffAttendanceRecordEntityConfiguration` throws `InvalidOperationException` on unknown enum text.
  - `AuditReader.RestoreAsync` safely inspects primary key properties.
  - `ImportCenterViewModel.CommitAsync` clears stage token and disables `CanCommit`.
  - `Session.cs` logs warning on identity-store read failures.
- **Task 24: Documentation close-out and full test verification.**
  - Full verification via `pwsh dotnet/build.ps1` green: 2,941 tests (Domain 74, Application 1,425, Infrastructure 662, App 780), 0 warnings and 0 errors under `-warnaserror` (Release configuration).
  - All decisions recorded in `decisions.md` (`D-SF1` through `D-SF21`) and all findings marked resolved in `software-fundamentals-review-2026-10-31.md`.

## Release notes

- **Optimistic concurrency protection:** Editing student records, teacher records, or student profile tabs now warns the user if another user or import modified the record concurrently. Profile tabs provide an explicit choice to either *Reload tab* (discarding local changes) or *Overwrite* with local edits.
- **Accidental edit protection:** Grade sheets and daily absence registers now mark the screen as modified immediately upon changing marks or attendance slots. Navigating away or changing date/section prompts for confirmation before discarding unsaved edits.
- **Student names on grade sheets:** The grade sheet screen now displays student full names alongside student codes for easier reference.
- **Clearable legacy absence hours:** Imported absence hours can now be cleared or updated directly from the daily absence register.
- **Persisted school holidays:** School holiday dates are now persistently stored in the school database and respected by daily absence validation and certificate range calculations.
- **Arabic and French decimal input:** Numeric fields in grade sheets and stage rules now correctly accept both commas and periods as decimal separators according to the system language.
- **Robust backup retention:** Automated backups are now preserved using a 3-tier retention policy (10 newest backups, 14 daily snapshots, and 3 pre-migration safety points), preventing recent backups from being overwritten during rapid restarts or system clock rollbacks.
- **Closed school years are read-only:** Once an academic year closes (after its end date or when explicitly closed by the principal), all modifications to its grades, attendance records, and imports are blocked across the UI, import pipeline, and services with `YEAR_CLOSED` («الموسم الدراسي مغلق ولا يقبل التعديل.»). Task 8 extends the block to students, correspondence, profiles, orientation, teachers, and staff records. Task 9 locks closed-year start/end dates (`YEAR_DATES_LOCKED`) and lets the principal close a year or reopen it briefly with a reason.
