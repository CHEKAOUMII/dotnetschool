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
| `staff-attendance.save/edit/remove/list/stats` | `StaffAttendanceService` + `IStaffAttendanceRepository` (conflict check in-repo) + `StaffAttendanceViewModel` + `StaffAttendanceView` |
| `compensation.seed/list/toggle/stats/tops` | `CompensationService` + `ICompensationRepository` (insert-ignore unique key) + `CompensationViewModel` + `CompensationView` + `FlowDocumentCompensationPrintService` |
| `daily-report.getData` | `DailyReportService.BuildAsync` + `DailyReportViewModel` + `DailyReportView` + `FlowDocumentDailyReportPrintService` |
| `system-tags.*` (v3 note groups) | `TagNoteService` + `MentionIndex` + `ITagNoteRepository` (+ the daily-report tag editor) |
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
| PQ-14 | staff-attendance | The reason list always carries the legacy «شهادة طبية» option (value `medical`, stored label «شهادة طبية»), like the legacy load-time injection; late rows show arrival · minutes in the time column and «—» in the sections column. |
| PQ-15 | compensation | Print renders the rows currently displayed (legacy reads the rendered `<tbody>`); the print button is disabled at 0 rows instead of legacy's «لا توجد بيانات للطباعة» toast. Seeding runs on activation, refresh and range change, and reports «تم توليد N حصة» (legacy seeds silently on load). |
| PQ-16 | daily-report | Session/hours slot labels come from the shared `TimetableSlots` map (h5..h8 → 14:30–18:30) instead of the legacy daily-report local map that started at 08:00; section names are normalized (group suffix removed) so the screen and the seeded compensation rows agree. |
| PQ-17 | performance | Print is a summary document (KPI line, ranked teacher table, comp/support figures, activities list, director signature) rather than a bitmap of the on-screen charts; the CSV keeps the legacy raw header/numeric cells. |
| PQ-18 | teachers-list | Assignment review covers `teacher_teaching_assignments` rows (confirm/reject/move, managers only) and unresolved grade identities (resolve by raw teacher name + subject + optional section). `decision_source` is `admin_decision` for admin and `principal_decision` for principal/developer (legacy rule). |
| PQ-19 | teachers-list | Resolving a grade identity rewrites `teacher_id`/`teacher_name` and sets `teacher_resolution='resolved'`, then creates `manager_review` assignment suggestions; the legacy alias write (`ensureTeacherAlias`) is not duplicated here because aliases are owned by the import/alias writer. |

## Proposed fixes (PF — shipped, diverging from legacy on purpose)

| Id | Page | Fix | Where |
|---|---|---|---|
| PF-1 | teachers, inspectors | Soft delete + audit instead of hard delete (`deleted_at`, audit interceptor). | entities + repositories |
| PF-4 | students-list | Birth-date search compares normalized `DateOnly`, not raw text. | `StudentQueryService` |
| PF-6 | staff-attendance | User-entered records soft delete + audit (legacy hard-deleted). | `IStaffAttendanceRepository` |
| PF-C1 | compensation/daily-report | `absence_period` honored when `Compensation.HonorAbsencePeriod=true` (default false = legacy). | `CompensationService`, `DailyReportService` |
| PF-D1 | daily-report | Session dedupe when `DailyReport.DedupeSessions=true` (default false = legacy). | `DailyReportService` |

## Page work items (from the two plans; status noted)

- teachers-list (shipped): print grouped by specialty with the surplus mark and signature column
  (`FlowDocumentTeacherListPrintService`, all filtered rows), import shortcut to the Import Center (`agent-xml`
  context), drawer administrative/professional/personal sections from the extended `Teacher` fields, async
  `TeacherService.AddAsync/UpdateAsync/DeleteAsync` running off the UI thread inside one `IUnitOfWork`
  transaction, and assignment review: `0008_AssignmentReview` adds the legacy confidence/decision columns,
  `AssignmentReviewService` (managers admin/principal/developer) confirms/rejects/moves with
  `decision_source`/`decided_by_user_id`/ISO `decided_at` and `is_active = confidence != rejected`, the drawer
  shows the assignment rows and review actions, non-managers see confirmed+active rows only. The manager
  “matching” card lists unresolved grade-teacher groups and resolves them (`0009_GradeTeacherResolution` adds
  `grades.teacher_resolution`; matching rows get teacher_id/name + `resolved`, and manager-review assignment
  suggestions are created with `source='manager_review'`).
