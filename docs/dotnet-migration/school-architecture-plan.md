# Pencil2 .NET — School Architecture Plan

Status: APPROVED FOR IMPLEMENTATION (2026-10-28). Owner decisions approved by the owner, CHEKAOUMI. Tasks marked
**Blocked** wait for the input they name; everything else can start once Task 1 is green.

Sources (read before starting):
- `dotnet-desktop-architecture-revised.md` at the repository root: section 3 (school concerns) and section 6
  (6.1 owner decisions 1–8, 6.2 gaps found in the code).
- `docs/dotnet-migration/hardening-plan.md` and `docs/dotnet-migration/review-fixes-plan.md`, whose conventions this
  plan follows.

Paths are relative to `dotnet/` unless they start with `docs/` or name the repository root. Decision IDs use the
prefix `D-SA`.

## Ground rules (every task)

1. **Precondition.** The working tree is committed on a clean branch, and `pwsh dotnet/build.ps1` is green. Task 1
   records the test count. On 2026-10-28 the branch `code-review-2026-10-19-fixes` had about 224 uncommitted changes
   that belong to other work: their owner commits or sets them aside first. Never commit, stash, or discard them
   yourself; stop and report instead.
2. **Test first.** Write the failing tests named in the task, confirm they fail for the stated reason, then implement.
3. **Done means:** `dotnet build dotnet/Pencil2.sln -warnaserror` passes with 0 warnings and
   `dotnet test dotnet/Pencil2.sln` passes. Use `--filter` while iterating and run the full suite once at the end.
4. **Analyzers are strict.** No underscores in test names (CA1707), braces on every `if` (IDE0011), no global
   suppressions.
5. **Behaviour changes are recorded.** Every behaviour change gets a `- D-SAn:` line in
   `docs/dotnet-migration/decisions.md`, in the style of the D-HP and D-RF entries. Keep
   `docs/dotnet-migration/status.md` accurate.
6. **Scope stays tight.** Do not refactor beyond the task. Note anything else under "Follow-ups" at the end of this
   file.
7. **Schema.** Every EF model change gets a new migration, numbered from `0013` in the existing
   `yyyyMMddHHmmss_NNNN_PascalName` pattern. Never regenerate `0001_Baseline`. Each migration gets an upgrade test from
   the previous migration, in the style of `tests/Pencil2.Infrastructure.Tests/Data/TimetableDataCycleMigrationTests`.
8. **Authorization.** Every new write method calls `AccessPolicy.Require` with a specific `Capability`
   (`src/Pencil2.Application/Auth/Capability.cs`). New capabilities are granted in `RoleCapabilities.BuildGrants` and
   covered by theories in `tests/Pencil2.Application.Tests/Auth/AccessPolicyTests.cs`. Admin and developer keep every
   capability through `RoleCapabilities.CapabilitiesFor`; add no bypass anywhere else. The cycle always comes from
   `IActorProvider` (`AccessPolicy.RequireCycle`), never from a parameter.
9. **Language.** User-facing text goes in `src/Pencil2.App/Resources/Strings.resx` (Arabic) and `Strings.fr.resx`.
   Error codes are stable upper-case strings; messages are Arabic.
10. **UI.** New pages are `PageViewModel`s with `GuardedCommand` (D-HP11), registered in
    `src/Pencil2.App/Navigation/PageRegistrations.cs` and in the page-role matrix (`RoleCapabilities` page lists /
    `PageAccess`). View roots are right to left; codes, dates, and school years are left to right.

## Decisions (defaults chosen; record each in decisions.md when its task lands)

- **D-SA1, school-year calendar (owner decision 1).**
  - New table `school_years`: `school_year` (PK, `2026/2027`), `start_date`, `end_date`, `reopened_by_user_id`,
    `reopened_at`, `reopen_reason`. Defaults: 1 September of the first calendar year to 31 July of the second.
  - Effective state, computed from the dates and the local date (`TimeProvider`): **Preparing** before `start_date`,
    **Active** from `start_date` through `end_date`, **Closed** from the day after `end_date`, unless reopened.
    A reopened year can be closed again, which clears the reopen fields.
  - Writes to Preparing and Active years are allowed; writes to a Closed year are refused with `YEAR_CLOSED`.
  - A year without a row uses the defaults derived from its name. `AppSession.ComputeCurrentAcademicYear` keeps its
    1 September switch, so in August the default year is the one that just closed.
  - Capability `YearReopen`: granted to `principal` (admin and developer through `CapabilitiesFor`). Editing the
    dates uses `SchoolSettingsWrite`.
