# Timetable rebuild — source audit

Date: 2026-11-02
Method: static source inspection by two read-only discovery agents, followed by
targeted source verification while writing the plan. No app/browser execution.
Line references are observations from this inspection and may move.

## Current repository evidence

Paths below are repository-relative.

| Source | Verified implication |
| --- | --- |
| `dotnet/src/Pencil2.App/Pencil2.App.csproj:3` | net10.0-windows WPF target with CommunityToolkit.Mvvm. |
| `dotnet/src/Pencil2.App/Timetable/TimetableViewModel.cs:21` | Read-only resource-key/query skeleton; no editable workspace. |
| `dotnet/src/Pencil2.App/Timetable/Views/TimetableView.xaml:24` | Current text-key/Load/read-only grid placeholder. |
| `dotnet/src/Pencil2.App/Services/AppComposition.cs:222` | ITimetableQuery registered unavailable; general report renderer also unavailable. |
| `dotnet/src/Pencil2.App/Navigation/PageRegistrations.cs:63` | Only timetable page registered among the requested timetable destinations. |
| `dotnet/src/Pencil2.App/Shell/SidebarMenu.cs:26` | Six timetable-related menu keys currently listed; requested UX needs two destinations and three internal tabs. |
| `dotnet/src/Pencil2.Domain/Teachers/TimetableDataRow.cs:11` | Current row has year, cycle, JSON and UpdatedAt, with no revision. |
| `dotnet/src/Pencil2.Infrastructure/Data/TimetableDataRowEntityConfiguration.cs:24` | Unique school-year/cycle destination. |
| `dotnet/src/Pencil2.Application/ImportCenter/ITimetableDataStore.cs:8` | Existing Get/Upsert/Delete persistence port. |
| `dotnet/src/Pencil2.Infrastructure/Repositories/EfTimetableDataStore.cs:36` | Whole-document upsert without expected-revision check. |
| `dotnet/src/Pencil2.Application/Data/IUnitOfWork.cs:9` | Existing transaction boundary; Infrastructure ambient scope joins repository writes. |
| `dotnet/src/Pencil2.Infrastructure/Data/EfUnitOfWork.cs:14` | Existing transaction implementation; nested work joins outer unit. |
| `docs/dotnet-migration/decisions.md:536` | D5/D6 require scoped, confirmed replacement and active-cycle import/read behavior. |
| `dotnet/src/Pencil2.Infrastructure/ImportCenter/Readers/FetReader.cs:38` | Existing .fet/.xml reader with supported companion workflows. |
| `dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTimetableCommitter.cs:486` | Version-3 writer metadata/document definition; lesson currently only subject/students/room/subjectCode. |
| `dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTimetableValidator.cs:318` | Position checks and teacher collision handling; not a complete class/room constraint engine. |
| `dotnet/src/Pencil2.Application/Timetable/TimetableSlots.cs:21` | Existing slot labels/merging helper. |
| `dotnet/src/Pencil2.Application/Timetable/TimetableMoveLogic.cs:25` | Consecutive range helper clamps at H4; it is not duration validation. |
| `dotnet/src/Pencil2.Infrastructure/Repositories/JsonStaffTimetableReader.cs:18` | Staff reader consumes teacher/day/period/slot JSON and canonical metadata. |
| `dotnet/src/Pencil2.App/Absences/DailyAbsencesViewModel.cs:1060` | Daily absence page also reads the existing ITimetableQuery seam. |
| `dotnet/src/Pencil2.Application/Grades/GradeStore.cs:78` | Existing grade store; no dedicated timetable redistribution operation. |
| `dotnet/src/Pencil2.Domain/Grading/StageRuleEntities.cs:92` | Grade records have section/subject/semester/teacher metadata; no explicit subgroup-membership field. |
| `dotnet/src/Pencil2.Application/Auth/Capability.cs:25` | Fixed write capabilities exist; timetable write capability must be added. |
| `dotnet/src/Pencil2.Application/Auth/RoleCapabilities.cs` | Current central role/page/capability matrix to extend consistently. |
| `dotnet/src/Pencil2.Application/Auth/PageAccess.cs:49` | Main timetable staff viewing and restricted redistribution defaults. |
| `dotnet/src/Pencil2.Application/Auth/AcademicWriteGuard.cs` | Year/term/cycle-aware academic write guard to reuse. |
| `dotnet/src/Pencil2.App/Common/Session/SessionContracts.cs:6` | Destination switch already participates in dirty-page handling. |
| `dotnet/src/Pencil2.App/Staff/CompensationPrintService.cs:34` | Existing dedicated WPF print-service pattern. |
| `.github/workflows/dotnet.yml` | Windows .NET 10 Release restore/build/test commands used by the plan. |

