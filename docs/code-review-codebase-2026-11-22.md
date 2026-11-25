# Code-review — codebase (Pencil2 WPF app)

**Date:** 2026-11-22 · **Scope:** whole solution — `dotnet/Pencil2.sln` (src: `Pencil2.Domain`, `Pencil2.Application`, `Pencil2.Infrastructure`, `Pencil2.App`, `Pencil2.UI`; tests: `Pencil2.Domain.Tests`, `Pencil2.Application.Tests`, `Pencil2.Infrastructure.Tests`, `Pencil2.App.Tests`). Method: 5 subagents reviewing Domain, Application, Infrastructure, App+UI and Tests/docs per `.scratch/code-review-quality/agent-prompt.md`; the previous review (`docs/code-review-fetchers.md`) was re-checked: the fetchers hotspots are partially fixed (`EfStudentRepository.GetByStatusAsync` — SQL GroupBy, M36) or still present (absence stats path, `MapCanonicalKeys` duplication); the fetchers async-absences finding (F3) is fixed and not repeated.

## Context

- **Commit:** `04e52747` (HEAD of the working tree; 2026-11-09). Working tree contains other people's uncommitted changes (many modified files) — left untouched.
- **Build:** `dotnet build dotnet/Pencil2.sln -warnaserror` → success, **0 warnings, 0 errors**.
- **Tests:** `dotnet test dotnet/Pencil2.sln` → `Pencil2.Domain.Tests` 254/254 pass; `Pencil2.Application.Tests` 2122/2122 pass; `Pencil2.Infrastructure.Tests` 1179/1179 pass; `Pencil2.App.Tests` 1547/1548 pass — **1 failure**: `StudentsListViewModelTests.ViewButtonOpensFullProfileInsideRoster` (asserts a button with predicate over a button collection; the file is among the tree's modified files — other people's changes, not something this review introduced).

## Summary

- The solution is in a good state after the earlier review-fixes wave: the MVVM foundation, unit-of-work boundaries, authorization architecture and migration conventions are in place, the build is warning-free, and the suite is green except the one failure in another person's uncommitted changes.
- This review ran **5 subagents** (Domain, Application, Infrastructure, App+UI, Tests/docs). It found **14 medium** findings — the head is in the absence-statistics path (three confirmed medium performance hotspots, plus the duplicate `MapCanonicalKeys` contract) and four medium doc-drift records in `decisions.md`/`status.md` describing features that are absent — and **25 low/possible** findings, chiefly Arabic-only literals on App view-model strings (~15), duplicated Domain/Infrastructure literals, dead Domain/Application members, one migration without the `_NNNN` segment, and a possible UI-thread deadlock in the timetable teacher editor. No high findings; nothing indicates a confirmed data-loss, security or hardening gap in scope.

## Findings

