# Pencil2 .NET — School Architecture Plan

> [!WARNING]
> **Superseded:** Academic context and school year resolution rules in this document have been superseded by the academic-context Single Source of Truth specification at [.scratch/ssot-academic-context/spec.md](../../.scratch/ssot-academic-context/spec.md). The current school year is date-derived from local time (August 1 through July 31), top bar selection is in-memory only, and settings do not mutate active session context.

Status: PARTIALLY SUPERSEDED by SSOT (2026-11-03). Prior Status: APPROVED FOR IMPLEMENTATION (2026-10-28), revised the same day after two reviews. Owner decisions approved by
the owner, CHEKAOUMI. Tasks marked **Blocked** wait for the input they name; everything else can start once Task 1 is
green. Defaults chosen during the revision are listed under "Inputs still needed" so the owner can revert them.

Sources (read before starting):
- `dotnet-desktop-architecture-revised.md` at the repository root: section 3 (school concerns) and section 6
  (6.1 owner decisions 1–8, 6.2 gaps found in the code).
- `docs/dotnet-migration/hardening-plan.md` and `docs/dotnet-migration/review-fixes-plan.md`, whose conventions this
  plan follows.

Paths are relative to `dotnet/` unless they start with `docs/` or name the repository root. Decision IDs use the
prefix `D-SA`.

## Ground rules (every task)

1. **Precondition.** The working tree is committed on a clean branch, and `pwsh dotnet/build.ps1` is green. Task 1
   records the test count. On 2026-10-28 the branch `code-review-2026-10-19-fixes` had more than 200 uncommitted
   changes that belong to other work: their owner commits or sets them aside first. Never commit, stash, or discard
   them yourself; stop and report instead.
2. **Test first.** Write the failing tests named in the task, confirm they fail for the stated reason, then implement.
3. **Done means:** `dotnet build dotnet/Pencil2.sln -warnaserror` passes with 0 warnings and
   `dotnet test dotnet/Pencil2.sln` passes. Use `--filter` while iterating and run the full suite once at the end.
4. **Analyzers are strict.** No underscores in test names (CA1707), braces on every `if` (IDE0011), no global
   suppressions.
5. **Behaviour changes are recorded.** Every behaviour change gets a `- D-SAn:` line in
   `docs/dotnet-migration/decisions.md`, in the style of the D-HP and D-RF entries. Keep
   `docs/dotnet-migration/status.md` accurate. A change that removes access users have today also gets a line in a
   "Release notes" section of `status.md`, written for the school.
6. **Scope stays tight.** Do not refactor beyond the task. Note anything else under "Follow-ups" at the end of this
   file.
7. **Schema, in order.** Every EF model change gets a new migration in the existing
   `yyyyMMddHHmmss_NNNN_PascalName` pattern. Never regenerate `0001_Baseline`. The migration-bearing tasks run one
   after another, never in parallel, because they share the EF model snapshot: Task 6 (`0013`), then Task 10
   (`0014`), then Task 14 (`0015`). Each migration gets an upgrade test from the previous one, in the style of
   `tests/Pencil2.Infrastructure.Tests/Data/TimetableDataCycleMigrationTests`. New entities are `IAudited`.
8. **Authorization.** Every new write method calls `AccessPolicy.Require` with a specific `Capability`
   (`src/Pencil2.Application/Auth/Capability.cs`) or goes through `AcademicWriteGuard` (D-SA11). New capabilities are
   granted in `RoleCapabilities.BuildGrants` to an explicit list of roles, never "every role that has X except Y",
   and covered by theories in `tests/Pencil2.Application.Tests/Auth/AccessPolicyTests.cs`. Admin and developer keep
   every capability through `RoleCapabilities.CapabilitiesFor`; add no bypass anywhere else. The cycle always comes
   from `IActorProvider` (`AccessPolicy.RequireCycle`), never from a parameter.
9. **Cached state is refreshed by whoever changes it.** The service that changes calendar data, teacher links, or
   teaching assignments refreshes the snapshot it affects (`ISchoolCalendar`, `ITeachingScopeProvider`) inside the
   same call, after the commit. Callers and view models never have to remember.
10. **Language.** User-facing text goes in `src/Pencil2.App/Resources/Strings.resx` (Arabic) and `Strings.fr.resx`.
    Error codes are stable upper-case strings; messages are Arabic.
11. **UI.** New pages are `PageViewModel`s with `GuardedCommand` (D-HP11), registered in
    `src/Pencil2.App/Navigation/PageRegistrations.cs` and in the page-role matrix (`RoleCapabilities` page lists /
    `PageAccess`). View roots are right to left; codes, dates, and school years are left to right. Read-only state and
    tooltips come from the same decision the service returns, never from a second copy of the rule.

## Decisions (defaults chosen; record each in decisions.md when its task lands)

