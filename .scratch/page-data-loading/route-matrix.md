# Phase 3 route matrix — page-data-loading (implementer 3 of 3)

Plan: `docs/page-data-loading-plan.md` (Phase 3). Scope owned here: `grades-sheets`,
`absence-analytics`, `student-profile-prototype`. Other routes are inventoried with
their first useful action; timings are cited only where NavPerf measured them.

## Acceptance criteria applied (plan)

| Criterion (plan) | How checked here |
|---|---|
| Return visit: first useful action ≤1s @2000 students (95%) | NavPerf warm numbers where measured; elsewhere static activation-path audit (no new timing run — another agent is benching the fresh published package) |
| First visit after login: target 2s per daily page, fresh process per route | Not re-measured in this slice; NavPerf cold numbers cited for profile |
| UI-thread stall <100ms (95% of repeat visits) | Static: which activation reads run inline on UI thread vs `Task.Run` |
| Correctness: same records/order/totals/permissions incl. previous years & next pages | Counting-fake unit tests added (see Verification); totals/pagination/edit-restore paths untouched |

## Evidence sources

- `.scratch/navperf/findings-pages.md`, `diagnosis.md`, `measurements.md` (NavPerf, 2000 students, Release/Debug).
- NavPerf `DefaultPages` (`dotnet/tools/NavPerf/Options.cs:198`) = 13 pages: index, students-list,
  students-register, students-status, students-movement, students-files, student-profile-prototype,
  settings-school, settings-imports, settings-users, settings-defaults, absence-daily, teachers-list.
  **`grades-sheets` and `absence-analytics` timing paths are unmeasured by NavPerf** — diagnosed
  statically + by record/query counts instead (plan §"أربعة أعداد": SQL commands, returned records,
  computed records, WPF containers).
- Static activation audit of every registered route (`PageRegistrations.All`, 44 entries).

## Route inventory (first useful action)

Evidence key: **M** = NavPerf-measured timing · **S** = static audit only · **U** = timing unmeasured.

