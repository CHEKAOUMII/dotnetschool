# Rebuild plan: «تدبير الموظفين» section (6 pages)

Source (read-only): `D:\Projects\gestionScholaire3` — sidebar `js\sidebar.js` L37-46, pages `*.html` + `js\pages\*.js`
(legacy unchanged since 2026-10-02, so line counts below are current).
Target: `dotnet\src\Pencil2.{Domain,Application,Infrastructure,App,UI}`.

Functional spec: §5.2–5.7 of `staff-students-pages-reconstruction-plan.md` (2026-10-11) still describe legacy behavior
accurately and remain the per-page checklist. **This plan supersedes that plan's §1 gap table, §3 (migrations), §4
print/chart choices, §6 phasing, and its conventions**, which predate the unit of work, access policy, async ports,
D-A additive migrations, D-RF1 port gating and task 15-16 activation cancellation.

## 1. Scope and current state

Order is the legacy menu order (the screenshot).

| # | Legacy label | Page key | Legacy JS / HTML | .NET today | Work |
|---|---|---|---|---|---|
| 1 | قائمة الأساتذة | `teachers-list` | 1192 / 245 L | `TeachersView`/`TeachersViewModel` registered and EF-backed (list, filters, stats, add/edit/delete, affiliations, review-queue toggle) | Gap close (S) |
| 2 | المفتشون | `inspectors` | 456 / 164 L | Not registered. `Inspector` entity is a stub (not mapped, no table) | New (S) |
| 3 | متابعة الأداء | `tracking-teachers-performance` | 1774 / 182 L | Not registered. Unmapped `TeacherPerformance` is unrelated | New (L) |
| 4 | الحضور والغياب | `staff-attendance` | 1163 / 241 L | Registered to the old check-in/out `StaffView`; hidden because `IStaffRecordsRepository`/`ISmallDomainRepository` are `UnavailablePort` | New, replaces `StaffView` (M) |
| 5 | التقرير اليومي | `staff-daily-report` | 1248 / 308 L | Not registered | New (L) |
| 6 | الحصص التعويضية | `compensation-tracking` | 765 / 211 L | Not registered. Unmapped `CompensationEntry` is the wrong shape | New (M) |

Already available and reused: `Application/Staff/*` (`AffectedSectionsResolver`, `Pagination`, `SectionNameNormalizer`,
`CsvExporter`, `StaffOptions`, `IStaffTimetableReader` + `NullStaffTimetableReader`), `Domain/Staff/StaffEnums.cs`
(`AttendanceType`, `AbsencePeriod`), `TeacherKeyResolver`, `TimetableSlots`, `Pencil2.UI` controls (`StatCard`/`StatCardRow`,
`PagerControl`, `DebouncedSearchBox`, `DetailDrawer`, `DialogWindow`, `FormField`, `InfoBar`, `PageScaffold`, `StateView`),
`PrintPreviewService` + FlowDocument print path, `EfTeacherRepository`, `EfAffiliationRepository`, `EfUnitOfWork`.

Not available: any table besides `teachers` + 3 child tables in this area; a timetable store (`timetable_data` is in
`ImportTables.OrderedTables` but skipped); `IReportRenderer` implementation; a chart library; teacher identity on `grades`;
`support_sessions` (in `ImportTables.DropTables`).

## 2. Navigation alignment (match the screenshot)

`SidebarMenu.cs` staff section currently lists 8 ids in a different order, and 4 labels differ from legacy.

1. Staff section ids, in order: `teachers-list, inspectors, tracking-teachers-performance, staff-attendance,
   staff-daily-report, compensation-tracking`.
2. `teachers-performance` («تقرير أداء الأساتذة») moves to the `reports` section, as in legacy (`sidebar.js` L94).
   `teachers-absence` is not in the legacy sidebar at all; remove it from the staff section (Q2).
3. `Strings.resx` labels to legacy wording (+ `Strings.fr.resx`):

   | Key | Now | Legacy |
   |---|---|---|
   | `Nav.teachers-list` | لائحة الأساتذة | قائمة الأساتذة |
   | `Nav.tracking-teachers-performance` | تتبع المردودية | متابعة الأداء |
   | `Nav.staff-attendance` | حضور الموظفين | الحضور والغياب |
   | `Nav.compensation-tracking` | تتبع التعويضات | الحصص التعويضية |

   `Nav.inspectors`, `Nav.staff-daily-report` and `Nav.group.staff` (تدبير الموظفين) already match.
