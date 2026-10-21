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
| Audit | soft delete -> audit row with actor; restore | `AuditAndBackupTests` |
| Backup | encrypted `VACUUM INTO`, manifest hash, tamper detection, restore | `AuditAndBackupTests` |
| Importer | read-only plaintext source -> encrypted target via `SqliteImportTarget`; timestamp normalization, rejects, NULL coercion, idempotent re-run, dry run | `ElectronImportEndToEndTests` |
| DI | every registered page view-model resolves from the production container | `CompositionTests` |

## Fail-closed placeholders (`UnavailablePort<T>` -> `ModuleNotAvailableException`)

No persistence adapter yet; pages open but every data call reports "module not available":
`ITeacherRepository`, `IAffiliationRepository`, `IStaffRecordsRepository`, `ISmallDomainRepository`,
`IProfileRepository`, `IOrientationRepository`, `IStageTransitionRepository`, `IGradeStore`,
`IStageRuleSetStore`, `IDashboardQuery`, `ITimetableQuery`, `IExamScheduleService`,
`IReportRenderer`, `IStudentStatusExcelExporter`; `ImportPipeline` has no readers/validators/committers.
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
