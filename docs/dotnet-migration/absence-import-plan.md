# Import Center: absences (سجل الغياب) import plan

Status: proposed (2026-10-27), user decisions recorded in §6. Not implemented.
Audience: the implementing agent.
Scope: `dotnet/` only. The legacy app (`D:\Projects\gestionScholaire3`) is reference, never edited.

Inputs:
- Current .NET code (verified 2026-10-27).
- Massar report `massar-absence-import-analysis.md` (workspace root), cited as "Massar report §n".
- Legacy `settings-imports.html` + `js/pages/settings-imports.js` `importAbsences()` (L3436-3761) and
  `js/import-center/import-type-check.js` (absence signature, L141-210).
- Four real Massar exports in `C:\Users\cheka\Downloads` (contain real student PII: never copy them into the repo;
  tests build synthetic workbooks with the same layout).

## 0. Why the card does not work today

The card is not broken: nothing exists behind it.

| Item | State | Location |
|---|---|---|
| Card "سجل الغياب" | Created, then disabled by `ApplyCommitterAvailability()` because no committer has `Kind == Absences`. Caption `IMPORT_UNAVAILABLE` (or `STUDENTS_REQUIRED` when no students). | `src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs` L527-534, L561-577, L707-716 |
| Reader / validator / committer | None registered for `ImportKind.Absences` | `src/Pencil2.App/Services/AppComposition.cs` L147-163 |
| Massar template | No absence entry in `massar-templates.json`; generic readers would fall back to the student template | `src/Pencil2.Application/ImportCenter/MassarTemplateMatcher.cs` |
| Card counter | No record count, not refreshed, `Absence` not in recent-import audit types | `ImportCenterViewModel.cs` L683-725, L732 |
| Validator exception code | No `Absences` case, falls back to `IMPORT_UNAVAILABLE` | `src/Pencil2.Application/ImportCenter/ImportPipeline.cs` L502-509 |
| Tests | `CardsWithoutACommitterAreDisabledWithAReason`, `SelectCardCommandRejectsDisabledCards` assert the card stays disabled | `tests/Pencil2.App.Tests/ImportCenter/ImportCenterViewModelTests.cs` |

Blocking rules in the reusable write path (`src/Pencil2.Application/Absences/AbsenceService.cs`):
- `ValidateRow` caps `Hours` at 24 (L393). Monthly totals exceed that (observed: 12 h for one student in one
  month, 85 h on a class line).
- `SaveBulkAsync` throws on the first unknown student code, aborting the whole batch (L155-160).
- `ReplaceByYearAsync` deletes the whole year+cycle; wrong for a one-class / one-month file.
- Upserts never clear a value: a re-export where an absence became 0 (justified later, corrected) keeps the old row.

## 1. The four Massar files (verified by opening them)

Storage is one row per (student_code, month, school_year, absence_type) with `Days` and `Hours`
(`AbsenceEntityConfiguration` unique partial index). Every layout below reduces to that shape:
per student, per month, `{justified days, justified hours, unjustified days, unjustified hours}`.

### 1.1 L1 – monthly entry template `export_abs_mois_<M>.xlsx` (Massar report §7)

- Sheet `Data` (only sheet), rows 1-2 and column A hidden, protected.
- Identity row 2: `C2` school code (`10401E`), `E2` class GUID, `F2` month, `G2` Massar year id (`19`),
  `H2` nefstat (`2A…` = collège, `3A…` = qualifiant), `I2` session.
- Labels: `D5` school name, `G5` year `2026/2027`, `D6` level, `G6` class (`1APIC-2`), `D7` month name.
- Headers rows 9-10; data from row 11: `A` internal id, `C` Massar code, `D`/`E` names,
  `F` justified days, `G` justified hours, `H` unjustified days, `I` unjustified hours.
- Blank ≠ 0: a not-yet-entered month has F-I blank. Blank cells are "no data" and must not write anything.
- Detection: sheet `Data` + `E2` is a GUID + `F2` in 1..12 + row 10 `F10..I10` = `عدد الأيام/عدد الساعات`.

### 1.2 L2 – class monthly summary (day grid) `export_abs_classe_<GUID>_mois_<M>.xlsx`

