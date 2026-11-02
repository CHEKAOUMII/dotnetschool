# Plan B integrity check — `docs/dotnet-migration/fundamentals-fixes-plan.md`

Verifier: `verify-plan-b-integrity` (task-4). Date: 2026-10-31. Scope: implementation-level factual claims, doc/environment
assumptions, F1–F8/L1–L4 coverage, internal contradictions.
Method: read/grep/glob only; no build, no tests, repo untouched apart from this file.
Path convention: paths are `dotnet/`- or `docs/`-relative; plan line numbers are `fundamentals-fixes-plan.md` lines.

**Verdict vocabulary:** CONFIRMED (exact) · CONFIRMED-SUBSTANCE (real, line/path drifted) · PARTIAL · FALSE · UNVERIFIABLE.

## Baseline measured in this working tree

- `git status --porcelain`: **95 entries = 60 modified + 35 untracked** (not 91).
- `dotnet/src/Pencil2.Infrastructure/Migrations/20261030224635_0014_StudentProfile.cs` (+`.Designer.cs`) = **untracked**;
  `Pencil2DbContextModelSnapshot.cs` modified. `20261028000000_0013_SchoolYears.cs` is **tracked**.
- `dotnet/build.ps1`, `dotnet/Pencil2.sln`, target framework **net10.0** all present.

## Verdict totals

| Verdict | Count |
|---|---:|
| CONFIRMED | 81 |
| CONFIRMED-SUBSTANCE | 15 |
| PARTIAL | 5 |
| FALSE | 2 |
| UNVERIFIABLE | 2 |
| **Total items checked** | **105** |

---

## 1. Backups, rotation, exit path (plan Tasks 2–4, D-SF1/D-SF2)

| # | Claim (plan ref) | Verdict | Evidence |
|---|---|---|---|
| B1 | `BackupOptions.cs:19` `BackupManifest` is a positional record | CONFIRMED | `dotnet/src/Pencil2.Infrastructure/Backup/BackupOptions.cs:19` `public sealed record BackupManifest(` (params through :25) |
| B2 | A trailing optional member is possible on it | CONFIRMED | positional record on net10.0; STJ honours optional ctor-parameter defaults since .NET 7 (plan itself hedges "Verify … if it does not, use an `init` property") |
| B3 | `IBackupService.CreateBackupAsync` is token-only today | CONFIRMED | `dotnet/src/Pencil2.Infrastructure/Backup/IBackupService.cs:14` `CreateBackupAsync(CancellationToken cancellationToken = default)` |
| B4 | `EncryptedBackupService.CreateBackupAsync` exists there | CONFIRMED | `EncryptedBackupService.cs:59` same signature |
| B5 | `Rotate`/`NextBackupName`/`ListBackups` locations | CONFIRMED | `Rotate()` :707; `NextBackupName()` :650 (returns `(string FileName, string Path)`); `ListBackups()` :513 |
| B6 | Dead `DeleteFileSet(partialPath)` at `:70` | CONFIRMED | `EncryptedBackupService.cs:70` `DeleteFileSet(partialPath); // stale copy…` is unreachable cleanup: `NextBackupName` (:663-668) already rejects names whose `.partial`/manifest/key exist; review F4:76 says the same |
| B7 | `'partial-written'` fault-injection hook exists | CONFIRMED | `EncryptedBackupService.cs:57` `internal Action<string>? FaultInjection` + invoke :87; test `tests/Pencil2.Infrastructure.Tests/Backup/EncryptedBackupServiceAtomicityTests.cs:78` |
| B8 | `GatedBackupService` exists and wraps Create in the exclusive gate | CONFIRMED | `dotnet/src/Pencil2.App/Services/GatedBackupService.cs:17-29` `_lifecycle.RunExclusiveAsync(... _inner.CreateBackupAsync(ct))`; registered `AppHostFactory.cs:137` |
| B9 | `BackupSetInfo` exists | **FALSE** (checklist-only) | no occurrence anywhere in `src`/`tests`; it must be introduced by Task 3 (plan calls the function "new" but never says the type is new) |
| B10 | `DeleteFileSet`/`ManifestPath`/`BackupKeyPath` exist | CONFIRMED | `EncryptedBackupService.cs:456`, `:541`, `:543` |
| B11 | SingleInstanceService = one process per data folder | CONFIRMED | `dotnet/src/Pencil2.App/Services/SingleInstanceService.cs:21` named-mutex guard |
| B12 | One backup at a time via `DatabaseLifecycle` exclusive side | CONFIRMED | `GatedBackupService.cs:18` + `DatabaseLifecycle.cs:240` `RunExclusiveAsync<T>` |
| B13 | Task 3 caller table: `ShutdownCoordinator.cs:79`, `App.xaml.cs:315`, `StartupCoordinator.cs:169`, `:447`, `DatabaseKeySlotPasswordSync.cs:65` | CONFIRMED 5/5 | all five lines are exactly `CreateBackupAsync` call sites (grep) |
| B14 | `ShutdownCoordinator.RequestCloseAsync (:79)` | CONFIRMED-SUBSTANCE | method is `:55-103`; `:79` is the backup-call line `Task.Run(() => _backup.CreateBackupAsync())` |
| B15 | `App.BackupOnExit (:300-322)` | CONFIRMED-SUBSTANCE | actual `dotnet/src/Pencil2.App/App.xaml.cs:303-323` (`private static void BackupOnExit`, doc comment :302) |
| B16 | Silent early return `:309-312` when encryption on and key unprovisioned | CONFIRMED | `App.xaml.cs:309` `if (!File.Exists(options.DbPath) || (options.EncryptionEnabled && !keys.IsProvisioned))` → `return;` :311, no log |
| B17 | `App.xaml.cs:277` exit wait | CONFIRMED | `App.xaml.cs:277` `if (!_shutdown.WaitForBackupAsync(ShutdownCoordinator.ExitBackupTimeout)` |
| B18 | `RestoreBackupAsync` `finally` deletes staging | CONFIRMED | `EncryptedBackupService.cs:275-277` `finally { DeleteFileSet(tempPath); }`; staging name `{_dbPath}.restore-{Guid:N}` :208 |
| B19 | Stale-artifact names match the code (`.db.partial`, manifest `.tmp`, `.keys.json`, `.restore-*`) | CONFIRMED | `.partial` :69; manifest `.tmp` :631; `*.keys.json` :543; `.restore-` :208 |
| B20 | Task 4 `MigrateAsync` calls sweep "before `_lifecycle.MarkOpen()`" | CONFIRMED-SUBSTANCE | `StartupCoordinator.cs:126-149`: `MarkOpen()` is currently first (:130), so the sweep must be inserted before :130 — the plan's ordering is implementable but not the current order |
| B21 | D-SF1 "KeepCount default 10, config `Backup:Keep`, unchanged" | CONFIRMED | `BackupOptions.cs:14` `KeepCount = 10`; `AppHostFactory.cs:29` `config.GetValue("Backup:Keep", 10)`; `:133` `new BackupOptions { KeepCount = options.BackupKeepCount }`; `appsettings.json` `"Backup": { "Keep": 10 }` |
| B22 | Task 3 read-path for the two new config keys | PARTIAL | plan says `Pencil2Options.FromConfiguration` (`AppHostFactory.cs:27`; actual method `:26-29`) reads `Backup:KeepDays`/`Backup:KeepPreMigration`, but the record has only `BackupKeepCount` (:21-24) and the `BackupOptions` construction at `:133` is the only wiring point — the task never says to extend the record and :133, so a literal implementer reads the keys and drops them |

