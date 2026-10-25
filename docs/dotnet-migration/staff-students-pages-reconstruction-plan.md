# Reconstruction plan — 7 legacy pages → Pencil2 (.NET / WPF)

> For the 6 staff pages, `staff-section-rebuild-plan.md` (2026-10-25) supersedes §1, §3, §4 (print/charts) and §6 of
> this plan. The legacy-behavior checklists in §5 stay valid.

Source (read-only): `D:\Projects\gestionScholaire3\*.html` + `js\pages\*.js` (Electron, Arabic RTL).
Target: `dotnet\src\Pencil2.{Domain,Application,Infrastructure,App}` (net10.0-windows, WPF, EF Core + SQLCipher, xUnit).
Conventions to follow: `docs\dotnet-migration\{mapping,status,decisions}.md`, parity doc per module
(`dotnet\docs\dotnet-migration\parity\*.md`: channel→use-case map, **Preserved quirks (PQ-n)**, **Proposed fixes (PF-n)**).

| # | Legacy page | Nav key (existing) | Legacy JS | Size |
|---|---|---|---|---|
| 1 | `students-list.html` | `students-list` | `students-list.js` | 868 L |
| 2 | `teachers-list.html` | `teachers-list` | `teachers-list.js` | 1192 L |
| 3 | `inspectors.html` | `inspectors` | `inspectors.js` | 456 L |
| 4 | `staff-attendance.html` | `staff-attendance` | `staff-attendance.js` | 1163 L |
| 5 | `compensation-tracking.html` | `compensation-tracking` | `compensation-tracking.js` | 765 L |
| 6 | `staff-daily-report.html` | `staff-daily-report` | `staff-daily-report.js` | 1248 L |
| 7 | `tracking-teachers-performance.html` | `tracking-teachers-performance` | `tracking-teachers-performance.js` | 1774 L |

Page keys, permissions (`Navigation.cs` L173–186) and sidebar slots (`SidebarMenu.cs`, sections `students`/`staff`) **already exist**; only
`PageRegistrations.All` and the views/VMs are missing for pages 3, 5, 6, 7.

---

## 1. Current state vs. required (gap analysis)

