# Pencil2 .NET — Software Fundamentals Fixes Plan (Unified & Verified)

Status: DRAFT (2026-11-01), awaiting owner approval. The decisions below use recommended defaults; the owner can change
any of them before the task that records it starts.

## Sources and Provenance

This unified plan reconciles and supersedes the two earlier draft plans (`docs/dotnet-migration/fundamentals-fixes-plan.md`
and `docs/software-fundamentals-fixes-plan.md`) after the four-verifier audit recorded in
`docs/reviews/fundamentals-fixes-plans-review-2026-10-31.md` and a subsequent deep code verification pass:

1. **`docs/reviews/software-fundamentals-review-2026-10-31.md`** — findings `F1`–`F8` and `L1`–`L4` (backup rotation,
   post-commit backfills, audit retention floor, exit-backup artifact leaks, optimistic concurrency tokens, absence
   `cycle_code` backfill, grade-band consolidation, first-login password lockout).
2. **Working-tree software-fundamentals inventory (`SF1`–`SF27`, persisted in §1 below)** — grade-sheet dirty-row saves,
   shell dirty guards, daily-absence legacy hours and load race, school-identity year validation, dashboard age calculation,
   monthly absence concurrency, grade-cell legacy uniqueness and audit/soft-delete, CSV encoding detection, student re-import
   field preservation, persisted school holidays, culture-aware numeric bindings, worklist authorization, and clock/enum/status
   hygiene. (`SF24` was proved false against `GradeValues.Round2` and golden fixtures and is dropped; `SF19` is merged into `F2`/Task 6.)
3. **Cross-referenced prior reviews:**
   - `docs/reviews/code-review-2026-10-31.md` (full-codebase review, `S-nn` / `P-nn` IDs) — `SF10` = §3.2 item 3
     (`AbsenceRanges.Holidays`), `SF20` = §3.2 item 17 (`GradesViewModels.cs:207-210`).
   - `docs/code-review-school-architecture-diff-2026-10-31.md` (Tasks 1–9 diff review, `F*` / `C*` / `R*` IDs) —
     `SF18` = `L1` = diff-review `F1` (`StaffService.cs:79`), `SF3` complements diff-review `R3`/`C2` (school-year
     validators), and Task 17 incorporates diff-review `F20` (actor-cycle check on `GradeService.DeleteAsync`).
4. **`docs/dotnet-migration/review-fixes-plan.md` and `docs/dotnet-migration/school-architecture-plan.md`** — ground rules,
   migration lane discipline, and task format.

Paths are relative to `dotnet/` unless they start with `docs/`. Decision IDs use the single unified prefix `D-SF`
(`D-SF1`–`D-SF20`).

---

## 1. Consolidated Findings Inventory

### 1.1 Findings from `software-fundamentals-review-2026-10-31.md` (`F1`–`F8`, `L1`–`L4`)

| ID | Severity | Lens | Location | Verified summary | Task |
|---|---|---|---|---|---|
| F1 | High | Blast radius | `src/Pencil2.Infrastructure/Backup/BackupOptions.cs:14`, `EncryptedBackupService.cs:707-728` | Count-only rotation (`KeepCount = 10`) shared by exits, migrations, and rekeys; sorting by filename timestamp means a clock rollback can delete the backup just created while returning a success manifest | Tasks 2, 3 |
| F2 (incl. SF19) | Medium | Observability | `src/Pencil2.Infrastructure/Importer/ElectronDbImporter.cs:199-244`, `src/Pencil2.Application/Auth/LoginService.cs:247`, `src/Pencil2.Application/SettingsMin/UserAdmin.cs:319` | Electron importer post-commit backfill failures are swallowed; absence-days backfill never retries at startup; DB-key password-slot promotion failures go only to `Trace.TraceError` with no listener | Tasks 6, 7 |
| F3 | Medium | Blast radius | `src/Pencil2.Infrastructure/Audit/AuditRetentionService.cs:88-99`, `src/Pencil2.App/App.xaml.cs:148-167` | `ResolveRetentionDays` accepts any value `>= 1` and purges `audit_log` at every launch without a floor | Task 5 |
| F4 | Medium | Idempotency | `src/Pencil2.App/Shell/ShutdownCoordinator.cs:79`, `src/Pencil2.App/App.xaml.cs:303-323`, `src/Pencil2.Infrastructure/Backup/EncryptedBackupService.cs:70,650-671` | Interrupted exit backups on the session-ending/`OnExit`/fallback paths leave `.db.partial`, `.tmp`, orphan sidecars, and `.restore-*` files that are never swept | Task 4 |
| F5 | Medium | Race conditions | `src/Pencil2.Infrastructure/Repositories/EfProfileRepository.cs:27-55`, `EfStudentRepository.cs:431-460`, `EfTeacherRepository.cs` | No `IsConcurrencyToken` anywhere; profile tabs and student/teacher editors overwrite newer changes silently | Tasks 8, 9 |
| F6 | — | Least privilege | `src/Pencil2.App/Navigation/Navigation.cs:121-166` | `page_role_access` overrides apply only to navigation visibility; services authorize via `AccessPolicy.Require` (deliberate per `review-fixes-plan.md:41` D-RF2) | Task 24 (doc pointer) |
| F7 | Low | Data modeling | `src/Pencil2.Infrastructure/Migrations/Pencil2DbContextModelSnapshot.cs:41-43,114-116`, `SqliteImportTarget.cs` | `absences.cycle_code` and `absence_days.cycle_code` are nullable; NULL rows from the Electron importer are invisible to cycle-filtered reads but block re-entry via the unique index | Task 10 |
| F8 | Low | SSOT | `src/Pencil2.Domain/Grading/GradeValues.cs:51-76`, `src/Pencil2.Application/Students/StudentListQuery.cs:78-104`, `src/Pencil2.Application/Staff/TeacherPerformanceService.cs:513-541` | Grade bands (16/14/12/10) duplicated; `FormatAverage` formats `F2` text but colours raw value (`9.996` → `"10.00"` with fail colour); `BuildDistribution` `< x.99` gaps drop `9.99`/`11.99` | Task 11 |
| L1 (SF18) | Low | Queues & async | `src/Pencil2.Application/Teachers/StaffService.cs:79` | `StaffRecordsService.DeleteAbsence` calls `.GetAwaiter().GetResult()` (dormant; no production callers, matches diff-review `F1`) | Task 23 |
| L2 | Low | Least privilege | `src/Pencil2.Application/Auth/LoginService.cs:189-257` | `CompletePasswordChangeAsync` skips `LockoutPolicy.EvaluateLoginAttempt` and does not verify `MustChangePassword == true` | Task 12 |
| L3 | Low | Coupling | `src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs:93-115,1028,1464,1503` | 22 constructor parameters (12 optional `= null`), direct `OpenFileDialog`/`SaveFileDialog`/`Clipboard` usage | Out of scope (separate plan) |
| L4 | Low | Least privilege | `src/Pencil2.App/Services/AppHostFactory.cs:28`, `tests/Pencil2.App.Tests/CompositionTests.cs:27` | `--Encryption:Enabled=false` accepted in Release builds (T12 residual; requires test-host refactor first) | Out of scope (owner decision) |

### 1.2 Verified Working-Tree Findings (`SF1`–`SF27`)