- **D-SA1, school-year calendar (owner decision 1).**
  - New `IAudited` table `school_years`: `school_year` (PK, `2026/2027`), `start_date`, `end_date`, `closed_at`,
    `reopened_by_user_id`, `reopened_at`, `reopen_until`, `reopen_reason`. Default dates: 1 September of the first
    calendar year to 31 July of the second.
  - State: **Preparing** before `start_date`; **Active** from `start_date` through `end_date`; **Closed** once
    `closed_at` is set; **Reopened** while `reopen_until` is in the future.
  - `closed_at` is written the first time the year is evaluated after `end_date` (or by an explicit close). Once set,
    moving the system clock back does not reopen the year. The evaluator runs at call time against the snapshot's
    dates, so an app left open across 31 July and 1 August changes state correctly.
  - Writes to Preparing, Active, and Reopened years are allowed; writes to a Closed year are refused with
    `YEAR_CLOSED`.
  - Reopen (`YearReopen`, granted to `principal`) needs a reason and sets `reopen_until`, by default 7 days later and
    at most 30. When it passes, or on an explicit close, the year is Closed again and the reopen fields are cleared;
    the audit row keeps their old values.
  - Once `closed_at` is set, `start_date` and `end_date` cannot change (`YEAR_DATES_LOCKED`). Before that, editing
    them uses `SchoolSettingsWrite`. The only way back to a writable state is the reopen path.
  - A year without a row uses the defaults derived from its name.
  - **Default year from the calendar.** At sign-in, if the stored active year (`school_identity.SchoolYear`) is Closed
    and the calendar has a following year that is Preparing or Active, the session uses that year (and persists it
    when the user is admin, as today). With nothing stored, the default is the Active year, else the next Preparing
    year, else the most recently closed one. `AppSession.ComputeCurrentAcademicYear` remains only as the fallback when
    the calendar is empty. This replaces the "August stays on the year that just ended" default from the first version
    of the architecture doc (see "Inputs still needed").
- **D-SA2, closed-year backstop.**
  - Infrastructure adds a SaveChanges backstop that refuses Added, Modified, and Deleted entries of any entity with a
    `SchoolYear` property in a Closed year. For Modified entries it checks both the original and the current
    `SchoolYear`, so a row cannot be moved out of a closed year.
  - If the calendar snapshot is not loaded, the backstop refuses year-scoped writes (fail closed). Startup loads the
    snapshot right after migrations, before seeding.
  - Explicit allowlist, each entry with a reason: `school_years` itself, `audit_log` and the retention purge, first-run
    setup, restore, and the Electron database importer (it fills a new database, which may contain closed years).
  - Direct ADO.NET writes bypass SaveChanges. `BulkWriteAllowlistTests` already bans `ExecuteDelete`,
    `ExecuteUpdate`, and `ExecuteSql*` outside its allowlist; Task 8 extends it to `CommandText` assignments that
    contain `INSERT`, `UPDATE`, or `DELETE` (today `SqliteImportTarget` and the `login_attempts` statements in
    `EfIdentityStores`), with the same allowlist mechanism.
  - The lock prevents mistakes; it is not a security boundary against someone who controls the database file or the
    system clock (architecture doc section 2.8). Say so in the decision line.
- **D-SA3, term calendar (owner decision 6).**
  - New `IAudited` table `school_terms`: `id`, `school_year`, `cycle_code`, `code`, `name_ar`, `name_fr`,
    `sort_order`, `start_date`, `end_date`, `council_date` (nullable), `state` (`open`, `closed`, `reopened`),
    `reopen_until`, `state_changed_by_user_id`, `state_changed_at`, `state_reason`, plus soft delete. Unique
    `(school_year, cycle_code, code)`, partial on `deleted_at IS NULL`.
  - `code` is the value stored in `GradeRecord.Semester`. NotesCC imports produce `"1"` and `"2"`
    (`NotesCcSemester.First`/`Second`), so terms that receive imported grades use those codes.
  - A year and cycle with no terms locks nothing. Once it has at least one term, a grade write whose `Semester` is
    empty or matches no term is refused with `PERIOD_UNKNOWN`, and import previews reject such rows.
  - A term's `code` cannot change once any grade uses it. A closed term cannot be edited or deleted until it is
    reopened. A term with grades cannot be deleted.
  - Term reopen works like year reopen: a reason and `reopen_until` (default 7 days, at most 30), after which the term
    is closed again.
  - Calendar editing uses `SchoolSettingsWrite`. New capabilities `TermClose` and `TermReopen`: granted to
    `principal`.
- **D-SA4, term lock rules.**
  - Grades: a write or delete whose `Semester` matches a closed term is refused with `TERM_CLOSED`.
  - Dated absences (`Absence.AbsenceDate`, `AbsenceDay.AbsenceDate`, `ClassSessionStatus.SessionDate`): refused when
    the date is inside a closed term of the same year and cycle.
  - Monthly absence rows (no date, only the month): refused when any day of that month falls inside a closed term.
    This is the stricter default; a term ending mid-month therefore also locks the next term's days in that month.
    The owner may relax it later.
  - Year-wide deletes and replacements (`AbsenceService.DeleteByYearAsync`, `ReplaceByYearAsync`, the students year
    clear) are refused while any term of that year and cycle is closed.