- Sheets `Data` (visible) and `Style` (hidden, ignore). No hidden identity row.
- Labels: `N1` `ملخص الغياب الشهري للمؤسسة`, `C5` school, `H5` year, `C6` level, `H6` class, `C7` month name.
  Class GUID and month number are in the file name only.
- Legend: `AA4` `غير مبرر` with red swatch `AE4` (`FFFF0000`); `AA5` `مبرر` with yellow swatch `AE5` (`FFFFFF00`).
- Row 10: `A` rank, `B` Massar code, `C`/`D` names, `E..AI` = days 1..31, `AJ10:AM10` merged `المجموع`.
- Row 11 under the totals: `AJ` يوم (red), `AK` يوم (yellow), `AL` ساعة (red), `AM` ساعة (yellow), so
  `AJ` unjustified days, `AK` justified days, `AL` unjustified hours, `AM` justified hours.
- Data from row 12; totals are explicit `'0'` text when there is no absence.
- The file is a month-to-date snapshot. Importing it overwrites that class-month with the latest totals.
  Re-importing the same or a newer file is idempotent.
- Only the `المجموع` columns are imported; day cells are ignored. Daily absence is not a file exchange: in Massar
  it is entered by hand on the daily screen (user, 2026-10-27), and in this app it is entered by hand too (Phase C).
- Detection: sheet `Data` + row 10 `E10..AI10` = 1..31 + `AJ10` = `المجموع`.

### 1.3 L3 – class yearly summary `export_abs_classe_<GUID>_mois_.xlsx`

- Sheet `Data` (+ empty `Feuil2`, `Feuil3`). Title `G2` `ملخص الغياب السنوي للمؤسسة`.
- Labels: `D6` school, `G6` year, `D8` level, `G8` class.
- Row 12: `B` rank, `D` Massar code, `E`/`F` names, then month blocks of 4 columns headed by Arabic month names:
  `G` شتنبر, `K` أكتوبر, `O` نونبر, `S` دجنبر, `W` يناير, `AA` فبراير, `AE` مارس, `AI` أبريل, `AM` ماي, `AQ` يونيو,
  `AU` المجموع (ignored). Row 13 `مبرر`/`غير مبرر`, row 14 `الأيام`/`الساعات`.
- Each block: `+0` justified days, `+1` justified hours, `+2` unjustified days, `+3` unjustified hours.
- Data from row 15, one row per student → 10 (student, month) entries per row.
- Parse blocks from the row-12 month labels, not fixed offsets (July may appear later in the year).
  Legacy `positionalMode` uses fixed offsets; keep it only as a cross-check in tests.
- Detection: row 12 contains ≥ 2 Arabic month names + row 13 `مبرر`/`غير مبرر` + Massar codes in the code column.
- Verified on 35 real files (`D:\Projects\gestionScholaire3\المعطيات\الغياب`, year 2025/2026, 1,233 students):
  - identical layout in all 35: code in `D`, month blocks at `G,K,O,S,W,AA,AE,AI,AM,AQ`, totals at `AU`;
  - every value is a non-negative integer, never blank, never text other than digits;
  - for every student the 10 month blocks sum exactly to the `AU..AX` totals (use this as a reader self-check;
    a mismatch means a wrong column map → `TEMPLATE_UNKNOWN`);
  - non-zero cells: unjustified hours 3,703, justified hours 228, unjustified days 43, justified days 17;
  - per-month maxima: justified hours 116, unjustified hours 102, unjustified days 13, justified days 7.
    This confirms the current 24 h cap is wrong for monthly rows.
  - Days and hours are independent counters (hours > 0 with days = 0 is the common case), so a row is written when
    either is > 0. Legacy only wrote rows with hours > 0 and dropped days-only absences; do not copy that.

### 1.4 L4 – establishment summary `export_abs_etab_<GUID>_mois_.xlsx`

- Same grid as L3 but rows are classes (`B` level, `E` class), no student codes. Sample: one line `1APIC-1`.
- Not importable: storage is per student. The reader detects it and fails with a dedicated code
  `ABSENCE_SUMMARY_NOT_IMPORTABLE`: "هذا ملخص على مستوى الأقسام ولا يحتوي على التلاميذ. صدّر ملف القسم من مسار".