| ID | Severity | Lens | Location | Verified summary | Task |
|---|---|---|---|---|---|
| SF1 | High | Idempotency / SSOT | `src/Pencil2.App/Grades/GradesViewModels.cs:169` | `SaveAsync` rebuilds a `GradeRecord` for every loaded row (no row `IsDirty`); saving after a concurrent import overwrites untouched cells with stale values | Task 13 |
| SF2 | High | Observability / UX | `src/Pencil2.App/Grades/GradesViewModels.cs:159-211`, `src/Pencil2.App/Absences/DailyAbsencesViewModel.cs:330-346,519-524` | Neither `GradesSheetsViewModel` nor `DailyAbsencesViewModel` calls `MarkDirty()` on row edits, so the shell `IDirtyAware` guard (`Navigation.cs:273`) never fires; changing date/section in daily absences rebuilds without confirmation | Task 14 |
| SF3 | High | Data modeling / SSOT | `src/Pencil2.App/Settings/SchoolIdentityViewModel.cs:160-176` | Free-text school year is saved to the identity store unvalidated and `StudentValidationException` from `_schoolYears.SetActiveAsync` is swallowed, leaving the stored year out of sync with the active session year | Task 16 |
| SF4 | High | Data modeling | `src/Pencil2.App/Dashboard/StudentDashboardQuery.cs:47-50` | Age computed as `_clock.GetUtcNow().Year - BirthDate.Value.Year` without subtracting 1 when the student's birthday has not yet occurred this year | Task 18 |
| SF5 | High | Wrong results | `src/Pencil2.App/Absences/DailyAbsencesViewModel.cs:687,704-707` | `HasLegacyHours` is folded into `isAbsent`; unticking all slots on a legacy-hours row still saves `isAbsent == true` with `hours = student.LegacyHours`, never reaching `deleteCodes` | Task 15 |
| SF6 | Medium | Race conditions | `src/Pencil2.Application/Absences/AbsenceService.cs:284-379` | `RecordDailySaveAsync` reads `storedTotals` before acquiring the SQLite write lock in `SaveDailyAbsencesAsync`, and `Absence` has no concurrency token | Task 19 |
| SF7 | Medium | Race conditions | `src/Pencil2.Infrastructure/Repositories/EfGradeStore.cs:379-452`, `src/Pencil2.Infrastructure/Data/LookupChildEntityConfigurations.cs:77-86` | Grade upsert is check-then-insert; the partial unique index covers only new-key rows (`subject_code IS NOT NULL AND assessment IS NOT NULL`), leaving legacy-key rows (`subject_code IS NULL`) without DB uniqueness | Task 17 |
| SF8 | Medium | Data modeling | `src/Pencil2.Infrastructure/ImportCenter/Readers/CsvReader.cs:95-102` | `Encoding.UTF8` replaces invalid bytes with `U+FFFD` without throwing, making the `catch` fallback dead code; Windows-1256 Arabic CSVs import garbled names | Task 20 |
| SF9 | Medium | SSOT | `src/Pencil2.Application/ImportCenter/StudentsCommitter.cs:95`, `src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs:314` | Re-importing a student roster unconditionally overwrites `existing.RegistrationType` with `"new"`, reverting manual edits | Task 21 |
| SF10 | Medium | SSOT | `src/Pencil2.Domain/Absences/AbsenceRanges.cs:23`, `src/Pencil2.Application/Absences/AbsenceService.cs:67`, `src/Pencil2.App/Services/AppComposition.cs:110` | Static `AbsenceRanges.Holidays` is never populated and `ConfiguredHolidayProvider` is registered parameterless; `HOLIDAY` validation never fires in production (also `code-review-2026-10-31.md` §3.2 item 3) | Task 22 |
| SF11 | Medium | Consistency | `src/Pencil2.Application/SettingsMin/UserAdmin.cs:97,170-191,209-230` | Last-admin check and mutation are not wrapped in a single unit-of-work transaction with a stable `LAST_ADMIN` error code | Task 23 |
| SF12 | Medium | Blast radius | `src/Pencil2.Infrastructure/Repositories/EfGradeStore.cs:278-294`, `src/Pencil2.Domain/Grading/StageRuleEntities.cs:87-91` | `GradeRecord` XML doc claims soft-delete + audit, but the class implements neither `IAudited` nor `ISoftDeletable` and `DeleteAsync` hard-deletes without checking the actor's cycle (diff-review `F20`) | Task 17 |
| SF13 | Medium | Race conditions | `src/Pencil2.App/Absences/DailyAbsencesViewModel.cs:548-666` | `LoadRosterAsync` re-reads live `SelectedSection` and `Date` across three `await` points (`:561, :564, :588`) and does not check cancellation/generation after `:588` before mutating `Students` | Task 15 |
| SF14 | Medium | Data modeling | `src/Pencil2.App/Grades/Views/GradesSheetsView.xaml:99-100`, `src/Pencil2.App/StageRules/Views/StageRulesView.xaml:436,443,450` | No `FrameworkElement.LanguageProperty` override and no binding parse-error tracking; typing `"15,5"` fails conversion silently, leaving the old value in the VM and reporting save success | Task 18 |
| SF15 | Medium | Observability | `src/Pencil2.Application/Staff/DailyReportService.cs:69-70,282-297` | `BuildAsync` is marked `[ReadOnlyOperation]` yet seeds compensation rows inside a silent `catch (Exception)` with no failure callback | Task 23 |
| SF16 | Medium | Least privilege | `src/Pencil2.App/UnresolvedWorklist/UnresolvedWorklistViewModel.cs:140,165`, `src/Pencil2.Infrastructure/Importer/LookupResolve/UnresolvedWorklistService.cs:33-57` | Worklist accept/reject passes `Environment.UserName` and has no `IActorProvider` or `AccessPolicy.Require` check (latent: page is not yet in `PageRegistrations.cs`) | Task 22 |
| SF17 | Low | Data modeling | `src/Pencil2.Application/Students/StudentCommands.cs:178-184`, `src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs:459,972-978` | `StudentStatusCodes.Parse` accepts `"inactive"`, which `StudentStatusCodes.IsValid` then drops in `ApplyField`, while `UpdateFieldsAsync` still returns `1` (`Success: true, Updated: 1`) | Task 23 |
| SF18 | Low | Queues & async | `src/Pencil2.Application/Teachers/StaffService.cs:79` | Duplicate of `L1` and diff-review `F1` | Task 23 |
| SF19 | Low | Observability | `src/Pencil2.Infrastructure/Importer/ElectronDbImporter.cs:216-219,240-243` | Duplicate of `F2` (merged into Task 6) | Task 6 |
| SF20 | Low | Observability | `src/Pencil2.App/Grades/GradesViewModels.cs:207-210` | Bare `catch (Exception)` sets a canned string without calling `DescribeError(ex)` (also `code-review-2026-10-31.md` §3.2 item 17) | Task 13 |
| SF21 | Low | Wrong display | `src/Pencil2.App/Grades/GradesViewModels.cs:21,114-124`, `GradesSheetsView.xaml:90` | `GradeRowViewModel.StudentName` is bound in XAML but never populated in `LoadAsync` | Task 13 |
| SF22 | Low | Data modeling | `src/Pencil2.Infrastructure/Data/StaffAttendanceRecordEntityConfiguration.cs:28-33` | Unknown stored `AttendanceType`/`AbsencePeriod` enum text silently falls back to `Absence`/`FullDay` instead of throwing | Task 23 |
| SF23 | Low | Abstraction | `src/Pencil2.Infrastructure/Audit/AuditReader.cs:168,184,227` | `RestoreAsync` assumes a single numeric `Id` PK; restrict/validate against `FindPrimaryKey()` metadata (note: natural-key lookups in `LookupCatalogs.cs` are not `IAudited` and use `rule_change_log`, not `audit_log`) | Task 23 |
| ~~SF24~~ | — | *Withdrawn* | `src/Pencil2.Application/Grades/StudentAverages.cs:97` | **False claim** (`A1`): `GradeValues.Round2((10.10 + 10.15) / 2)` already returns `10.13` (`Math.Floor(x * 100 + 0.5) / 100`). Rounding parity test is covered by Task 11 | Dropped |
| SF25 | Low | Idempotency (UX) | `src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs:1225-1234` | Successful commit does not clear `Review`/`_stageToken`; when `RequiresChangeConfirmation` is false, Commit stays enabled and clicking it again surfaces `ALREADY_COMMITTED` | Task 23 |
| SF26 | Low | Observability | `src/Pencil2.App/Services/Session.cs:212-215` | Bare `catch { }` on identity-store read in `SetActiveAsync`, unlike the other logged fallbacks in `Session.cs` | Task 23 |
| SF27 | Low | Clocks | `src/Pencil2.App/Students/StudentMovementsViewModel.cs:65`, `StudentsStatusViewModel.cs:131`, `StudentsListViewModel.cs:521` | Direct `DateTime.UtcNow` / `DateTime.Now` usage instead of injected `TimeProvider.GetLocalNow()` | Task 18 |

---

## 2. How This Plan Fits the Other Plans

- **`school-architecture-plan.md` is the branch driver.** This plan does not reorder it:
  - **Backups.** Tasks 2–4 here change `EncryptedBackupService` rotation, naming, and the exit path. School-architecture
    Tasks 18–20 (external copies, the backups screen, the year-end archive) build on the same code. Tasks 2–4 must land
    before school-architecture Task 18 starts. School-architecture Task 20's planned `D-SA9` rule (`school-architecture-plan.md:445`,
    "year-end sets are excluded from rotation", not yet recorded in `decisions.md`) will then plug into the new rotation.
  - **Single Ordered Migration Lane.** The EF model snapshot cannot be edited in parallel. Furthermore, the uncommitted
    `20261030224635_0014_StudentProfile` migration currently collides with `0014_SchoolTerms` reserved by
    `school-architecture-plan.md` Task 10 (review `P-01`). All four migration-bearing tasks in this plan
    (**Tasks 8, 10, 17, 22**) wait until `P-01` is resolved and run **strictly sequentially** in the migration lane,
    never in parallel with each other or with a school-architecture migration task.
- **Higher-priority items tracked in `docs/reviews/code-review-2026-10-31.md`:**
  - `S-01` (audit redaction of `StudentProfileData.DataJson` and `StudentRiskSnapshot`): note that
    `StudentProfileDataConfiguration.cs:20` in the working tree already has `.IsAuditRedacted()` applied uncommitted;
    finish `S-01` (including `StudentRiskSnapshot` if applicable and existing `audit_log` remediation) and `P-06`/`P-13`
    (fail-open `AcademicWriteGuard` constructor fallbacks, diff-review `R1`) before or alongside Phase 1.

---

## 3. Ground Rules (Every Task)

1. **Precondition.** The working tree is committed on a clean branch, and `pwsh dotnet/build.ps1` is green. As of
   2026-10-31, `school-architecture` has uncommitted changes (~60 modified and ~35 untracked files, review `P-02`,
   including the StudentProfile rebuild and diff-review fixes `R0`/`R5`). Their owner commits or sets them aside first;
   never commit, stash, or discard them yourself. Stop and report instead.
2. **Test first.** Write the failing tests named in the task, confirm they fail for the stated reason, then implement.
3. **Done means:**
   - `dotnet build dotnet/Pencil2.sln -warnaserror` passes with 0 warnings.
   - `dotnet test dotnet/Pencil2.sln` passes (including architecture and allowlist scans such as
     `BulkWriteAllowlistTests`, `MvvmArchitectureTests`, `ApplicationAuthorizationArchitectureTests`, and
     `LocalizationParityTests`).
   - Use `--filter` while iterating, and run the full suite once at the end.
4. **Analyzers are strict.** No underscores in test names (`CA1707`), braces on every `if` (`IDE0011`), no global
   suppressions.
5. **Behaviour changes are recorded.** Every behaviour change gets a `- D-SFn:` line in
   `docs/dotnet-migration/decisions.md`, in the style of the `D-HP`, `D-RF`, and `D-SA` entries. Keep
   `docs/dotnet-migration/status.md` accurate. Any user-visible change also gets a line in the `status.md` "Release notes"
   section, written for the school.
6. **Scope stays tight.** Do not refactor beyond the task. Note anything else under "Follow-ups" at the end of this file.
7. **Schema, in order.** Every EF model change gets a new migration in the `yyyyMMddHHmmss_NNNN_PascalName` pattern,
   taking the next free number after `P-01` is resolved, with an upgrade test from the immediately preceding migration in
   the style of `tests/Pencil2.Infrastructure.Tests/Data/SchoolYearsMigrationTests.cs`. Never regenerate `0001_Baseline`.
8. **Deterministic time and real overlap.** Tests drive time through `TimeProvider` (`FakeTimeProvider`), never
   `Task.Delay` or the wall clock (`D-RF31`). Benchmarks assert counts, never elapsed time (`D-RF26`). Concurrency tests
   must interleave two contexts/units of work, not merely call a method twice sequentially.
9. **Layer boundaries and allowlists.**
   - `Pencil2.Domain` and `Pencil2.Application` have no logging package references; when an Application or Infrastructure
     service needs to report an operational warning/error without throwing, inject an optional callback delegate (e.g.
     `Action<Exception, ...>?`) and wire it to `Serilog.Log.*` in `Pencil2.App/Services/AppComposition.cs`.
   - Never use `ExecuteUpdate`, `ExecuteDelete`, `ExecuteSql*`, or raw `CommandText` writes on tables mapped to
     `IAudited`/`ISoftDeletable` entities; keep mutations tracked through EF `SaveChangesAsync` so
     `AuditSaveChangesInterceptor` and `ClosedYearBackstop` run. Where a raw SQL backfill is legitimately required (Task 6),
     update `BulkWriteAllowlistTests` with the required decision prefix (`D-RF*` for `RawSqlAllowlist`, `D-SA*` for
     `CommandTextAllowlist`).
10. **Language.** User-facing text goes in `src/Pencil2.App/Resources/Strings.resx` (Arabic) and `Strings.fr.resx`.
    Application exceptions shown to users carry a stable `Code` (`D-RF11`).

---

## 4. Decisions (Defaults Chosen; Record Each in `decisions.md` When Its Task Lands)