Minor drift: `BackupOptions.cs` doc "default 10" is :13-14; review F1 cites `BackupOptions.cs:14`, plan cites `:19` — both resolve.
Review F4's `NextBackupName() (:649-670)` is actually `:650-671` (1-line drift); the plan does not cite that line itself.

## 2. Audit retention (Task 5, D-SF3)

| # | Claim | Verdict | Evidence |
|---|---|---|---|
| A1 | `AuditRetentionService.cs:84-93` | CONFIRMED-SUBSTANCE | current `ResolveRetentionDays` is `dotnet/src/Pencil2.Infrastructure/Audit/AuditRetentionService.cs:88-99` (doc :88, body :89-99). Review F3:64 also says `:84-93`; the file has drifted |
| A2 | `SettingsMinService.SetAsync` at `SettingsMinStores.cs:53` | CONFIRMED | `dotnet/src/Pencil2.Application/SettingsMin/SettingsMinStores.cs:53` `public async Task SetAsync(string key, string value, …)` |
| A3 | `AllowedSettingsKeys` / `systemLogsRetentionDays` key | CONFIRMED | same file `:12` class, `:20` `SystemLogsRetentionDays = "systemLogsRetentionDays"` |
| A4 | D-RF9 730-day default | CONFIRMED | `AuditRetentionService.cs:21` `DefaultRetentionDays = 730`; D-RF9 itself is `docs/dotnet-migration/review-fixes-plan.md:70-73`, cross-referenced `decisions.md:450` |
| A5 | Floor design (parsed 1–364→365; unset/invalid→730) fits current code shape | CONFIRMED | current :89-99 already returns 730 for null/blank/non-int/<1 |
| A6 | `SETTING_OUT_OF_RANGE` can be carried by `ApplicationValidationException` | CONFIRMED | `dotnet/src/Pencil2.Application/Common/ApplicationValidationException.cs:13-16` `(string message, string? code = null)` + `override string? Code`; code string does not exist yet in `src` (new) |