4. Per-item icons (legacy: users, search, chart-line, clipboard-check, file-alt, exchange-alt) and the group caption
   «الموارد البشرية والإدارة»: add only if the shell sidebar template renders item glyphs / group captions. Not verified;
   check `ShellView` before doing this.
5. Each page appears only once it is registered **and** its required ports have adapters (D-RF1). Pages therefore light
   up one by one at the end of their phase; no placeholder entries.
6. Update `SidebarTests` (order, `staff-attendance` hidden assertion at L99 flips once its ports are real).

## 3. Conventions every page follows

- **Activation:** load in `IPageActivation.ActivateAsync(ct)`; honor `PageToken`; never load in `View.Loaded`.
- **Dirty guard:** forms derive from `PageViewModel` and call `MarkDirty()`/`MarkClean()` (inspector form, attendance
  form, tag-note form).
- **Writes:** async ports, `IUnitOfWork.ExecuteAsync`, repositories lease `AmbientDbScope` (pass
  `DbContextLeaseAllowlistTests`). Model: `AffiliationService`.
- **Authorization:** `AccessPolicy.Require(actor, Capability.X)` in Application services; actor from `IActorProvider`;
  cycle from `actor.CycleCode`, year from `ISchoolYearProvider` (never from UI input). Typed `AuthorizationException`.
- **Errors:** `GuardedCommand`, `DescribeError` → `UserError`; no `ex.Message` in App (`NoRawExceptionMessagesInTheUi`).
- **Audit/soft delete:** new tables with user data derive from `AuditableEntity`; partial unique indexes add
  `deleted_at IS NULL`.
- **Time:** inject `TimeProvider` (month-scoped stats, "today" defaults); tests use `FakeTimeProvider`.
- **Strings:** all UI copy in `Strings.resx` using the legacy Arabic wording; no hard-coded Arabic in new VMs.
- **Registration:** `PageRegistrations.All` entry with required ports, DI in `AppComposition`, remove the matching
  `AddUnavailable<T>` line, `CompositionTests` green (`ValidateOnBuild`/`ValidateScopes`).
- **Legacy parity rule:** preserve legacy behavior by default; fixes ship behind a setting in `StaffOptions`, default off,
  tested in both modes (unchanged from the old plan §6).

## 4. Data and ports

### 4.1 Additive migrations (D-A, never regenerate the baseline)

Column lists come from `schema.final.sql` (inspectors L236, staff_attendance L471, compensation_tracking L33,
system_tags_v3 L844, support_sessions L705, timetable_data L986). Verify each against that file when writing the
configuration.

| Migration | Tables | Notes |
|---|---|---|
| `0004_Inspectors` | `inspectors` | first/last name, specialty, phone, email, status, last_visit_date, notes, school_year; `AuditableEntity` (soft delete + audit, Q5) |
| `0005_StaffOperations` | `staff_attendance`, `compensation_tracking`, `system_tags` (v3 shape) | attendance: no DB unique key, conflict check in the repository (teacher + date + type, + period for absences). compensation: unique `(absence_date, teacher_name, section, period_slot, school_year)`, insert-ignore seeding. tags: `note_group` hard delete by group, audited |
| `0006_TimetableData` | `timetable_data` (read-only copy: school_year unique, data_json) | Feeds a real `IStaffTimetableReader`. Q3 decides whether this interim store is acceptable before the timetable module lands |
| `0007_PerformanceInputs` | `grades.teacher_id`, `grades.teacher_name`; `support_sessions` (read-only) | Gated by design decisions Q6/Q7 |

The unmapped speculative types (`StaffAttendanceDay`, `CompensationEntry`, `TeacherPerformance`, old `Inspector`, old
`SystemTag`) have no tables, so replacing them is a code-only change: update `StaffRecordsService`, `SmallDomainService`,
`StaffViewModel` and their tests in the same PR.

### 4.2 Ports (async, unit-of-work aware) and adapters