- **D-SF1 (F1), backup order and tiered retention.**
  - **Order.** Every `BackupManifest` gets a `Sequence` number, one more than the highest sequence in the backup folder.
    Rotation orders by `(Sequence desc, file name desc)` rather than by the filename timestamp alone, so a clock rollback
    cannot reorder sets. Sets without a sequence (v1 manifests, or a `.db` with no manifest) sort below all numbered sets,
    in filename order. `MAX + 1` is safe because `SingleInstanceService` guarantees one process per data folder and
    `DatabaseLifecycle` serializes backups.
  - **The set just written is never deleted by its own rotation.**
  - **Tiers.** A set survives rotation if it is in any of:
    1. the newest `KeepCount` sets (default `10`, config `Backup:Keep`, unchanged);
    2. the newest set of each of the `KeepDailyDays` most recent local calendar days *that have a set* (default `14`,
       config `Backup:KeepDays`, so a summer break does not empty the tier);
    3. the newest `KeepPreMigration` sets taken with `BackupReason.PreMigration` (default `3`, config
       `Backup:KeepPreMigration`).
  - **Disk cost.** At most `10 + 14 + 3 + 1 = 28` sets of the database's size.
  - **Year-end sets.** Year-end archive sets (planned in `school-architecture-plan.md` Task 20 as `D-SA9`) live in their
    own folder and are untouched.

- **D-SF2 (F4), bounded exit backup and stale-file cleanup.**
  - On paths with a finite timeout (session-ending, `App.OnExit`, and `App.BackupOnExit` fallback; note that ordinary
    window close in `ShellWindow.xaml.cs:66` passes `Timeout.InfiniteTimeSpan` to `ShutdownCoordinator.RequestCloseAsync`),
    the exit backup receives a `CancellationToken` that is cancelled when the 30 s bound expires.
  - Every backup run first sweeps the backup folder under the exclusive lifecycle gate, deleting:
    - leftover `*.db.partial` files and their `-wal`/`-shm`/`-journal` siblings;
    - manifest `.tmp` files;
    - manifests and `.keys.json` sidecars whose `.db` does not exist.
  - Startup (`StartupCoordinator.MigrateAsync`) sweeps leftover restore staging files (`{db}.restore-*` and sidecars)
    before `_lifecycle.MarkOpen()` opens the database.
  - Cleanup on the next run is the guarantee; cancelling an in-flight `VACUUM INTO` may not interrupt SQLite immediately
    (Task 4 characterizes and records the observed SQLCipher behaviour).

- **D-SF3 (F3), audit retention bounds.**
  - `systemLogsRetentionDays` has a floor of `365` days and a ceiling of `3650` days (10 years).
  - In `AuditRetentionService.ResolveRetentionDays`, a stored integer from `1` to `364` is clamped to `365` (covering
    imported values and manual DB edits); unset, non-integer, or `<= 0` values still return the `730`-day default
    (`D-RF9`).
  - Saving a value outside `365..3650` through `SettingsMinService.SetAsync` is refused with
    `ApplicationValidationException` code `SETTING_OUT_OF_RANGE`.
  - Pre-purge backup is intentionally not added at every launch because the 365-day floor plus D-SF1's 14-day daily
    backup tier prevents a bad setting from wiping recent audit history before a restore point can be recovered.

- **D-SF4 (F2, SF19), post-commit failures are reported.**
  - A failed post-commit backfill in `ElectronDbImporter` is recorded in `ImportReport.PostCommitWarnings` by stable code
    and exception type (`GRADE_ASSESSMENT_BACKFILL_FAILED:{ExceptionType}`,
    `ABSENCE_DAYS_BACKFILL_FAILED:{ExceptionType}`), never raw exception messages (which can contain student data).
  - The idempotent (`WHERE NOT EXISTS`) absence-days backfill runs at every startup in `StartupCoordinator.SeedLookupsAsync`,
    mirroring `BackfillGradeAssessmentsAsync`, via shared helper `AbsenceDayBackfill.RunAsync`.
  - A failed DB-key password-slot promotion in `LoginService` or `UserAdminService` invokes an injected callback wired to
    `Serilog.Log.Error` with the `UserId`. If promotion fails after the login hash commits, the staged pending slot stays
    on disk and is promoted at the next unlock that supplies the new password (`D-RF18`).

- **D-SF5 (F5), optimistic concurrency tokens on profile tabs and student/teacher editors.**
  - `StudentProfileData`, `Student`, and `Teacher` configure `UpdatedAt` with `.IsConcurrencyToken()`.
  - To prevent sub-millisecond drift between in-memory `DateTime` ticks (100 ns) and SQLite text storage
    (`UtcTextValueConverter.Format = "yyyy-MM-ddTHH:mm:ss.fffZ"`), `AuditSaveChangesInterceptor` truncates its `now`
    timestamp to whole milliseconds before stamping `CreatedAt`/`UpdatedAt`/`DeletedAt`.
  - A save carries the `ExpectedUpdatedAt` loaded by the screen (`null` when a profile tab had no stored row at load time).
    Setting `OriginalValue = expectedUpdatedAt.Value` is only performed when updating an existing row
    (`row is not null && expectedUpdatedAt.HasValue`). A mismatch (row created since load, row deleted since load,
    `DbUpdateConcurrencyException`, or unique-constraint `DbUpdateException` on concurrent first insert) returns/throws
    code `CONCURRENT_CHANGE` without writing anything or leaving an audit row.
  - **Profile tabs** keep the user's edits on screen and offer *Reload tab* (discard local edits) or *Overwrite* (re-read
    current `UpdatedAt` and save local content).
  - **Student and teacher editors** keep edits on screen, show the conflict warning, and offer *Reload* only.
  - Bulk imports keep last-writer-wins within their own unit of work.

- **D-SF6 (F7), absence cycle resolution and backfill.**
  - When `SqliteImportTarget` imports an `absences` row whose `cycle_code` is NULL/empty, `ResolveValue` resolves the
    cycle from the imported/live student enrollment with the same `(code, school_year)`. If no matching active student
    enrollment exists, the row is rejected into `ImportBatchResult.Rejects` with `Reason = "CYCLE_UNRESOLVED: ..."`
    rather than inserting an invisible NULL-cycle row.
  - Existing NULL `cycle_code` rows in `absences` and `absence_days` are repaired by data migration
    `NNNN_AbsenceCycleBackfill` from `students(code, school_year)`.
  - Making `cycle_code` `NOT NULL` is deferred to a later contract migration after the school's database audit (`A2`)
    shows zero NULL rows for one release.

- **D-SF7 (F8), one grade-band rule.**
  - `GradeBands` in `Pencil2.Domain.Grading` is the single source of truth: `>= 16` Excellent, `>= 14` Good,
    `>= 12` Average, `>= 10` Pass, else Poor, classified on `GradeValues.Round2(value)`.
  - `GradeValues.FormatAverage` and `GradeHex` both use `GradeBands.Classify`, so the formatted text (`"10.00"` for
    `9.996`) and the badge colour always agree.
  - `StudentGradeBands.Classify` and (subject to owner confirmation, default: fix) `TeacherPerformanceService.BuildDistribution`
    delegate to `GradeBands.Classify` so marks like `9.99` and `11.99` are no longer dropped between bins.

- **D-SF8 (L2), first-login password change lockout and precondition.**
  - `LoginService.CompletePasswordChangeAsync` requires `user.MustChangePassword == true` (returning
    `INVALID_CREDENTIALS` otherwise) and evaluates `LockoutPolicy.EvaluateLoginAttempt` before verifying the old password,
    returning `LOCKED_OUT` when locked, matching `LoginAsync`.

- **D-SF9 (SF1, SF20, SF21), grade sheets save dirty rows only, classify errors, and show student names.**
  - `GradeRowViewModel` tracks `IsDirty` and `MarkClean()`. `LoadAsync` populates `StudentName` (resolved by student code
    in the active year/cycle) and marks loaded rows clean.
  - `SaveAsync` validates all dirty rows (preserving the M14 whole-batch validation guarantee), writes only dirty rows via
    `grades.SaveManyAsync`, marks saved rows clean, and routes any exception through `DescribeError(ex)` (`D-EH7`).

- **D-SF10 (SF2), every edit marks the page dirty; every rebuild asks for confirmation.**
  - Editing a grade row in `GradesSheetsViewModel` or a slot/full-day/type/reason in `DailyAbsencesViewModel` calls
    `MarkDirty()` on the `PageViewModel`, arming the shell navigation guard (`Navigation.cs:273`).
  - Any in-page rebuild (`DailyAbsencesViewModel.Date` setter, `OnSectionChanged`, `GradesSheetsViewModel.LoadAsync`)
    checks `IsDirty` first and prompts for confirmation before discarding unsaved edits; refusing cancels the rebuild and
    restores the previous selector value.

- **D-SF11 (SF5, SF13), daily absences: clearable legacy hours and generation-guarded roster loads.**
  - Legacy imported hours (`HasLegacyHours`) get an explicit clear action (and clearing/unticking marks the row dirty
    with `LegacyHours` cleared to `0`), so `SaveAsync` places the student in `deleteCodes` and zeroes stored hours/days.
  - `LoadRosterAsync` captures `(SchoolYear, SelectedSection, Date)` into locals before the first `await`, increments a
    monotonic load-generation counter (`_loadGeneration`) with a linked `CancellationTokenSource`, and verifies both
    `ct.ThrowIfCancellationRequested()` and the generation counter after the final `await` before mutating `Students` or
    `SessionSlots`.

- **D-SF12 (SF3), one school-year validator at identity save.**
  - `SchoolIdentityViewModel.SaveAsync` validates `SchoolYear` with `StudentValidation.RequireSchoolYear` (or the unified
    domain validator once diff-review `R3` lands) *before* writing to the identity store, surfacing an inline field error
    and never swallowing `StudentValidationException`.

- **D-SF13 (SF4, SF27), one clock and one domain age rule.**
  - `StudentAge.AgeAt(DateOnly birthDate, DateOnly on)` in `Pencil2.Domain.Students` computes completed years (subtracting
    1 when `on < birthDate.AddYears(age)`). `StudentDashboardQuery` uses `_clock.GetLocalNow()` and `StudentAge.AgeAt`.
  - All UI date pre-fills (`StudentMovementsViewModel`, `StudentsStatusViewModel`, `StudentsListViewModel`) use injected
    `TimeProvider.GetLocalNow()`, enforced by an architecture source-scan test in `Pencil2.App.Tests`.

- **D-SF14 (SF6), atomic monthly absence updates via tracked EF concurrency.**
  - Monthly absence rows (`Absence`) stay EF-tracked so `IAudited`, `ISoftDeletable`, `ClosedYearBackstop`, and
    `BulkWriteAllowlistTests` are preserved (no raw `UPDATE absences` SQL, and monthly imports remain absolute totals,
    never deltas).
  - Inside `AbsenceService.RecordDailySaveAsync`'s `_unit.ExecuteAsync` transaction, `SaveDailyAbsencesAsync` runs first
    (acquiring the SQLite write lock on the connection), and `GetByStudentCodesAsync` reads `storedTotals` *after* the
    write lock is held, ensuring a concurrent `ImportMonthlyAsync` cannot commit between reading `storedTotals` and
    writing `ApplyMonthlyBatchAsync`.