## 3. Electron importer, startup backfills (Task 6, D-SF4)

| # | Claim | Verdict | Evidence |
|---|---|---|---|
| I1 | `ImportReport` positional ctor at `IElectronDbImporter.cs:30` | CONFIRMED | `dotnet/src/Pencil2.Infrastructure/Importer/IElectronDbImporter.cs:30-37` `public sealed record ImportReport(` (7 positional params) |
| I2 | Positional ctor stays unchanged while adding `PostCommitWarnings { get; init; } = []` | CONFIRMED | body :38-42 shows computed props; an extra `init` prop is additive |
| I3 | `BackfillGradeAssessmentsAsync`/`BackfillAbsenceDaysAsync` at `:199-243` | CONFIRMED-SUBSTANCE | actual `dotnet/src/Pencil2.Infrastructure/Importer/ElectronDbImporter.cs:199-244` |
| I4 | `ImportCoreAsync (:171-189)` sets them on the report | CONFIRMED-SUBSTANCE | `ImportCoreAsync` starts :74 and ends :197; the cited :170-189 block is the commit/backfill/report construction inside it (`new ImportReport(` :187) |
| I5 | `_0012_AbsenceDaysAndClassSessionStatus.BackfillAbsenceDaysSql` exists | CONFIRMED | `dotnet/src/Pencil2.Infrastructure/Migrations/20261027120000_0012_AbsenceDaysAndClassSessionStatus.cs:9` `public partial class _0012_…`, `:11` `public const string BackfillAbsenceDaysSql`; already used by `ElectronDbImporter.cs:234` and migration :157 |
| I6 | `StartupCoordinator.SeedLookupsAsync` at `:191` | CONFIRMED | `dotnet/src/Pencil2.App/Startup/StartupCoordinator.cs:191` `public async Task SeedLookupsAsync()` |
| I7 | `BackfillGradeAssessmentsAsync (:216-233)` | CONFIRMED-SUBSTANCE | actual `:215-234` (mirror target for the new absence backfill) |
| I8 | Backfill SQL is idempotent `NOT EXISTS` | CONFIRMED | 0012 const block `:80` `AND NOT EXISTS (`; `decisions.md:459-461` (D-RF32) "the same idempotent `WHERE NOT EXISTS` backfill" |
| I9 | Importer has no UI caller; only registered in DI | CONFIRMED | registered `dotnet/src/Pencil2.Infrastructure/Data/ServiceCollectionExtensions.cs:115`; no `Pencil2.App` reference |
| I10 | "fix both misleading comments" | PARTIAL | absence comment `ElectronDbImporter.cs:242` is misleading (startup does **not** retry absences today; migration 0012 already applied — review F2:50-52); grade comment `:218` "the next startup retries and logs the counts" is accurate (`StartupCoordinator.cs:215-234` does retry/log grades), so "both" overstates |

## 4. Auth / key-slot promotion (Tasks 7, 12; D-SF4, D-SF8)

| # | Claim | Verdict | Evidence |
|---|---|---|---|
| K1 | `LoginService.cs:247` `Trace.TraceError` | CONFIRMED | `dotnet/src/Pencil2.Application/Auth/LoginService.cs:247` `Trace.TraceError("DB-key password slot promotion failed: {0}", ex);` |
| K2 | `UserAdmin.cs:319` `Trace.TraceError` in `UserAdminService` | CONFIRMED | `dotnet/src/Pencil2.Application/SettingsMin/UserAdmin.cs:95` class `UserAdminService`; `:319` identical trace text |
| K3 | AppComposition `ImportPipeline` `logFailure` pattern at `:183-200` | CONFIRMED-SUBSTANCE | `dotnet/src/Pencil2.App/Services/AppComposition.cs:181` `new ImportPipeline(`; `logFailure:` lambda `:189-201` (`Serilog.Log.Error(ex, "Import failure {ErrorId}", id)`) |
| K4 | D-RF18 staged slot adopted at next unlock | PARTIAL | `decisions.md:366-373` says "a promotion failure **leaves the pending slot for the next new-password unlock**". Plan D-SF4 says "adopted at the next unlock" and "No user action is needed" — true only for an unlock that supplies the new password |
| K5 | Promotion failure currently unlogged (Trace only) | CONFIRMED | K1/K2; no listener/Serilog result |
| K6 | `LoginAsync` lockout block `:138-150` | CONFIRMED | `LoginService.cs:138-150` (`EvaluateLoginAttempt` :140, `LOCKED_OUT` :143, `Expired` reset :146-150) |
| K7 | `CompletePasswordChangeAsync (:189-262)` | CONFIRMED-SUBSTANCE | method is `:189-257` (ends `return new LoginResult(true,…)`, `}` :257) |
| K8 | Current method skips the lockout check and the must-change precondition | CONFIRMED | `:189-257` never calls `EvaluateLoginAttempt` and never reads `user.MustChangePassword`; only `RegisterFailedAttemptAsync` on bad old password (:203-207) |
| K9 | Its only caller is the first-login flow `LoginViewModel.cs:144` | CONFIRMED | `dotnet/src/Pencil2.App/Startup/LoginViewModel.cs:144` `await _login.CompletePasswordChangeAsync(`; no other production caller (LoginService:170 is a comment) |