Anything else → `TEMPLATE_UNKNOWN` with a detail listing the three supported Massar exports.

## 2. Write semantics (decided here)

- Scope of a file = the (student, month) pairs it contains. Nothing outside that scope is touched: no year-wide
  delete, `ReplaceByYearAsync` is not used.
- Per (student, month, type):
  - both days and hours blank (L1 only) → skip, keep stored value;
  - both 0 → soft-delete the stored row if one exists ("cleared");
  - otherwise → upsert `Days`, `Hours`, `Month` = plain month number (`"10"`, same as manual entry),
    `AbsenceDate` = null, `Reason` = `null`.
- Massar is authoritative for the months it covers (confirmed by the user 2026-10-27). Manual rows for the same
  key are overwritten; preview shows a warning count `MANUAL_ROWS_OVERWRITTEN`.
- Monthly bounds (rows without a date): days 0..31 in steps of 0.5, hours 0..300 (observed max 116).
  Dated rows keep 0..24 / 0..31.
- Unknown or foreign-cycle students are rejected per row in preview; they never abort the commit.
- One commit = one unit of work per file. Re-importing a file is idempotent.

## 3. Implementation phases

### Phase A – single-file import of L1/L2/L3 (makes the card work)

A1. Reader `src/Pencil2.Infrastructure/ImportCenter/Readers/MassarAbsenceReader.cs` (+ `MassarAbsenceLayout.cs`)
- `IKindImportReader`, `Kind = Absences`, ClosedXML (same as `NotesCcReader`), `.xlsx` only, ignores `~$` files.
- Detects L1/L2/L3/L4 as in §1; picks sheet `Data` by name.
- Emits one `ImportRow` per (student, month), `RowNumber` = Excel row. Values:
  `code`, `massar_id` (L1 column A), `full_name`, `level`, `section`, `month`, `justified_days`,
  `justified_hours`, `unjustified_days`, `unjustified_hours` (raw text, null when blank).
- Metadata: `absence.layout`, `absence.month` (L1/L2), `absence.classGuid` (L1 `E2`, else file name),
  `absence.nefstat`, `absence.session`, `school_code` (L1 `C2`), `school_name`, `schoolYear`, `level`, `section`.
  These keys feed the existing generic preflight (school year Block on mismatch, school name review, cycle from
  per-row `level`; add an nefstat `2A`/`3A` check when present).
- L2 month: file name `_mois_<M>` first, else map `C7` month name. If they disagree → `TEMPLATE_UNKNOWN` detail.
- L2 type mapping: read legend swatch colours and map `AJ..AM` by fill + row-11 label; fall back to the fixed
  order in §1.2 when fills are missing.
- Stop at 5 consecutive empty code cells (same rule as NotesCC).

A2. Validator `src/Pencil2.Application/ImportCenter/Absences/AbsencesValidator.cs` (`IKindImportValidator`)
- Resolves codes in the active year (batched, via `IAbsenceStudentResolver.ResolveManyAsync`).
- Rejects: `UNKNOWN_STUDENT`, `FOREIGN_CYCLE`, `INVALID_ABSENCE_NUMBER` (non-numeric, negative, not a 0.5 step),
  `ABSENCE_OUT_OF_RANGE`, `DUPLICATE_STUDENT_MONTH`, `INVALID_MONTH`.
- Warnings: `SECTION_MISMATCH` (stored section ≠ file class), `MANUAL_ROWS_OVERWRITTEN`, `ROSTER_GAP` (students of
  that section missing from the file; info only).
- Diff against stored rows (like `GradeDiff`): new / changed / unchanged / cleared / skipped-blank, exposed on the
  review so the preview can show "old → new".
- `CanCommit` when at least one valid change and no blocking file-level check.

A3. Service + repository
- `AbsenceService.ImportMonthlyAsync(string schoolYear, IReadOnlyList<MonthlyAbsenceWrite>, ct)`: requires
  `Capability.AbsencesWrite`, cycle from actor, one unit of work, returns applied/cleared/skipped.
- `IAbsenceRepository.ApplyMonthlyBatchAsync(...)` in `EfAbsenceRepository`: same owner/cycle guard as
  `UpsertBatchAsync`, plus soft-delete for cleared keys. Does not throw on unknown codes (validator already
  filtered them; return skipped instead).