Existing tests worth extending:
- `dotnet/tests/Pencil2.App.Tests/Timetable/TimetableViewModelTests.cs`
- `dotnet/tests/Pencil2.Application.Tests/Timetable/TimetableSlotsTests.cs`
- `dotnet/tests/Pencil2.Application.Tests/Golden/timetableParityTests.cs`
- `dotnet/tests/Pencil2.Infrastructure.Tests/ImportCenter/FetTimetableCommitIntegrationTests.cs`
- `dotnet/tests/Pencil2.Infrastructure.Tests/Data/TimetableDataCycleMigrationTests.cs`

## Legacy parity inventory

Legacy root: `D:\Projects\gestionScholaire3`. This is source evidence,
not a runtime or deployment dependency of the rebuilt application.

| Feature | Legacy evidence | Rebuild treatment |
| --- | --- | --- |
| Three named tabs | `timetable.html:153` | Preserve names/order; use native WPF views. |
| Teacher editor, move, save/cancel, changes | `js/pages/timetable.js:2056`, `:2239`, `:3850` | Preserve with one validated draft. |
| Student level/class + split group cells | `js/pages/timetable-students.js:120`, `:348` | Preserve, render live draft. |
| Room occupancy and utilization | `js/pages/timetable-rooms.js:61`, `:207` | Preserve, count unique occupancy correctly. |
| Saved-only derived tabs | `js/pages/timetable.js:3885` | Approved improvement: live shared draft. |
| Redistribution filters/pagination/weekly assignments | `js/pages/timetable-redistribution.js:153`, `:287`, `:505` | Preserve with independent subgroups and final-state batch validation. |
| Optional grade teacher reassignment | `js/pages/timetable-redistribution.js:583`; `main/repos/grades.js:361` | Explicit opt-in, selected semesters, exact scope and one transaction. |
| Teachers_Timetable XML import | `js/pages/settings-imports.js:3763` | Reuse more capable current Import Center instead. |
| XML / CSV / JSON exports | `js/pages/timetable.js:3934`, `:3965`, `:4085` | Implement approved exports; no JSON replay. |
| Move occupancy/gap intent | `js/shared/timetable-move-logic.js:125`, `:173`, `:280` | Replace inconsistent callers with shared rules. |
| Year/cycle SQLite JSON storage | `main/repos/timetable.js:6`, `:27` | Same active-document scope; add safe write concurrency. |

## Confirmed defects and planned coverage

| Defect | Legacy evidence | Ticket |
| --- | --- | --- |
| Multi-select Clear only clears selection styling | `js/pages/timetable.js:579` | 06 |
| Redo is disabled/placeholder | `js/pages/timetable.js:602` | 04, 06 |
| Move can overwrite same teacher's other lesson | `js/pages/timetable.js:3406`, `:3137` | 02, 06 |
| Selected teacher changes but editor uses stale identity | `js/pages/timetable.js:1051`, `:2056` | 04, 06 |
| Dirty cycle switch misses pending timetable edits | `js/pages/timetable.js:841`, `:1999` | 04 |
| Edit-mode toggle leaves pending mutations without clear lifecycle | `js/pages/timetable.js:2077`, `:3657` | 04, 06 |
| Redistribution reports success without checking save response | `js/pages/timetable-redistribution.js:574` | 03, 07 |
| Sequential redistribution rejects valid swaps | `js/pages/timetable-redistribution.js:532`, `:612` | 02, 07 |
| Parallel groups overwrite each other in target teacher map | `js/pages/timetable-redistribution.js:166`, `:632` | 01, 02, 07 |
| Redistribution reconstructs lessons and loses metadata | `js/pages/timetable-redistribution.js:642` | 01, 07 |
| Canonical teacher labels become storage-key text | `js/pages/timetable-students.js:130`; `js/pages/timetable-rooms.js:88` | 05 |
| Class search only changes tab, not class selection | `js/pages/timetable.js:385` | 05 |
| Ctrl+P always selects teacher output | `js/pages/timetable.js:142`, `:528` | 06, 10 |
| Manual edits bypass teacher/class checks; edit always adds 1 to workload | `js/pages/timetable.js:3277`, `:3452`, `:3561` | 02, 06 |
| Whole class and :G1 treated as unrelated resources | `js/pages/timetable.js:2597` | 01, 02 |
| Student/room outputs hardcode 2025-2026 | `js/pages/timetable-students.js:265`; `js/pages/timetable-rooms.js:258` | 10 |
| Filtered redistribution print only has rendered page | `js/pages/timetable-redistribution.js:62`, `:327` | 10 |
| XML import/export loses activity IDs/tags | `js/pages/settings-imports.js:3845`; `js/pages/timetable.js:4153` | 01, 09, 11 |
| “Replace” reimport retains old missing teachers | `js/pages/settings-imports.js:1506` | 09 |
| Room utilization/parallel group rows miscount hours | `js/pages/timetable-students.js:234`; `js/pages/timetable-rooms.js:211` | 05 |
| Timetable and grade reassignment commit separately | `js/pages/timetable-redistribution.js:574`, `:597` | 03, 08 |

No automatic timetable-generation behavior was found in these legacy pages.
The plan therefore does not introduce a scheduling solver.