| Port (Application) | Ef adapter | Used by |
|---|---|---|
| `IInspectorRepository` (list, stats, upsert, soft delete) | `EfInspectorRepository` | 2, 5 (@mentions) |
| `IStaffAttendanceRepository` (save batch with conflicts, update, delete, query by range/month) | `EfStaffAttendanceRepository` | 4, 5, 6 |
| `ICompensationRepository` (insert-ignore batch, query, set done, stats) | `EfCompensationRepository` | 3, 5, 6 |
| `ITagNoteRepository` (by date, by entity, save/replace/delete group) | `EfTagNoteRepository` | 3, 5 |
| `IStaffTimetableReader` (exists) | `JsonStaffTimetableReader` over `timetable_data` | 4, 5, 6 |
| `IGradeStore.ListByYearAsync(year, cycle)` (new method) + `ISupportSessionReader` | existing grade store adapter / new reader | 3 |

The old sync `IStaffRecordsRepository` and `ISmallDomainRepository` are retired once `StaffView` goes (Q1). Each page's
`PageViewEntry` lists only the ports it needs, so a missing adapter hides that page alone.

### 4.3 Capabilities

- `StaffWrite` (exists): attendance records, compensation toggle, tag notes.
- `InspectorsWrite` (new): principal, supervisor, external-guardian (+ admin/developer bypass). Legacy is "everyone but
  viewer" on a page only those roles can open; a dedicated capability keeps the rule in the service, not the page gate.
- `TeachersWrite` / `TeachersDelete` (exist): teachers-list. Assignment review: admin, principal, developer (legacy).
- Performance page is read-only.
- Verify each legacy write gate against `RoleCapabilities.PageDefaults` before coding (old plan cites them per page).

### 4.4 Importer

As each table lands, `SqliteImportTarget` stops skipping it. Add column mappings and NULL coercion for `inspectors`,
`staff_attendance`, `compensation_tracking`, `system_tags_v3` (and `system_tags` v1 if present), `timetable_data`, and
the `grades` teacher columns. Moving `support_sessions` out of `DropTables` is part of Q7. Round-trip tests on a real
SQLCipher file per table.

## 5. Shared prerequisites (Phase 0)

1. **Print (decision D-P):** reuse the existing FlowDocument path (`PrintPreviewService`) for the 4 printable pages
   (teachers grouped by specialty, compensation list, daily report with signature block, performance report). No new
   package, native RTL. `IReportRenderer`/QuestPDF stays out of scope here.
2. **Charts (decision D1, page 3 only):** bar, grouped bar, doughnut, radar. Option A: small custom chart controls in
   `Pencil2.UI` (no dependency). Option B: LiveCharts2 or ScottPlot (pinned version). Spike before Phase 7, not before.
3. **No-timetable banner:** shared `InfoBar` copy for pages 4–6 when `HasTimetableDataAsync` is false, because then no
   affected sections, no compensation rows and zero lost hours are produced (legacy fallback). This must be visible, not
   silent.
4. **Stat card click-to-filter** (surplus card on page 1): `StatCard` is a `Button`, so bind its `Command`; add a
   selected/pressed visual state if it has none. Print buttons are disabled at 0 rows on every page.

## 6. Page plans

Each page follows: domain → port → service + tests → Ef adapter + round-trip test → VM + tests → XAML → registration →
parity rows. Behavior checklists are in the old plan's sections cited below.

### 6.1 قائمة الأساتذة — `teachers-list` (old plan §5.2)

Layout: 5 stat cards (total, ministry file, male, female, surplus → toggles surplus-only), add/edit form, filter toolbar,
10-column grid + pager, detail drawer, assignment review section.

Gaps to close (verified absent in `TeachersViewModel`: print, import shortcut, review actions):
1. Print: list grouped by specialty with surplus marks and signature column; warn when empty.
2. Import shortcut → Import Center `agent-xml` with source context (`import-destination-context-plan.md`).
3. `AssignmentReviewService`: confirm, reject, confirm-and-move-cycle, resolve ambiguous match; managers only;
   non-managers see confirmed/active only.
4. Drawer: check against legacy sections (administrative, professional, personal, contact, assignments by
   cycle/level/section/subject/confidence/decision). Not verified field by field yet.
5. Move `TeacherService.Add/Update/Delete` to async + `IUnitOfWork` while touching it; move hard-coded Arabic to resx.