## 5. Concurrency tokens and editors (Tasks 8–9, D-SF5)

| # | Claim | Verdict | Evidence |
|---|---|---|---|
| C1 | No `.IsConcurrencyToken()`/`.IsRowVersion()` anywhere in `src` today | CONFIRMED | grep across `dotnet/src` = 0 matches |
| C2 | `StudentProfileDataConfiguration.cs:25` is the `updated_at` mapping | CONFIRMED | `dotnet/src/Pencil2.Infrastructure/Data/StudentProfileDataConfiguration.cs:25` `builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");` |
| C3 | `StudentEntityConfiguration.cs:35` | CONFIRMED | same text at :35 |
| C4 | `TeacherEntityConfiguration.cs:50` | CONFIRMED | same text at :50 |
| C5 | `UtcTextValueConverter.Format` = `yyyy-MM-ddTHH:mm:ss.fffZ`; tokens have ms precision | CONFIRMED | `dotnet/src/Pencil2.Infrastructure/Data/UtcTextValueConverter.cs:11`; convention applied to **every** `DateTime`/`DateTime?` in `ModelBuilderExtensions.cs:54-76`, so `updated_at` uses it |
| C6 | `ProfileTabRow` at `ProfileService.cs:13`, needs `DateTime UpdatedAt` | CONFIRMED | `dotnet/src/Pencil2.Application/Profile/ProfileService.cs:13` `ProfileTabRow(string TabKey, string DataJson, string? UpdatedBy)` — no date today |
| C7 | `EfProfileRepository.ListTabsAsync` `:18-25` | CONFIRMED | `dotnet/src/Pencil2.Infrastructure/Repositories/EfProfileRepository.cs:18-25` |
| C8 | `EfProfileRepository.SaveTabAsync` reloads the row and overwrites `DataJson` unconditionally | CONFIRMED-SUBSTANCE | `:27-55`; load :43-45, unconditional assign `row.DataJson = sanitizedDataJson;` :51, save :53 (review F5 cites `:27-54`) |
| C9 | `IProfileRepository.SaveTabAsync` returns `bool` today; `SaveTabResult(bool Ok, string? Error)` | CONFIRMED | `ProfileService.cs:40-41` returns `Task<bool>`; `:22` `SaveTabResult(bool Ok, string? Error)` |
| C10 | `ProfileTabService.SaveTabAsync` is the mapper | CONFIRMED | class :151; save :188-206 |
| C11 | `StudentProfileViewModel` refs `:344`, `:464`, `:516` | CONFIRMED 3/3 | `:344` `GetAllTabsAsync`; `:464` single-tab `SaveTabAsync`; `:516` save-all `SaveTabAsync` |
| C12 | `StudentEditorViewModel.cs:232` / `TeacherEditorViewModel.cs:232` call sites | CONFIRMED 2/2 | student `:232` `_commands.UpdateAsync(_editingId.Value, fields, ct)`; teacher `:232` `_teachers.UpdateAsync(id!.Value, upsert, ct)` |
| C13 | `SqliteImportTarget.cs:308-314` profile insert (model for absence resolution) | CONFIRMED | `:308` `INSERT INTO student_profile_data (… cycle_code …) SELECT id, code, school_year, cycle_code …`; `:312-314` upsert keyed on student |
| C14 | "Adding the token alone causes no false conflicts. Every repository compares against the value it just read in the same context" | UNVERIFIABLE | profile repo does read+save in one context (:43-53), but the claim covers all repositories and import paths; raw-SQL/`UpsertBulkAsync` paths never compare tokens, so the universal wording is not established without running tests |
| C15 | Conflict handling `ConflictWritesNoAuditRow` relies on "the audit interceptor's two-save transaction rolls back" | CONFIRMED | `dotnet/src/Pencil2.Infrastructure/Audit/AuditSaveChangesInterceptor.cs:5-9` "the interceptor owns the write transaction and saves twice… failure in the second save rolls the first one back" |
| C16 | A conflict can throw `BusinessRuleException` with `CONCURRENT_CHANGE` and reach `CommandErrorSink` as a warning toast | CONFIRMED | `dotnet/src/Pencil2.Domain/Common/UserFacingException.cs:21-28` (code-carrying `BusinessRuleException`); `CommandErrorSink.cs:38-45`; `ErrorPresenter.cs:38` maps expected failures to `MessageSeverity.Warning` |