- inspectors (shipped): new page (`InspectorsView`, `InspectorsViewModel`, `InspectorService`); backend stats, specialty junk-name filter, soft delete + audit (PF-1), `InspectorsWrite` capability gate, accent/spacing-sensitive substring search (PQ-6).
- staff-attendance (shipped): new page (`StaffAttendanceView`, `StaffAttendanceViewModel`) replacing the retired
  check-in `StaffView`; form (type toggle, subject/teacher, period, date or range + day pill, reason with the
  dynamic medical option, late arrival/duration, notes), month-scoped stat cards, no-timetable banner, registry
  with type/date filters and pager 20, one record per schedulable date, duplicates reported, edit updates one
  record, soft delete + audit (PF-6). Grid time column mirrors legacy `timeInfo` (absence → merged schedule
  blocks, late → arrival · minutes) and the sections column is «—» for lates (legacy). Quirks: PQ-3/PQ-4/PQ-5.
- compensation-tracking (shipped): new page (`CompensationView`, `CompensationViewModel`, `FlowDocumentCompensationPrintService`);
  seed-on-activate/refresh/range-change (idempotent, reported), merged consecutive slots with a single
  mark-done/undo for the whole group, stats before the status filter, top-3 lists, default range today−30 → today,
  pending default status, 60-day cap in the repository, print of the displayed rows (PQ-15).
- staff-daily-report (shipped, 7a+7b together): `DailyReportService` (id-driven / name+subject absence
  dedupe, weekday sessions with the 1-slot=1-hour rule, affected sections, cycle-label fallback
  «غير محدد — لم تُربط الحصة بسلك في جدول الحصص», compensation seed unless administrative or the actor cannot
  write, done/total from `compensation.getByDate`, legacy `time::` tag details) + `TagNoteService` (18 tag
  types, contextual detail label, `note_group` = general row + one row per mention, edit replaces the group,
  hard delete by group) + `MentionIndex` (teachers ≤8, inspectors ≤4, subjects ≤4, all sections; a mention is
  saved only while "@name" remains in the text) + `DailyReportViewModel`/`DailyReportView` (date + context,
  5 stat cards, no-timetable banner, absences/sessions/tardiness/hours tables, day-log editor with @mention
  suggestions) + FlowDocument print with the الناظر(ة)/المدير(ة) signature block, screen-only sessions excluded.
  Quirks: PQ-9 (absence-period setting), PQ-10 (session dedupe setting), PQ-16 (shared slot labels).
- tracking-teachers-performance (shipped): `TeacherPerformanceService` (golden-tested formulas: rating, legacy
  un-binned distribution gaps, rank/benchmark peers, radar, ±0.5 trend, comp/support, activities, CSV) +
  `PerformanceViewModel`/`PerformanceView` (subject → semester → teacher cascade, 4 KPI cards, ranking table with
  rating/trend badges, row selection reloads the teacher card) + the four custom Q8 chart controls
  (`DoughnutChart` distribution, `BarChart` sections/support, `GroupedBarChart` semesters, `RadarChart` KPIs) +
  compensation/support block + inspections/activities + `ICsvExportSink` SaveFileDialog export +
  `FlowDocumentPerformancePrintService` (ranked table, comp/support, activities, director signature).
  Quirks: PQ-11 (no weighted KPI path), PQ-12 (no cycle filter on teachers/tags/compensation).
- students-list: level/gender filters, count badge, client sort, student card, print-all-filtered,
  filter persistence, page size 25.