| Route | First useful action | Activation path (static) | Evidence |
|---|---|---|---|
| index | Read first KPI / open its details | `ActivateAsync` off-thread (`Task.Run` pattern) | M: warm total 843ms, stall 32ms |
| students-list | First 25 correct rows; open a record | Roster queries in `Task.Run`; full-roster filter/sort in memory (Phase 2 owner) | M: warm total 958ms, stall 101ms |
| students-register | Edit the target student's fields | Light activation (year load) | M: warm 75ms / stall 50ms |
| students-movement | Read movement list | Light activation | M: warm 45ms / stall 34ms |
| school-file-request | Choose student/year, generate file | `ActivateAsync` loads year context | S/U |
| school-file-send | Choose student/year, send file | Same VM family as request | S/U |
| students-arrivals | Read arrival transfers | `ActivateAsync` (transfers VM shared with departures) | S/U |
| students-departures | Read departure transfers | Same transfers VM | S/U |
| students-status | Read status sheet totals/rows | Light activation | M: warm 59ms / stall 52ms |
| students-access-codes | Show/generate a student's code | No heavy activation found statically | S/U |
| students-files | Read/print student files grid | Light activation | M: warm 23ms / stall 17ms |
| student-profile-prototype | Open target student's identity + first tab (request path); pick student (picker path) | Request: profile query chain already off-thread (`ReadDetailsAsync` `Task.Run`+shared gate). **Was:** full picker roster read inline before the request load. **Fixed here** | M: parameterised warm 3606ms/stall 3594ms, cold 5712ms (pre-fix tree); sidebar-only path 37ms executeCall |
| absence-daily | Choose section, then enter a student's absence for a valid date | Section catalog then section+date roster; save paths already `Task.Run` (`DailyAbsencesViewModel`) | M: warm 2254ms / stall 2150ms (pre-existing measurement) |
| absence-students | Read monthly absence totals grid | `ActivateAsync` loads year totals | S/U |
| absence-weekly | Read weekly sheet rows | `ActivateAsync` loads weekly rows | S/U |
| absence-analytics | Read first indicator (total hours / ratio buckets), open top-absentee details | **Diagnosed, not changed (see below)** | **U** — not in NavPerf pages |
| absence-correspondence | Generate a letter for a student/section | `ActivateAsync` loads year context | S/U |
| grades-sheets | Choose section/subject/semester (filter options), then load a 20-row page and edit a grade | **Fixed here:** page names were resolved from the full year roster; section options from a full roster read. Both now targeted reads (see below) | **U** — not in NavPerf pages |
| periodic-grade-sheets | Choose section/period, open the sheet | `ActivateAsync` loads scope options + sheet | S/U |
| exam-paper-tracking | Choose class/exam, tick received papers | `ActivateAsync` loads exam/class options | S/U |
| grades-results | Choose scope, compute official results (complete totals mandatory) | Full-scope calculation by design; no paging shortcut allowed | S/U |
| grades-continuous-assessment-marks | Choose section/subject/semester, enter marks | `ActivateAsync` loads section roster + marks | S/U |
| class-council | Open a council for a section/period | `ActivateAsync` loads councils | S/U |
| students-orientation | Read orientation decisions list | `ActivateAsync` loads orientation rows | S/U |
| exams-schedule | Build/read exam schedule grid | `ActivateAsync`; gated on `IExamScheduleService` | S/U |
| exams-rooms | Assign/read exam rooms | `ActivateAsync`; gated on `IExamScheduleService` | S/U |
| exams-proctors | Assign/read proctors | `ActivateAsync` | S/U |
| teachers-list | Read first teacher rows | Fetch off-thread; view/settle dominates | M: warm total 1500ms, stall 739ms |
| inspectors | Read inspectors list | `ActivateAsync` | S/U |
| staff-attendance | Mark/read attendance for a date | `ActivateAsync` | S/U |
| compensation-tracking | Read compensation sessions | `ActivateAsync` | S/U |
| staff-daily-report | Read/generate daily report | `ActivateAsync` | S/U |
| staff-work-certificates | Generate a work certificate | `ActivateAsync` | S/U |
| staff-minutes | Read minutes list | `ActivateAsync` | S/U |
| tracking-teachers-performance | Read teacher performance table (full-year grade read by design) | `ActivateAsync` | S/U |
| timetable (+aliases timetable-teachers/students/rooms) | Open week grid for the chosen scope | `ActivateAsync` loads week data | S/U |
| timetable-redistribution | Choose scope, preview redistribution | `ActivateAsync` | S/U |
| reports-forms | Choose report, generate preview | `ActivateAsync`; gated on `IReportRenderer` | S/U |
| settings-school | Edit school identity (light-route comparison sample) | One identity read | M: warm 59ms / stall 50ms; activation ~2ms |
| settings-imports | Choose import kind/file | Long sync activation chain (other owner's route) | M: warm 2195ms / stall 2072ms |
| settings-users | Read users list | No page-data activation | M: warm 39ms / stall 35ms |
| settings-defaults | Coefficients tab selectable/correct | All-tab load (Phase 1 owner's route) | M: warm 6516ms / stall 6676ms |
| setup | Complete first-run wizard step | No heavy activation found statically | S/U |

Aliases `timetable-teachers|timetable-students|timetable-rooms` map to `timetable`
(same first useful action).

## Focus routes — diagnosis and fixes

### 1. grades-sheets — FIXED (two targeted reads replaced full-roster reads)

File: `dotnet/src/Pencil2.App/Grades/GradesViewModels.cs` (`GradesSheetsViewModel` only).

**Before**
- `LoadAsync`: after the paged grade read (20 rows), names for those ≤20 students were resolved by
  `students.ListByYearAsync(year, cycle)` — every student record of the year/cycle materialised
  (2000 records at scale) to name one page. Records returned before first editable row: **page 20 + roster 2000**.
- `RefreshFilterOptionsAsync`: section options fell back to the same full roster read
  (`ListByYearAsync`) just to collect distinct `Section` codes (**another 2000 records** per activation).

**After**
- `LoadAsync` resolves the distinct student codes on the page in one scoped `ListDisplayNamesAsync`
  query. The query returns only code and name for live, unarchived matches and retains the
  case-insensitive matching previously applied to the roster. Records returned are bounded by
  the requested students for ordinary unique Massar codes.
- `RefreshFilterOptionsAsync`: roster fallback replaced by
  `students.ListSectionLevelsAsync(year, cycle)` — the same live (non-archived) distinct section set
  as a server-side `DISTINCT` projection. Records returned: **distinct sections (≈10)**.

**Preserved:** official `Total`/`TotalPages` from the paged `ListAsync` unchanged; pagination
(`Page`/`GoToPageAsync`) unchanged; save path (`SaveManyAsync` atomic batch, write guard,
`LoadedScopeMatches` edit block) untouched; correction/teacher-correction partials untouched.

**Residual (documented, out of ownership):** `RefreshFilterOptionsAsync` still calls
`grades.ListByYearAsync(year)` — **every grade cell of the year/cycle** — solely to derive distinct
subjects/semesters not present in catalogs. Output-equivalent fix needs a distinct-values query in
Application/Infrastructure (`IGradeStore`), which is outside this slice's ownership
(App/Grades Grades Sheets only). Recommended follow-up: `ListFilterValuesAsync(year, cycle)`
returning distinct (section, subject, subjectCode, semester) projections, captured with
`EXPLAIN QUERY PLAN` before/after per plan. This read runs on every activation; it was not removed
because dropping it would silently drop data-only subjects/semesters from the filter options.

### 2. student-profile-prototype — FIXED (picker roster deferred off the direct-open path)

File: `dotnet/src/Pencil2.App/StudentProfile/StudentProfileViewModel.cs`.

**Before:** `ActivateAsync` always read the full year roster
(`StudentQueryService.ListByYearAsync` → 2000 `StudentDto`s) *before* loading a directly requested
student's profile — even though the picker is hidden while a profile is shown (`ShowPicker` false
when `HasProfile`/`IsBusy`). NavPerf measured the parameterised path at 3606ms warm / 5712ms cold
(pre-fix tree; note `LoadAsync`'s own reads are already off-thread via `ReadDetailsAsync`
`Task.Run` + `RunSharedAsync`, so the roster read was a remaining inline cost on the critical path).

**After:** roster loads only when the picker is the next user action —
(a) sidebar entry with no `StudentProfileRequest`, or
(b) direct request fails (`!HasProfile && ProfileError is null`) and the picker fallback is shown.
`ChangeStudentAsync` keeps its existing lazy behavior via the shared `LoadPickerStudentsAsync`
helper (loads only when empty). Records returned before the target profile: **0 roster records**
(request path), unchanged on picker path.

**Preserved:** direct-open semantics, missing-student picker message, tab save/conflict/restore
paths untouched.

### 3. absence-analytics — DIAGNOSED, NOT CHANGED (no safe VM-only reduction)

File: `dotnet/src/Pencil2.App/Absences/AbsenceAnalyticsViewModel.cs` (`RefreshAsync` → one
`AbsenceService.GetAnalyticsAsync` call; buckets computed from returned hours).

Why no change in this slice:
- The page's numbers are whole-year aggregates (official totals): stats + per-student hours +
  top absentees. There is no smaller correct subset to page to; the plan's Phase-3 row for
  analytics says "استخدام إجماليات من القاعدة حين تكفي" (database totals when they suffice) —
  totals must still cover every record.
- The expensive part lives in Infrastructure:
  `EfAbsenceRepository.LoadAnalyticsSnapshotAsync` projects **all** absence rows of the
  year/cycle plus **all** student rows, then aggregates in memory
  (`AggregateAnalytics`). A server-side `GROUP BY` aggregation would be the real fix, but
  Infrastructure/Application are outside this slice's ownership.
- The VM awaits inline on the UI thread (sync-under-async SQLite), so the snapshot read also
  blocks the UI thread. Offloading with `Task.Run` (like `DailyAbsencesViewModel` does) would
  remove the freeze but not the read volume; left as follow-up together with the repository
  aggregation so the two changes measure cleanly apart.
- Timing is **unmeasured**: `absence-analytics` is not in NavPerf `DefaultPages`.
  Recommended probe: add the page to a NavPerf run (200/2000 students) and record
  SQL commands = 2 snapshot reads, records returned = absences(year) + students(year),
  computed = same, WPF containers = top-absentee rows + 6 bands. No long benchmark was run
  here to avoid colliding with the parallel published-package bench.

## Verification

Commands run (2026-12-08, tree contains other implementers' in-flight WIP):

1. `dotnet build dotnet/src/Pencil2.App/Pencil2.App.csproj -c Release --no-dependencies`
   → **Build succeeded, 0 warnings, 0 errors.**
2. First test attempt was blocked by two pre-existing errors in other owners' in-flight files:
   `Pencil2DbContextFactory.cs` CS0246 (DbPerf interceptor WIP — since fixed by its owner;
   `dotnet build dotnet/src/Pencil2.Infrastructure/... -c Release` now succeeds, 0 errors) and
   `StudentsListPhase2AcceptanceTests.cs(271)` CS0535 (Phase 2 fake missing
   `UpdateStatusBulkAsync`). One stub line was added to that fake in their existing style
   (`throw new NotImplementedException()`) to unblock the assembly; flagging here for the
   Phase 2 owner — no production Students-list code was touched.
3. Focused run (after unblock):
   `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj -c Release --filter "FullyQualifiedName~GradesSheetsViewModelTests|FullyQualifiedName~GradesSheetsLookupTests|FullyQualifiedName~StudentProfileViewModelTests|FullyQualifiedName~GradeCorrectionUiTests|FullyQualifiedName~GradeTeacherCorrectionUiTests|FullyQualifiedName~GradesSheetsViewModelClosedYearTests|FullyQualifiedName~AbsenceAnalyticsSnapshotTests"`
   → **Passed: 78/78, 0 failed.**
4. Wider safety run:
   `dotnet test ... --no-build --filter "FullyQualifiedName~StudentProfile|FullyQualifiedName~AbsenceAnalytics|FullyQualifiedName~GradesSheets|FullyQualifiedName~GradeCorrection|FullyQualifiedName~PeriodicGradeSheets"`
   → **Passed: 200/200, 0 failed** (22s). Includes correction/restore UI suites and closed-year suites.
5. New tests added:
   - `GradesSheetsViewModelTests.LoadResolvesPageNamesByCodeWithoutLoadingWholeRoster`
     — asserts names (live shown, archived/missing empty, case-insensitive duplicate resolved),
     zero whole-roster calls and one request containing the distinct page codes.
   - `GradesSheetsViewModelTests.RefreshFilterOptionsUsesDistinctSectionLevelsWithoutRoster`
     — asserts sections {1A, 2A} (archived 3A excluded), `ListByYearCalls == 0`,
     `ListSectionLevelsCalls == 1`.
   - `StudentProfileViewModelTests.DirectRequestLoadsProfileWithoutLoadingPickerRoster`
     — asserts profile loads with `ListByYearCalls == 0`.
   - `StudentProfileViewModelTests.MissingStudentLoadsPickerRosterOnlyForFallback`
     — asserts picker roster loads exactly once on fallback; filtered picker contains the student.
4. No NavPerf/long benchmark run in this slice (parallel published-package bench by another
   agent). NavPerf reproduction command (plan): `dotnet run --project dotnet/tools/NavPerf/NavPerf.csproj -c Release -- --out <dir> --label baseline --students 2000 --iterations 2 --pages students-list,absence-daily,settings-defaults`
   — extend `--pages` with `grades-sheets,absence-analytics,student-profile-prototype` for
   before/after timing of this slice's routes.

## Acceptance checklist

- [x] grades-sheets: first-useful-action data reduced (20 page names from one scoped query;
      section options from distinct projection). Totals/pagination/save/correction semantics preserved.
- [x] student-profile: direct open no longer waits on the 2000-record picker roster; picker paths unchanged.
- [x] absence-analytics: diagnosed with exact read counts; no unsafe change made (whole-year totals preserved).
- [x] All 44 registered routes inventoried with first useful action; measured vs unmeasured stated.
- [x] Focused test execution — 78/78 focused + 200/200 wider safety run passed (commands above).
- [ ] Published-package first-visit timings for grades-sheets / absence-analytics — unmeasured
      paths noted; owned by the parallel Phase-0 bench.

### Integrated follow-up

The Grades Sheets and lookup tests passed 24/24 after batching names. An additional EF integration test verified one student SELECT, case-insensitive matching, and exclusion of archived and soft-deleted records.