- **D-SA2, closed-year enforcement is structural.**
  - Application write paths check the year first, for an early, friendly error.
  - Infrastructure adds a SaveChanges backstop that refuses Added, Modified, and Deleted entries of any entity with a
    `SchoolYear` property whose year is Closed. Allowlist (explicit list, each with a reason): `school_years`,
    `audit_log`, the audit retention purge, and the restore path.
- **D-SA3, term calendar (owner decision 6).**
  - New table `school_terms`: `id`, `school_year`, `cycle_code`, `code`, `name_ar`, `name_fr`, `sort_order`,
    `start_date`, `end_date`, `council_date` (nullable), `state` (`open`, `closed`, `reopened`),
    `state_changed_by_user_id`, `state_changed_at`, `state_reason`, plus soft delete. Unique
    `(school_year, cycle_code, code)`, partial on `deleted_at IS NULL`.
  - `code` is the value stored in `GradeRecord.Semester`. Today NotesCC imports produce `"1"` and `"2"`
    (`NotesCcSemester.First`/`Second`), so a school that names its terms differently still uses those codes for
    imported grades.
  - Nothing is hard-coded: a year and cycle with no terms locks nothing. A grade whose `Semester` matches no term is
    not locked, and import previews add a `PERIOD_UNDEFINED` warning.
  - Calendar editing uses `SchoolSettingsWrite`. New capabilities `TermClose` and `TermReopen`: granted to
    `principal`.
- **D-SA4, term lock rules.**
  - Grades: a write or delete whose `Semester` matches a closed term is refused with `TERM_CLOSED`.
  - Dated absences (`Absence.AbsenceDate`, `AbsenceDay.AbsenceDate`, `ClassSessionStatus.SessionDate`): refused when
    the date is inside a closed term of the same year and cycle.
  - Monthly absence rows (no date, only the month): refused when any day of that month falls inside a closed term.
    This is the stricter default; the owner may relax it later.
  - Year-wide deletes and replacements (`AbsenceService.DeleteByYearAsync`, `ReplaceByYearAsync`, the students year
    clear) are refused while any term of that year and cycle is closed.
- **D-SA5, users linked to teachers (owner decision 2).** New column `users.teacher_ppr` (nullable). The link is the
  PPR, not a teacher id, because `teachers` rows are per school year (unique PPR plus year). Resolution: the active
  year's teacher row with that PPR, then its `teacher_teaching_assignments` rows that are `confirmed`, active, and in
  the active year and cycle. A `teacher` account with no PPR, or no teacher row in the active year, has no write
  scope.
- **D-SA6, own classes only.**
  - New capabilities `GradesWriteAll` (every role holding `GradesWrite` except `teacher`) and `AbsencesWriteAll`
    (every role holding `AbsencesWrite` except `teacher`).
  - Without `GradesWriteAll`, a grade write needs an assignment with the same section and the same subject code. An
    assignment with no subject code grants nothing.
  - Without `AbsencesWriteAll`, an absence write needs an assignment with the same section.
  - Refusals use `NOT_ASSIGNED`. Reads are unchanged.
- **D-SA7, sensitive profile categories (owner decision 3).**
  - Remove `Capability.ProfileWrite`. Add `ProfileHealthRead`/`Write`, `ProfileSocialRead`/`Write` (the `social` and
    `economic` tabs), `ProfileGuardianRead`/`Write` (the `followup` tab), and `ProfileGuidanceRead`/`Write`.
  - Starting map: health and social to `principal` and `social-specialist`; guidance to `principal` and
    `educational-specialist`; guardian to the roles in `RoleCapabilities.Correspond`.
  - `ProfileTabService.SaveRiskSnapshot` requires `ProfileSocialWrite` and gains the missing `RequireCycle`.
  - Behaviour change: roles that read and write these tabs today lose access. The owner confirms the map when
    reviewing the `AccessPolicyTests` diff, before merge.