| ID | Severity | Confidence | Category | Location | One-line description |
|----|----------|-----------|----------|----------|----------------------|
| F01 | Medium | confirmed | quality | `dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs:723–738` | `GetMovementStatsAsync` selects one row per movement and counts the 4 enum buckets in memory |
| F02 | Medium | confirmed | quality | `dotnet/src/Pencil2.Infrastructure/Repositories/EfAbsenceRepository.cs:94–104` | `GetBySectionAsync` loads every student in the year+cycle and every absence row, then filters in memory (no FK between `absences` and `students`) |
| F03 | Medium | confirmed | quality | `dotnet/src/Pencil2.Infrastructure/Repositories/EfAbsenceRepository.cs:359–400` | `GetStatsAsync` materializes all absences + students and aggregates (section distinct-count, month sums, top-10) in memory |
| F04 | Medium | confirmed | quality | `dotnet/src/Pencil2.Infrastructure/Repositories/EfAbsenceRepository.cs:402+` | `GetSummaryByStudentAsync` repeats the full-fetch + in-memory aggregation pattern |
| F05 | Medium | confirmed | repetition | `XlsxReader.cs:163, XlsReader.cs:143, CsvReader.cs:204` | `MapCanonicalKeys` duplicated verbatim across 3 readers (+ duplicated metadata/section/level fallback blocks) |
| F06 | Medium | confirmed | quality | `dotnet/src/Pencil2.Infrastructure/Repositories/EfAssignmentReviewRepository.cs:78–92` | `AddSuggestionsAsync` runs one `AnyAsync` existence check + one `Add` per suggestion (2N round trips) |
| F07 | Low | confirmed | practice | `dotnet/src/Pencil2.Infrastructure/Migrations/20261021214653_SoftDeleteUniqueIndexes.cs` | Migration lacks the `_NNNN` sequence segment required by ground rule 7 (`yyyyMMddHHmmss_NNNN_PascalName`) |
| F08 | Low | possible | practice | `dotnet/src/Pencil2.Infrastructure/Repositories/SectionLevelProvider.cs:26–30` | Tracked read in `GetLevelsAsync`; no `AsNoTracking()` (result feeds a pure mapper) |
| F09 | Low | likely | quality | `dotnet/src/Pencil2.Application/Teachers/TeacherProfileData.cs:196` | Raw `ex.Message` (BusinessRuleException) flows into user-facing `TeacherProfileSaveResult.ErrorMessage`; the D-RF28 regex misses this `new(...)` shape (safe by D-EH1 contract today) |
| F10 | Low | likely | practice | `dotnet/src/Pencil2.Application/Profile/OrientationService.cs:1069` | `StageTransitionRequest.Actor` is dead: no reader of `.Actor` anywhere in `dotnet/src` (pre-D-HP9 remnant) |
| F11 | Medium | likely | practice | `dotnet/src/Pencil2.Application/Auth/AcademicWriteGuard.cs:29–32` | `TERM_CLOSED`/`PERIOD_UNKNOWN` constants exist but no rule returns them (Tasks 10–13 pending) |
| F12 | Low | likely | repetition | `dotnet/src/Pencil2.Application/Absences/AbsenceService.cs:763–768` + `dotnet/src/Pencil2.Application/Absences/CorrespondenceService.cs:141–145` | Identical private `RequireWriteCycle()` ×2 with different capabilities (`AbsencesWrite`, `CorrespondenceWrite`) |
| F13 | Low | possible | practice | `OrientationService.cs:548,1048`, `Teachers/TeacherService.cs:370`, `Teachers/TeacherProfileData.cs:159,177` | `"INVALID_RECORD"` literal ×4 |
| F14 | Low | likely | practice | `dotnet/src/Pencil2.Application/Auth/AcademicWriteGuard.cs:522–526` | `EnsureWritableAsync` accepts `CancellationToken ct` but never uses it (caller: `TimetableSaveService.cs:119` passes it) |
| F15 | Low | likely | practice | `dotnet/src/Pencil2.Application/ImportCenter/GradesValidator.cs:220–235`, `dotnet/src/Pencil2.Application/ImportCenter/Absences/AbsencesValidator.cs:208–233` | Dead per-row guard blocks in production: validators get `_guard = null` (`AppComposition.cs:215–218` registers them without a guard); the pipeline-level guard covers closed-year blocks |
| F16 | Medium | moderate | practice | `dotnet/src/Pencil2.Application/Staff/TeacherPerformanceService.cs:1037–1046` | Legacy parity: caller-supplied `cycleCode` overrides the actor's (documented deviation; reads only — no fix) |
| F17 | Medium | confirmed | repetition | `Domain/Absences/AbsenceType.cs:15` + `Domain/Grading/GradeValues.cs:16` + `Application/ImportCenter/Absences/AbsencesCommitter.cs:243` + `AbsencesValidator.cs:567` | `"justified"` duplicated (2 consts + 2 literals) |
| F18 | Low | confirmed | repetition | `Domain/Grading/StageRuleEntities.cs:24`, `Domain/Students/Student.cs:28`, `Domain/Lookups/LookupRules.cs:17`, `App/StudentProfile/Views/ProfileConverters.cs:68`, `App/Students/StudentsStatusViewModel.cs:111`, `Infrastructure/Data/SchoolYearEntityConfiguration.cs:44` | `"active"` serves different vocabularies; raw-literal defaults exist (`LookupRules.cs:17`, `SchoolYearEntityConfiguration.cs:44` state) |
| F19 | Low | confirmed | practice | `Domain/Profile/OrientationErrors.cs:112` | `OrientationErrors.IsShared` — dead: zero references in src+tests |
| F20 | Low | confirmed | practice | `Domain/Profile/OrientationErrors.cs:114` | `OrientationErrors.IsPageOnly` — dead: zero references |
| F21 | Low | confirmed | practice | `Domain/Absences/AbsenceRanges.cs:83` | `AbsenceRanges.GroupByMonth` — no production callers (test refs only: `AbsenceDomainTests.cs:278,288`) |
| F22 | Low | confirmed | practice | `Domain/Calendar/SchoolYearCalendar.cs:96` | `SchoolYearCalendar.GetPreviousYear` — no production callers |
| F23 | Low | confirmed | practice | `Domain/Identity/IdentityRecords.cs:16` | `UserAccount.Role` defaults to raw `"viewer"` — no const in Domain |
| F24 | Low | confirmed | practice | `Domain/Students/Student.cs:106` + `Application/Students/StudentCommands.cs:141,199` | `"new"` RegistrationType literal ×3 |
| F25 | Low | possible | practice | `Domain/Absences/AbsenceRanges.cs:6,43` vs `Domain/Absences/AbsenceMonth.cs:16` | Dual month shapes: `ExpandedAbsenceDay.MonthKey` is `YYYY-MM` while `AbsenceMonth` accepts `1`–`12` + `YYYY-MM` — intentional per Electron port parity |
| F26 | Low | confirmed | localization | `App/Absences/AbsencesViewModel.cs:57,101,133,151` | Arabic literals on `StatusMessage`/`Reason` — bypasses `ILocalizer` (French satellite exists); violates ground rule 10 |
| F27 | Low | confirmed | localization | `App/Absences/DailyAbsencesViewModel.cs:148–149,424–425,479–480,536–537,755,858,1135` + `DailyAbsencesViewModel.Correction.cs:76–78,130–132,239,281–292,307,314` | ~20 Arabic literals on daily-absences `StatusMessage`/`Notice`/confirm texts/audit strings |
| F28 | Low | confirmed | localization | `App/Absences/CorrespondenceViewModel.cs:55,99` | 2 Arabic literals on correspondence VM |
| F29 | Low | confirmed | localization | `App/UnresolvedWorklist/UnresolvedWorklistViewModel.cs:122,150,178,197` | 4 Arabic literals on the worklist VM |
| F30 | Low | confirmed | localization | `App/Dashboard/StudentDashboardQuery.cs:18–25,121–127,366,377–408` | Arabic risk/milestone labels, gender value ("ذكر"), month names |
| F31 | Low | confirmed | repetition | `App/Absences/DailyAbsencesViewModel.cs:423–455,478–507,535–566,586–603` | Dirty-confirm setters (`SelectedLevel`/`SelectedSection`/`Date`) triplicated; shared helper pattern |
| F32 | Low | confirmed | localization | `App/ImportCenter/AbsenceBatchItem.cs:116` + Strings | `AbsenceBatchStatus.Skipped` → hardcoded `"تم التجاهل"`; `Import_Batch_Status_Skipped` is missing from `Strings.resx`/`Strings.fr.resx` (key declared at :105, zero matches in Resources) |
| F33 | Low | possible | practice | `App/Timetable/TimetableTeacherEditViewModel.cs:490` | `ConfirmAsync(...).GetAwaiter().GetResult()` on the UI thread; deadlock if `IMessageService` returns an async dialog (safe today: completed-task fast path) |
| F34 | Medium | confirmed | doc drift | `docs/dotnet-migration/decisions.md` D-SA3 + `school-architecture-plan.md:97,466–484` | `school_terms` table + `0014_SchoolTerms` migration absent (grep: 0 matches; only plan + `agent-reports/task10-term-calendar-blueprint.md` exist) — "done" reads as "planned" |
| F35 | Medium | confirmed | doc drift | `decisions.md` D-SA5 + plan `:366–367` | `users.teacher_ppr` / `0015_UserTeacherLink` / `UserAdminService.SetTeacherLinkAsync` absent (grep: 0) |
| F36 | Medium | confirmed | doc drift | `decisions.md` D-SA6 + plan `:131–135` | `GradesWriteAll`/`AbsencesWriteAll` + teaching-scope rule absent from `Capability`/`RoleCapabilities` (grep: 0) |
| F37 | Medium | confirmed | doc drift | `decisions.md` D-SA7 + D-SP6 + `Capability.cs:49` | Profile-category caps absent; Tasks 16/17 not marked not-landed anywhere |
| F38 | Low | confirmed | doc drift | `docs/dotnet-migration/status.md:282` | Stale claim: "A full Application run still reports the pre-existing `GoldenManifestTests` `risk.json` hash mismatch" — `risk.json` is referenced only by `golden/riskParityTests.cs:11,48` |
| F39 | Medium | likely | practice | (mirrors F34–F37) | Missing tests mirror the missing features (F34–F37); every existing migration/auth/architecture test is present and green |