| Page | Today in .NET | Gap |
|---|---|---|
| students-list | `StudentsListView/ViewModel` – plain DataGrid, 3 text boxes (name/class/code), server paging 20, delete. `StudentQueryService`, `StudentDto` (has Gender, BirthDate, Level, Section) | No level/gender filters, no stat count badge, no client sort, no student card (absences + grades KPIs), no print preview, no import shortcut, wrong columns (legacy: #, Massar, name, class, gender, birth date, actions), page size 20 vs legacy 25, no filter persistence |
| teachers-list | `TeachersView/ViewModel` – read-only grid (name, PPR, subject, scope, needs-review), review-queue toggle, `TeacherService`, `AffiliationService` | `Teacher` entity lacks gender, cadre, grade, echelon, CIN, FR name, hire/birth data, source (`agent_xml/fet/manual`), `is_surplus`, address; no add/edit form, no stats cards, no filters, no detail drawer, no assignment review UI/approval, no print, no import shortcut |
| inspectors | **No page.** `Inspector` entity (FullName, Subject, CycleCode, Phone) + `SmallDomainService.UpsertInspector` | Entity lacks first/last name split, email, status, last_visit_date, notes; no view/VM/registration; no stats |
| staff-attendance | `StaffView` = *check-in/check-out day grid + notifications* (different concept). `StaffAttendanceDay` (CheckIn/CheckOut/Status) | Legacy model is **absence/late records** (type, period, range, reason, arrival, duration, affected sections). Needs new entity + page; `StaffView` must not be reused as-is |
| compensation-tracking | `CompensationEntry` (Hours/Kind/Amount/Status), only `AddCompensation` | Legacy = **one row per lost timetable session** (date, section, slot, time, subject, compensated flag/date). New entity + auto-seed + merge-consecutive UI |
| staff-daily-report | none | Whole page: aggregates, tags (`system_tags`), @mentions, print layout with signature block |
| tracking-teachers-performance | `TeacherPerformance` entity (Score/Grade/Comment) – unrelated | Whole analytics page (KPIs, 4 charts, comp/support & inspection blocks, CSV export, print) |

Cross-cutting blockers (from `status.md`): `ITeacherRepository`, `IStaffRecordsRepository`, `ISmallDomainRepository`, `ITimetableQuery`, `IReportRenderer`,
`IGradeStore` are still `UnavailablePort<T>` (fail-closed) → **persistence adapters are the critical path**. Baseline migration has 12 tables; this
plan needs ≈ 8 more (see §3).

---

## 2. Target architecture (per layer)

```
Domain       Teachers/Teacher (extend), Inspector (extend), StaffAttendanceRecord (new), CompensationSession (new),
             SystemTag (reshape → note groups), SupportSession (read-only), enums: AttendanceType, AbsencePeriod,
             CompensationStatus, TeacherSource, TeacherRating
Application  Students/StudentQueryService (+filters, card query), Teachers/{TeacherService, AssignmentReviewService},
             Staff/{InspectorService, StaffAttendanceService, CompensationService, DailyReportService, TagNoteService,
             TeacherPerformanceService, AffectedSectionsResolver}, Timetable/TeacherKeyResolver (exists – reuse)
Infrastructure  Ef*Repository for each new port + EntityConfigurations + regenerated 0001_Baseline (§3, M1), IReportRenderer (QuestPDF) templates
App          One View + ViewModel per page (below), shared controls (§4), PageRegistrations entries, Strings.{resx,fr.resx}
Tests        Domain/Application unit tests (pure logic), Infrastructure repo round-trip on real SQLCipher file, App VM tests
```

Rules: no business logic in view-models (existing convention); role/cycle checks in Application services from `ActorContext`; school-year string
(`"2025/2026"`) scoping everywhere; soft delete + audit for deletes (PF-1) except where noted.

---

## 3. Data model changes (regenerate `0001_Baseline`)

**Migration strategy (decision M1, Q8):** nothing is deployed and `status.md` already says to regenerate `0001_Baseline` as modules land, so this plan
**regenerates the baseline** rather than adding a `0002`. Tables are authored in two groups so Phase 1a never depends on timetable-bound tables:

- **Master data (Phase 1a):** `teachers` (+ assignments/affiliations review fields), `inspectors`.
- **Transactional (Phase 1b):** `staff_attendance`, `compensation_tracking`, `system_tags`, `support_sessions`, `grades` (+ teacher identity).

If the owner prefers additive migrations instead, the same two groups become `0002_MasterData` and `0003_StaffTransactions`.

Verify column names against `docs\dotnet-migration\schema.final.sql` (L33 compensation_tracking, L236 inspectors, L471 staff_attendance, L827/844
system_tags(_v3), L705 support_sessions, L926 teachers) before writing configurations.

| Table | Change |
|---|---|
| `teachers` | add `full_name_fr, cin, gender, cadre, grade, echelon, function_title, specialty_subject, hire_date, birth_date, birth_place, marital_status, address, source (agent_xml/fet/manual), is_surplus, position, statut`; keep `ppr, phone, email, subject` |
| `teacher_teaching_assignments` / `teacher_cycle_affiliations` | assignment review fields: `confidence (confirmed/review_required/rejected)`, decision source/date, source file (affiliations already exist in domain) |
| `inspectors` | `first_name, last_name, specialty, email, status ('نشط'/'غير نشط'), last_visit_date, notes` (keep `FullName` as computed) ; soft delete already present |
| `staff_attendance` | `teacher_id, teacher_name, subject, attendance_date, type(absence/late), absence_period, arrival_time, late_duration, reason, notes, school_year, created_at`. **No DB unique constraint** (legacy has none, `schema.final.sql` L471). Duplicate detection is an application-level conflict check in the repository, legacy-faithful (`repos/staff-attendance.js` `findConflict`): same teacher identity + date + type, **plus `absence_period` for absences** (so morning + afternoon records on one day are allowed). Non-unique index on `(school_year, attendance_date)` |
| `compensation_tracking` | `absence_date, teacher_id/name, section, period_slot(h1..h8), period_time, subject, compensated, compensated_date, reason, notes, school_year, cycle_code`; **unique** `(absence_date, teacher_name, section, period_slot, school_year)` — legacy-faithful (`schema.final.sql` L46). Consequence: keyed on `teacher_name`, so renaming a teacher after seeding creates a second row set; accepted for parity, tracked as R-name in §9 |
| `grades` | **add `teacher_id`, `teacher_name`** (legacy page 7 reads the teacher from grade rows). `Domain.Grading.GradeRecord` has no teacher identity today (only student code, section, subject, grade, semester) — see design task in §5.7 |
| `teacher_absences` (existing `TeacherAbsence`, hours-based) | **kept as-is** = legacy `teacher_absences` module (justified/hours, certificate). Not the source for `staff_attendance` pages. Relationship documented in `mapping.md`: `teacher_absences` = formal absence ledger; `staff_attendance` = daily absence/late events that drive compensation. No sync between them (matches legacy; Q9) |
| `system_tags` (v3 wins) | `tag_date, entity_type, entity_id, entity_name, tag_key, tag_label, details, note_group, note_text, school_year` |
| `support_sessions` | read-only mapping for the performance page (`teacher_id/name, section, duration_hours, school_year, cycle`) |
| old `StaffAttendanceDay`, `CompensationEntry`, `TeacherPerformance` | **replace** (never deployed; baseline is regenerated). Keep check-in/out view only if the owner confirms it is wanted (open question Q1). Existing tests/VMs that reference them are updated in Phase 1a/1b on purpose (see DoD §8) |

**Delete semantics (Q12):** `inspectors`, `teachers` → soft delete + audit (PF-1). `staff_attendance` → soft delete + audit (user-entered data, legacy hard-deleted; PF-6). `compensation_tracking` rows are never deleted by the UI (only toggled); regeneration is idempotent. `system_tags` notes → hard delete of the `note_group` as in legacy (they are annotations, audited via the audit log).

Importer: extend `ImportTables.OrderedTables` / `ElectronDbImporter` mappings so existing Electron DBs populate the new columns (NULL-coercion counted, per existing policy).

---

## 4. Shared building blocks (build first, reused by all 7 pages)

| Block | Purpose | Replaces legacy |
|---|---|---|
| `PageScaffold` (header, school-year/cycle badge, theme toggle slot, import shortcut button) | consistent RTL page shell | `.header`, `data-import-shortcut` |
| `StatCard` / `StatCardRow` control (icon, value, label, optional click-to-filter) | stat tiles | `.staff-stat-card`, `.att-stat-card`, `.comp-stat-card`, `.report-stat-card` |
| `FilterBar` + debounced search box (150 ms teachers / 300 ms students) | filters | `FilterManager`, `gs-form-section` |
| `PagedDataGrid` (sortable headers, `ar` culture compare, page size param, pager with range text, empty/loading/error rows) | tables | `renderPaginationControls`, `.sl-table` |
| `DetailDrawer` / `ModalDialog` host | student card, teacher drawer | `.sl-modal`, `.detail-panel` |
| `ConfirmDialog`, toast (`IUserPrompts`/`IMessageService` – exist) | confirms | `showConfirm`, `showToast` |
| `PrintPreviewService` over `IReportRenderer` (QuestPDF, A4, letterhead from `SchoolIdentity`, count, school year, date, optional signature block) | print | `PrintSystem.preview`, `orientation-topbar-print.js` |
| `CsvExporter` (UTF-8 BOM, escape) | CSV | `shared/csv.js` |
| Charting: pick one WPF lib (**decision D1**: LiveCharts2 or ScottPlot; OxyPlot fallback) – needs bar, doughnut, radar, grouped bar | page 7 | Chart.js |
| `ArabicText` (exists in `Domain.Grading`) – normalization/sort | search/sort | `localeCompare('ar')` |
| `AffectedSectionsResolver` (Application) – timetable + `TeacherKeyResolver` + `TimetableSlots` (exist) | pages 4, 5, 6 | `timetable-utils.js` (`ttResolveTeacherKeys`, `ttGetPeriodEntries`) |
| **No-timetable fallback stub** (`NullTimetableQuery`): returns "no timetable data" so resolvers apply the legacy rule *keep every date, no affected sections* (§5.4). This is the explicit UI-unblocking seam: pages 4–6 can be built and UAT'd before the real `ITimetableQuery` adapter (Phase 1b) lands | pages 4, 5, 6 | `timetable.get` unavailable path |
| `SectionNameNormalizer` (strip `:[Gg]\d+$` group suffix) | pages 4, 5, 6 | inline regex |

---

## 5. Page plans

### 5.1 students-list  → extend existing `StudentsListView`
**Legacy behavior** (students-list.js): read-only list; `students.search(query, className, '', year)`; filters level (client, derived from class if missing), class, gender (`M`/`F`), search (name / Massar / birth date – birth date client-side); header sort (`ar` localeCompare, `#` unsortable); `PAGE_SIZE=25`; filter state in `sl_filters`; Ctrl+F focuses search; count badge; avatar colour from name hash; **student card modal**: identity, justified/unjustified absence hours, grade KPIs (general avg via `computeWeightedGeneralAverageResult` + stage rules + active cycle, subject count, grade count, max/min), per-subject averages and chips by semester, activity subjects `أنشطة مندمجة`, “full profile” link when Massar code; print = **all filtered rows** (A4, letterhead); import shortcut (`type=students&source=students-list`).

**Work**
1. `StudentQueryService.SearchAsync` → add `level`, `gender`, free-text incl. birth date (normalized `DateOnly` compare, PF-4), server-side sort whitelist, `PageSize` param (default 25 – PQ).
2. `StudentCardQuery` (new, Application): absence totals by type (`IAbsenceRepository`), grade breakdown via `Application.Grades.StudentAverages.ComputeWeightedGeneralAverage` + `SubjectAveraging` (both exist) — reuse, don't re-port.
3. VM: `Level/Gender/SearchText` props, debounce, sort command, `OpenCardCommand`, `PrintCommand` (disabled when 0 rows), `NavigateToProfile(code)`, filter persistence via settings store (replaces localStorage).
4. XAML: rebuild per §4 (filter section, count badge, 7 columns, card dialog); keep RTL.
5. Grade colour thresholds (≥16 / ≥14 / ≥12 / ≥10 / else) as a converter; gender mapping `M→ذكر`, `F→أنثى`, unknown `-`.
6. Delete: legacy page is read-only → **remove/hide Delete button** here (it belongs to students-register) — PF-5, confirm Q2.

**Tests**: query filter matrix (level/class/gender/text/birth-date), paging total=0→page 1 (PQ-4), card KPI parity vs golden values (reuse `dotnet/tools/GoldenGen`), print-all-filtered count.

### 5.2 teachers-list  → extend existing `TeachersView`
**Legacy behavior**: `teachers.getScoped(year,{includeReview})` (fallback `getAll`); stat cards (total, from ministry file, male, female, **surplus** – click toggles surplus-only); search across `full_name, full_name_fr, ppr, subject, specialty_subject, phone, cin` (debounce 150 ms); filters gender / subject (translated label) / cadre / source / function (teaching vs non-teaching: `function_title` contains `مدرس|enseignant|surnombre|فائض`); `PAGE_SIZE=20`, no sorting; source badge (`agent_xml→الوزارة`, `fet→FET`, else `يدوي`); institution-wide (`مشترك على مستوى المؤسسة`) / assigned (`مكلّف`) badges; add/edit form (name required; subject, phone, email optional; hidden id; cancel); delete with confirm; **detail drawer** (FR/AR name, cycle affiliations with remove for manual only / ministry immutable, assignments by cycle/level/section/subject/confidence/decision, manager scope controls, administrative / professional / personal / contact sections); **assignment review section** (admin/principal/developer only: confirm, reject, confirm-and-move-cycle, resolve ambiguous match; non-managers only see confirmed/active); affiliation add (cycle required, note ≤ 500) / remove (confirm); print grouped by specialty with surplus marks + signature column; import shortcut (`agent-xml`).

**Work**
1. Extend `Teacher` + `TeacherListItem` (§3); `TeacherService.List` → `TeacherQuery { Text, Gender, Subject, Cadre, Source, Function, SurplusOnly }` + `TeacherStats`.
2. Port exact predicates as pure, tested functions: `IsSurplus` (`is_surplus==1` or position/statut/function contains `surnombre|excédentaire|excedentaire|فائض`), `IsTeachingRole`, gender mapping (`1`/`ذكر`→M, `2`/`أنثى`→F), `translateSubject/Cadre/Grade` via `Pencil2.Application.Levels`/`ma-education-labels` equivalents.
3. `TeacherService.Add/Update` (trim name, school-year stamp, `active=1`); soft delete + audit (PF-1; legacy delete behavior backend-defined).
4. `AssignmentReviewService` (Confirm/Reject/ConfirmAndMove/ResolveAmbiguous) with role gate `admin|principal|developer`; reuse `AffiliationService` (add/remove manual, ministry immutable, note ≤ `ManualNoteMaxLength`=500).
5. VM split: `TeachersViewModel` (list/filters/stats/form) + `TeacherDetailViewModel` (drawer) + `AssignmentReviewViewModel`.
6. XAML: stats row, add/edit form, filter toolbar, grid (10 cols: #, PPR, name, subject, cadre, grade, rank, phone, source, actions), drawer, review section (visible only for managers).
7. Print: specialty-grouped list (A4), warn when empty.

**Tests**: predicate tables (surplus/teaching/gender), stats on unfiltered set, filter combinations, role gating for review & affiliations, ministry-affiliation removal rejected (`AFFILIATION_NOT_MANUAL`), soft-delete audit.

### 5.3 inspectors  → new page (`inspectors`)
**Legacy behavior**: table `inspectors`; `getAll(year)` ordered `last_name, first_name`; **backend stats** (total, active=`نشط`, distinct specialties, visits in current calendar month by `last_visit_date`) – not computed from the filtered list; inline add/edit form (last name*, first name*, specialty* (from `subjects.getAll`, trimmed/deduped/sorted, spreadsheet junk names filtered: `sheet, sheet1, feuil1, notes, notescc, note, ورقة1, ورقة`), phone, email, last visit date, status, notes); edit shows `تعديل: <name>`, cancel button, scroll to top; search over `last+first, specialty, email` (lowercase, **not** trimmed/normalized – PQ); filters status & specialty (from loaded rows); `PAGE_SIZE=20`; initials avatar + colour hash; delete confirm (legacy **hard delete** → PF-1 soft delete, `Inspector.DeletedAt` exists); write roles: all but `viewer`; no print/export/import; no cycle scoping; school-year change resets form & reloads.

**Work**
1. Extend `Inspector` (§3); keep `FullName` computed `last + " " + first`.
2. `InspectorService` (validate 3 required fields, update-whitelist: names, specialty, phone, email, status, last_visit_date, notes; viewer = read-only) + `InspectorStats` query.
3. `ISmallDomainRepository` Ef adapter for inspectors (+ stats SQL); `SubjectCatalog` (exists in `Domain.Grading`) feeds the specialty list.
4. `InspectorsViewModel` + `InspectorsView`; register in `PageRegistrations` (`"inspectors"`).
5. Also exposes `IInspectorLookup` for @mentions in daily report (§5.6).

**Tests**: required-field validation, viewer denied, stats (month boundary), specialty list sanitation, soft delete hides row, edit resets on delete of edited item.

### 5.4 staff-attendance  → new page (do **not** overload `StaffView`)
**Legacy behavior**: teachers from grades (`getFromGrades`) with fallback `getAll`; timetable via `timetable.get(year)`; form: type toggle (absence/late), subject filter, teacher*, **absence period** (`full_day`, `morning` 08–12, `afternoon` 14–18) for absence only, date (range `from→to` for absence only; `to ≥ from`; “N days” pill), reason (`رخصة, تكوين, لقاء تربوي, إضراب, بدون, أخرى` + dynamic `شهادة طبية` when `medical`), late-only arrival time + duration (1–480 min), notes; save → one record **per schedulable date** (dates where teacher has ≥1 lesson in the selected period; if no timetable/teacher match → every date kept); duplicates ignored and reported (“same teacher and date”), partial success reported; edit mode updates a single record; delete confirm; affected sections = timetable lessons for that weekday/period, group suffix removed, deduped, sorted; fallback to daily-report sections; filters (type, exact date); `PAGE_SIZE=20`; stat cards: absences/lates **of the current calendar month**, total = all year records.

**Work**
1. Entities/migration (§3); `StaffAttendanceService.Save(request)` returning `{Saved, Duplicates, SkippedDates}` and `Update/Delete` (soft delete + audit, PF-6). Conflict check = teacher identity + date + type (+ `absence_period` for absences), done in the repository inside the save transaction.
2. `AffectedSectionsResolver.GetSections(teacher, date, period)` + `GetSchedule(...)` (merge consecutive periods for same section) using `TeacherKeyResolver` (ID → exact → normalized → partial) and `TimetableSlots`; weekday map Sunday–Saturday (Arabic names).
3. `SchedulableDates(teacher, from, to, period)` (pure, tested).
4. VM: `StaffAttendanceViewModel` (type toggle, range pill, edit mode, filters, pager, stats) + view; keep `StaffView` only if Q1 says keep (rename to `StaffCheckInView`, remove from `staff-attendance` key).
5. Do **not** seed compensation rows on save — legacy seeds lazily from the compensation page (see 5.5); expose `ICompensationSeeder` for reuse.
6. `TeacherAbsence` (hours-based ledger) is untouched and unrelated to this page (§3).

**Preserved quirks**: PQ-A1 stats are month-scoped while total is year-scoped; PQ-A2 holidays not checked (only timetable presence); PQ-A3 `medical` reason mapped to `شهادة طبية`.
**Tests**: weekday/period selection, range with weekend skip, duplicate+partial save, no-timetable fallback keeps all dates, month-boundary stats, edit/delete.

### 5.5 compensation-tracking  → new page (`compensation-tracking`)
**Legacy behavior**: on load, **auto-seed** from `staff_attendance` absences in range: for each absent teacher/day → one `compensation_tracking` row per timetable lesson (section, `h1–h8`, time, subject) via `saveBatch` (insert-ignore on unique key); then pending rows (all) + completed rows per-day in range (cap 60 days); filters: date range (default today-30d → today), section, subject, teacher, status (default **pending**; `done`); consecutive slots of same teacher/date/section/subject **merged visually** (`CONSECUTIVE_SLOT_MAP`), mark-done applies to all underlying ids; `toggleCompensated(id, bool)` sets `compensated_date = today/null`; stats (total, pending, done computed **before** status filter), top-3 pending teachers (by teacher+subject) and top-3 pending sections; sort pending first then date desc; `PAGE_SIZE=20`; print (needs ≥1 row; columns date/section/teacher/subject/period/status).

**Work**
1. `CompensationService`: `SeedFromAttendance(range)`, `Query(filter)`, `SetDone(ids, done)`, `Stats`, `TopLists`, `MergeConsecutive` (pure; port `CONSECUTIVE_SLOT_MAP`).
2. Repository insert-ignore via the unique index (`INSERT OR IGNORE` / EF upsert-skip).
3. VM/View with filter section, 5 stat cards (two are top-3 lists), grid with merged rows + action (mark done/undo), pager, print.
4. **Seeding contract (resolves legacy's load-time side effect):**
   - *Trigger:* runs on first view load **and** on an explicit `RefreshCommand` (also fired when the date range changes); never on a timer. The legacy auto-seed-on-load behavior is preserved, but now it is a named command so it can be tested and surfaced (“تم توليد N حصة”).
   - *Transaction:* one transaction per seed call (whole range); partial failure rolls back and shows an error toast.
   - *Concurrency:* two page instances / the daily report seeding the same day are safe because the unique key + insert-ignore makes seeding idempotent; the service reports inserted vs ignored counts.
   - *60-day cap:* enforced in `CompensationService.Query` (completed rows older than 60 days from range end are not loaded, legacy-faithful), not in the view.
   - *Admin context:* skipped when the daily-report context is `administrative` (5.6).
5. **absence_period policy (PF-C1 → setting, default = preserve):** legacy ignores `absence_period` when seeding. Default keeps that (so counts match legacy/imported DBs); a setting `Compensation.HonorAbsencePeriod` (default `false`) enables the fix. Tests run **both modes** explicitly. Same setting governs the daily-report lost-hours loop (5.6) so the two pages never disagree.
6. Late records never seed rows.

**Tests**: seeding idempotence (run twice → no duplicates; counts reported), concurrent seed from two services, merge of h1+h2, mark-done on merged group, stats before status filter, 60-day cap in the service, top-3 ordering ties, both `HonorAbsencePeriod` modes (morning-only absence → 8 rows vs 4).

### 5.6 staff-daily-report  → new page (`staff-daily-report`)
**Legacy behavior** (`dailyReport.getData(date,{schoolYear,cycleCode})`): date picker + load; report context (active cycle/session); stat cards (absent teachers, lates, affected sections, lost hours, compensated `done/total`); **absences table** (teacher, normalized subject, schedule periods, reason+notes, affected sections, linked-session cycle label – fallback `غير محدد — لم تُربط الحصة بسلك في جدول الحصص`) with dedup by teacher id or name+subject; **affected sessions needing compensation** grid (screen-only); **tardiness table**; **compensatory hours by section** (1 timetable slot = 1 lost hour, per section + absent teachers set; hours sum → stat); **سجل اليوم (tags/events)**: add/edit/delete notes with tag type (18 types from `system-tag-types.js`), contextual detail label (`TAG_DETAIL_CONFIG`), event time (stored as `time::HH:MM|title`), note text with **@mention** autocomplete (teachers ≤8, inspectors ≤4, subjects ≤4, all sections; only mentions still present in text are saved; one note = one general row + one row per mention sharing `note_group` UUID); edit replaces group/tag/legacy event; print layout (title, date, context, absences + tardiness + tags, signature block الناظر(ة) / المدير(ة)); auto-persists detailed sessions with `compensation.saveBatch` unless `reportContext.administrative`.

**Delivered in two slices (shipped and UAT'd independently):**

- **7a — Aggregates + print:** date/context controls, 5 stat cards, absences table, affected-sessions grid, tardiness table, compensatory-hours-by-section, read-only «سجل اليوم» list of existing tags, QuestPDF print with signature block, auto-persist of detailed sessions (seeding contract from 5.5).
- **7b — Tags + mentions:** add/edit/delete note form, tag-type list + `TAG_DETAIL_CONFIG`, event time encoding, `@mention` autocomplete, `note_group` semantics. Depends on inspectors (Phase 4) and on the tag repository.

**Work**
1. **7a** `DailyReportService.Build(date, schoolYear, cycleCode)` → `DailyReportDto` (absences, tardiness, sections, hours, compensation counts) using `StaffAttendanceService`, `AffectedSectionsResolver`, `CompensationService.SeedForDate`.
2. **7a** View: date controls, 5 stat cards, sections; QuestPDF template for print incl. signature block; screen-only sections excluded from print (`no-print` equivalent flag).
3. **7b** `TagNoteService` (Save/Edit/Delete by group; mention parsing; time encoding helpers `time::HH:MM|title` kept for import compatibility) + `SystemTagTypes` constant list (18 keys/labels) + `TagDetailConfig`.
4. **7b** `MentionIndex` (teachers, sections, inspectors, subjects) + VM autocomplete popup (substring match, limits above); WPF `MentionTextBox` behavior.
5. **PF-D1 → setting, default = preserve**: legacy can double count when several timetable keys match the same lesson; dedupe individual sessions only when the setting `DailyReport.DedupeSessions` is on (default off; tests run both). **PQ-D1**: `absence_period` handling follows the same `Compensation.HonorAbsencePeriod` setting as 5.5.

**Tests**: 7a — dedupe key, lost-hours per section (both flag modes), cycle-label fallback, print excludes screen-only sections, administrative context skips seeding. 7b — tag note group create/edit/delete (+ legacy event replace), mention filtering of removed `@name`, time-detail round-trip.

### 5.7 tracking-teachers-performance  → new page (`tracking-teachers-performance`)
**Legacy behavior**: inputs `grades:getAll` (cycle-scoped, year), `absences`, `system_tags`, `teachers`, `compensation_tracking`, `support_sessions`; filters subject → semester → teacher (teacher list derived from filtered grades, keyed `id:` else `name:`, invalid/placeholder names sanitized, first teacher auto-selected), Analyze / Reset / Print preview, CSV export. **Formulas** (equal weight, **no coefficients**):
- avg = Σgrade/count; pass rate = count(≥10)/count·100; students = distinct id→code→name; sections = distinct; sem1/sem2 avg, diff = sem2−sem1 (null if either missing).
- rating: Excellent avg≥14 & pass≥85; Good ≥12 & ≥70; Acceptable ≥10 & ≥50; else Needs support.
- rank among peers (same sole subject else all): avg desc, then pass rate desc; benchmark% = round(count(peer.avg ≤ teacher.avg)/peerCount·100) (100 if single).
- improvement/decline: group by student+subject, exam number from `فرض N`, ≥2 exams, delta=last−first (order by exam no., created_at); student mean delta >+0.5 improved, <−0.5 declined, else stable.
- charts: section bars (≤10 sections, 0–20), distribution doughnut (16–20 ممتاز, 14–16 جيد, 12–14 حسن, 10–12 مقبول, 0–10 غير كافٍ; 20 included), semester compare (selected teacher or top-15 |diff|), radar 0–100: avg·5 (max 100), pass rate, consistency `(1−σ/10)·100` (population σ, clamp), sections·20 (max 100), semester progress `50+diff·10` (clamp, 50 if null).
- Compensation & support block: filter by exact trimmed teacher name; done/pending counts, completion % = round(done/(done+pending)·100), pending badge (0 none, 1–2 follow-up, >2 intervention), support sessions count/hours/distinct sections, bars top-6 sections.
- Inspections & activities: `system_tags` matched by id or normalized name, dedup by `note_group`, newest first, `tag_key=='inspection'` ⇒ inspection else activity, details `time::HH:MM|title`.
- Export CSV `الأستاذ, المادة, الأقسام, التلاميذ, المعدل, نسبة النجاح, التصنيف, فرق الدورتين`, sorted pass desc then avg desc, filename `tracking-teachers-performance-YYYY-MM-DD.csv`, BOM; print A4 portrait with teacher in title.

**Work**
0. **Design task (gate, before coding):** grade rows must carry teacher identity. Verified: `Domain.Grading.GradeRecord` + `IGradeStore` currently expose no `teacher_id/teacher_name`. Decide and record in `decisions.md`: (a) add `TeacherId/TeacherName` to `GradeRecord` + `grades` columns and populate them from the Electron import (preferred, legacy-faithful), or (b) derive via section+subject join against `teacher_teaching_assignments`/timetable (not legacy-faithful, ambiguous when several teachers share a section/subject). Also add an `IGradeStore.ListByYearAsync(year, cycle)` (unpaged, `AsNoTracking`) — current port only has paged/by-student reads.
1. `TeacherPerformanceService` (Application, pure + tested): `BuildRows`, `Rate`, `Rank`, `Benchmark`, `StdDev`, `Distribution`, `TrendClassification`, `RadarScores`, `CompSupportSummary`, `ActivitySummary`; `TeacherNameSanitizer` (numbers, placeholders, note/observation labels).
2. Data access: `IGradeStore` (with step 0), `ICompensationRepository`, `ISupportSessionReader`, `ITagRepository`.
3. VM `TeacherPerformanceViewModel` (filters cascade, `AnalyzeCommand`, `ResetCommand`, `ExportCommand`, `PrintCommand`, loading overlay, state line, empty/error text) + view with 4 collapsible blocks (`Expander`) and charts (D1).
4. Remove legacy defects knowingly: `renderKpisBySubject` is unused and its “weighted” label is unweighted (PQ-P1: skip port); teachers/tags/compensation are not cycle-filtered (PQ-P2: keep, mitigated by name match; flag Q4).
5. Replace old `TeacherPerformance` entity usage (not used by this page).

**Tests**: golden-value tests from the legacy JS (extract functions into `GoldenGen` fixtures): rating thresholds, bin edges (10, 12, 14, 16, 20), rank tie-break, benchmark with 1 peer, σ=0, trend ±0.5 boundaries, CSV header/BOM/filename, sanitizer cases.

---

## 6. Phasing and dependencies

**Governing principle (applies to every PQ/PF decision, incl. Q3/Q4):** *preserve legacy behavior by default so counts match legacy/imported databases; any fix ships behind a named setting, defaults to off, and its tests run in both modes.* Exceptions are the security/data-safety fixes already in the migration docs (soft delete + audit, PF-1/PF-6, `DateOnly` parsing, PF-4) and the read-only students list (PF-5, pending Q2).

```
Phase 0  Foundation spike ────── (parallel with 1a) chart lib decision D1 + one PagedDataGrid prototype + one QuestPDF RTL print proof;
                                  then shared blocks (§4), Strings.resx keys, NullTimetableQuery stub
Phase 1a Master-data layer ───── regenerated baseline (teachers, inspectors, review fields) + Ef adapters for ITeacherRepository,
                                  IAffiliationRepository, inspector part of ISmallDomainRepository; importer mappings; round-trip tests;
                                  update tests referencing replaced entities. UNBLOCKS 2, 3, 4
Phase 1b Transactional layer ─── staff_attendance, compensation_tracking, system_tags, support_sessions, grades.teacher_*;
                                  IStaffRecordsRepository, tag repo, ITimetableQuery + IGradeStore adapters, IReportRenderer. GATES 5+
Phase 2  students-list ───────── independent (needs only Phase 0); validates §4 controls
Phase 3  teachers-list ───────── depends on 1a
Phase 4  inspectors ──────────── depends on 1a; small
Phase 5  staff-attendance ────── depends on AffectedSectionsResolver; runs on NullTimetableQuery until 1b timetable adapter lands
Phase 6  compensation-tracking ─ depends on 5 (seeding) + 1b compensation repo
Phase 7a daily-report aggregates+print ─ depends on 5, 6
Phase 7b daily-report tags+mentions ─── depends on 4 (inspectors), 7a, tag repo
Phase 8  tracking-perf ───────── depends on 1b grade teacher-identity design task (§5.7 step 0), 6, 7b (tags), support sessions
Phase 9  Hardening ───────────── parity doc, UAT script, sidebar/permission check, a11y/RTL pass, print visual review
```
Critical path: **0 ∥ 1a → (2 ∥ 3 ∥ 4) ; 1b → 5 → 6 → 7a → 7b → 8.** Phases 2–4 do not wait for 1b.

Per phase task template: domain → port → service+tests → Ef adapter+round-trip test → VM+tests → XAML → register page → remove placeholder → parity-doc rows → `dotnet build` + `dotnet test` green.

---

## 7. Integration checklist (every page)

- [ ] `PageRegistrations.All` entry (pages 3, 5, 6, 7 are new; 4 repoints from `StaffViewModel`); DI registration in `AppComposition`; `CompositionTests` resolves the VM.
- [ ] Permissions already in `Navigation.cs`; verify `viewer` is read-only on write actions.
- [ ] Sidebar placement (already in `SidebarMenu`) – confirm label strings in `Strings.resx` / `Strings.fr.resx`.
- [ ] School year + active cycle come from `ActorContext`/settings (never from the view); cycle scoping per page as documented above.
- [ ] RTL layout, keyboard (Ctrl+F on students, Esc closes drawers), focus order, screen-reader names (legacy has aria labels).
- [ ] Empty / loading / error states with the legacy Arabic copy.
- [ ] Import shortcuts: students → ImportCenter `students`, teachers → `agent-xml` (navigate with source context; see `import-destination-context-plan.md`).
- [ ] Dark/light theme (`Theming/Themes.xaml`) – no hard-coded colours; use semantic resources (success/warning/danger/info surfaces used by legacy stat icons).
- [ ] Audit rows for create/update/delete; soft delete where entity supports it.

## 8. Definition of done

1. Behavior parity checked against the legacy JS function list in §5 (parity doc `parity/staff-and-students-lists.md` with channel→use-case map, PQ/PF items).
2. Unit + repository + VM tests pass: `dotnet test dotnet\Pencil2.sln -c Release`. Baseline (362/362) must be green **after the planned test updates for replaced entities** (`StaffAttendanceDay`, `CompensationEntry`, `TeacherPerformance`, and `StaffViewModel`/repo tests that reference them). Those updates are made in the same PR as the entity replacement (Phase 1a/1b) and listed in the PR description, so a red-then-fixed test is on plan, not a regression; any *other* test going red is a regression.
3. `dotnet build dotnet\Pencil2.sln -c Release` has 0 errors/warnings-as-errors (`Directory.Build.props`).
4. Manual UAT against a synthetic DB (`dotnet\tools\SyntheticDb`) and one imported Electron DB: each page opens, filters, CRUD, print preview PDF renders RTL Arabic with bundled font.
5. `docs\dotnet-migration\status.md` updated (remove fail-closed placeholders that are now real).

## 9. Risks

| Risk | Mitigation |
|---|---|
| Timetable adapter (`ITimetableQuery`) still a placeholder – blocks pages 4–7 | Phase 1b builds it; until then `NullTimetableQuery` (legacy no-timetable fallback) keeps pages 4–6 usable; golden tests for `TeacherKeyResolver` already exist |
| Phase 1 was the critical-path hot spot | Split into 1a (master data, unblocks 2–4) and 1b (transactional/timetable/grades) |
| Entity replacement (`StaffAttendanceDay`, `CompensationEntry`, `TeacherPerformance`) touches existing tests/VMs (`StaffViewModel`) | Baseline regenerated in the same PR; compile-driven cleanup; planned test updates listed in the PR (DoD §8.2); keep old types only if Q1 = keep |
| `GradeRecord` has no teacher identity → page 7 not a free read | Design-task gate §5.7 step 0 before Phase 8; add `teacher_id/name` to `grades` + importer |
| R-name: `compensation_tracking` unique key uses `teacher_name` (legacy-faithful); renames after seeding duplicate rows | Accept for parity; resolve teacher by id first in seeding; log rename-collision count; revisit with owner |
| Chart lib adds a dependency + RTL quirks (radar/doughnut) | Spike in Phase 0 (D1) before page 7 |
| Name-matching of teachers (ID/exact/normalized/partial) can mis-attribute sessions | Reuse `TeacherKeyResolver`; surface unmatched teachers in a warning line instead of silently skipping |
| Legacy quirks that look like bugs (PQ-A1/A2, PQ-D1, PQ-P2) | Governing principle §6: preserve by default; fixes behind settings (`Compensation.HonorAbsencePeriod`, `DailyReport.DedupeSessions`), tested in both modes |
| Large data volumes (grades ≫ 10k) in performance page | Aggregate in SQL/Application with `AsNoTracking`; run analysis off the UI thread with the loading overlay |

## 10. Open questions for the owner

- **Q1** Keep the existing check-in/check-out `StaffView` (day presence) as an extra page, or drop it in favor of absence/late records?
- **Q2** `students-list` is read-only in legacy – remove the Delete button from the .NET list (delete stays in students-register)?
- **Q3** (policy Q3+Q4 together, §6 principle) Legacy-bug fixes — `absence_period` honored in compensation seeding/lost hours (PF-C1), session dedupe (PF-D1) — default **off** behind settings. Confirm the default, or flip to on?
- **Q4** Performance page: legacy does not cycle-filter teachers/tags/compensation. Preserve (default, under the same principle) or filter by active cycle?
- **Q5** Inspector delete: soft delete with audit (proposed) vs legacy hard delete?
- **Q6** Chart library choice (D1) and acceptable new NuGet dependency (resolved by the Phase 0 spike).
- **Q7** Student card: reuse the full `StudentProfileView` (page 11 in `inventory/pages.md`) instead of a separate modal?
- **Q8** Migration approach: regenerate `0001_Baseline` (proposed, matches `status.md`) vs additive `0002_MasterData` + `0003_StaffTransactions`.
- **Q9** `TeacherAbsence` (hours ledger, `teacher_absences`) coexists with `staff_attendance`; confirm no synchronization between them (legacy has none).
- **Q10** Compensation seed trigger: view-load + explicit `RefreshCommand` (proposed) vs explicit command only.
- **Q11** Filter persistence (students `sl_filters`): per-user settings key in the settings table (proposed) vs per-user local config file.
- **Q12** Delete semantics: soft delete + audit for teachers, inspectors, attendance (proposed); compensation rows never deleted; tag notes hard-deleted by group.