## 6. Data rules: absences and grade bands (Tasks 10–11, D-SF6/D-SF7)

| # | Claim | Verdict | Evidence |
|---|---|---|---|
| D1 | `absences.cycle_code` and `absence_days.cycle_code` are nullable | CONFIRMED | `AbsenceEntityConfiguration.cs:29` and `AbsenceDayEntityConfiguration.cs:25` map `cycle_code` without `IsRequired()` |
| D2 | `absences` unique key `(student_code, month, school_year, absence_type)` excludes the cycle | CONFIRMED | `AbsenceEntityConfiguration.cs:32` `.IsUnique()`; `absence_days` unique key is `(student_code, absence_date, school_year)` (`AbsenceDayEntityConfiguration.cs:28-31`) |
| D3 | `SqliteImportTarget` has an `ImportReject` path (`ImportBatchResult.Rejects`) | CONFIRMED | `SqliteImportTarget.cs:211` rejects list, `:222/:234/:245/:278/:349/:358` construction; `ImportBatchResult` `IElectronDbImporter.cs:56` |
| D4 | A row can become "an `ImportReject` with code `CYCLE_UNRESOLVED`" | PARTIAL | `ImportReject` has `(Table, Reason, LegacyKey, Detail)` — no `Code` member (`IElectronDbImporter.cs:23`). The task must either extend the record or fold the code into `Reason` |
| D5 | Audit-kit files exist: `audit-kit-A1-A10.sql`, `column-confirmation.sql`, `README.md` | CONFIRMED | all under `docs/audits/` |
| D6 | Query A2 exists and does not yet include `absences`/`absence_days` | CONFIRMED | `docs/audits/audit-kit-A1-A10.sql:19-32` (9 tables listed; none of the two absence tables) |
| D7 | `column-confirmation.sql` can answer "does legacy `absences` have `cycle_code`" | CONFIRMED | `docs/audits/column-confirmation.sql:2` "Live column-set confirmation for ALTER-added cycle_code"; `:24-28` per-table `has_cycle_code` |
| D8 | `GradeValues.GradeHex` + `FormatAverage` at `:51-76` | CONFIRMED | `dotnet/src/Pencil2.Domain/Grading/GradeValues.cs:52-55` (`FormatAverage`, F2 text + `GradeHex(v)`), `:57-75` (`GradeHex`), file ends :76 |
| D9 | `StudentGradeBands.Classify` at `StudentListQuery.cs:78-104` | CONFIRMED | `dotnet/src/Pencil2.Application/Students/StudentListQuery.cs:78` `public static class StudentGradeBands`, `:81-104` classify |
| D10 | `TeacherPerformanceService.BuildDistribution` `:508-535` | CONFIRMED-SUBSTANCE | actual `:513-541` (doc comment `:509-512`); inner thresholds `:518-537` |
| D11 | Quirk comment at `:15-17` | CONFIRMED-SUBSTANCE | `:15-16` is the gradeBands quirk bullet (`grade >= 14 && grade < 15.99`-style un-binned ranges); `:17-18` is the next bullet |
| D12 | `GradeBands` does not exist yet | CONFIRMED | no `GradeBands*.cs` under `dotnet/src` |
| D13 | 9.99 / 11.99 land in no bin today | CONFIRMED | `TeacherPerformanceService.cs:518-537`: bins are `>=10 && <11.99`, `>=0 && <9.99`, etc.; 9.99/11.99/13.99/15.99 fall between |
| D14 | `FormatAverage` formats F2 text but colours the raw value (9.996 → "10.00" in fail colour) | CONFIRMED | `GradeValues.cs:52-55` `v.ToString("F2")` + `GradeHex(v)`; `GradeHex` 9.996 < 10 → `#f44336` (:74) |
| D15 | Rounding helpers differ only at negative midpoints | CONFIRMED | `GradeValues.Round2` floor-half-up `:47` vs `Math.Round(…, AwayFromZero)` in `StudentRiskEngine.cs:17` and `BmScoringEngine.cs:354`; they diverge only at negative exact halves |
| D16 | Repair SQL columns exist: `absences(student_code, school_year, cycle_code)`, `students(code, school_year, cycle_code, deleted_at)` | CONFIRMED | `AbsenceEntityConfiguration.cs:19,27,29`; `StudentEntityConfiguration.cs:18,29,33,36` |
| D17 | Contract step (`NOT NULL` + FK) is not in this plan | CONFIRMED | plan :103-104 and out-of-scope :482 |