Cross-layer note (not repeated as a finding — pre-existing): `dotnet/src/Pencil2.App/Dashboard/StudentDashboardQuery.cs:24` loads the full year roster for counts — previous review F1, still present.

## Repetition clusters

- **C1 — `"justified"` (F17).** Sites: `AbsenceTypeText.Justified` (`AbsenceType.cs:15`), `GradeValues.JustifiedAbsence` (`GradeValues.cs:16`), `AbsencesCommitter.cs:243`, `AbsencesValidator.cs:567`. Copies differ on purpose (different columns: `absences.absence_type` vs `grades.absence`); single version should live in `AbsenceTypeText.Justified`.
- **C2 — `"active"` (F18).** Sites: `RuleSetStatuses.Active` (`StageRuleEntities.cs:24`), `StudentStatusCodes.Active` (`Student.cs:28`), raw defaults `LookupRules.cs:17`, `ProfileConverters.cs:68`, `StudentsStatusViewModel.cs:111`, `SchoolYearEntityConfiguration.cs:44`. Two meanings (rule-set vs student status); raw literals should route to `RuleSetStatuses.Active`.
- **C3 — private `RequireWriteCycle()` (F12).** Two identical 4-line bodies with different capabilities (`AbsenceService.cs:763–768`, `CorrespondenceService.cs:141–145`).
- **C4 — `"INVALID_RECORD"` (F13).** 4 sites: `OrientationService.cs:548,1048`, `Teachers/TeacherService.cs:370`, `Teachers/TeacherProfileData.cs:159,177`.
- **C5 — Arabic VM confirm/status literals (F26–F33).** ~20 sites across `AbsencesViewModel.cs`, `DailyAbsencesViewModel.cs` + `.Correction`, `CorrespondenceViewModel.cs`, `UnresolvedWorklistViewModel.cs`, `StudentDashboardQuery.cs`, `AbsenceBatchItem.cs:116`.