- `ValidateRow`: monthly bounds from §2 when `AbsenceDate` is null.

A4. Committer `src/Pencil2.Application/ImportCenter/Absences/AbsencesCommitter.cs`
- Re-validates staged rows, maps to `MonthlyAbsenceWrite`, calls the service, writes an `ImportRun` audit entry
  (entity type `Absence`, layout, class, month(s), counts).

A5. Wiring and UI
- Register reader, validator, committer in `AppComposition.cs`.
- `ImportPipeline`: add `ImportErrorCodes.AbsencesUnavailable` to the validator-exception switch; add
  `ABSENCE_SUMMARY_NOT_IMPORTABLE`.
- Card: filter `Massar (*.xlsx)|*.xlsx`; record count label `سجل غياب` + `showStatus: true`; count via a new
  `AbsenceService.CountAsync(year)` in `RefreshCardsAndCountsAsync`; add `Absence` to `LoadRecentImportsAsync`.
- Preview panel: layout name, class, month(s), diff counts, rejects/warnings (reuse the existing review list).
- `Strings.resx` / `Strings.fr.resx`: new error and warning keys; card description mentions the three Massar files.

A6. Tests (synthetic workbooks built with ClosedXML in the test, no real names/codes)
- Reader: L1 blank template, L1 filled, L2 zeros, L2 with totals, L3 multi-month, L4 rejected, unknown sheet,
  month name/file-name disagreement, lock file, hidden `Style` sheet ignored.
- Validator: unknown student is a row reject (not batch abort), foreign cycle, hours > 24 accepted for a month,
  0.5-day steps, duplicate rows, section mismatch warning, diff counts.
- Service/repository (SQLite, `Pencil2.Infrastructure.Tests`): blank skips, zero clears, re-import idempotent,
  newer L2 snapshot overwrites, other months/students untouched, cycle isolation.
- VM: update the two tests that assert the card is disabled; card enabled when students exist; counter refresh.
- Run `pwsh -File dotnet/build.ps1` (warnings as errors + all tests).

### Phase B – several files at once (all classes)

- Absences card allows multi-select and drop of several files.
- The VM previews each file through the same pipeline sequentially and shows one line per file:
  layout, class, month, valid/rejected counts, status.
- Same class + month twice in one selection → keep the newest file (mtime), warn on the other.
- "Import all valid" commits file by file (one unit each); a failed file does not roll back the others; final
  toast with totals. Keep it separate from the Grades batch code (`ImportCenterViewModel.Batch.cs` is NotesCC
  specific).

### Phase C – per-day detail (required: user confirmed 2026-10-27 that per-day detail is needed)

Problem: the `absences` upsert key `(student_code, month, school_year, absence_type)` has no date, so every dated
row of the same month and type collapses into one. This already breaks manual per-day entry and certificate
expansion (`AbsencesViewModel.ExpandCertificate` produces one row per day; the batch upsert keeps only the last).

Design: keep `absences` as the monthly totals table and add a separate day-detail table. Changing the existing key
instead would make every `SUM(hours)` reader (stats, per-student summary, analytics, letters) double-count months
that have both a Massar total and day rows.

C1. Schema (EF migration, with downgrade)
- New entity `AbsenceDay` → table `absence_days`, one row per (student, date), matching the Massar daily screen:
  `id`, `student_id`, `student_code`, `absence_date` (required), `is_full_day` (Massar `يوم`), `slots` (sorted
  hour slots out of the 11 slots `8-9 … 18-19`), `hours` (= number of slots), `absence_type` (Massar `نوع الغياب`),
  `reason`, `source` (`manual` | `certificate`), `school_year`, `cycle_code`, `created_at`, `deleted_at`.
- Unique partial index `(student_code, absence_date, school_year) WHERE deleted_at IS NULL`;
  index `(school_year, cycle_code, absence_date)`.
- New table `class_session_status`: `(section, date, slot, status, school_year, cycle_code)`, `status` =
  `not_held` (`حصة غير منجزة`) | `no_absence` (`لا يوجد غياب`). This is the Massar `تتبع الحصص` block.