- **D-SF15 (SF7, SF12, diff-review F20), grades are audited, soft-deleted, cycle-checked on delete, and unique across both key shapes.**
  - `GradeRecord` implements `IAudited` and `ISoftDeletable` (new columns `created_at`, `updated_at`, `deleted_at` in
    migration `NNNN_GradesAuditAndLegacyUniqueness`).
  - Both partial unique indexes on `grades` filter **`AND deleted_at IS NULL`**:
    - new-key index: `(school_year, student_code, subject_code, assessment, semester) WHERE subject_code IS NOT NULL AND assessment IS NOT NULL AND deleted_at IS NULL`;
    - legacy-key index: `(school_year, student_code, subject, semester) WHERE subject_code IS NULL AND deleted_at IS NULL`.
    This guarantees soft-deleted grades (and undone grade import batches via `EfGradeImportStore.DeleteGradesAsync`) never
    collide with re-entered or re-imported grades.
  - `EfGradeStore.SaveCoreAsync` catches a unique-index `DbUpdateException` on concurrent legacy-key insert and retries
    once as an update.
  - `GradeService.DeleteAsync` verifies `record.CycleCode == actorCycle` (refusing foreign-cycle deletes with `FORBIDDEN`,
    fixing diff-review `F20`) before calling `_store.DeleteAsync`.

- **D-SF16 (SF8), CSV encoding detection with `U+FFFD` rejection.**
  - `CsvReader` decodes bytes using UTF-8 with `EncoderReplacementFallback` / `DecoderExceptionFallback` (or checks for
    `U+FFFD`); on invalid UTF-8 bytes it retries with `Windows-1256` (`CodePagesEncodingProvider.Instance`); if the retry
    still contains `U+FFFD` or control-character corruption, it rejects the file with stable code `CSV_INVALID_ENCODING`.
  - As defense in depth, `StudentsValidator` rejects any student name containing `U+FFFD`.

- **D-SF17 (SF9), student re-import preserves editor-owned `RegistrationType`.**
  - `StudentsCommitter` leaves `RegistrationType` empty (`null`) unless the source file explicitly supplies one;
    `EfStudentRepository` stamps `"new"` on insert when empty and preserves the existing `RegistrationType` on update
    when the incoming value is empty.

- **D-SF18 (SF10), holidays come from one persisted store.**
  - New `IAudited` table `school_holidays` (`id`, `school_year`, `holiday_date`, `label`, `created_at`, `updated_at`,
    `deleted_at`, unique `(school_year, holiday_date) WHERE deleted_at IS NULL`).
  - `IHolidayProvider` queries the store (or a refreshed snapshot per Ground Rule 9); static `AbsenceRanges.Holidays` is
    deleted.

- **D-SF19 (SF14), culture-correct numeric input and explicit parse errors.**
  - Startup sets `FrameworkElement.LanguageProperty.OverrideMetadata` to `XmlLanguage.GetLanguage(CultureInfo.CurrentUICulture.IetfLanguageTag)`.
  - Numeric bindings in `GradesSheetsView.xaml` and `StageRulesView.xaml` enable validation on conversion errors and bind
    `Validation.HasError` so an unparseable cell marks the row invalid and blocks `SaveAsync` with a localized message.

- **D-SF20 (SF16), worklist writes are capability-checked and actor-attributed.**
  - `UnresolvedWorklistService` injects `IActorProvider`, requires `Capability.ImportsWrite` (or `LookupWrite`) via
    `AccessPolicy.Require`, and records the signed-in actor instead of `Environment.UserName`.

---

## 5. Tasks

### Phase 0 — Baseline

### Task 1: Record a green baseline
- **Changes:**
  - Confirm Ground Rule 1 (all unrelated working-tree changes committed or set aside by owner; `P-01` status noted).
  - Record the test count and date in `docs/dotnet-migration/status.md` under a new `## Fundamentals fixes (D-SF*)`
    section.
- **Done when:** The section exists and `pwsh dotnet/build.ps1` is green with 0 warnings.

---

### Phase 1 — Restore Points, Backups, and Audit Retention

### Task 2: Backup order that survives a clock change (F1, part 1)
- **Objective.** Rotation never deletes the backup set it just wrote, and a system clock rollback cannot reorder sets.
- **Changes:**
  - `src/Pencil2.Infrastructure/Backup/BackupOptions.cs:19` — `BackupManifest` gains a trailing optional
    `long Sequence = 0` (verify `System.Text.Json` deserializes old v1 manifests without `Sequence` as `0`; if positional
    defaulting fails, use an `init` property with default `0`).
  - `src/Pencil2.Infrastructure/Backup/EncryptedBackupService.cs`:
    - Add `NextSequence()`: the highest `Sequence` among readable manifests in `_backupDir`, plus `1` (unreadable or v1
      manifests count as `0`). Document why `MAX + 1` is safe (`SingleInstanceService` + `DatabaseLifecycle` exclusive
      gate).
    - Write `Sequence` into the manifest in `CreateBackupAsync`.
    - `Rotate(string justCreatedPath)` orders by `(Sequence desc, FileName desc)` so unnumbered sets sort last, and
      explicitly excludes `justCreatedPath` from deletion.
    - `ListBackups()` (`:513`) uses the same `(Sequence desc, FileName desc)` order key.
- **Tests (write first, `tests/Pencil2.Infrastructure.Tests/Backup/`):**
  - `RotationKeepsNewBackupAfterClockMovesBack`: create 10 sets at `T`, move `FakeTimeProvider` back to `T - 1 day`,
    create 1 more set — the new set survives and the lowest sequence is deleted.
  - `SequenceIncreasesAcrossServiceInstances`.
  - `ManifestWithoutSequenceStillRotatesAndRestores`.
  - `DbWithoutManifestSortsBelowNumberedSets`.
- **Done when:** All four tests pass and `RestoreBackupAsync`/`ValidateBackupAsync` accept both manifest shapes.
- **Decision:** `D-SF1` (order part).

### Task 3: Tiered backup retention (F1, part 2)
- **Depends on:** Task 2.
- **Objective.** A bad import or edit discovered a week later still has a restore point from before the incident.
- **Changes:**
  - Introduce `public enum BackupReason { Routine, PreMigration, KeyRotation, Manual }` and
    `public sealed record BackupSetInfo(string DbPath, long Sequence, DateTime CreatedUtc, BackupReason Reason)` in
    `src/Pencil2.Infrastructure/Backup/BackupOptions.cs`.
  - `BackupManifest` gains optional `BackupReason? Reason = null` (missing value treated as `BackupReason.Routine`).
  - `IBackupService.CreateBackupAsync(BackupReason reason = BackupReason.Routine, CancellationToken cancellationToken = default)`
    updates all five production call sites:
    - `src/Pencil2.App/Shell/ShutdownCoordinator.cs:79` → `BackupReason.Routine`
    - `src/Pencil2.App/App.xaml.cs:315` → `BackupReason.Routine`
    - `src/Pencil2.App/Startup/StartupCoordinator.cs:169` → `BackupReason.PreMigration`
    - `src/Pencil2.App/Startup/StartupCoordinator.cs:447` → `BackupReason.KeyRotation`
    - `src/Pencil2.Infrastructure/Encryption/DatabaseKeySlotPasswordSync.cs:65` → `BackupReason.KeyRotation`
    Update `GatedBackupService` (`src/Pencil2.App/Services/GatedBackupService.cs:17-29`) and test fakes to forward `reason`.
  - `BackupOptions` gains `KeepDailyDays { get; set; } = 14` and `KeepPreMigration { get; set; } = 3`.
  - **Config wiring (`B3` fix):** Extend `Pencil2Options` (`src/Pencil2.App/Services/AppHostFactory.cs:21-29`) with
    `BackupKeepDays` (`config.GetValue("Backup:KeepDays", 14)`) and `BackupKeepPreMigration`
    (`config.GetValue("Backup:KeepPreMigration", 3)`), pass both into `new BackupOptions { ... }` at
    `AppHostFactory.cs:133`, and add `"KeepDays": 14, "KeepPreMigration": 3` under `"Backup"` in `appsettings.json`.
  - Add pure function `BackupRetention.SelectForDeletion(IReadOnlyList<BackupSetInfo> sets, BackupOptions options, TimeZoneInfo zone, string justCreatedPath)` implementing the `D-SF1` tiers using `_timeProvider.LocalTimeZone`.
- **Tests (write first):**
  - Pure unit tests: `ThreeRoutineSetsPerDayForThirtyDaysKeepsTenRecentAndFourteenDaily`,
    `PreMigrationSetSurvivesFiftyLaterRoutineSets`, `DailyTierCountsDaysThatHaveSets`, `JustCreatedIsNeverSelected`,
    `MissingReasonCountsAsRoutine`.
  - Host config test: `AppHostFactory` binds `Backup:KeepDays` and `Backup:KeepPreMigration` into the resolved
    `BackupOptions`.
  - Integration test on real files with `FakeTimeProvider`: a `PreMigration` set survives 30 routine exits.
- **Done when:** All tests pass; `status.md` records the `28 × DB size` bound and release note.
- **Decision:** `D-SF1` (tiers).

### Task 4: Bounded exit backup and stale-file cleanup (F4)
- **Depends on:** Task 2.
- **Objective.** Timed-out exit backups cancel cleanly, and leftover `.partial`/`.tmp`/orphan sidecar/`.restore-*` files
  are swept automatically.
- **Changes:**
  - `ShutdownCoordinator.RequestCloseAsync` (`src/Pencil2.App/Shell/ShutdownCoordinator.cs:55-103`):
    - Create a `CancellationTokenSource` and pass `cts.Token` to `_backup.CreateBackupAsync(BackupReason.Routine, cts.Token)`.
    - In the `TimeoutException` catch (which fires on the 30 s session-ending / non-infinite timeout paths; note ordinary
      window close passes `Timeout.InfiniteTimeSpan`), call `cts.Cancel()` before logging, and dispose `cts` in a
      continuation after the backup task settles.
  - `App.BackupOnExit` (`src/Pencil2.App/App.xaml.cs:303-323`):
    - Log a `Warning` on the early return when encryption is enabled and the key is not provisioned (`:309-312`).
    - Use `CancellationTokenSource` with `CancelAfter(ShutdownCoordinator.ExitBackupTimeout)` and pass its token to
      `CreateBackupAsync`.
  - `EncryptedBackupService.CreateBackupAsync`:
    - Call a new private `SweepStaleArtifacts()` at the start of `CreateBackupAsync` (deleting `*.db.partial` +
      `-wal`/`-shm`/`-journal`, `*.manifest.json.tmp`, and orphan `.manifest.json`/`.keys.json` whose `.db` is missing).
    - Remove the dead `DeleteFileSet(partialPath)` call at `:70`.
  - Add `EncryptedBackupService.SweepStaleRestoreStaging()` (deletes `{_dbPath}.restore-*` and sidecars) and call it in
    `StartupCoordinator.MigrateAsync` (`src/Pencil2.App/Startup/StartupCoordinator.cs:126`) **before**
    `_lifecycle.MarkOpen()` at `:130`.