- **D-SA8, external backups (owner decision 7).**
  - Settings keys `backupExternalFolder` and `backupExternalLastCopyUtc`, added to `AllowedSettingsKeys`.
  - Keep the newest 5 regular sets on the target. Remind `principal` and `admin` after 7 days without a copy.
  - Capability `BackupManage` (external copy, verify, folder choice): granted to `principal`.
  - Capability `BackupRestore`: no stored role; admin and developer only, through `CapabilitiesFor`. Restore replaces
    the live database, so it stays with the account that can also recover keys.
- **D-SA9, year-end archive (owner decision 4).** On the first startup after a year becomes Closed, take one encrypted
  backup set into `backups/year-end/`, named with the year, excluded from rotation, and included in external copies
  (never rotated there either). The set holds that year's audit rows together with all data, so it implements the
  yearly export from `questions.md` Q17 with existing, tested backup code. The 730-day live purge (D-RF9, D-RF30)
  stays. These sets hold personal data; no deletion is implemented until legal advice sets a retention period.
- **D-SA10, PDF library gate (owner decisions 5 and 8).** Adopt QuestPDF only after Task 17 passes and `legal.md`
  records the license basis. If either fails, stop and report; do not switch libraries without the owner.

## Phase 0 — Baseline and quick fixes

### Task 1: Record a green baseline
- **Objective.** Confirm the precondition, run `pwsh dotnet/build.ps1`, and record the test counts per project in
  `status.md`.
- **Demo.** The baseline is green and the counts are recorded.

### Task 2: Refuse a live database with a newer schema
- **Changes:**
  - Move `FindLatestKnownMigration` out of `EncryptedBackupService` into a shared Infrastructure helper (for example
    `Data/MigrationCatalog.LatestKnownMigrationId`) and use it from both places.
  - `StartupCoordinator.MigrateAsync` (`src/Pencil2.App/Startup/StartupCoordinator.cs`) reads
    `GetAppliedMigrationsAsync` first. If the newest applied id is newer than the build's, it throws
    `BusinessRuleException` with code `SCHEMA_NEWER_THAN_APP` before the backup and migrate steps.
- **Tests:**
  - App.Tests: a database whose `__EFMigrationsHistory` holds an id later than the build's is refused and left
    unchanged; the normal path still backs up and migrates (`PreMigrationBackupTests` stay green).
  - `EncryptedBackupServiceRestoreTests.RestoreRefusesABackupFromANewerSchema` stays green.
- **Demo.** Opening a database written by a newer build shows a clear message instead of running.

### Task 3: Single-instance guard per Windows user
- **Changes.** In `src/Pencil2.App/Services/SingleInstanceService.cs`, include the current user's SID in the mutex
  name (`Global\Pencil2_SingleInstance_v2_{SID}`), so a second Windows user on the same PC can run Pencil2 on their
  own data. Treat `UnauthorizedAccessException` from opening the mutex as "already running".
- **Tests** (`tests/Pencil2.App.Tests/Services/SingleInstanceServiceTests.cs`): two SIDs produce two names (inject the
  SID provider); the same SID refuses a second instance; the access-denied path returns false without throwing.
- **Demo.** Two Windows users on one PC each run Pencil2; one user cannot start it twice.

### Task 4: Authorization test per write method
- **Changes.** Extend `tests/Pencil2.Application.Tests/Architecture/ApplicationAuthorizationArchitectureTests.cs`:
  every public write method of an Application service (the name prefixes from hardening plan section A) must call
  `AccessPolicy.Require` or one of an explicit list of guard helpers (`RequireWriteCycle`, `BindRecords`, …) in its
  own body. Exceptions go in an allowlist with a reason.
- **Tests.** The scanner fails on a sample source with an unguarded write method in a class that guards its other
  methods, and passes on today's code (fix or allowlist what it finds).
- **Demo.** Adding an unguarded write method to a guarded service fails the build.

## Phase 1 — School calendar

