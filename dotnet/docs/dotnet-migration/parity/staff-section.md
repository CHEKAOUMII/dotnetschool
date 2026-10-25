# Parity: staff section + students-list (تدبير الموظفين)

Channel→use-case map, preserved quirks (PQ) and proposed fixes (PF) for the six staff pages and the
students-list extension. Governing rule: legacy behavior is preserved by default so counts match legacy
and imported databases; fixes ship behind settings (`CompensationOptions.HonorAbsencePeriod`,
`DailyReportOptions.DedupeSessions`), default off, tested in both modes. Decisions: `decisions.md`
("Staff-section rebuild decisions (2026-10-25)").

Legacy sources: `gestionScholaire3\js\pages\{teachers-list,inspectors,tracking-teachers-performance,staff-attendance,staff-daily-report,compensation-tracking,students-list}.js`
+ shared helpers (`timetable-utils.js`, `system-tag-types.js`, `csv.js`).

## Channel→use-case map

| Legacy channel (Electron IPC) | Pencil2 use-case |
|---|---|
| `teachers.getScoped/getAll/add/update/remove` | `TeacherService` (+ async Add/Update/Delete) |
| `teacher-assignments` review confirm/reject/move | `AssignmentReviewService` (managers only) |
| `inspectors.getAll/add/update/remove/stats` | `InspectorService` + `IInspectorRepository` stats + `InspectorsViewModel` + `InspectorsView` |
| `staff-attendance.save/edit/remove/list/stats` | `StaffAttendanceService` + `IStaffAttendanceRepository` (conflict check in-repo) |
| `compensation.seed/list/toggle/stats/tops` | `CompensationService` + `ICompensationRepository` (insert-ignore unique key) |
| `daily-report.getData` | `DailyReportService.BuildAsync` |
| `system-tags.*` (v3 note groups) | `TagNoteService` + `ITagNoteRepository` |
| `grades.getAll` (teacher columns) | `IGradeStore.ListByYearAsync` + `EfGradeStore` |
| `timetable.get` | `IStaffTimetableReader` (`JsonStaffTimetableReader` over `timetable_data`; `NullStaffTimetableReader` fallback) |
| `support_sessions` | `ISupportSessionReader` (read-only import copy) |
| `students.search` (+filters, card, print) | `StudentQueryService` + `StudentCardQuery` + `StudentsListViewModel` |

## Preserved quirks (PQ — intentional, matches legacy)

| Id | Page | Quirk |
|---|---|---|
| PQ-1 | students-list | Legacy page is read-only; the .NET list keeps no Delete button (delete lives in students-register). |
| PQ-2 | students-list | Page size 25 (`PAGE_SIZE`), server paging with client sort; `#` column unsortable. |
| PQ-3 | staff-attendance | Stat cards are month-scoped (absences/lates of the current calendar month) while the total card is year-scoped. |
| PQ-4 | staff-attendance | Holidays are not checked; only timetable presence matters (no-timetable → every date kept). |
| PQ-5 | staff-attendance | `medical` reason is stored/displayed as «شهادة طبية». |
| PQ-6 | inspectors | Search is lowercase `contains` but NOT trimmed/normalized (accent/spacing sensitive). |
| PQ-7 | compensation | Rows are keyed on `teacher_name` (unique key is legacy-faithful); renaming a teacher after seeding creates a second row set — accepted (R-name), seeding resolves teacher by id first. |
| PQ-8 | compensation | Completed rows older than 60 days from range end are not loaded (cap is in `CompensationRepository.Query`, not the view). |
| PQ-9 | daily-report | Absence `absence_period` is ignored when seeding/lost-hours unless `Compensation.HonorAbsencePeriod` is on (PF fix behind setting, default preserves legacy). |
| PQ-10 | daily-report | Several timetable keys matching one lesson double-count unless `DailyReport.DedupeSessions` is on (PF fix behind setting, default preserves legacy). |
| PQ-11 | performance | Unused weighted-KPI code path (`renderKpisBySubject`) is not ported; label was unweighted anyway. |
| PQ-12 | performance | Teachers/tags/compensation are not cycle-filtered (grades are); preserved per Q9. |
| PQ-13 | teachers-list | Ministry (`agent_xml`) affiliations are immutable; only manual affiliations are removable. |

## Proposed fixes (PF — shipped, diverging from legacy on purpose)

| Id | Page | Fix | Where |
|---|---|---|---|
| PF-1 | teachers, inspectors | Soft delete + audit instead of hard delete (`deleted_at`, audit interceptor). | entities + repositories |
| PF-4 | students-list | Birth-date search compares normalized `DateOnly`, not raw text. | `StudentQueryService` |
| PF-6 | staff-attendance | User-entered records soft delete + audit (legacy hard-deleted). | `IStaffAttendanceRepository` |
| PF-C1 | compensation/daily-report | `absence_period` honored when `Compensation.HonorAbsencePeriod=true` (default false = legacy). | `CompensationService`, `DailyReportService` |
| PF-D1 | daily-report | Session dedupe when `DailyReport.DedupeSessions=true` (default false = legacy). | `DailyReportService` |

## Page work items (from the two plans; status noted)

- teachers-list: print grouped by specialty + signature column; import shortcut (`agent-xml`); assignment
  review service (confirm/reject/move/resolve, managers only); drawer legacy sections; async service.
- inspectors (shipped): new page (`InspectorsView`, `InspectorsViewModel`, `InspectorService`); backend stats, specialty junk-name filter, soft delete + audit (PF-1), `InspectorsWrite` capability gate, accent/spacing-sensitive substring search (PQ-6).
- staff-attendance: new page replaces the retired check-in `StaffView`; one record per schedulable date;
  duplicates reported; no-timetable banner; month stat cards.
- compensation-tracking: new page; seed-on-activate/refresh (idempotent), merged consecutive slots,
  stats before status filter, top-3 lists, 60-day cap, print.
- staff-daily-report: 7a aggregates + print with signature block; 7b tags + @mentions (18 tag types,
  `note_group` semantics, `time::HH:MM|title` encoding).
- tracking-teachers-performance: pure formula service (golden-tested), 4 charts, comp/support block,
  inspections & activities, CSV with BOM + legacy header/filename.
- students-list: level/gender filters, count badge, client sort, student card, print-all-filtered,
  filter persistence, page size 25.