- **D-SA5, users linked to teachers (owner decision 2).**
  - New column `users.teacher_ppr` (nullable) with a unique filtered index on non-null values: one PPR links to at
    most one account. The link is the PPR, not a teacher id, because `teachers` rows are per school year (unique
    PPR plus year among live rows).
  - Resolution: the active year's teacher row with that PPR, then its `teacher_teaching_assignments` rows that are
    `confirmed`, active, and in the active year and cycle. A `teacher` account with no PPR, or no teacher row in the
    active year, has no write scope.
  - When `TeacherService` or the PPR import changes a teacher row's PPR and an account is linked to the old value,
    the link moves to the new value in the same unit of work, with its own audit row.
- **D-SA6, own classes only.**
  - New capabilities with explicit role lists:
    - `GradesWriteAll`: `principal`, `supervisor`, `external-guardian`, `educational-specialist`.
    - `AbsencesWriteAll`: `principal`, `supervisor`, `external-guardian`, `internal-guardian`, `admin-assistant`,
      `educational-specialist`, `social-specialist`.
    - `teacher` gets neither. A role added later gets neither unless it is listed.
  - Without `GradesWriteAll`, a grade write needs an assignment with the same section and the same subject code. An
    assignment with no subject code grants nothing. Without `AbsencesWriteAll`, an absence write needs an assignment
    with the same section.
  - Refusals use `NOT_ASSIGNED`. Reads are unchanged.
- **D-SA7, sensitive profile categories (owner decision 3).**
  - Replace `Capability.ProfileWrite` with `ProfileHealthRead`/`Write`, `ProfileSocialRead`/`Write` (the `social` and
    `economic` tabs), `ProfileGuardianRead`/`Write` (the `followup` tab), and `ProfileGuidanceRead`/`Write`.
  - Tab keys (`ProfileTabs.Keys`) map to capabilities through one exhaustive `switch` that throws on an unknown key,
    so a new tab is refused until it is mapped.
  - Lands in two steps. Step 1 (Task 16) grants the new capabilities exactly as `ProfileWrite` and page access grant
    today, so nothing changes for users. Step 2 (Task 17) switches to the confirmed map.
  - Proposed map for step 2: health and social to `principal` and `social-specialist`; guidance to `principal` and
    `educational-specialist`; guardian to the roles in `RoleCapabilities.Correspond`. Admin and developer keep every
    capability, as for all capabilities.
  - `ProfileTabService.SaveRiskSnapshot` requires `ProfileSocialWrite` and gains the missing `RequireCycle`.
- **D-SA8, external backups (owner decision 7).**
  - Settings keys `backupExternalFolder`, `backupExternalLastVerifiedUtc`, and `backupExternalPendingVerify`, added to
    `AllowedSettingsKeys`.
  - A manual copy is verified in full: hash compare, then `ValidateBackupAsync` on the copy. Old regular sets on the
    target are rotated (keep 5) only after the new set validates, and only validated sets count toward the 5.
  - The exit copy is best effort: it uses only the time left in `ShutdownCoordinator.ExitBackupTimeout` (30 s) after
    the local exit backup, computes the hash while writing, skips `ValidateBackupAsync`, and on timeout cancels and
    removes its `.partial` files. It is marked pending, validated in the background at the next startup, and counts
    for the reminder only once validated.
  - The reminder appears for `principal` and `admin` when the last validated external copy is older than 7 days.
  - Capability `BackupManage` (external copy, verify, folder choice): granted to `principal`.
  - Capability `BackupRestore`: no stored role; admin and developer only, through `CapabilitiesFor`.
- **D-SA9, year-end archive (owner decision 4).**
  - When a year becomes Closed (first close, an explicit re-close, or a reopen expiring), take an encrypted backup set
    into `backups/year-end/`, named with the year and a timestamp. Earlier sets for the same year are kept. Year-end
    sets are excluded from rotation and included in external copies, where they are never rotated either.
  - The sets hold the year's audit rows with all data, so they implement the yearly export from `questions.md` Q17
    with the existing backup code. The 730-day live purge (D-RF9, D-RF30) stays.
  - The sets hold personal data and are never deleted by the app until legal advice sets a retention period. Review
    date: before the first year-end set exists, 1 August 2027.
- **D-SA10, PDF library gate (owner decisions 5 and 8).** Adopt QuestPDF only after Task 5 passes and `legal.md`
  records the license basis. Fallback if it fails: WebView2's print-to-PDF (Chromium text shaping, needs the WebView2
  Runtime). Switching needs the owner's approval; stop and report instead of switching.
- **D-SA11, one write gate for school data.**
  - `AcademicWriteGuard` in Application takes a write intent (capability, school year, section, subject code, term
    code, date or month; the cycle always from the actor) and returns a decision with a stable code and an Arabic
    reason. `Require(intent)` throws `AuthorizationException` or a validation exception with that code.
  - Rules are added by tasks: capability and closed year (Task 7), term locks and unknown codes (Task 11), teaching
    scope (Task 15).
  - Services, import validators, and view models all call the guard: services before writing, validators per row in
    the preview, view models for read-only cells and tooltips. No rule is copied into a caller.
  - Task 4's scanner accepts `AcademicWriteGuard.Require` as a guard.