- Data migration: copy existing `absences` rows that have `absence_date` into `absence_days` with
  `source = manual` (best effort: collapsed days cannot be recovered). Monthly rows are untouched.

Day rows come only from manual entry (daily screen below, certificate expansion). No import writes them.

C2. Ownership rules between the two tables
- Monthly totals (`absences`) stay authoritative for all existing reports. No existing reader changes.
- Saving a day recomputes that student/month/type total in `absences` from the day rows: hours = number of
  checked slots, days = count of full days. Assumption to confirm in testing: a full day adds 1 day and no hours,
  as Massar stores days and hours as separate counters.
- Any Massar import (L1, L2, L3) updates monthly totals only and keeps day rows. Massar wins on totals, as decided.
  Preview warns `DAY_DETAIL_DIFFERS` when stored day rows for that student/month no longer match the new totals.
- Certificate expansion writes justified full-day rows in `absence_days`. This fixes the collapse bug.

C3. Daily entry screen (new page "الغياب اليومي", modelled on the Massar daily screen)
- Filters: level → class (from the students table), day (date picker, default today).
- `تتبع الحصص` block: per slot, checkboxes `حصة غير منجزة` and `لا يوجد غياب`, saved to `class_session_status`.
- Student grid: Massar code, name, `نوع الغياب` (justified / unjustified, plus optional reason), `يوم` checkbox,
  one checkbox per slot `8-9 … 18-19`. Checking `يوم` checks and locks all slots of that row.
- When a FET timetable is imported, slots with no lesson for that class on that weekday are greyed out.
  Without a timetable, all slots are enabled.
- Save = one unit of work for the class/day: upsert checked students, soft-delete unchecked students that had a
  row, recompute monthly totals for the affected students, write `class_session_status`.
- Refuses future dates and configured holidays (reuse the `AbsenceRanges` holiday set). Requires
  `Capability.AbsencesWrite`; cycle comes from the actor.
- Keyboard: arrow keys move between cells, space toggles; accessible name "<student> – <slot>".

C4. Consumers
- `AbsenceWeeklyViewModel` reads `absence_days` instead of dated `absences` rows.
- Absences page shows day detail for a student/month when present.

C5. Tests
- Migration up/down on a database with dated and undated rows.
- Two days in one month keep two day rows and a correct monthly total.
- Full day locks slots; unchecking a student removes the day row and lowers the total.
- Future date and holiday are refused; foreign-cycle student is refused.
- Massar L3 import keeps day rows, overwrites totals, raises `DAY_DETAIL_DIFFERS`.
- Weekly sheet shows marks from `absence_days`.

### Phase D – optional

- Stale-snapshot guard: warn when an L2 file is older than the last import of the same class-month.
- Undo of the last absence import (snapshot the overwritten rows in the audit batch, like grades undo).

## 4. Out of scope

- Writing back to Massar (export template generation, `/ImportFile`). Massar report §11 rules apply if that is
  ever added.
- CSV / `.xls` absence files and free-form spreadsheets (legacy header-alias mode). Can be added later behind the
  same validator.

## 5. Acceptance checks

- With students imported, the "سجل الغياب" card is enabled and accepts each of L1, L2, L3; L4 gives the summary
  message; any other workbook gives `TEMPLATE_UNKNOWN`.
- Importing a class's L2 file twice gives the same stored state; importing a newer one updates only that
  class-month.
- On the daily entry page, two absent days in one month give two day rows and the correct monthly total; a later
  Massar import replaces the total and keeps the day rows.
- A student who was absent then had the absence cleared in Massar ends with no stored row for that month/type.
- One unknown student code in a file produces one reject and the rest commits.
- The card counter and recent-imports list update after commit.
- `build.ps1` passes.

## 6. Decisions and remaining question

Decided by the user (2026-10-27):
- Massar imports overwrite manual entries for the same student/month/type (§2).
- Per-day detail is needed → Phase C is in scope.
- Daily absence is never exported or imported; it is entered by hand (Massar daily screen: day, class, `يوم`,
  hour slots `8-9 … 18-19`, `نوع الغياب`, `تتبع الحصص`). Phase C3 reproduces that screen in the app. L2 day cells
  are not parsed.

Assumption to confirm while building C3: a full-day absence counts as 1 day and 0 hours in the monthly totals.