- **Tests (write first):**
  - `CreateBackupRemovesPartialFromEarlierRun`, `CreateBackupRemovesOrphanManifestAndSidecar`,
    `CreateBackupKeepsCompleteSets`, `StartupRemovesStaleRestoreStaging`,
    `ExitBackupTokenIsCancelledWhenTheBoundExpires`, `CancelledBackupLeavesNoArtifacts` (using `FaultInjection` at
    `"partial-written"`), plus a characterization test recording SQLCipher `VACUUM INTO` cancellation behaviour.
- **Done when:** All tests pass and no `.partial`, `.tmp`, orphan sidecar, or `.restore-*` survives the next backup/startup.
- **Decision:** `D-SF2`.

### Task 5: Audit retention floor and range validation (F3)
- **Independent.**
- **Changes:**
  - `src/Pencil2.Infrastructure/Audit/AuditRetentionService.cs:88-99`:
    - Add `internal const int MinRetentionDays = 365;`.
    - Clamp parsed values in `1..364` to `365`; unset, invalid, or `<= 0` values still return `DefaultRetentionDays` (`730`).
  - `SettingsMinService.SetAsync` (`src/Pencil2.Application/SettingsMin/SettingsMinStores.cs:53`):
    - When `key == AllowedSettingsKeys.SystemLogsRetentionDays`, require an integer in `365..3650`; otherwise throw
      `ApplicationValidationException` with code `SETTING_OUT_OF_RANGE` and localized resx strings in `Strings.resx` and
      `Strings.fr.resx`.
- **Tests (write first):**
  - Theory on `ResolveRetentionDays`: `"0"` → `730`, `"1"` → `365`, `"364"` → `365`, `"365"` → `365`, `"730"` → `730`,
    `""` → `730`, `"abc"` → `730`.
  - `SetRetentionOutOfRangeIsRefused` (for `"30"` and `"5000"`).
  - `PurgeWithStoredValueOneKeepsRowsYoungerThanAYear` on a real SQLCipher database.
- **Done when:** All tests pass.
- **Decision:** `D-SF3`.

---

### Phase 2 — Post-Commit Observability and First-Login Hardening

### Task 6: Electron importer backfills are reported and retried at startup (F2 part 1, SF19)
- **Independent.**
- **Changes:**
  - `ImportReport` (`src/Pencil2.Infrastructure/Importer/IElectronDbImporter.cs:30`) gains
    `public IReadOnlyList<string> PostCommitWarnings { get; init; } = [];` (positional constructor unchanged).
  - Create `src/Pencil2.Infrastructure/Data/Absences/AbsenceDayBackfill.cs` with
    `public static Task<int> RunAsync(Pencil2DbContext db, CancellationToken ct = default)` executing
    `_0012_AbsenceDaysAndClassSessionStatus.BackfillAbsenceDaysSql` via `db.Database.ExecuteSqlRawAsync`.
  - **Update `BulkWriteAllowlistTests` (`B17` fix):** In
    `tests/Pencil2.Infrastructure.Tests/Data/BulkWriteAllowlistTests.cs:43-47`, move the `RawSqlAllowlist` entry from
    `src/Pencil2.Infrastructure/Importer/ElectronDbImporter.cs` to
    `src/Pencil2.Infrastructure/Data/Absences/AbsenceDayBackfill.cs`, keeping the `"D-RF32 (absence D2) / D-SF4: ..."`
    decision prefix so `EveryRawSqlAllowlistEntryNamesADrfDecision` (`:203-209`) stays green.
  - `ElectronDbImporter.BackfillGradeAssessmentsAsync` and `BackfillAbsenceDaysAsync` (`:199-244`):
    - Return `string?` (`"GRADE_ASSESSMENT_BACKFILL_FAILED:" + ex.GetType().Name` /
      `"ABSENCE_DAYS_BACKFILL_FAILED:" + ex.GetType().Name`) on exception instead of swallowing silently.
    - Populate `PostCommitWarnings` in `ImportCoreAsync` (`:170-189`).
    - Update the comment in `BackfillAbsenceDaysAsync` (`:242`) to accurately state that startup retries it (`B4` fix;
      the grade comment at `:218` is already accurate).
  - `StartupCoordinator.SeedLookupsAsync` (`src/Pencil2.App/Startup/StartupCoordinator.cs:191`): call a new
    `BackfillAbsenceDaysAsync(db)` mirroring `BackfillGradeAssessmentsAsync` (`:215-234`), logging `Information` when
    rows are inserted and `Warning` on failure.
  - Measure the startup absence-days backfill once on a 50,000-row `absences` table and record the time in `status.md`
    (if `> 500 ms`, stop and report).
- **Tests (write first):**
  - `ImportReportsAbsenceBackfillFailure` and `ImportReportsGradeBackfillFailure` (using a `BEFORE INSERT` / `BEFORE UPDATE`
    SQLite trigger that raises `ABORT`).
  - `StartupBackfillsMissingAbsenceDays` and `StartupAbsenceBackfillIsIdempotent`.
  - `BulkWriteAllowlistTests` passes.
- **Done when:** All tests pass and `PostCommitWarnings` serializes in the report JSON.
- **Decision:** `D-SF4` (importer and startup part).

### Task 7: Key-slot promotion failures reach Serilog (F2 part 2)
- **Independent.**
- **Changes:**
  - `LoginService` (`src/Pencil2.Application/Auth/LoginService.cs:247`) and `UserAdminService`
    (`src/Pencil2.Application/SettingsMin/UserAdmin.cs:319`) gain an optional constructor parameter
    `Action<Exception, long>? reportPromotionFailure = null`, replacing `Trace.TraceError`.
  - Wire both in `src/Pencil2.App/Services/AppComposition.cs` to
    `Serilog.Log.Error(ex, "DB-key password slot promotion failed for user {UserId}", userId)`.
  - Add a source-scan test next to `MvvmArchitectureTests` forbidding `System.Diagnostics.Trace.` and `Debug.Write` in
    `dotnet/src/`.
- **Tests (write first):**
  - `PasswordChangeReportsPromotionFailure`, `AdminResetReportsPromotionFailure`, and the source-scan test.
- **Done when:** All three tests pass.
- **Decision:** `D-SF4` (promotion part).