## Phase 0 — Baseline, quick fixes, and the PDF gate

### Task 1: Record a green baseline
- **Objective.** Confirm the precondition, run `pwsh dotnet/build.ps1`, and record the test counts per project in
  `status.md`.
- **Demo.** The baseline is green and the counts are recorded.

### Task 2: Refuse a database with unknown migrations
- **Changes:**
  - Move `FindLatestKnownMigration` out of `EncryptedBackupService` into a shared Infrastructure helper (for example
    `Data/MigrationCatalog`) that also exposes the set of migration ids compiled into the build.
  - `StartupCoordinator.MigrateAsync` (`src/Pencil2.App/Startup/StartupCoordinator.cs`) reads
    `GetAppliedMigrationsAsync` first. If any applied id is not in the build's set (a newer build, or a branch build),
    it throws `BusinessRuleException` with code `SCHEMA_UNKNOWN_MIGRATION` before the backup and migrate steps.
  - Restore keeps its newest-id check and also refuses a backup with an unknown applied id.
- **Tests:**
  - App.Tests: a database with a later id is refused and left unchanged; a database with an unknown id dated earlier
    than the newest known one is refused; the normal path still backs up and migrates (`PreMigrationBackupTests`
    stay green).
  - `EncryptedBackupServiceRestoreTests.RestoreRefusesABackupFromANewerSchema` stays green, plus a case for an
    unknown older-dated id.
- **Demo.** Opening a database written by another build shows a clear message instead of running.

### Task 3: Single-instance guard per data folder
- **Changes.** In `src/Pencil2.App/Services/SingleInstanceService.cs`, name the mutex after the data folder, not the
  user: `Global\Pencil2_SingleInstance_v2_{hash}`, where the hash is SHA-256 (hex, first 16 bytes) of the folder's
  full path, normalized (trailing separators trimmed, upper-cased invariant). The folder comes from
  `Pencil2Options.DataDir`, which the `DbPath` setting can point anywhere. Two Windows users with their own folders
  can run at the same time; two sessions on one folder cannot. Treat `UnauthorizedAccessException` when opening the
  mutex (another user created it) as "already running".
- **Tests** (`tests/Pencil2.App.Tests/Services/SingleInstanceServiceTests.cs`): two folders give two names; the same
  folder written differently (case, trailing separator) gives one name; a second instance on the same folder is
  refused; the access-denied path returns false without throwing.
- **Demo.** Two Windows users on one PC each run Pencil2 on their own data; pointing both at one folder lets only one
  run.

### Task 4: Authorization scan with a write-by-default rule
- **Changes.** Extend `tests/Pencil2.Application.Tests/Architecture/ApplicationAuthorizationArchitectureTests.cs`:
  - Every public method of an Application service counts as a write unless its name is on a read allowlist (`Get`,
    `List`, `Count`, `Find`, `Load`, `Preview`, `Validate`, `Search`) or it carries a `[ReadOnlyOperation]`
    attribute. This catches names the old prefix list missed, such as `MarkPrintedAsync`, `RecordDailySaveAsync`,
    and this plan's `CloseYearAsync`, `ReopenTermAsync`, and `PrepareNextYearAsync`.
  - Each write must call `AccessPolicy.Require`, `AcademicWriteGuard.Require`, or a private guard helper on an
    explicit list (`RequireWriteCycle`, `BindRecords`, …), and the helper itself must call one of the first two.
  - Exceptions go in an allowlist with a reason.
- **Tests.** The scanner fails on a sample source with an unguarded method in a class that guards its other methods,
  and on a write method whose name is not a known prefix; it passes on today's code (fix or allowlist what it finds).
- **Demo.** Adding an unguarded method to a guarded service fails the build.

### Task 5: Arabic PDF spike and license record (gate)
- **Start on day one**, in parallel with the other Phase 0 tasks; the owner's sign-off is on the critical path of
  Phase 4.
- **Changes:**
  - A throwaway console project under `dotnet/tools/PdfSpike` (not referenced by the app) that renders one A4 page
    with QuestPDF: an Arabic paragraph with joined letters and lam-alef, a student name with diacritics, a mixed string
    such as `القسم 3APIC-2`, the school year `2026/2027`, a grade `12,50`, a right-to-left table, and an embedded
    Arabic font under an open license (for example Noto Naskh Arabic or Amiri, with its license file). Synthetic data
    only. Also print the page through the planned image path at 300 DPI to check sharpness.
  - `docs/dotnet-migration/legal.md`: record the owner (CHEKAOUMI), QuestPDF Community License version 3.0 (effective
    6 July 2026), the eligibility category claimed, and the date checked.
  - Record the result as a D-SA line, with the QuestPDF version tested. If it fails, describe the failure and the
    fallback from D-SA10, and stop.
- **Blocked** for completion until the owner signs off the rendered and printed page.
- **Demo.** The owner reviews the PDF and the printout and confirms the Arabic is correct.

## Phase 1 — School calendar and the write gate

