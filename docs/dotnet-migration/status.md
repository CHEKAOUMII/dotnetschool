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
| Backup | encrypted `VACUUM INTO`, manifest hash, tamper detection, restore | `AuditAndBackupTests` |
| Importer | read-only plaintext source -> encrypted target via `SqliteImportTarget`; timestamp normalization, rejects, NULL coercion, idempotent re-run, dry run | `ElectronImportEndToEndTests` |
| DI | every registered page view-model resolves from the production container | `CompositionTests` |

## Fail-closed placeholders (`UnavailablePort<T>` -> `ModuleNotAvailableException`)

No persistence adapter yet; pages open but every data call reports "module not available":
`ITeacherRepository`, `IAffiliationRepository`, `IStaffRecordsRepository`, `ISmallDomainRepository`,
`IProfileRepository`, `IOrientationRepository`, `IStageTransitionRepository`, `IGradeStore`,
`IStageRuleSetStore`, `IDashboardQuery`, `ITimetableQuery`, `IExamScheduleService`,
`IReportRenderer`, `IStudentStatusExcelExporter`; `ImportPipeline` only has readers/validators/committers for Massar
students and student status.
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