## 7. Password change (Task 12, D-SF8)

| # | Claim | Verdict | Evidence |
|---|---|---|---|
| P1 | `CompletePasswordChangeAsync` is `:189-262` | CONFIRMED-SUBSTANCE | `LoginService.cs:189-257` (see K7) |
| P2 | `LoginAsync` lockout pattern to copy at `:138-150` | CONFIRMED | see K6 |
| P3 | Caller `LoginViewModel.cs:144` | CONFIRMED | see K9 |
| P4 | `PasswordChangeFailureCountsTowardLockout` is existing behaviour | CONFIRMED | wrong old password already calls `RegisterFailedAttemptAsync` (`LoginService.cs:203-207`) |

## 8. Doc / environment assumptions

| # | Claim | Verdict | Evidence |
|---|---|---|---|
| X1 | `school-architecture-plan.md` reserves `0013`/`0014`/`0015` (plan cites lines 35-36, 508) | CONFIRMED | `docs/dotnet-migration/school-architecture-plan.md:35-36` "Task 6 (`0013`), then Task 10 (`0014`), then Task 14 (`0015`)"; `:508` same; ground rule 7 at `:33-37` |
| X2 | `0014` is reserved there for Task 10 | CONFIRMED | school-architecture :35-36 and :311 `0014_SchoolTerms` |
| X3 | Tasks 18–20 are external copies / backups screen / year-end archive | CONFIRMED | school-architecture :412 (`Task 18: External backup copy`), :430 (`Task 19: Backups screen… exit copy`), :443 (`Task 20: Year-end archive`) |
| X4 | D-SA9 rule "year-end sets are excluded from rotation" | CONFIRMED | school-architecture :159 "D-SA9, year-end archive"; `:445` "`EncryptedBackupService.Rotate` skips it". Note: D-SA9 is **not** an entry in `decisions.md` |
| X5 | Uncommitted `20261030224635_0014_StudentProfile` collides with the reserved 0014 | CONFIRMED | two untracked files + modified snapshot; review P-01 `docs/reviews/code-review-2026-10-31.md:147` describes exactly this |
| X6 | Review P-01 wording and "unresolved" status | CONFIRMED | review :147 reserves "`0014` for Task 10 (SchoolTerms)" and says "planned chain is impossible without renumbering"; open question :210 |
| X7 | "On 2026-10-31 `school-architecture` had 91 uncommitted changes (review P-02)" | **FALSE** | review P-02 is `docs/reviews/code-review-2026-10-31.md:148`: "**~50 uncommitted changes**". Measured tree = **95** (60 M + 35 ??). No source for 91; school-architecture ground rule 1 itself says "more than 200" on 2026-10-28 (`:19`). Plan line 30-31 |
| X8 | S-01, P-06/P-13 locations in the code review | CONFIRMED | review :51 (S-01), :158 (P-06), :178 (P-13) |
| X9 | `status.md` has no "Fundamentals fixes" section yet | CONFIRMED | `docs/dotnet-migration/status.md` headings end with "School architecture baseline (2026-10-28)" (:365) and "Release notes" (:381); no fundamentals section |
| X10 | `status.md` has a "Release notes" section | CONFIRMED | `status.md:381` |
| X11 | `decisions.md` contains D-RF2, D-RF18, D-RF26, D-RF31, D-SP3 | CONFIRMED | `decisions.md:316, :366, :422, :452, :612` |
| X12 | `decisions.md` contains D-RF9 / D-RF11 / D-SA9 | PARTIAL | `decisions.md` has no D-RF3–D-RF11 entries (jumps D-RF2c :327 → D-RF12 :331); D-RF9 is `review-fixes-plan.md:70-73` (referenced `decisions.md:450`), D-RF11 `review-fixes-plan.md:80-83` (referenced `:440`); D-SA9 is `school-architecture-plan.md:159/:445`. Plan B's use of them is still correct |
| X13 | F6 "recorded decision D-RF2" | CONFIRMED-SUBSTANCE | D-RF2 entry `decisions.md:316-320`; the exact navigation-only rule ("may narrow or widen *visibility* only. They never grant write capabilities") is in `review-fixes-plan.md:41`, not in the decisions.md entry — so Task 13's new pointer is warranted |
| X14 | L3: `ImportCenterViewModel` 22 ctor params (12 optional) | CONFIRMED | `dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs:93-115`: 22 params, 12 with `= null` (:104-115) |
| X15 | L3 dialog/clipboard refs `:1028`, `:1464`, `:1503` | CONFIRMED 3/3 | `OpenFileDialog` :1028; `SaveFileDialog` :1464; `Clipboard.SetText` :1503 |
| X16 | L3 "hot file (12 commits)" | CONFIRMED-SUBSTANCE | `git log` on the file = **13** commits |
| X17 | L4: `CompositionTests` passes `--Encryption:Enabled=false` | CONFIRMED | `dotnet/tests/Pencil2.App.Tests/CompositionTests.cs:27` |
| X18 | L1: `StaffRecordsService` at `Teachers/StaffService.cs:25`, sync-over-async `:79`, no callers, only such call in Application | CONFIRMED | `dotnet/src/Pencil2.Application/Teachers/StaffService.cs:25` class; `:79` `.GetAwaiter().GetResult()`; only `GetAwaiter().GetResult` in `Pencil2.Application`; no production construction (only the class and tests) |
| X19 | Source review exists with F1–F8/L1–L4 IDs | CONFIRMED | `docs/reviews/software-fundamentals-review-2026-10-31.md:25-36` (IDs match) |
| X20 | `.scratch/student-profile-rebuild` spec exists (P-02 context) | CONFIRMED | `.scratch/student-profile-rebuild/spec.md` |