### Task 6: School-year calendar data
- **Changes:**
  - Domain: a `SchoolYearCalendar` record and a pure `SchoolYearStateEvaluator` (D-SA1), including the default-year
    rule.
  - Infrastructure: entity, configuration, store, and migration `0013_SchoolYears`.
  - Application: an `ISchoolCalendar` port that returns an immutable snapshot (years now, terms in Task 10), loaded
    after migrations and refreshed by the services that change it (ground rule 9) and on year switch.
  - `AppSession.InitializeAfterLoginAsync` picks the default year from the calendar.
- **Tests:**
  - Domain: for 2026/2027, Preparing on 2026-08-31, Active on 2026-09-01 and 2027-07-31, Closed on 2027-08-01;
    `closed_at` set means Closed even if the clock goes back; Reopened until `reopen_until`; custom dates; a year with
    no row uses the defaults; an invalid name is rejected.
  - Default year: a stored closed year with a following Preparing year gives the following year; an empty calendar
    falls back to `ComputeCurrentAcademicYear`.
  - Infrastructure: the upgrade test from `0012`; store round trip; the snapshot reflects an edit.
- **Demo.** The calendar for the active year loads with default dates, and in August a new session opens the
  preparing year.

### Task 7: Write gate with the closed-year rule, on grades and absences
- **Depends on** Task 6.
- **Changes:**
  - `AcademicWriteGuard` (D-SA11) with two rules: capability and closed year (`YEAR_CLOSED`).
  - Route every `GradeService` write (`SaveAsync`, `SaveManyAsync`, `SaveManyWithResultsAsync`, `DeleteAsync`),
    `GradeImportUndoService.UndoLatestAsync`, and every `AbsenceService` write (`ImportMonthlyAsync`,
    `RecordDailySaveAsync`, `SaveSessionStatusesAsync`, `SaveOneAsync`, `SaveBulkAsync`, `ReplaceByYearAsync`,
    `DeleteByIdAsync`, `DeleteByYearAsync`) through the guard, replacing their direct capability checks.
  - `GradesValidator` and `AbsencesValidator` ask the guard per row; `GradesSheetsViewModel` and
    `DailyAbsencesViewModel` use its decision for read-only state.
- **Tests.** The guard's rules on their own; each listed write refuses a closed year and accepts an active one; the
  existing capability tests for these services stay green; previews reject closed-year rows.
- **Demo.** A grade sheet of a closed year opens read-only with the reason.

### Task 8: Closed-year rule in the remaining services and imports
- **Depends on** Task 7.
- **Changes.** Apply the guard's year rule to `StudentCommandService`, `CorrespondenceService`, `ProfileTabService`,
  `OrientationService`, `StageTransitionService`, `TeacherService`, and the staff services. `ImportPipeline` previews
  report `YEAR_CLOSED` as a blocking reject; commits refuse. Extend `BulkWriteAllowlistTests` to `CommandText`
  writes (D-SA2).
- **Tests.** Per service, a write to a closed year is refused and reads still work; the extended scan flags a sample
  `CommandText = "UPDATE …"` and passes on today's code with its allowlist.
- **Demo.** Every year-scoped screen is read-only for a closed year.

### Task 9: Backstop, close, reopen, and expiry
- **Depends on** Task 8.
- **Changes:**
  - The SaveChanges backstop from D-SA2, with its allowlist and fail-closed behaviour.
  - `SchoolCalendarService.ReopenYearAsync(year, reason, until)` and `CloseYearAsync(year)` (`YearReopen`), and the
    automatic close when `reopen_until` passes (evaluated at sign-in and on each snapshot load).
  - The date-edit lock (`YEAR_DATES_LOCKED`).
- **Tests:**
  - The backstop refuses a direct repository write to a closed year, a Modified row moved out of a closed year, and
    any year-scoped write with no snapshot; allowlisted paths still work.
  - A reflection test over the EF model: every entity with a `SchoolYear` property is covered or allowlisted.
  - Reopen requires a reason and caps `reopen_until` at 30 days; expiry closes the year; the audit rows keep the old
    reopen values; editing a closed year's dates is refused.
- **Demo.** On 1 August the previous year becomes read-only; the principal reopens it for 3 days and corrects a
  grade; after 3 days it is closed again.

### Task 10: Term calendar data and rules
- **Depends on** Task 6 (and runs after it for the migration order).
- **Changes:**
  - Domain: a `SchoolTerm` entity and pure validation: dates inside the year, no overlap, ordered by `sort_order` and
    dates, unique codes, no edit or delete of a closed term, no code change once grades use it, no delete when grades
    exist.
  - Infrastructure: configuration, store, and migration `0014_SchoolTerms`; a query for whether grades use a term code.
  - Application: `SchoolCalendarService` CRUD (`SchoolSettingsWrite`), `CloseTermAsync(id, reason?)` (`TermClose`),
    and `ReopenTermAsync(id, reason, until)` (`TermReopen`), with the expiry from D-SA3. The snapshot now includes
    terms.