## Refactoring plan

Ordered so each step is safe on its own; **five marked Do first**:

1. **Do first — Absence stats SQL pushdown (F01, F02, F03, F06).** Problem: three medium perf hotspots + one per-row loop in the absence statistics path. Sketch: `EfAbsenceRepository.GetBySectionAsync` — SQL `Where` on section + preloaded student IDs; `GetStatsAsync`/`GetSummaryByStudentAsync` — push SUM-by-section/month into SQL `GroupBy`, keep `Distinct(StudentCode)` per section via join; `EfStudentRepository.GetMovementStatsAsync` (:723–738) — SQL `GroupBy(m => m.MovementType)` with count. Files: `EfAbsenceRepository.cs` (:94–185), `EfStudentRepository.cs` (:723–738); `EfAssignmentReviewRepository.cs:78–92`. Tests: extend `EfAbsenceRepositoryTests` / `EfStudentRepositoryTests` (Repositories tests) with count assertions; verify on real SQLCipher data. Effort: M.
2. **Do first — Doc drift: mark D-SA3/D-SA5/D-SA6/D-SA7 not-landed (F34–F37) and fix status.md:282 (F38).** Files: `decisions.md`, `status.md`. Breakage: none (docs). Effort: S.
3. **Do first — Localization pass on App VMs (F26–F33).** Add ~12 keys to `Strings.resx` + `Strings.fr.resx`; inject `ILocalizer` into `AbsencesViewModel`, `DailyAbsencesViewModel(.Correction)`, `CorrespondenceViewModel`, `UnresolvedWorklistViewModel`, `StudentDashboardQuery`, `AbsenceBatchItem` (F32 — add `Import_Batch_Status_Skipped` key). Effort: M.
4. **Do first — Extract Massar reader mapping (F05).** New `Infrastructure/ImportCenter/Readers/MassarRowMapper.cs` (static `BindRow(sheetName, binding, metadata, values)` incl. `MapCanonicalKeys` + metadata/section/level fallback + binding loop); call sites `XlsxReader.cs:154`, `XlsReader.cs:134`, `CsvReader.cs:88`. Breakage: none (readers' tests unchanged). Effort: S.
5. **Do first — Dead member/literal cleanup (F07, F08, F10, F11, F12, F13, F14, F15, F17, F18).** Delete `OrientationErrors.IsShared`/`IsPageOnly` (:112,:114), `AbsenceRanges.GroupByMonth` (:83), `SchoolYearCalendar.GetPreviousYear` (:96); `UserAccount.Role` literal → const (`IdentityRecords.cs:16`); `"new"` literals → `Student.RegistrationTypeNew` const (`Student.cs:106`, `StudentCommands.cs:141,199`); delete dead `RequireWriteCycle` bodies (F12); unify `"justified"` on `AbsenceTypeText.Justified` (F17); route `LookupRules.cs:17` + App literals to `RuleSetStatuses.Active` (F18); `INVALID_RECORD` → const (F13); `EnsureWritableAsync` uses ct (F14); remove dead per-row validator guards (F15); add `TERM_CLOSED`/`PERIOD_UNKNOWN` rules (F11) — do this when Tasks 10/11 land, not now. Breakage: none (all zero-caller or equal-value). Effort: S per sub-step.
6. `EfAssignmentReviewRepository.AddSuggestionsAsync` batching (F06). Sketch: `HashSet<(TeacherId,SchoolYear,CycleCode,LevelCode,Section,SubjectCode)>` from one query, skip existing, `AddRange`, one save. Effort: S.
7. TimetableTeacherEditViewModel async confirm (F33). Make `Delete()` async (`await ConfirmAsync(...).GetAwaiter().GetResult()` → `await ConfirmAsync(...)`), preserve close semantics; add `IsCompleted` fast path if desired. Effort: M.
8. TeacherPerformanceService cycle parity review (F16). Decide: relax `ResolveScopeAsync` to actor-only, or document the legacy deviation (D-SA11) — owner decision. Effort: S.
9. Close the D-RF28 scan gap (F09): extend `NoRawExceptionMessagesInUserFacingRecords` (App.Tests) to catch `new XxxResult(...)` shapes with `ex.Message` on inferred types (tighten the regex to any `new(` … `)` ending in `Result`/`SaveResult`), or replace the `ex.Message` in `TeacherProfileData.cs:196` with a fixed Arabic string. Effort: S.
10. Migration naming exception (F07). Rename to `20261021214653_NNNN_SoftDeleteUniqueIndexes` only if it is today's first migration (else record the exception). Effort: S.
11. Tests for the doc-drift fixes (F34–F38): nothing to test (doc-only); F39's coverage gap fills as F34–F37 features land (Effort: M).

## Good as is

- Centralized MVVM foundation: `PageViewModel` + `GuardedCommand` everywhere in `src/Pencil2.App`; architecture scans green (`MvvmArchitectureTests`, `ApplicationAuthorizationArchitectureTests`, `BulkWriteAllowlistTests`, source scans ban new hand-written `ICommand`/`async void`); D-HP11/13/14 conventions documented.
- Unit-of-work + lease pattern: all repositories lease via `DbContextLease`; `IUnitOfWork` (D-HP7) boundary enforced; `ClosedYearBackstop` active (D-SA2).
- Migration conventions: pattern-compliant, `IAudited` new entities, per-migration upgrade tests (0013, 0015, 0016–0020 verified).
- Sensitive-field surface clean: student list/search/dashboard DTOs and CSV export columns carry no health/social/guardian tab fields (verified: D-HP16 task-16 work stands; no `ProfileHealthRead`/`ProfileSocialRead`/`ProfileGuardianRead`/`ProfileGuidanceRead` usages anywhere).
- Authorization: every traced write calls `AccessPolicy.Require` with a specific capability; capability codes stable upper-case strings; source scans pass.
- Domain: small, pure, no layering violations; nothing smells.
- Tests: behavior-level (no underscore names), golden parity + production-container host with `ValidateScopes`, broad coverage of risky code (architecture tests, migration upgrade tests, authorization theories).

## Not verified

- UI in both light and dark themes (F26–F33 are display strings; theme switching not tested here).
- Printing paths (previous review noted).
- Real-database behavior of the SQL pushdowns (F01–F04, F06) — verified by reading; verify with migration/upgrade tests and a real SQLCipher run.
- F09 user-facing error strings on real BusinessRuleException save failures (`TeacherProfileData.cs:196`).
- The App.Tests failure attribution (other people's uncommitted changes: `StudentsListViewModelTests.cs` + `Students` VMs/XAML are modified in the tree) — untested that it passes once they settle.
- F33's UI-thread deadlock — unverified in a real dialog host; safe today because `WpfMessageService` returns a completed task on the sync path.
- The suggested French translations for F26–F32 (translator-quality not checked).
