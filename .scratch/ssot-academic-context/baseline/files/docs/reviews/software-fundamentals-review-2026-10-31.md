# Software-fundamentals review — 2026-10-31

- **Branch:** `school-architecture` (working tree).
- **Method:** the `software-fundamentals` skill (15 lenses). Four parallel investigations covered design, data,
  reliability and operations, and every finding below was re-checked against the code.
- **Excluded:** anything already reported in `code-review-2026-10-31.md`. That covers S-01 (unredacted profile JSON in
  `audit_log`), P-06/P-13 (fail-open closed-year guard), `AbsenceRanges.Holidays` and the other S-/P- items. Those
  findings still stand, and S-01 and P-06/P-13 rank above most items here.
- **Fix plan:** `docs/dotnet-migration/fundamentals-fixes-plan.md` (decision prefix `D-SF`).

Paths are relative to `dotnet/src/`.

## Verdict

The core write paths are sound: transactions, key rotation, backup creation and parameterized SQL. The weak spots are
recovery and visibility:
- backup retention can delete every restore point from before an incident;
- some failures after a commit leave no trace;
- nothing prevents lost updates.

## Findings

| ID | Severity | Lens | Summary | Status |
|---|---|---|---|---|
| F1 | High | Blast radius | Count-only rotation (10 sets) shared by every exit, migration and rekey; clock rollback deletes the new set | **Resolved** (Tasks 2, 3: D-SF1) |
| F2 | Medium | Observability | Electron importer backfill failures are swallowed; absence-days backfill never retries; key-slot promotion failure goes to `Trace` only | **Resolved** (Tasks 6, 7: D-SF4) |
| F3 | Medium | Blast radius | Audit retention accepts 1 day and purges at every startup without a backup | **Resolved** (Task 5: D-SF3) |
| F4 | Medium | Idempotency | An interrupted exit backup leaves a full-size `.partial` file that is never removed | **Resolved** (Task 4: D-SF2) |
| F5 | Medium | Race conditions | No concurrency token anywhere; profile and editor saves overwrite newer data silently | **Resolved** (Tasks 8, 9: D-SF5) |
| F6 | — | Least privilege | Page-role overrides apply only to navigation. **Already decided by D-RF2**; not a defect | **Clarified** (by-design, documented under D-RF2) |
| F7 | Low | Data modeling | Absences with a NULL `cycle_code` are invisible but block re-entry through the unique key | **Resolved** (Task 10: D-SF6) |
| F8 | Low | Single source of truth | Grade bands and rounding defined in several places with different boundary rules | **Resolved** (Task 11: D-SF7) |
| L1 | Low | Queues & async | `StaffRecordsService.DeleteAbsence` blocks on async (the class currently has no callers) | **Resolved** (Task 23: D-SF21) |
| L2 | Low | Least privilege | `CompletePasswordChangeAsync` skips the lockout check and the must-change precondition | **Resolved** (Task 12: D-SF8) |
| L3 | Low | Coupling | `ImportCenterViewModel`: 22 constructor parameters (12 optional `= null`), WPF dialogs and clipboard inside the VM | Deferred (separate plan) |
| L4 | Low | Least privilege | `--Encryption:Enabled=false` is accepted from the command line or environment in Release builds (T12 accepted residual) | Accepted residual |

### F1 — High, blast radius: backup retention can leave no pre-incident restore point

> **Resolution (Tasks 2 & 3, D-SF1):** Manifests now carry monotonic `Sequence` numbers and rotate by `(Sequence desc, FileName desc)` protecting newly created backups from clock rollback. Backup retention is tiered: newest 10 sets, 14 daily sets, and 3 pre-migration sets (`KeepDailyDays = 14`, `KeepPreMigration = 3`).

- **Where:** `Infrastructure/Backup/BackupOptions.cs:14` (`KeepCount = 10`) and `EncryptedBackupService.Rotate()` (`:707-728`).
- **What fills the pool:** a single count-based pool receives a set from every exit (`App/Shell/ShutdownCoordinator.cs:79`,
  `App/App.xaml.cs:315`), every pre-migration run (`App/Startup/StartupCoordinator.cs:169`), every recovery-key
  rotation (`:447`) and every password rekey (`Infrastructure/Encryption/DatabaseKeySlotPasswordSync.cs:65`).