- **Tests.** Domain rules one by one; capability theories for `TermClose` and `TermReopen`; each refused edit; reopen
  expiry; audit rows; the upgrade test from `0013`.
- **Demo.** A test creates two terms for 2026/2027, closes the first, and the snapshot reports it closed.

### Task 11: Term locks in the write gate
- **Depends on** Tasks 7 and 10.
- **Changes.** Add the D-SA3 and D-SA4 rules to `AcademicWriteGuard` (`TERM_CLOSED`, `PERIOD_UNKNOWN`). The callers
  from Task 7 need no change beyond passing the term code, date, or month. `GradeService.DeleteAsync` loads the
  record's semester first.
- **Tests.** Each rule through the guard; a locked grade and absence are refused through the service and the preview;
  a reopened term accepts writes; the monthly rule; unknown and empty codes are refused once a calendar exists; no
  terms means no locks.
- **Demo.** After the first term closes, its grades are read-only on the grade sheet and a NotesCC file for that term
  is rejected in the preview.

### Task 12: Term calendar screen
- **Depends on** Tasks 9 and 10.
- **Changes.** New settings page `settings-calendar` (`SchoolCalendarViewModel` and view):
  - Year selector with the year's dates and state, and reopen (with reason and end date) and close actions.
  - Terms per cycle: add, edit, reorder, delete; close and reopen with a reason dialog; fields that the rules lock are
    read-only with the reason.
  - Hints: the `Semester` codes already used by grades in that year and cycle.
  - Page access: `principal` (admin and developer through `CapabilitiesFor`). Commands follow the capabilities.
- **Tests.** ViewModel tests with fakes: validation errors surface on the field; close asks for confirmation;
  commands are disabled without the capability; the page-role matrix test includes the new page.
- **Demo.** The principal enters next year's terms and closes the first term after the class council.

### Task 13: Year rollover
- **Depends on** Task 10.
- **Changes.** `SchoolYearRolloverService.PrepareNextYearAsync(fromYear)` (`SchoolSettingsWrite`), started from the
  calendar screen, in one unit of work:
  - Ensure the next `school_years` row exists with default dates.
  - Copy each missing term by `code` (code, names, order; no dates; open).
  - Copy each missing active section by its key.
  - Copy each missing confirmed, active teaching assignment by its natural key, as `review_required`, so it goes
    through the existing review queue.
  - Never overwrite a row that already exists in the target year. Refresh the snapshots (ground rule 9).
  - Rule sets keep using `StartupCoordinator.EnsureYearRulesAsync`. Students, grades, and absences are never copied
    (students arrive through the Massar import).
- **Tests.** What is copied and what is not; a second run adds only what is missing and changes nothing else; refused
  without the capability; the source year is not modified.
- **Demo.** In August the admin prepares 2027/2028 and sees its terms ready to receive dates.

## Phase 2 — Permissions

### Task 14: Link user accounts to teachers
- **Depends on** Task 10 (migration order).
- **Changes:**
  - `UserAccount.TeacherPpr` with the unique filtered index, and migration `0015_UserTeacherLink`.
  - `UserAdminService.SetTeacherLinkAsync(userId, ppr)` (`UserAdmin`): the PPR must exist in some year's `teachers`
    and must not be linked to another account.
  - `TeacherService` and `PprTeachersCommitter` move the link when they change a linked PPR (D-SA5).
  - A teacher picker in `UsersAdminViewModel`; `SessionUser` carries the PPR.
- **Tests.** Link, unlink, an unknown PPR refused, a second account refused; a PPR edit moves the link in the same
  unit; audit rows; the upgrade test from `0014`.
- **Demo.** The admin links a teacher account to its teacher record.

### Task 15: Teaching scope in the write gate
- **Depends on** Tasks 7 and 14.
- **Changes:**
  - `GradesWriteAll` and `AbsencesWriteAll` with the explicit role lists from D-SA6.
  - An `ITeachingScopeProvider` port: the linked user's sections, and section plus subject pairs, loaded with the
    session and refreshed on year and cycle switches and by the services that change links or assignments (ground
    rule 9). `ActorContext` stays unchanged.
  - Add the teaching-scope rule (`NOT_ASSIGNED`) to `AcademicWriteGuard`; the callers from Task 7 already pass section
    and subject.
- **Tests.** Matrix theories (teacher lacks both capabilities; a new role gets neither unless listed); a teacher
  writes their own section and subject; another section or subject is refused; an unlinked teacher is refused; a
  `review_required` assignment grants nothing; principal and supervisor are unaffected; the import preview rejects
  unassigned rows; confirming an assignment updates the scope without signing out.
- **Demo.** A teacher opens the grade sheet, edits their own class, and sees other classes read-only. Release note
  added (ground rule 5).