### Task 5: School-year calendar data
- **Changes:**
  - Domain: a `SchoolYearCalendar` record and a pure `SchoolYearStateEvaluator` (D-SA1).
  - Infrastructure: entity, configuration, store, and migration `0013_SchoolYears`.
  - Application: an `ISchoolCalendar` port that returns an immutable snapshot (years now, terms in Task 7), loaded
    after sign-in and refreshed after every calendar edit and year switch, so checks stay in memory.
- **Tests:**
  - Domain: for 2026/2027, Preparing on 2026-08-31, Active on 2026-09-01 and 2027-07-31, Closed on 2027-08-01;
    reopened is writable; custom dates; a year with no row uses the defaults; an invalid year name is rejected.
  - Infrastructure: the upgrade test from `0012`; store round trip; snapshot refresh after an edit.
- **Demo.** The calendar for the active year loads with default dates.

### Task 6: Enforce closed years
- **Changes:**
  - Application: a `SchoolCalendarGuard.RequireWritable(schoolYear)` check at the top of the write paths of
    `StudentCommandService`, `AbsenceService`, `CorrespondenceService`, `GradeService`, `GradeImportUndoService`,
    `ProfileTabService`, `OrientationService`, `StageTransitionService`, `TeacherService`, and the staff services.
    `ImportPipeline` previews report `YEAR_CLOSED` as a blocking reject; commits refuse.
  - Infrastructure: the SaveChanges backstop from D-SA2, with its allowlist.
  - Application: `SchoolCalendarService.ReopenYearAsync(year, reason)` and `CloseYearAsync(year)` (`YearReopen`),
    both audited, with a reason required to reopen.
- **Tests:**
  - Per service, a write to a closed year is refused with `YEAR_CLOSED`, and reads still work.
  - The backstop refuses a direct repository write to a closed year.
  - A reflection test over the EF model: every entity with a `SchoolYear` property is covered by the backstop or
    named in the allowlist.
  - Reopen allows writes and writes an audit row; closing again refuses them.
- **Demo.** On 1 August the previous year becomes read-only; the principal reopens it with a reason and corrects a
  grade.

### Task 7: Term calendar data and rules
- **Changes:**
  - Domain: a `SchoolTerm` entity and pure validation: dates inside the year, no overlap, ordered by `sort_order` and
    dates, unique codes, no date change on a closed term.
  - Infrastructure: configuration, store, and migration `0014_SchoolTerms`; a query that says whether grades exist
    for a term code, used to refuse deleting such a term.
  - Application: `SchoolCalendarService` CRUD (`SchoolSettingsWrite`), `CloseTermAsync(id, reason?)` (`TermClose`),
    and `ReopenTermAsync(id, reason)` (`TermReopen`), all audited. The snapshot from Task 5 now includes terms.
- **Tests.** Domain rules one by one; capability matrix theories for `TermClose` and `TermReopen`; deleting a term
  with grades is refused; close and reopen write audit rows; the upgrade test from `0013`.
- **Demo.** A test creates two terms for 2026/2027, closes the first, and the snapshot reports it closed.

### Task 8: Term calendar screen
- **Changes.** New settings page `settings-calendar` (`SchoolCalendarViewModel` and view):
  - Year selector with the year's start and end dates and its state, plus reopen and close actions (`YearReopen`).
  - Terms per cycle: add, edit, reorder, delete; close and reopen with a reason dialog.
  - Hints: the `Semester` codes already used by grades in that year and cycle.
  - Page access: `principal` (admin and developer through `CapabilitiesFor`). Commands follow the capabilities, with
    the refusal reason as a tooltip.
- **Tests.** ViewModel tests with fakes: validation errors surface on the field; close asks for confirmation;
  commands are disabled without the capability; the page-role matrix test includes the new page.
- **Demo.** The principal enters next year's terms and closes the first term after the class council.