Tests: review role gating, review state transitions, print grouping, existing `TeachersViewModelListTests` stay green.

### 6.2 المفتشون — `inspectors` (old plan §5.3)

Layout: 4 stat cards (total, active, specialties, visits this month — **backend stats, not the filtered list**), inline
add/edit form (`تعديل: <name>`, cancel), search + status/specialty filters, grid with initials avatar, pager 20.

Work: `Inspector` reshaped (`FullName` computed `last + " " + first`), `InspectorService` (3 required fields, update
whitelist, `InspectorsWrite`), `InspectorStats` query, specialty list from subjects with the legacy junk-name filter
(`sheet, sheet1, feuil1, notes, notescc, note, ورقة1, ورقة`), year change resets the form. No print/export/import (legacy).
Exposes an inspector lookup for daily-report mentions.

Tests: validation, viewer denied, month-boundary stats, specialty sanitation, soft-deleted row hidden, deleting the row
being edited resets the form.

### 6.3 الحضور والغياب — `staff-attendance` (old plan §5.4)

Layout: form card «تسجيل غياب أو تأخر» (type toggle, subject filter, teacher, period, date or range + "N days" pill,
reason, arrival time + late minutes, notes), 3 stat cards (absences this month, lates this month, total this year),
list card «سجل الحضور والغياب» with type/date filters and pager 20.

Work: `StaffAttendanceService.SaveAsync` → `{Saved, Duplicates, SkippedDates}` (one record per schedulable date;
no-timetable → every date kept), `UpdateAsync`, `DeleteAsync` (soft delete + audit); `SchedulableDates` pure helper;
affected sections via `AffectedSectionsResolver`; teachers from grades with fallback to all teachers (needs Q6, else
fallback only). New `StaffAttendanceViewModel`/`StaffAttendanceView`; repoint the `staff-attendance` entry; retire or
rename `StaffView` per Q1. Does not seed compensation (legacy seeds lazily from page 6).

Tests: weekday/period selection, range, duplicate + partial save message, no-timetable fallback, month-boundary stats,
edit/delete, `medical` → «شهادة طبية».

### 6.4 الحصص التعويضية — `compensation-tracking` (old plan §5.5)

Layout: filters (date range default today−30 → today, section, subject, teacher, status default pending), 5 stat cards
(total, pending, done, top-3 pending teachers, top-3 pending sections), grid with merged consecutive slots and
mark-done/undo action, pager 20, print.

Work: `CompensationService` (`SeedFromAttendanceAsync(range)` in one transaction, idempotent via insert-ignore and
reporting inserted/ignored; `QueryAsync` with the 60-day cap for completed rows; `SetDoneAsync(ids, done)`; stats before
status filter; top lists; `MergeConsecutive` via `TimetableSlots`). Seed on activation and on `RefreshCommand` / range
change; skipped in administrative context. `CompensationOptions.HonorAbsencePeriod` default false. Lates never seed.

Tests: seeding twice → no duplicates, merged-group mark-done, stats before status filter, 60-day cap, top-3 ties, both
`HonorAbsencePeriod` modes.

### 6.5 التقرير اليومي — `staff-daily-report` (old plan §5.6), two slices

Layout: date picker + context, 5 stat cards (absent, late, affected sections, lost hours, compensated done/total), then
«الأساتذة الغائبون», «الحصص المتضررة التي تحتاج تعويض» (screen only), «التأخرات», «الأقسام الأكثر احتياجاً لحصص تعويضية»,
«سجل اليوم»; print with title, date, context, signature block الناظر(ة) / المدير(ة).

- **6.5a Aggregates + print:** `DailyReportService.BuildAsync(date)` → `DailyReportDto` (dedupe by teacher id or
  name+subject, cycle-label fallback text, 1 slot = 1 lost hour, per-section absent-teacher sets), auto-persist sessions
  through `CompensationService` unless administrative context, read-only tag list, FlowDocument print excluding
  screen-only blocks. `DailyReport.DedupeSessions` default false.
- **6.5b Tags + mentions:** `TagNoteService` (save/edit/delete by `note_group`, one general row + one row per mention,
  `time::HH:MM|title` encoding kept for import compatibility), 18 tag types + `TagDetailConfig`, `MentionIndex`
  (teachers ≤ 8, inspectors ≤ 4, subjects ≤ 4, all sections), WPF mention popup behavior on the note box. Needs 6.2.