### Task 16: Sensitive profile categories, step 1 (no behaviour change)
- **Depends on** Task 8 (both edit `ProfileTabService`).
- **Changes:**
  - Add the eight category capabilities and grant them exactly as `ProfileWrite` and the profile page access grant
    today; remove `ProfileWrite`.
  - `ProfileTabService` (`src/Pencil2.Application/Profile/ProfileService.cs`) maps tab keys to capabilities through
    the exhaustive `switch` (D-SA7); `GetAllTabs` omits tabs the actor cannot read; `SaveTab` requires the tab's write
    capability; `SaveRiskSnapshot` per D-SA7.
  - `StudentProfileViewModel` hides unreadable tabs and makes readable-only tabs read-only.
  - Guard tests: student list, search, and dashboard DTOs contain no sensitive fields; `ReportCatalog` required
    fields and CSV export columns contain none (today's only CSV export, teacher performance, has no student profile
    fields).
- **Tests.** An unknown tab key throws; read and write refusal per tab with a test role; the risk snapshot cycle check;
  the guard tests above; every role keeps exactly today's access.
- **Demo.** Nothing changes for users; a test role without the health capabilities sees no health tab.

### Task 17: Sensitive profile categories, step 2 (confirmed map)
- **Blocked** until the owner confirms the map (D-SA7).
- **Depends on** Task 16.
- **Changes.** Switch the grants to the confirmed map; update the `AccessPolicyTests` theories; add the release note.
- **Demo.** A supervisor no longer sees the health tab; the social specialist does.

## Phase 3 — Backups and retention