### Task 9: Enforce term locks
- **Changes:**
  - Domain: a pure `TermLockPolicy` over the snapshot (D-SA4), returning a reason.
  - Application: apply it in every `GradeService` write (`SaveAsync`, `SaveManyAsync`, `SaveManyWithResultsAsync`,
    and `DeleteAsync`, which loads the record's semester first), `GradeImportUndoService.UndoLatestAsync`, and every
    `AbsenceService` write (`ImportMonthlyAsync`, `RecordDailySaveAsync`, `SaveSessionStatusesAsync`, `SaveOneAsync`,
    `SaveBulkAsync`, `ReplaceByYearAsync`, `DeleteByIdAsync`, `DeleteByYearAsync`).
  - Imports: `GradesValidator` and `AbsencesValidator` reject locked rows with `TERM_CLOSED` in the preview, and
    `GradesValidator` adds `PERIOD_UNDEFINED` warnings.
  - UI: `GradesSheetsViewModel` makes a closed term's cells read-only with the reason; `DailyAbsencesViewModel`
    refuses dates in closed terms before saving.
- **Tests.** Each write path refuses a locked row and accepts an open one; a reopened term accepts writes; the monthly
  rule from D-SA4; previews report the codes; no terms means no locks.
- **Demo.** After the first term closes, its grades are read-only on the grade sheet and a NotesCC file for that term
  is rejected in the preview.

### Task 10: Year rollover
- **Changes.** `SchoolYearRolloverService.PrepareNextYearAsync(fromYear)` (`SchoolSettingsWrite`), started from the
  calendar screen. It creates the next `school_years` row with default dates, copies the term structure (codes,
  names, order; no dates; open), copies active sections, and copies confirmed, active teaching assignments as
  `review_required` so they go through the existing review queue. Rule sets keep using
  `StartupCoordinator.EnsureYearRulesAsync`. Students, grades, and absences are never copied (students arrive through
  the Massar import). Running it twice changes nothing.
- **Tests.** What is copied and what is not; idempotence; refused without the capability; the source year is not
  modified.
- **Demo.** In August the admin prepares 2027/2028 and sees its terms ready to receive dates.

## Phase 2 — Permissions

### Task 11: Link user accounts to teachers
- **Changes.** `UserAccount.TeacherPpr` and migration `0015_UserTeacherLink`; `UserAdminService.SetTeacherLinkAsync(
  userId, ppr)` (`UserAdmin`), which validates that the PPR exists in some year's `teachers`; a teacher picker in
  `UsersAdminViewModel`; `SessionUser` carries the PPR.
- **Tests.** Link, unlink, and an unknown PPR refused; the audit row records the change; the upgrade test from
  `0014`.
- **Demo.** The admin links a teacher account to its teacher record.

### Task 12: Teachers write only for their own classes
- **Depends on** Task 11.
- **Changes:**
  - `GradesWriteAll` and `AbsencesWriteAll` in `RoleCapabilities` (D-SA6).
  - A `TeachingScope` (sections, and section plus subject pairs) loaded with the session for linked users, refreshed
    on year and cycle switches through the activation hooks, and exposed through a new port (keep `ActorContext`
    unchanged).
  - A pure `TeachingScopePolicy` applied in every `GradeService` and `AbsenceService` write, in `GradesValidator` and
    `AbsencesValidator` (`NOT_ASSIGNED` rejects in the preview), and in the grade sheet and daily absences screens
    (other sections are read-only).
- **Tests.** Matrix theories (teacher lacks both `*All` capabilities, the other roles keep them); a teacher writes
  their own section and subject; another section or subject is refused; an unlinked teacher is refused; a
  `review_required` assignment grants nothing; principal and supervisor are unaffected; the import preview rejects
  unassigned rows.
- **Demo.** A teacher opens the grade sheet, edits their own class, and sees other classes read-only.

### Task 13: Sensitive profile categories
- **Blocked** for merge until the owner confirms the category map (D-SA7); implementation can proceed.
- **Changes:**
  - Remove `Capability.ProfileWrite` and add the eight category capabilities.
  - `ProfileTabService` (`src/Pencil2.Application/Profile/ProfileService.cs`): `GetAllTabs` omits tabs the actor
    cannot read; `SaveTab` requires the tab's write capability; `SaveRiskSnapshot` per D-SA7.
  - `StudentProfileViewModel` hides unreadable tabs and makes readable-only tabs read-only.
  - Guard tests: student list, search, and dashboard DTOs contain no sensitive fields; the `ReportCatalog` required
    fields and CSV export columns contain none either (today's only CSV export, teacher performance, has no student
    profile fields).
- **Tests.** Category theories in `AccessPolicyTests`; read and write refusal per tab; the risk snapshot cycle check;
  the guard tests above; an architecture assertion that `ProfileWrite` is gone.
- **Demo.** A supervisor opens a student profile and no longer sees the health tab; the social specialist does.

## Phase 3 — Backups and retention

### Task 14: External backup copy and verification
- **Changes.** An `ExternalBackupService` in `src/Pencil2.Infrastructure/Backup`, called through the lifecycle gate
  like `GatedBackupService`:
  - Create a fresh backup, copy the set (`.db`, manifest, `.keys.json`) to the target under `.partial` names, compare
    the copy's SHA-256 with the manifest, rename, then run `ValidateBackupAsync` on the copy.
  - Keep the newest 5 regular sets on the target; never rotate year-end sets.
  - Report a same-drive target (compare `Path.GetPathRoot` with the data directory's) as a warning, not an error.
  - `ValidateExternalAsync(path)` validates a copy without restoring it.
- **Tests.** Happy path; a hash mismatch leaves no renamed file; an interrupted copy leaves no final file and the
  `.partial` set is cleaned on the next run; a missing target gives a clear error; rotation on the target.
- **Demo.** A copy to a USB drive validates.

### Task 15: Backups screen, reminder, and restore
- **Depends on** Task 14.
- **Changes:**
  - New settings page `settings-backups` (`BackupsViewModel`): choose the target folder, show the last external copy
    date, "Back up to external drive", "Verify external backup", and lists of local and external sets.
  - Restore (`BackupRestore`): pick a set, confirm, call `RestoreBackupAsync`, then restart through `IAppRestart`.
  - Reminder: after sign-in, a `principal` or `admin` whose last external copy is older than 7 days (`TimeProvider`)
    sees a message with a button to the page.
  - At exit, if the configured target is present, copy the exit backup there too, inside the existing
    `ShutdownCoordinator.ExitBackupTimeout` bound.
- **Tests.** ViewModel tests with a fake service; the reminder at 6 and 8 days; no reminder for other roles; restore
  refused without `BackupRestore`; the exit copy is skipped when the drive is absent and never extends shutdown past
  the bound.
- **Demo.** The principal backs up to a USB drive; a week later the reminder appears; the admin restores a set.

### Task 16: Year-end archive
- **Depends on** Tasks 5 and 14.
- **Changes.** D-SA9: `BackupOptions` gains a year-end directory; `EncryptedBackupService.Rotate` skips it; startup
  creates the set once per closed year; Task 14 includes year-end sets in external copies. Update `questions.md` Q17
  to describe this.
- **Tests.** Created once per closed year; not rotated locally or on the target; restorable like any set.
- **Demo.** After 1 August, `backups/year-end/` holds the 2026/2027 set and the next external copy includes it.

## Phase 4 — PDF documents

### Task 17: Arabic PDF spike and license record (gate)
- **Changes:**
  - A throwaway console project under `dotnet/tools/PdfSpike` (not referenced by the app) that renders one A4 page
    with QuestPDF: an Arabic paragraph with joined letters and lam-alef, a student name with diacritics, a mixed string
    such as `القسم 3APIC-2`, the school year `2026/2027`, a grade `12,50`, a right-to-left table, and an embedded
    Arabic font under an open license (for example Noto Naskh Arabic or Amiri, with its license file). Synthetic data
    only.
  - `docs/dotnet-migration/legal.md`: record the owner (CHEKAOUMI), QuestPDF Community License version 3.0 (effective
    6 July 2026), the eligibility category claimed, and the date checked.
  - Record the spike result as a D-SA line, with the QuestPDF version tested.
- **Blocked** for completion until the owner signs off the rendered page visually.
- **Demo.** The owner reviews the PDF and confirms the Arabic is correct.

### Task 18: Renderer, print service, and the first two documents
- **Depends on** Task 17.
- **Changes:**
  - Pin QuestPDF exactly in `Directory.Packages.props`, referenced from Infrastructure only.
  - `QuestPdfReportRenderer : IReportRenderer` (`src/Pencil2.Infrastructure/Reporting`): letterhead from school
    identity (the fields `PrintPreviewService.BuildReportData` already fills), footer, A4 portrait and landscape,
    right to left, embedded fonts; `ReportValidation.MissingFields` fails closed.
  - A real `IPrintService` replaces `NotConfiguredPrintService` (`src/Pencil2.App/Services/AppHostFactory.cs`), and
    the renderer replaces `AddUnavailable<IReportRenderer>` (`src/Pencil2.App/Services/AppComposition.cs`). Preview
    and print use page images rendered by the library and printed through WPF's `PrintDialog`; PDF export writes the
    file. Rendering runs inside `Task.Run` with cancellation; only dialogs touch the UI thread.
  - Documents: `class-list` and `attendance-certificate`.
- **Tests.** Each document renders with its required fields and fails on a missing one; letterhead fields appear in
  the extracted text (compare against a reference extracted the same way, per architecture doc section 3.7); a
  ViewModel test shows rendering is awaited off the UI thread.
- **Demo.** The secretary previews, prints, and saves a class list as PDF.

### Task 19: Student documents
- **Depends on** Tasks 9 and 18.
- **Changes.** Data builders in Application for `semester-report`, `transcript`, and `absence-notice`, reusing the
  existing calculation services (no recomputation in the report layer). A semester report for a term that is not
  closed carries a visible "provisional" mark.
- **Tests.** Data builders against golden inputs; the provisional mark; one text snapshot per document.
- **Demo.** The principal prints semester reports for a closed term.

### Task 20: Correspondence document
- **Depends on** Task 18.
- **Changes.** `correspondence-out` from `CorrespondenceService` data; `MarkPrintedAsync` runs only after the print
  succeeds.
- **Tests.** Required fields; printed state set only after success.
- **Demo.** An outgoing letter prints with the letterhead.

### Task 21: Exam and timetable documents
- **Blocked** until `ITimetableQuery` and `IExamScheduleService` have adapters; both are registered as
  `UnavailablePort` in `AppComposition` today. When they exist: `exam-invitation`, `exam-attendance-sheet`,
  `timetable-teacher`, and `timetable-class`, with the same tests as Task 18.

## Phase 5 — Close-out

### Task 22: Documentation
- **Changes.** `status.md`; every D-SA line in `decisions.md`; `threat-model.md` gains two sentences (anyone on the same
  Windows account can open the database outside the app, whatever their in-app role; an external drive holding
  backup sets is part of the sensitive set from T6, and the printed recovery key is stored apart from it); refresh
  section 6.2 of `dotnet-desktop-architecture-revised.md`.
- **Demo.** The docs match the code.

## Order and dependencies

- Phase 0 first (Tasks 1–4).
- Tasks 5 → 6, 5 → 7 → 8 → 9, and 7 → 10.
- Task 11 → 12. Task 13 is independent.
- Task 14 → 15, and Tasks 5 and 14 → 16.
- Task 17 → 18 → 19 (also after 9), 18 → 20; Task 21 waits for its ports.
- Phases 2, 3, and 4 can run in parallel once their dependencies are met; Task 22 is last.

## Inputs still needed

| Input | From | Blocks |
| :--- | :--- | :--- |
| Confirm the sensitive-category map (D-SA7) | Owner | Merge of Task 13 |
| Keep or relax the monthly absence lock rule (D-SA4) | Owner | Nothing; the strict default applies until changed |
| Visual sign-off of the Arabic PDF spike | Owner | Completion of Task 17, then Tasks 18–21 |
| Retention periods for former students and year-end sets | Legal adviser | Any deletion of that data (not in this plan) |
| Adapters for `ITimetableQuery` and `IExamScheduleService` | Other work | Task 21 |

## Out of scope (tracked for a later pass)

- Replacing `SQLitePCLRaw.bundle_e_sqlcipher` 2.1.11 (deprecated from SQLitePCLRaw 3.0): choose Zetetic's packages or
  SQLite3 Multiple Ciphers. An owner decision, then its own plan.
- Sign-out and switch-user with a per-session shell (architecture doc section 1.3).
- Moving in-memory paging into the database in `TeacherService`, `StaffAttendanceService`, and
  `EfCompensationRepository`.

## Follow-ups

(Add items found during implementation here.)
