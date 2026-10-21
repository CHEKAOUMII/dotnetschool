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

Tasks 1–13 of `hardening-plan.md` are complete. Full suite green at 1,358 tests (Domain 14, Application 757,
Infrastructure 348, App 239).

- Task 1: baseline remeasured — 32 tables, 1,235 tests.
- Task 2: startup/design-time fail closed unless `PRAGMA cipher_version` proves SQLCipher is active.
- Task 3: keys go through `sqlite3_key`/`sqlite3_rekey` spans, never command text; buffers are zeroed and pools
  cleared on lock/logout.
- Task 4: `keys.json` v2 (stable master + sealed DB key), crash-safe `Pending` rotation, no `.bak`; password change
  and recovery regeneration rotate the DB key (D-HP1).
- Task 5: restore uses the backup's DPAPI key sidecar and rekeys the staged copy, refuses newer schemas, and refuses
  a tampered sidecar cleanly (D-HP2). Threat model: `threat-model.md`.
- Task 6: the audit interceptor owns the audited write transaction and defers `Created` rows until after the insert,
  so `EntityId`/`AfterJson` carry the real key; actor ids are `long?`; baseline regenerated (D-HP3).
- Task 7: users, cycle access, page role overrides, settings and school identity are audited; password hashes are
  redacted as `"***"`; composite keys are addressable; each committed import run writes one `Imported` row (D-HP4).
- Task 8: rule resets and seed retirements soft-delete through tracked removals; the three rule natural-key unique
  indexes are partial, so a reset value can be re-added; a source-scan test bans non-allowlisted EF bulk writes in
  Infrastructure; baseline regenerated (D-HP5).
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
  write, and run bulk/replace writes in one unit so a mid-batch failure leaves no partial rows. The correspondence
  id fallback now resolves the actor cycle (not the school year), and the pages await the services (D-HP8).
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