### Task 18: External backup copy and verification
- **Changes.** An `ExternalBackupService` in `src/Pencil2.Infrastructure/Backup`, called through the lifecycle gate
  like `GatedBackupService`, implementing D-SA8:
  - Manual copy: create a fresh backup, copy the set (`.db`, manifest, `.keys.json`) under `.partial` names while
    computing SHA-256, compare with the manifest, rename, run `ValidateBackupAsync` on the copy, then rotate.
  - Exit copy: the best-effort variant with a deadline and pending verification.
  - A same-drive target (compare `Path.GetPathRoot` with the data folder's) is a warning, not an error.
  - `ValidateExternalAsync(path)` validates a copy without restoring it.
- **Tests:**
  - Happy path; a hash mismatch leaves no renamed file; an interrupted copy leaves no final file and the `.partial`
    set is cleaned on the next run; a missing target gives a clear error.
  - Repeated failed copies never delete the last validated sets; rotation keeps 5 validated sets and never touches
    year-end sets.
  - The exit copy stops at its deadline and cleans up; a pending copy is validated at the next startup.
  - The copied `.keys.json` holds no password slot and opens only through DPAPI for the same Windows user or the
    recovery key (threat model T6, D-RF3).
- **Demo.** A copy to a USB drive validates.

### Task 19: Backups screen, reminder, restore, and exit copy
- **Depends on** Task 18.
- **Changes:**
  - New settings page `settings-backups` (`BackupsViewModel`): choose the target folder, show the last validated
    external copy, "Back up to external drive", "Verify external backup", and lists of local and external sets.
  - Restore (`BackupRestore`): pick a set, confirm, call `RestoreBackupAsync`, then restart through `IAppRestart`.
  - Reminder after sign-in for `principal` and `admin` (D-SA8), with a button to the page.
  - `ShutdownCoordinator` runs the exit copy after the local exit backup when the target is present.
- **Tests.** ViewModel tests with a fake service; the reminder at 6 and 8 days and with only a pending copy; no
  reminder for other roles; restore refused without `BackupRestore`; the exit copy is skipped when the drive is absent
  and never extends shutdown past the bound.
- **Demo.** The principal backs up to a USB drive; a week later the reminder appears; the admin restores a set.

### Task 20: Year-end archive
- **Depends on** Tasks 9 and 18.
- **Changes.** D-SA9: `BackupOptions` gains a year-end directory; `EncryptedBackupService.Rotate` skips it; a set is
  taken on each close event from Task 9; Task 18 copies year-end sets externally. Update `questions.md` Q17 to
  describe this.
- **Tests.** A set on the first close; another on a re-close after a correction, with the earlier set kept; none when
  nothing closes; not rotated locally or on the target; restorable like any set.
- **Demo.** After 1 August, `backups/year-end/` holds the 2026/2027 set; after a reopen and correction, a second set
  appears next to it.

## Phase 4 — PDF documents

### Task 21: Renderer, print service, and the first two documents
- **Depends on** Task 5.
- **Changes:**
  - Pin QuestPDF exactly in `Directory.Packages.props`, referenced from Infrastructure only.
  - `QuestPdfReportRenderer : IReportRenderer` (`src/Pencil2.Infrastructure/Reporting`): letterhead from school
    identity (the fields `PrintPreviewService.BuildReportData` already fills), footer, A4 portrait and landscape,
    right to left, embedded fonts; `ReportValidation.MissingFields` fails closed.
  - A real `IPrintService` replaces `NotConfiguredPrintService` (`src/Pencil2.App/Services/AppHostFactory.cs`), and
    the renderer replaces `AddUnavailable<IReportRenderer>` (`src/Pencil2.App/Services/AppComposition.cs`).
    - Preview shows page images.
    - Print sends page images rendered at 300 DPI or more through WPF's `PrintDialog`.
    - PDF export writes the file.
    - Rendering runs inside `Task.Run` with cancellation; only dialogs touch the UI thread.
  - A print counts as successful once the job is handed to the spooler or the file is saved. A reprint is always
    possible; a paper jam can leave a document marked printed, which is accepted.
  - Documents: `class-list` and `attendance-certificate`.
- **Tests.** Each document renders with its required fields and fails on a missing one; letterhead fields appear in
  the extracted text (compared against a reference extracted the same way, per architecture doc section 3.7); print
  images are at least 300 DPI; a ViewModel test shows rendering is awaited off the UI thread.
- **Demo.** The secretary previews, prints, and saves a class list as PDF.

### Task 22: Student documents
- **Depends on** Tasks 11 and 21.
- **Changes.** Data builders in Application for `semester-report`, `transcript`, and `absence-notice`, reusing the
  existing calculation services (no recomputation in the report layer). A semester report for a term that is not
  closed carries a visible "provisional" mark.
- **Tests.** Data builders against golden inputs; the provisional mark; one text snapshot per document.
- **Demo.** The principal prints semester reports for a closed term.

### Task 23: Correspondence document
- **Depends on** Task 21.
- **Changes.** `correspondence-out` from `CorrespondenceService` data; `MarkPrintedAsync` runs after the print counts
  as successful (Task 21), and marking never blocks a reprint.
- **Tests.** Required fields; printed state set only after success; a reprint of a printed letter works.
- **Demo.** An outgoing letter prints with the letterhead.

### Task 24: Exam and timetable documents
- **Blocked** until `ITimetableQuery` and `IExamScheduleService` have adapters; both are registered as
  `UnavailablePort` in `AppComposition` today. When they exist: `exam-invitation`, `exam-attendance-sheet`,
  `timetable-teacher`, and `timetable-class`, with the same tests as Task 21.

## Phase 5 — Close-out

### Task 25: Documentation
- **Changes.** `status.md` (including the release notes); every D-SA line in `decisions.md`; `threat-model.md` gains
  two sentences (anyone on the same Windows account can open the database outside the app, whatever their in-app
  role; an external drive holding backup sets is part of the sensitive set from T6, and the printed recovery key is
  stored apart from it); refresh section 6.2 of `dotnet-desktop-architecture-revised.md`.
- **Demo.** The docs match the code.

## Order and dependencies

- Phase 0: Tasks 1–4, with Task 5 started on day one.
- Migrations, strictly in order: Task 6 (`0013`) → Task 10 (`0014`) → Task 14 (`0015`).
- Calendar: 6 → 7 → 8 → 9; 6 → 10; 7 and 10 → 11; 9 and 10 → 12; 10 → 13.
- Permissions: 7 and 14 → 15; 8 → 16 → 17 (17 also waits for the owner).
- Backups: 18 → 19; 9 and 18 → 20.
- Documents: 5 → 21 → 23; 11 and 21 → 22; 24 waits for its ports.
- Task 25 is last. Work that edits the same files (Tasks 7, 8, 11, and 15 on the grade and absence services) runs in
  that order, not in parallel.

## Inputs still needed

| Input | From | Blocks | Default until answered |
| :--- | :--- | :--- | :--- |
| Default year in August (D-SA1) | Owner | Nothing | The session moves to the preparing year once the previous one closes |
| One PPR per account (D-SA5) | Owner | Nothing | One PPR links to at most one account |
| Sensitive-category map (D-SA7) | Owner | Task 17 | Today's access (Task 16) |
| Monthly absence lock rule (D-SA4) | Owner | Nothing | Any day of the month in a closed term locks the month |
| Visual sign-off of the Arabic PDF spike | Owner | Completion of Task 5, then Tasks 21–24 | — |
| Retention periods for former students and year-end sets | Legal adviser | Any deletion of that data (not in this plan) | Keep; review by 1 August 2027 |
| Adapters for `ITimetableQuery` and `IExamScheduleService` | Other work | Task 24 | — |

## Out of scope (tracked for a later pass)

- Replacing `SQLitePCLRaw.bundle_e_sqlcipher` 2.1.11 (deprecated from SQLitePCLRaw 3.0): choose Zetetic's packages or
  SQLite3 Multiple Ciphers. An owner decision, then its own plan.
- Sign-out and switch-user with a per-session shell (architecture doc section 1.3).
- Moving in-memory paging into the database in `TeacherService`, `StaffAttendanceService`, and
  `EfCompensationRepository`.

## Follow-ups

- Optional: audit reads of the health and social tabs, and review whether IT roles (admin, developer) need them.
- Optional: an audit-only period before Tasks 15 and 17 enforce, logging the writes and reads they would refuse.
- Optional: replace Task 4's source scan with a Roslyn analyzer.
- Task 8: id-only writes that cannot resolve a school year stay on direct capability checks until the Task 9 backstop:
  `CorrespondenceService.MarkPrintedAsync`, `CompensationService.SetDoneAsync`, `StaffAttendanceService.DeleteAsync`, and
  `StudentCommandService.UpdateStatusBulkAsync`. Consider repository lookups or backstop coverage for them.

(Add items found during implementation here.)