---

## FALSE list (2)

1. **F-01 — "91 uncommitted changes (review P-02)"** — plan :30-31. P-02 says "~50 uncommitted changes"
   (`docs/reviews/code-review-2026-10-31.md:148`); measured tree has **95** (60 M + 35 ??). 91 matches neither the cited
   review nor today's tree. Impact: ground-rule-1 precondition text is wrong/mis-cited; it does not change the work.
2. **F-02 — `BackupSetInfo` exists** (checklist item, consumed by Task 3 :172-175) — no such type anywhere in
   `dotnet/src`/`dotnet/tests`. Task 3 must create it; the task's wording ("New pure function … `BackupSetInfo` carries
   the path, sequence, `CreatedUtc` and reason") only implies it.

## PARTIAL list (5)

1. **P-01 — new config keys not wired** (Task 3 :169-171): plan extends `BackupOptions` but only says
   `Pencil2Options.FromConfiguration` reads the keys; `Pencil2Options` has only `BackupKeepCount`
   (`AppHostFactory.cs:21-29`) and `BackupOptions` is constructed at `:133`. Literal execution leaves `Backup:KeepDays`
   and `Backup:KeepPreMigration` read-and-dropped.
2. **P-02 — "fix both misleading comments"** (Task 6 :251): only the absence comment
   (`ElectronDbImporter.cs:242`) is misleading; the grade comment `:218` is accurate.
3. **P-03 — "adopted at the next unlock (D-RF18)"** (D-SF4 :87-88): D-RF18 says next **new-password** unlock
   (`decisions.md:369-370`); "No user action is needed" overstates.
4. **P-04 — "an `ImportReject` with code `CYCLE_UNRESOLVED`"** (Task 10 :380): `ImportReject` has `Reason`, not `Code`
   (`IElectronDbImporter.cs:23`). Extend the record or fold the code into `Reason`.
5. **P-05 — decisions.md locations** (X12): D-RF9/D-RF11/D-SA9 are not entries in `decisions.md`; one is in
   `review-fixes-plan.md`, one in `school-architecture-plan.md`.

**Line drift only (CONFIRMED-SUBSTANCE, no factual loss):** `AuditRetentionService.cs:84-93` → `:88-99` (A1);
`RequestCloseAsync :79` is a line inside a method starting `:55` (B14); `BackupOnExit :300-322` → `:303-323` (B15);
`ImportCoreAsync :171-189` vs method `:74-197` (I4); `Backfill… :199-243` → `:199-244` (I3); `BackfillGradeAssessmentsAsync
:216-233` → `:215-234` (I7); `AppComposition :183-200` vs lambda `:189-201` (K3); `CompletePasswordChangeAsync
:189-262` → `:189-257` (K7/P1); `BuildDistribution :508-535` → `:513-541` (D10); quirk comment `:15-17` → `:15-16` (D11).
None of these changes the plan's intent; only A1's insertion point could mislead an implementer editing by line.

## UNVERIFIABLE (2)

- **U-01** — STJ deserializing old manifests into the extended positional record (B2): framework-supported on net10.0, but
  not proven without a build/test run (plan itself orders the check).
- **U-02** — "Adding the token alone causes no false conflicts" (C14): requires the planned tests.

## Coverage matrix — F1–F8 / L1–L4