- **Scenario:** a bad import on Monday; three exits a day; by Thursday no set predates the import.
- **Clock rollback:** `Rotate` sorts by the time stamp in the file name, so after the clock moves back the new set sorts
  last and is deleted at once. `CreateBackupAsync` still returns a success manifest.

### F2 — Medium, observability: post-commit failures leave no trace

> **Resolution (Tasks 6 & 7, D-SF4):** Post-commit backfill failures are recorded in `ImportReport.PostCommitWarnings` by stable error codes; absence-days backfill runs idempotently at every startup in `StartupCoordinator.SeedLookupsAsync`; and password-slot promotion failures invoke injected callbacks wired to `Serilog.Log.Error`.

- **Absence-days backfill:** `Infrastructure/Importer/ElectronDbImporter.cs:222-243` catches every exception. Its
  comment says "the next startup/migration retries", but `BackfillAbsenceDaysSql` runs only in migration `0012`
  (already applied) and here.
- **Grade backfill:** it does retry at startup (`StartupCoordinator.cs:216-233`), but the importer's failure is still
  invisible.
- **No logging in Infrastructure:** `Pencil2.Infrastructure` has no logging calls at all.
- **Key-slot promotion:** a failure is reported only through `Trace.TraceError`
  (`Application/Auth/LoginService.cs:247`, `Application/SettingsMin/UserAdmin.cs:319`). No listener is configured,
  so it never reaches the Serilog file.
- **Correction after review:** the Electron importer is registered in DI but has no production caller yet. The
  backfill half is hardening before it is wired; the `Trace` half is live today.

### F3 — Medium, blast radius: one setting can erase the audit history

> **Resolution (Task 5, D-SF3):** Added `MinRetentionDays = 365` floor. `ResolveRetentionDays` clamps values in `1..364` to 365, and `SettingsMinService.SetAsync` validates that `systemLogsRetentionDays` is in `365..3650`, throwing `SETTING_OUT_OF_RANGE` otherwise.

- **Where:** `Infrastructure/Audit/AuditRetentionService.ResolveRetentionDays` (`:84-93`) accepts any value of 1 or more.
- **When it runs:** the purge runs on every launch (`App/App.xaml.cs:147-166`), with no backup.
- **Scenario:** `systemLogsRetentionDays = 1`, set by hand or imported, deletes the whole `audit_log` at the next
  start, and F1 then rotates out the sets that still hold it.

### F4 — Medium, idempotency: interrupted exit backups leak full-size files

> **Resolution (Task 4, D-SF2):** Exit backups receive a `CancellationToken` linked to the exit timeout and are cancelled on timeout. `EncryptedBackupService.SweepStaleArtifacts()` sweeps `*.db.partial`, `-wal`/`-shm`/`-journal`, `.tmp`, and orphan sidecars before every backup. `SweepStaleRestoreStaging()` removes `{db}.restore-*` at startup before opening the database.

- **Why the backup gets cut off:**
  - The exit backup starts without a cancellation token (`ShutdownCoordinator.cs:79`).
  - After 30 s the window closes and `OnExit` waits another 30 s (`App.xaml.cs:277`).
  - The process then exits and can kill `VACUUM INTO` midway.
- **Why the files are never removed:**
  - `NextBackupName()` (`:649-670`) skips names whose `.partial` file exists, so the cleanup at `:70` is dead code.
  - `Rotate` only matches `*.db`.
  - Restore staging files (`{db}.restore-{guid}`) leak the same way.

### F5 — Medium, race conditions: lost updates

> **Resolution (Tasks 8 & 9, D-SF5):** `StudentProfileData`, `Student`, and `Teacher` configure `UpdatedAt` with `.IsConcurrencyToken()`. Millisecond truncation in `AuditSaveChangesInterceptor` ensures DB/memory precision alignment. Profile tab saves detect version drift and offer Reload or Overwrite; student and teacher editors detect conflicts and offer Reload.