Tests: 6.5a dedupe key, lost hours (both flag modes), administrative context skips seeding, print content. 6.5b group
create/edit/delete, removed `@name` not saved, time-detail round-trip.

### 6.6 متابعة الأداء — `tracking-teachers-performance` (old plan §5.7)

Layout: filter row (subject → semester → teacher cascade, Analyze, Reset, Print, CSV), KPI block, 4 charts (sections bar,
distribution doughnut, semester comparison, radar), compensation & support block, inspections & activities block
(collapsible `Expander`s), loading overlay.

Work: gate on Q6 (teacher identity on grades) and Q7 (support sessions) first. `TeacherPerformanceService` as pure,
golden-tested functions (rows, rating thresholds, rank + benchmark, σ, distribution bins incl. 20, trend ±0.5, radar
scores, comp/support summary, activity summary, `TeacherNameSanitizer`). CSV via `CsvExporter` with the legacy header and
file name. Analysis off the UI thread with `AsNoTracking` reads. Skip the unused weighted-KPI code (PQ-P1).

Tests: golden values generated from the legacy JS (`dotnet\tools\GoldenGen`), CSV header/BOM/file name, sanitizer cases,
empty-data states.

## 7. Phasing

```
P0  Navigation alignment (§2) + D-P print decision + no-timetable banner           S   no dependencies
P1  teachers-list gap close (6.1)                                                  S   independent, start now
P2  0004_Inspectors + port/adapter/importer → inspectors page (6.2)                S
P3  0005_StaffOperations + 0006_TimetableData + adapters/importer                  M   Q3
P4  staff-attendance (6.3), retire StaffView                                       M   P3, Q1
P5  compensation-tracking (6.4)                                                    M   P4
P6a daily report aggregates + print (6.5a)                                         M   P4, P5
P6b daily report tags + mentions (6.5b)                                            M   P2, P6a
P7  0007_PerformanceInputs + charts spike (D1) → performance page (6.6)            L   Q6, Q7, P5, P6b
P8  Hardening: parity doc parity/staff-section.md, UAT on SyntheticDb + one
    imported Electron DB, RTL/keyboard/screen-reader pass, print visual review     S
```

P1 and P2 can run in parallel with P3. P4 and later can start on `NullStaffTimetableReader` if P3's timetable part slips;
the banner (§5.3) makes the reduced output explicit.

## 8. Definition of done (per page)

1. Every item of the old plan's checklist for that page is either implemented or recorded as PQ/PF in
   `dotnet\docs\dotnet-migration\parity\staff-section.md`.
2. `dotnet\build.ps1` green: build with 0 warnings, all tests pass (baseline 1,810 per `status.md`). Planned updates to
   tests of replaced speculative types are listed in the PR; any other red test is a regression.
3. Page visible in the sidebar at its legacy position with the legacy label; hidden for roles without access; viewer is
   read-only.
4. Manual UAT: opens, filters, CRUD, print preview renders Arabic RTL; with and without timetable data.
5. `status.md` updated (ports moved from `UnavailablePort` to real adapters, tables added).

## 9. Open questions

- **Q1** Drop the check-in/out `StaffView` concept, or keep it as a separate page outside this section?
- **Q2** `teachers-absence`: keep it out of the sidebar (legacy) or place it elsewhere?
- **Q3** Interim read-only `timetable_data` (JSON copy from the Electron DB) for pages 4–6, or wait for the timetable module?
- **Q4** Print through FlowDocument (proposed) vs. implementing `IReportRenderer` now?
- **Q5** Inspector and attendance delete: soft delete + audit (proposed) vs. legacy hard delete?
- **Q6** Teacher identity on grades: add `teacher_id/teacher_name` columns imported from Electron (proposed) vs. deriving
  from teaching assignments?
- **Q7** `support_sessions`: import it (remove from `DropTables`) or show the support block empty?
- **Q8** Charts: custom controls in `Pencil2.UI` vs. a pinned NuGet library (D1)?
- **Q9** Performance page: keep legacy "no cycle filter" on teachers/tags/compensation (default) or filter by active cycle?