### Task 12: First-login password change lockout and precondition (L2)
*(Ordered here with Phase 2 auth work as it is migration-free and touches `LoginService.cs`; task numbers 8–11 stay matched to Plan B's original numbering below.)*
- **Independent** (coordinate edits in `LoginService.cs` with Task 7).
- **Changes:**
  - In `LoginService.CompletePasswordChangeAsync` (`src/Pencil2.Application/Auth/LoginService.cs:189-257`):
    - After `FindByIdAsync` (`:197`), if `!user.MustChangePassword`, return `new LoginResult(false, "INVALID_CREDENTIALS")`
      immediately without checking the password or mutating state.
    - Evaluate `LockoutPolicy.EvaluateLoginAttempt` identically to `LoginAsync` (`:138-150`, including resetting expired
      lockouts), returning `LOCKED_OUT` when locked.
- **Tests (write first):**
  - `PasswordChangeIsRefusedWhileLocked`, `PasswordChangeIsRefusedWithoutMustChangeFlag`,
    `PasswordChangeFailureCountsTowardLockout`, plus existing first-login tests.
- **Done when:** All tests pass.
- **Decision:** `D-SF8`.

---

### Phase 3 — UI Data-Loss Prevention and Correctness (Former Plan A Phase 1)

### Task 13: Dirty-row grade-sheet save, error classification, and student names (SF1, SF20, SF21)
- **Objective.** Saving a grade sheet writes only rows the user actually edited, classifies failures through
  `DescribeError`, and displays each student's name alongside their code.
- **Changes:**
  - `GradeRowViewModel` (`src/Pencil2.App/Grades/GradesViewModels.cs:15-30`):
    - Add `bool IsDirty { get; private set; }`, `void MarkClean()`, and an optional `Action? onEdited` callback invoked
      when `Grade` changes while not suppressing dirty tracking.
  - `GradesSheetsViewModel.LoadAsync` (`:104-157`):
    - Resolve student names for the page's `StudentCode`s (via `GradeService` / student lookup for `(Filter.SchoolYear, Filter.CycleCode)`),
      populate `GradeRowViewModel.StudentName`, call `row.MarkClean()`, and call `ClearDirty()` on the page VM.
  - `GradesSheetsViewModel.SaveAsync` (`:159-211`):
    - Filter to `var dirtyRows = Rows.Where(r => r.IsDirty).ToList();`. If `dirtyRows.Count == 0`, set
      `StatusMessage = "لا توجد تغييرات للحفظ"` and return without calling the store.
    - Validate all `dirtyRows` before writing (preserving M14 atomicity: one invalid row aborts the whole save).
    - Pass only the dirty records to `grades.SaveManyAsync(records, ct)`, then call `row.MarkClean()` on each saved row
      and `ClearDirty()` on the page VM.
    - Replace the bare `catch (Exception)` at `:207-210` with `StatusMessage = DescribeError(ex).Message;` so failures
      are logged and reference-id'd per `D-EH7` (SF20).
- **Tests (write first, `tests/Pencil2.App.Tests/Grades/GradesSheetsViewModelTests.cs`):**
  - Editing 1 row out of 20 and saving sends exactly 1 `GradeRecord` to the store; untouched rows (e.g. modified by a
    concurrent import) are not overwritten.
  - Saving a second time without further edits is a no-op (`0` store writes).
  - Store exception routes through `ICommandErrorSink` (`DescribeError`) rather than swallowing.
  - Loaded rows carry non-empty `StudentName`.
- **Done when:** All four tests pass.
- **Decision:** `D-SF9`.

### Task 14: Dirty guards and rebuild confirmations on grade sheets and daily absences (SF2)
- **Depends on:** Task 13.
- **Objective.** Neither navigation nor in-page date/section/filter switching can silently discard unsaved grade or
  absence edits.
- **Changes:**
  - `GradesSheetsViewModel`: wire each `GradeRowViewModel`'s edit notification to call `MarkDirty()` on the page VM;
    in `LoadAsync`, if `IsDirty` is true, confirm with `IMessageService.ConfirmAsync` before reloading.
  - `DailyAbsencesViewModel` (`src/Pencil2.App/Absences/DailyAbsencesViewModel.cs`):
    - Wire row dirty transitions (`DailyAbsenceStudentRow` slot, `IsFullDay`, `AbsenceType`, `Reason`, and legacy-hour
      clear) and `SessionSlots` changes to call `MarkDirty()` on `DailyAbsencesViewModel`, and call `ClearDirty()` at
      the end of `LoadRosterAsync` and `SaveAsync`.
    - In the `Date` setter (`:330-346`) and `SelectedSection` setter / `OnSectionChanged` (`:320-328, :519-532`), when
      `IsDirty` is true, prompt for confirmation before rebuilding; if the user cancels, revert `_date` /
      `_selectedSection` without triggering a reload.
- **Tests (write first):**
  - Editing a grade cell or an absence slot sets `pageVm.IsDirty == true`, causing `Navigation.CanLeaveAsync` to prompt.
  - Changing `Date` or `SelectedSection` while `DailyAbsencesViewModel.IsDirty` is true prompts; declining keeps the
    previous `Date`/`SelectedSection` and preserves the edited rows; accepting reloads and resets `IsDirty` to `false`.
- **Done when:** All dirty-guard and rebuild-confirmation tests pass.
- **Decision:** `D-SF10`.

### Task 15: Daily absences — clearable legacy hours and generation-guarded roster loads (SF5, SF13)
- **Depends on:** Task 14.
- **Objective.** Imported legacy-hour absences can be cleared by the user, and rapid section/date changes cannot mix
  absence state across awaits.
- **Changes:**
  - **Clearable legacy hours (SF5, `DailyAbsencesViewModel.cs:115-117, 687, 704-707`):**
    - Change `DailyAbsenceStudentRow.LegacyHours` from `init` to a mutable property with a `ClearLegacyHours()` command/method
      that sets `LegacyHours = 0`, unchecks slots/`IsFullDay`, and marks the row dirty; also clear `LegacyHours` whenever
      the user checks a specific slot or `IsFullDay` (since slot selection replaces legacy hours).
    - When `LegacyHours == 0`, `!IsFullDay`, and no slot is checked on a dirty row whose code is in
      `_previouslyAbsentCodes`, `isAbsent` at `:687` evaluates to `false` and the student is added to `deleteCodes`
      (`:725-728`).
  - **Generation-guarded roster load (SF13, `DailyAbsencesViewModel.cs:548-666`):**
    - Add a linked `CancellationTokenSource? _loadCts` and `int _loadGeneration` field.
    - At the top of `LoadRosterAsync`, cancel the previous `_loadCts`, increment `int myGeneration = ++_loadGeneration`,
      and capture `string year = SchoolYear; string? section = SelectedSection; DateOnly date = Date;` into local
      variables.
    - Pass the locals `(year, section, date)` to `GetScheduledSlotsAsync`, `GetSessionStatusesAsync`, `ListDaysAsync`,
      and the `_allStudents` filter at `:602-605` instead of re-reading the mutable properties across `await`s.
    - After `ListDaysAsync` returns (`:588`), check `if (loadToken.IsCancellationRequested || myGeneration != _loadGeneration) return;`
      before mutating `ResetSessionSlots()`, `_previouslyAbsentCodes`, or `Students`.
- **Tests (write first):**
  - Clearing a row loaded with `LegacyHours = 2.0` and saving passes the student code in `deleteCodes` and zeroes stored
    hours; saving a second time is a no-op.
  - Overlapping `LoadRosterAsync` calls (first load resumes after the second load has already completed for a new
    section) leave `Students` and `SessionSlots` populated strictly with the second section's data.
- **Done when:** Both tests pass.
- **Decision:** `D-SF11`.

### Task 16: School identity validates the school year before saving (SF3)
- **Independent.**
- **Changes:**
  - `SchoolIdentityViewModel.SaveAsync` (`src/Pencil2.App/Settings/SchoolIdentityViewModel.cs:160-177`):
    - Validate `SchoolYear` with `StudentValidation.RequireSchoolYear(SchoolYear)` (or `SchoolYearCalendar.TryParse` if
      diff-review `R3` has landed) *before* calling `_identityStore.SaveAsync`.
    - On invalid format/span, surface the localized inline field error and return without saving or toasting success.
    - Remove the `catch (StudentValidationException)` swallow block at `:173-176` (note `_schoolYears.SetActiveAsync`
      already validates at `Session.cs:223`).
- **Tests (write first):**
  - Saving `"2025/26"` or `"٢٠٢٥/٢٠٢٦"` is refused with the field error, `_identityStore` is untouched, and no success
    toast is shown.
  - Saving `"2025/2026"` persists to `_identityStore` and updates `_schoolYears`.
- **Done when:** Both tests pass.
- **Decision:** `D-SF12`.

### Task 18: One clock and one domain age rule + culture-aware numeric bindings (SF4, SF14, SF27)
*(Numbered 18 so Task 17 stays in the Migration Lane §Phase 4 below.)*
- **Independent.**
- **Changes:**
  - **Age calculation (SF4):**
    - Add `StudentAge.AgeAt(DateOnly birthDate, DateOnly on)` in `src/Pencil2.Domain/Students/Student.cs` (computes
      `int age = on.Year - birthDate.Year; if (on < birthDate.AddYears(age)) { age--; } return age;`).
    - Update `StudentDashboardQuery.BuildAges` (`src/Pencil2.App/Dashboard/StudentDashboardQuery.cs:47-50`) to compute
      `DateOnly today = DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);` and group by
      `StudentAge.AgeAt(s.BirthDate!.Value, today)`.
  - **One clock in App VMs (SF27):**
    - Inject `TimeProvider` (defaulting to `TimeProvider.System`) into `StudentMovementsViewModel` (`:65`),
      `StudentsStatusViewModel` (`:131`), and `StudentsListViewModel` (`:521`), replacing `DateTime.UtcNow` /
      `DateTime.Now` with `timeProvider.GetLocalNow().DateTime`.
    - Add a source-scan test in `tests/Pencil2.App.Tests/Architecture/MvvmArchitectureTests.cs` forbidding
      `DateTime.Now` and `DateTime.UtcNow` in `src/Pencil2.App/` outside an explicit allowlist.
  - **Culture-aware numeric input (SF14):**
    - In `App.OnStartup` (`src/Pencil2.App/App.xaml.cs`), set
      `FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(CultureInfo.CurrentUICulture.IetfLanguageTag)))`
      (guarded so it runs once per AppDomain).
    - In `GradesSheetsView.xaml:99-100` and `StageRulesView.xaml:436,443,450`, enable `ValidatesOnExceptions=True` /
      conversion validation and track row parse errors so an unparseable text entry marks the row invalid and blocks
      `SaveAsync` with a clear field error instead of silently saving the previous number (`A10` fix).
- **Tests (write first):**
  - `StudentAgeTests`: birthday tomorrow (`on = 2026-05-09, birth = 2010-05-10` → `15`), birthday today (`16`), leap-day
    birthday (`2012-02-29` on `2026-02-28` → `13`, on `2026-03-01` → `14`).
  - `StudentDashboardQueryTests` with `FakeTimeProvider`.
  - Clock source-scan test + `StudentMovementsViewModel` pre-fill test around UTC midnight.
  - Culture binding test under `fr-FR` (`"15,5"` updates VM to `15.5`; `"15,5,5"` marks invalid and blocks save).
- **Done when:** All tests pass.
- **Decision:** `D-SF13` and `D-SF19`.

### Task 19: Atomic monthly absence updates without raw SQL (SF6)
- **Independent (no migration required).**
- **Objective.** Concurrent daily-absence saves and monthly absence imports cannot silently drop each other's updates,
  while preserving EF change tracking, `IAudited`, `ISoftDeletable`, `ClosedYearBackstop`, and `BulkWriteAllowlistTests`.
- **Changes (`A16` fix):**
  - In `AbsenceService.RecordDailySaveAsync` (`src/Pencil2.Application/Absences/AbsenceService.cs:284-379`):
    - Keep `oldDays` read before `SaveDailyAbsencesAsync` (`:284`, needed to compute the day delta), perform
      `SaveDailyAbsencesAsync` (`:296`, which executes `INSERT`/`UPDATE`/`DELETE` on `absence_days` inside
      `_unit.ExecuteAsync`, immediately upgrading the SQLite transaction to the exclusive writer lock), and move
      `GetByStudentCodesAsync` (`storedTotals`, currently at `:290`) **after** `SaveDailyAbsencesAsync` so `storedTotals`
      is read only while holding the SQLite write lock.
    - Keep `ImportMonthlyAsync` (`:71-101`) writing **absolute** monthly totals (`ApplyMonthlyBatchAsync`), never deltas.
- **Tests (write first, real overlap per Ground Rule 8):**
  - Two interleaved tasks on a real SQLCipher database (one `RecordDailySaveAsync` adding a 2-hour daily absence, one
    `ImportMonthlyAsync` setting baseline monthly hours) serialize cleanly on the transaction write lock without losing
    the daily delta or violating `BulkWriteAllowlistTests`.
- **Done when:** The concurrency test and all existing absence tests pass.
- **Decision:** `D-SF14`.

### Task 20: CSV encoding detection and `U+FFFD` defense-in-depth (SF8)
- **Independent.**
- **Changes:**
  - `src/Pencil2.Infrastructure/ImportCenter/Readers/CsvReader.cs:95-102`:
    - Ensure `Encoding.RegisterProvider(CodePagesEncodingProvider.Instance)` is registered.
    - Read bytes and decode as UTF-8. If the decoded text contains `\uFFFD` (replacement character), retry decoding the
      bytes with `Encoding.GetEncoding(1256)` (`Windows-1256`).
    - If the retry still contains `\uFFFD` (or NUL bytes indicating binary input), throw an import validation exception
      with stable code `CSV_INVALID_ENCODING` (localized in `Strings.resx` / `Strings.fr.resx`).
  - Extend `StudentsValidator` (`src/Pencil2.Application/ImportCenter/StudentsValidator.cs`) to reject any student row
    whose `FullName` contains `\uFFFD` regardless of source reader.
- **Tests (write first):**
  - A Windows-1256 Arabic CSV imports clean Arabic names.
  - A corrupted/binary file with unmappable bytes is rejected with `CSV_INVALID_ENCODING`.
  - A clean UTF-8 CSV imports as before.
- **Done when:** No import path can commit a student name containing `U+FFFD`.
- **Decision:** `D-SF16`.

### Task 21: Student re-import preserves editor-owned `RegistrationType` (SF9)
- **Independent.**
- **Changes:**
  - `src/Pencil2.Application/ImportCenter/StudentsCommitter.cs:95`: stop hardcoding `RegistrationType = "new"` on every
    staged row; pass `null` (or the source value if mapped).
  - `src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs:270-325` (`UpsertBulkAsync`):
    - On insert: set `RegistrationType = string.IsNullOrWhiteSpace(item.RegistrationType) ? "new" : item.RegistrationType.Trim()`.
    - On update (`:314`): update `existing.RegistrationType` only when `!string.IsNullOrWhiteSpace(item.RegistrationType)`
      (or when `existing.RegistrationType` is empty), matching the existing guard pattern on `Level` (`:297-300`) and
      `OriginSchoolName` (`:302-305`).
- **Tests (write first):**
  - Import roster → change a student's `RegistrationType` in the editor → re-import the same roster → the edited
    `RegistrationType` survives; a newly added student in the second import still gets `"new"`.
- **Done when:** The round-trip test passes.
- **Decision:** `D-SF17`.

---

### Phase 4 — Schema & Migration Lane (Strictly Serialized After Review `P-01`)

> **Migration Lane Rule:** Tasks 8, 10, 17, and 22 modify the EF model or add migrations. Wait until `P-01`
> (`0014_StudentProfile` vs `0014_SchoolTerms`) is resolved, then execute Tasks 8 → 9 → 10 → 17 → 22 **one at a time**,
> never in parallel with each other or with any `school-architecture-plan.md` migration task.

### Task 8: Concurrency tokens and the profile-tab conflict flow (F5, part 1)
- **Depends on:** `P-01` resolved; migration lane free.
- **Changes:**
  - **Millisecond precision alignment (`B16` fix):** In
    `src/Pencil2.Infrastructure/Audit/AuditSaveChangesInterceptor.cs:194`, truncate `now` to whole milliseconds
    (`new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerMillisecond), DateTimeKind.Utc)`) so the in-memory
    `UpdatedAt` stamped on entities matches the `.fffZ` precision persisted by `UtcTextValueConverter`.
  - **Model and migration (`NNNN_ConcurrencyTokens`):**
    - Add `.IsConcurrencyToken()` to `UpdatedAt` in:
      - `src/Pencil2.Infrastructure/Data/StudentProfileDataConfiguration.cs:25`
      - `src/Pencil2.Infrastructure/Data/StudentEntityConfiguration.cs:35`
      - `src/Pencil2.Infrastructure/Data/TeacherEntityConfiguration.cs:50`
    - Add migration `NNNN_ConcurrencyTokens` (snapshot update) with an upgrade test from the preceding migration.
  - **Profile repository (`B15` fix):**
    - `ProfileTabRow` (`src/Pencil2.Application/Profile/ProfileService.cs:13`) gains `DateTime UpdatedAt`, and
      `EfProfileRepository.ListTabsAsync` (`:18-25`) selects `x.UpdatedAt`.
    - `SaveTabRequest` gains `DateTime? ExpectedUpdatedAt = null`.
    - `IProfileRepository.SaveTabAsync` accepts `DateTime? expectedUpdatedAt = null` and returns
      `SaveTabOutcome(SaveTabStatus Status, DateTime? UpdatedAt)` (`Saved`, `UnknownStudent`, `ForeignCycle`, `Conflict`).
    - In `EfProfileRepository.SaveTabAsync` (`:27-55`):
      - If `row is not null && expectedUpdatedAt is null` → return `Conflict` (row was created after screen loaded).
      - If `row is null && expectedUpdatedAt is not null` → return `Conflict` (row was deleted after screen loaded).
      - If `row is not null && expectedUpdatedAt is not null`: set
        `db.Entry(row).Property(r => r.UpdatedAt).OriginalValue = expectedUpdatedAt.Value;`.
      - If `row is null && expectedUpdatedAt is null`: create and `Add(row)` **without** touching `OriginalValue` (`B15` fix).
      - Catch `DbUpdateConcurrencyException` (and unique-index `DbUpdateException` on concurrent first insert) and return
        `Conflict`.
  - **Application & ViewModel:**
    - `SaveTabResult` gains `string? Code = null` and `DateTime? UpdatedAt = null`; `ProfileTabService.SaveTabAsync`
      maps `Conflict` to `CONCURRENT_CHANGE`.
    - `StudentProfileViewModel` (`src/Pencil2.App/StudentProfile/StudentProfileViewModel.cs`) stores the loaded
      `UpdatedAt` per tab (`:344`), refreshes it after each successful save (`:464, :516`), and on `CONCURRENT_CHANGE`
      keeps the tab dirty and shows an InfoBar with *Reload tab* and *Overwrite* commands.
- **Tests (write first):**
  - Infrastructure: `SaveTabNewRowWithNullExpectedVersionSaves` (verifies `B15`),
    `SaveTabSequentialSavesWithoutReloadSucceed` (verifies `B16` millisecond alignment),
    `SaveTabWithStaleVersionReturnsConflict`, `SaveTabWhenRowWasCreatedSinceLoadReturnsConflict`,
    `ConflictWritesNoAuditRow`, `ImportedRowChangeIsDetected`.
  - App: `ConflictKeepsEditsAndOffersChoice`, `OverwriteAfterConflictSaves`, `ReloadAfterConflictDiscardsEdits`,
    `SaveAllReportsConflictedTabsAndTakesNoSnapshot`.
- **Done when:** All tests and the migration upgrade test pass.
- **Decision:** `D-SF5` (profile part).

### Task 9: Conflict detection in the student and teacher editors (F5, part 2)
- **Depends on:** Task 8 (no new migration).
- **Changes:**
  - Include `DateTime? UpdatedAt` on the student and teacher DTOs loaded by `StudentEditorViewModel` and
    `TeacherEditorViewModel`.
  - `StudentEditorViewModel.cs:232` → `StudentCommandService.UpdateAsync` → `EfStudentRepository.UpdateFieldsAsync`
    (`:431-460`): pass optional `DateTime? expectedUpdatedAt = null`. When `expectedUpdatedAt.HasValue`, set
    `context.Entry(student).Property(s => s.UpdatedAt).OriginalValue = expectedUpdatedAt.Value;` before
    `SaveChangesAsync` and translate `DbUpdateConcurrencyException` into `BusinessRuleException` with code
    `CONCURRENT_CHANGE`.
  - Apply the same pattern to `TeacherEditorViewModel.cs:232` → `TeacherService.UpdateAsync` → `EfTeacherRepository`.
  - On `CONCURRENT_CHANGE`, the editor stays open with the user's edits and offers *Reload*.
  - Bulk/import paths (`UpsertBulkAsync`, Import Center committers) pass `expectedUpdatedAt: null` and keep
    last-writer-wins.
- **Tests (write first):**
  - For both editors: `EditorSaveAfterConcurrentChangeIsRefused`, `EditorReloadShowsCurrentValues`,
    `EditorTwoConsecutiveSavesSucceed`.
  - `BulkStudentImportIgnoresEditorVersions`.
- **Done when:** All tests pass.
- **Decision:** `D-SF5` (editor part).

### Task 10: Absences always have a cycle (F7, expand step)
- **Depends on:** Task 8 (migration lane order).
- **Changes:**
  - **Audit queries:** Add `absences` and `absence_days` to query `A2` in `docs/audits/audit-kit-A1-A10.sql` and update
    the table count in `docs/audits/README.md:39` from nine to eleven.
  - **Prevent in importer (`B7` & `B17` fixes):**
    - In `src/Pencil2.Infrastructure/Importer/SqliteImportTarget.cs`, do **not** add a new `CommandText = "INSERT ..."`
      statement (which would break `BulkWriteAllowlistTests.CommandTextAllowlist` and bypass `WriteBatchAsync` checks).
      Instead, when `_targetTable == "absences"` and `row["cycle_code"]` is NULL/blank, resolve the student's
      `cycle_code` in `WriteBatchAsync` / `ResolveValue` via a parameterized `SELECT cycle_code FROM students WHERE code = $code AND school_year = $year AND deleted_at IS NULL` lookup (cached per `(code, school_year)`).
    - If no active student enrollment matches, add an `ImportReject("absences", "CYCLE_UNRESOLVED: student enrollment missing for absence row", LegacyKey(row), "column=cycle_code")` (`B7` fix: uses `ImportReject.Reason`) and skip the row.
  - **Repair migration (`NNNN_AbsenceCycleBackfill`):**
    - Data migration updating NULL `cycle_code` rows in `absences` and `absence_days` from live `students(code, school_year)`
      (`Down` is a documented no-op).
- **Tests (write first):**
  - Migration upgrade test from Task 8's migration: resolvable NULL rows in `absences` and `absence_days` are filled;
    unresolvable rows remain NULL for the audit query.
  - `ImportResolvesAbsenceCycleFromStudent`, `ImportRejectsAbsenceWithUnknownStudentCycle`,
    `ReEnteringABackfilledAbsenceUpdatesInsteadOfFailing`, and `BulkWriteAllowlistTests`.
- **Done when:** All tests pass.
- **Decision:** `D-SF6`.

### Task 17: Grades are audited, soft-deleted, cycle-checked on delete, and unique on legacy keys (SF7, SF12, diff-review F20)
- **Depends on:** Task 10 (migration lane order). Combines former Plan A Tasks 7 and 8 into a single migration so the
  indexes and `deleted_at` column land atomically (`A17` fix).
- **Changes:**
  - `GradeRecord` (`src/Pencil2.Domain/Grading/StageRuleEntities.cs:91`) implements `IAudited` and `ISoftDeletable`
    (gains `CreatedAt`, `UpdatedAt`, `DeletedAt`).
  - `GradeLookupConfiguration` (`src/Pencil2.Infrastructure/Data/LookupChildEntityConfigurations.cs:77-86`):
    - Map `created_at`, `updated_at`, `deleted_at`.
    - **Crucial (`A17` fix):** Update the existing new-key unique index filter to
      `"subject_code IS NOT NULL AND assessment IS NOT NULL AND deleted_at IS NULL"`.
    - Add the legacy-key unique index on `(SchoolYear, StudentCode, Subject, Semester)` with filter
      `"subject_code IS NULL AND deleted_at IS NULL"`.
  - Add migration `NNNN_GradesAuditAndLegacyUniqueness` and its upgrade test.
  - `GradeService.DeleteAsync` (`src/Pencil2.Application/Grades/GradeStore.cs:222-240`): verify
    `record.CycleCode == actorCycle` (throwing `ForbiddenAccessException` when mismatched, closing diff-review `F20`).
  - `EfGradeStore.DeleteAsync` (`src/Pencil2.Infrastructure/Repositories/EfGradeStore.cs:278-294`): pass `reason` via
    `AuditSaveChangesInterceptor.WithReason(reason)`; `Remove(row)` now soft-deletes and writes a `Deleted` audit entry.
  - `EfGradeStore.SaveCoreAsync` (`:379-452`): if `SaveChangesAsync` throws a unique-constraint `DbUpdateException` on a
    concurrent legacy-key insert, reload the live row by key and retry once as an update.
- **Tests (write first):**
  - Migration upgrade test from Task 10's migration.
  - Soft-deleting a grade writes a `Deleted` row in `audit_log`, hides the grade from `ListAsync`, allows
    `AuditReader.RestoreAsync` to restore it, **and** allows re-entering or re-importing a new grade for the same cell
    while the old row is soft-deleted (`A17` regression test, including `GradeImportUndoService.UndoAsync` + re-import).
  - Deleting a grade belonging to another cycle throws `ForbiddenAccessException` (`F20`).
  - Two interleaved `SaveCoreAsync` calls for the same legacy-key cell leave one live row with the second value.
- **Done when:** All tests pass.
- **Decision:** `D-SF15`.

### Task 22: Persisted school holidays and worklist authorization (SF10, SF16)
- **Depends on:** Task 17 (migration lane order for `school_holidays`).
- **Changes:**
  - **Holidays store (SF10):**
    - Add `SchoolHolidayRow : AuditableEntity, IAudited` (`SchoolYear`, `HolidayDate`, `Label`) in `Pencil2.Domain` and
      configure table `school_holidays` with unique index `(school_year, holiday_date) WHERE deleted_at IS NULL`.
    - Add migration `NNNN_SchoolHolidays` with upgrade test.
    - Implement `IHolidayProvider` backed by a cached snapshot refreshed on holiday mutations (Ground Rule 9); delete
      `AbsenceRanges.Holidays` (`src/Pencil2.Domain/Absences/AbsenceRanges.cs:23`) and update `AbsenceService.cs:67` and
      `AppComposition.cs:110`.
  - **Worklist authorization (SF16):**
    - Inject `IActorProvider` into `UnresolvedWorklistService`
      (`src/Pencil2.Infrastructure/Importer/LookupResolve/UnresolvedWorklistService.cs`), call
      `AccessPolicy.Require(_actor.Current, Capability.ImportsWrite)` before accept/reject mutations, and record the
      session actor instead of `Environment.UserName` (`UnresolvedWorklistViewModel.cs:140,165`).
- **Tests (write first):**
  - Migration upgrade test; configured holiday is rejected by `AbsenceService.ValidateDailyDate` with code `HOLIDAY` and
    skipped by certificate-range expansion.
  - Viewer role calling `UnresolvedWorklistService` accept/reject is refused with `FORBIDDEN`; authorized call records
    the session actor name.
- **Done when:** All tests pass and `AbsenceRanges.Holidays` no longer exists.
- **Decision:** `D-SF18` and `D-SF20`.

---

### Phase 5 — Grade Bands, Polish, and Close-Out

### Task 11: One grade-band rule (F8)
- **Independent.** (If owner has not yet confirmed changing `BuildDistribution`, implement Steps 1–3 and exclude
  `TeacherPerformanceService.cs` from the grep check per `B9` fix; default is to include Step 4.)
- **Changes:**
  - Create `src/Pencil2.Domain/Grading/GradeBands.cs` with threshold constants (`16`, `14`, `12`, `10`),
    `enum GradeBand { Poor, Pass, Average, Good, Excellent }`, and `Classify(double value)` operating on
    `GradeValues.Round2(value)`.
  - Update `GradeValues.GradeHex` and `FormatAverage` (`src/Pencil2.Domain/Grading/GradeValues.cs:51-76`) to use
    `GradeBands.Classify` so `9.996` formats as `"10.00"` with the Pass colour.
  - Delegate `StudentGradeBands.Classify` (`src/Pencil2.Application/Students/StudentListQuery.cs:78-104`) to
    `GradeBands.Classify`.
  - Update `TeacherPerformanceService.BuildDistribution`
    (`src/Pencil2.Application/Staff/TeacherPerformanceService.cs:513-541`) to classify with `GradeBands.Classify`,
    updating the comment at `:15-16` and golden expectations per `D-SF7`.
  - Add `RoundingHelpersAgreeOnGradeRange` test tying `GradeValues.Round2`, `StudentRiskEngine`, and `BmScoringEngine`
    together across `[0, 20]`.
- **Tests (write first):**
  - Boundary theory (`9.99`, `9.994`, `9.995`, `9.996`, `10`, `11.99`, `12`, `13.995`, `16`, `20`),
    `FormatAverageTextAndColourAgree`, `DistributionCountsEveryGradeOnce`, and `RoundingHelpersAgreeOnGradeRange`.
- **Done when:** All tests pass.
- **Decision:** `D-SF7`.

### Task 23: Correctness and observability batch (SF11, SF15, SF17, SF18/L1, SF22, SF23, SF25, SF26)
- **Independent.**
- **Changes:**
  - **SF11 (`UserAdmin.cs:155-231`, `A18` fix):** Keep `UserAccount` mutations on the tracked EF path (`EfIdentityStores`
    `MutateAsync` so `AuditSaveChangesInterceptor` records role/disable changes and `BulkWriteAllowlistTests` stays
    green). Run the check-and-mutate inside `_unit.ExecuteAsync` under `LastAdminGate` and pass stable code
    `"LAST_ADMIN"` to `ApplicationValidationException` at `:181` and `:220`.
  - **SF15 (`DailyReportService.cs:69-70, 282-297`, `A9` fix):** Add optional constructor callback
    `Action<Exception, DateOnly, int>? reportSeedFailure = null` to `DailyReportService` (wired in `AppComposition.cs`
    to `Serilog.Log.Warning(ex, "Daily report compensation seed failed for {Date} ({Count} rows)", date, count)`), and
    invoke it in the catch at `:294`.
  - **SF17 (`StudentCommands.cs:178-181`, `EfStudentRepository.cs:972-978`):** Validate `"status"` edits in
    `StudentCommandService.UpdateAsync` against `StudentStatusCodes.IsValid` before calling the repository, returning a
    validation failure with code `INVALID_STATUS` instead of silently dropping `"inactive"` and returning `Updated: 1`.
  - **SF18 / L1 (`StaffService.cs:79`):** Make `StaffRecordsService.DeleteAbsence` `DeleteAbsenceAsync` and `await`
    `_schoolYears.GetActiveAsync(ct)` (matches diff-review `R2`).
  - **SF22 (`StaffAttendanceRecordEntityConfiguration.cs:28-33`):** Throw `InvalidOperationException` with the offending
    stored value when `AttendanceTypeCodes.Parse` or `AbsencePeriodCodes.Parse` returns `null`, rather than silently
    defaulting to `Absence` / `FullDay`.
  - **SF23 (`AuditReader.cs:168, 184, 227`, `A19` fix):** In `AuditReader.RestoreAsync`, check
    `IKey? primaryKey = modelType.FindPrimaryKey()` first; if `primaryKey is null || primaryKey.Properties.Count != 1`,
    return `false` cleanly, and use `primaryKey.Properties[0].Name` instead of hardcoded `"Id"` in
    `FindIgnoringFiltersCore` (supporting single-column string or integer PKs on `IAudited` + `ISoftDeletable` entities).
  - **SF25 (`ImportCenterViewModel.cs:1225-1234`):** Clear `_stageToken` (and mark the staged review committed/consumed
    so `CanCommit` is `false`) on successful commit in `CommitAsync`, preventing an immediate re-click from hitting
    `ALREADY_COMMITTED`.
  - **SF26 (`Session.cs:212-215`):** Log the identity-store read failure in `AppSession.SetActiveAsync` with
    `Log.Warning(ex, ...)` matching the other catches in `Session.cs`.
- **Tests (write first):**
  - One focused test per item (8 tests total).
- **Done when:** All 8 tests and the full test suite pass.
- **Decision:** Record `D-SF` notes in `decisions.md`.

### Task 24: Documentation close-out
- **Depends on:** All prior tasks.
- **Changes:**
  - Verify all `D-SF1`–`D-SF20` entries are recorded in `docs/dotnet-migration/decisions.md` and
    `docs/dotnet-migration/status.md` (including release notes).
  - Add a pointer under `D-RF2` in `decisions.md`: *"page_role_access overrides are navigation-only by design; services
    authorize by capability (see `review-fixes-plan.md` D-RF2 and `software-fundamentals-review-2026-10-31.md` F6)."*
  - Mark each finding in `docs/reviews/software-fundamentals-review-2026-10-31.md` as resolved with its task number.
- **Done when:** Docs and code are in sync and `pwsh dotnet/build.ps1` is green.

---

## 6. Execution Order and Dependencies

```
Phase 0:  Task 1 (green baseline)
            │
Phase 1:    ├──► Task 2 ──► Task 3
            │      └───► Task 4        (Tasks 2–4 touch EncryptedBackupService; run sequentially before school-arch Task 18)
            ├──► Task 5                (independent)
            │
Phase 2:    ├──► Task 6                (independent; updates BulkWriteAllowlistTests)
            ├──► Task 7 ──► Task 12    (both touch LoginService.cs; run sequentially)
            │
Phase 3:    ├──► Task 13 ──► Task 14 ──► Task 15   (grade/absence dirty state & roster load; sequential)
            ├──► Task 16, 18, 19, 20, 21           (independent; any order)
            │
Phase 4:  [Wait for P-01 resolution & free migration lane]
            └──► Task 8 ──► Task 9
                   └───► Task 10 ──► Task 17 ──► Task 22   (strictly serialized EF migrations!)
            │
Phase 5:    ├──► Task 11, 23           (independent)
            └──► Task 24               (close-out after all tasks complete)
```

---

## 7. Inputs Still Needed from Owner

| Input | Blocks | Default used until answered |
|---|---|---|
| Resolution of the `0014` migration collision (`P-01`: `0014_StudentProfile` vs `0014_SchoolTerms`) | Phase 4 (Tasks 8, 10, 17, 22) | — (hard gate for Phase 4 only; Phases 1–3 can run once tree is clean) |
| Typical database size, to size backup retention tiers (`D-SF1`) | Nothing | `10` recent + `14` daily + `3` pre-migration (`<= 28` sets) |
| Audit retention range (`D-SF3`) | Nothing | `365`–`3650` days (default `730`) |
| Fix `TeacherPerformanceService.BuildDistribution` `< x.99` gaps (`D-SF7`) | `BuildDistribution` part of Task 11 | Fix it |
| Profile conflicts: allow *Overwrite* (`D-SF5`) | Nothing | Allowed on profile tabs; student/teacher editors offer *Reload* only |
| Absence import: reject unresolvable NULL-cycle rows (`D-SF6`) | Nothing | Reject into `ImportBatchResult.Rejects` |

---

## 8. Out of Scope / Follow-Ups

- **Tracked in `docs/reviews/code-review-2026-10-31.md`:** `S-01` (finish `StudentRiskSnapshot` redaction and decide on
  existing `audit_log` rows; `StudentProfileDataConfiguration.cs:20` is already edited in working tree) and `P-06`/`P-13`
  (make `IAcademicWriteGuard` required on service constructors, diff-review `R1`).
- **L3 (`ImportCenterViewModel` decomposition):** 3,500-line partial class with 22 constructor parameters and direct WPF
  dialog/clipboard calls — give it a dedicated refactoring plan after current feature work settles.
- **L4 (`--Encryption:Enabled=false` in Release builds):** Requires migrating `CompositionTests` to a test key provider
  first; owner decision under threat-model `T12`.
- **Dead/duplicate code sweep (after Phase 5):** `GradeColorConverter` (`SharedConverters.cs:18-56`, unreferenced),
  `PageAccess.cs` unused helpers (`:87-131`), `FetXmlParser.cs` (unreferenced duplicate of `FetDocumentParser`), and
  gender-code normalizer consolidation in `Pencil2.Domain`.