- **Evidence:** there is no `IsConcurrencyToken` or `IsRowVersion` in `src`. For example,
  `Infrastructure/Repositories/EfProfileRepository.SaveTabAsync` (`:27-54`) reloads the row and overwrites `DataJson`
  unconditionally.
- **Scenario:** the profile loads at 10:00, an import writes the tab at 10:05, and «حفظ الكل» at 10:10 restores the
  10:00 copy.
- **Why single-instance doesn't help:** the single-instance mutex stops a second process, but pages, dialogs and
  imports in one process still overlap.

### F6 — Least privilege: page-role overrides are navigation-only (already decided)

> **Clarification:** Confirmed by-design per D-RF2: `page_role_access` overrides are navigation-only and do not grant write capabilities. Documented explicitly in `decisions.md` under D-RF2.

- **What happens:** `page_role_access` overrides are applied by `App/Navigation/Navigation.cs:121-165` only, and
  services authorize through `AccessPolicy` capabilities.
- **Why it is not a defect:** D-RF2 already states that overrides "may narrow or widen visibility only. They never
  grant write capabilities."
- **What remains:** the cache is loaded once per login and `InvalidateOverrideCache` has no callers. That matters only
  once the Electron importer is wired to the UI; it is tracked as a follow-up.

### F7 — Low, data modeling: invisible absences block re-entry

> **Resolution (Task 10, D-SF6):** Added migration `0016_AbsenceCycleBackfill` backfilling missing `cycle_code` from active student records. In `SqliteImportTarget`, `cycle_code` is resolved from student enrollment; unresolvable rows are rejected with `CYCLE_UNRESOLVED` instead of inserting invisible rows.

- **Where:** `absences.cycle_code` and `absence_days.cycle_code` are nullable (model snapshot `:39-41`, `:105-107`).
  Every read filters by cycle, and the unique key `(student_code, month, school_year, absence_type)` does not include
  the cycle.
- **Scenario:** a NULL-cycle row disappears from every list and total, yet re-entering that absence fails as a
  duplicate.
- **Where the NULLs come from:** only the Electron importer can write them today. `AbsenceService` stamps the cycle
  (D-HP8).

### F8 — Low, single source of truth: grade bands and rounding

> **Resolution (Task 11, D-SF7):** `GradeBands` in `Pencil2.Domain.Grading` is now the single source of truth for grade thresholds and classification. `GradeValues.FormatAverage` and `GradeHex` both use `GradeBands.Classify`, ensuring text and colour badge agree. `StudentGradeBands` and `TeacherPerformanceService.BuildDistribution` delegate to `GradeBands.Classify`.

- **Thresholds:** 16/14/12/10 live in `Domain/Grading/GradeValues.GradeHex` and
  `Application/Students/StudentListQuery.cs` (`StudentGradeBands`).
- **Distribution chart:** `Application/Staff/TeacherPerformanceService.BuildDistribution` (`:508-535`) uses `< x.99`
  upper bounds, so 9.99 and 11.99 land in no bin. This is a documented "preserved quirk".
- **Text and colour disagree:** `GradeValues.FormatAverage` formats `F2` text but colours the raw value: 9.996 shows
  "10.00" in the fail colour.
- **Rounding:** three `Round2` variants disagree only on negative midpoints.

## Already good

- **Crash safety:**
  - Backup creation writes a `.partial`, validates it, fsyncs the manifest, writes the sidecar and renames the `.db`
    last.
  - Key rotation is two-phase (Pending, then promote), and `UnlockVia` recovers from every crash point.
- **Database basics:** `PRAGMA foreign_keys = ON` is applied on every physical open, and all raw SQL is
  parameterized. Project references point inward only.
- **Async and clocks:** there is no `Task.WhenAll`/`Parallel`, persisted time comes from `TimeProvider` UTC, and
  lockout is a pure function.

## Not verified

- Re-run idempotency of the PPR, FET and absence Import Center committers.
- Whether `AbsenceService`'s monthly recompute runs in the same unit as the day-row writes.
- The bodies of `ErrorPresenter` and `CommandErrorSink`, so I don't know whether the student codes in exception
  messages reach the plaintext logs.