| Finding | Where in plan | Status | Gap? |
|---|---|---|---|
| F1 (backup retention/clock) | Tasks 2, 3 (D-SF1) | Addressed | no |
| F2 (swallowed post-commit failures) | Tasks 6, 7 (D-SF4) | Addressed | no |
| F3 (audit retention floor) | Task 5 (D-SF3) | **Partially addressed** | **Yes — review F3 also flags that the purge "runs on every launch … with no backup" (`docs/reviews/software-fundamentals-review-2026-10-31.md:65`); no task adds a pre-purge backup. Current purge is a bare shared-gate run (`dotnet/src/Pencil2.App/App.xaml.cs:148-167` `StartAuditRetention` → `retention.PurgeAsync`, no `IBackupService` call). Plan only adds a 365-day floor** |
| F4 (interrupted exit backup leaks) | Task 4 (D-SF2) | Addressed | no |
| F5 (lost updates) | Tasks 8, 9 (D-SF5) | Addressed | no — bulk imports keep last-writer-wins by decision |
| F6 (page-role overrides) | none; D-RF2 pointer added by Task 13 | Explicitly "no task / not a defect" | no (decision-only, as review says) |
| F7 (NULL absence cycle) | Task 10 (D-SF6) | Addressed | contract `NOT NULL` explicitly deferred (:103-104, :482) |
| F8 (grade bands) | Task 11 (D-SF7) | Addressed except `BuildDistribution`, deferred to owner input (:397-398) | deferred part is explicit |
| L1 (sync-over-async `StaffRecordsService`) | Follow-ups :490-491 | Explicitly deferred | no |
| L2 (password change on first login) | Task 12 (D-SF8) | Addressed | no |
| L3 (`ImportCenterViewModel` coupling) | Out of scope :478-479 | Explicitly deferred ("give it its own plan") | no |
| L4 (`Encryption:Enabled=false` in Release) | Out of scope :480-481 | Explicitly deferred ("owner decision, given threat-model T12") | no |

## Internal contradictions / mis-execution risks

1. **Task 11 completion criterion contradicts its own deferral.** Task 11 says "implement everything except the
   `BuildDistribution` change" (:397-398) and, for the same task, "**Done when** … Every threshold literal outside
   `GradeBands` is gone; a grep check is enough" (:417). `BuildDistribution`'s literals (`16/20.001/14/15.99/12/13.99/
   10/11.99/9.99` at `TeacherPerformanceService.cs:518-537`) cannot be removed until the owner answers. Either the
   Done-when must exclude that file while deferred, or the task must not be marked done.
2. **D-SF6 vs Task 10 contract-step timing.** D-SF6: "only after the audit query shows zero NULL rows on the school's
   database" (:103-104); Task 10: "only after the audit shows zero NULL rows **for one release**" (:385-386). Pick one.
3. **D-SF4 vs D-RF18 promotion wording** (P-03 above): "next unlock" vs "next **new-password** unlock".
4. **Task 3 config wiring gap** (P-01 above): task edits `BackupOptions`/`Pencil2Options` but not the
   `new BackupOptions { KeepCount = … }` site (`AppHostFactory.cs:133`), so a literal execution silently ignores the new
   keys.
5. **Task 6 "both comments"** (P-02): the grade comment is accurate; only the absence comment is stale.
6. No contradiction between D-SP3 and Task 8: D-SP3 requires the risk snapshot only after a save-all in which *every* tab
   saved (`decisions.md:612-613`), and Task 8 says save-all with conflicts lists them and takes no snapshot — consistent.
7. D-SF2's "Startup deletes leftover restore staging files … before the database opens" (:76) is satisfied only if the
   sweep is added before `_lifecycle.MarkOpen()` at `StartupCoordinator.cs:130` (currently the first statement of
   `MigrateAsync`); Task 4 states the right ordering, but the surrounding code order is worth calling out to the
   implementer.

## Notes for the Lead

- Plan B's implementation-level line references are unusually accurate for the backup/exit/importer/concurrency core:
  5/5 `CreateBackupAsync` callers, 3/3 concurrency configurations, 3/3 `StudentProfileViewModel` lines, 2/2 editor lines,
  the `:70` dead call, the silent exit return `:309-312`, and the `ImportReport` ctor all match exactly.
- The only load-bearing FALSE is the uncommitted-count citation (X7). The `0014` collision and P-01 wording are exactly
  as the plan states.
- Biggest real gap: F3's "purge without a backup" half is not covered by any task.
- `docs/audits/README.md` says the A2 list has "nine" tables (:39) and A2 itself lists nine; Task 10 adds two, so the
  README line will need updating with the A2 edit.
- Task 13's pointer under D-RF2 is justified: the navigation-only override rule is currently only in
  `review-fixes-plan.md:41`, not in the `decisions.md` D-RF2 entry.
