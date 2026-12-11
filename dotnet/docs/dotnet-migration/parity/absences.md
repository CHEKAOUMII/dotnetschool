# Parity checklist — M2 Absences & correspondence

Source pages: `absence-students`, `absence-weekly`, `absence-analytics`, `absence-correspondence`.
Source logic: `main/ipc/absences.js`, `main/repos/absences.js`, `js/pages/absence-weekly.js`,
`js/pages/absence-analytics.js`, `js/pages/analytics.js` (bands quirk), `main/db/schema.js`.

## Absence CRUD

- [x] List/get by year, student id/code, section (cycle-scoped, soft-delete excluded)
- [x] Save single (requires `absence_date`; upsert on student_code+month+school_year+absence_type)
- [x] Save bulk (≤5000 rows; foreign-cycle rows skipped, unknown codes throw in Arabic)
- [x] Delete by id / by year
- [x] Replace by year: all-or-nothing, requires per-row year match, `confirm` flag,
      INCOMPLETE_COVERAGE guard with missingMonths + first 20 missingKeys
- [x] Validation: student_code + school_year required; date XOR month required;
      hours 0–24, days 0–31; SCHOOL_YEAR_MISMATCH / CYCLE_SCOPE_MISMATCH codes
- [x] Month formats: 1–12, YYYY-MM, سنوي/annuel/annual; canonical form for coverage compare
- [x] Stats: totalHours, bySection, byMonth, top-10 absentees; per-student justified/unjustified split

## Medical-certificate range expansion (P0.6 unlocated rule, implemented per §6)

- [x] Inclusive bounds [start, end]; single-day certificate yields one day
- [x] Sundays skipped (school week Mon–Sat); explicit holidays skipped
- [x] Overlap/adjacency merge before expansion (no double count)
- [x] Month/year-crossing ranges split per YYYY-MM month key (upsert key contains month)

## Weekly sheet

- [x] Monday start, Mon–Sat columns, and per-class roster rows
- [x] The WPF page defaults to the Monday containing the selected date and
      generates 48 explicit morning/afternoon slots
- [x] Timetable subject labels merge into the slot headers; recorded absences can
      be shown, shaded, or hidden
- [x] PDF preview and direct print use the same immutable weekly-sheet snapshot
- [x] Timetable-slot merge contract (day + explicit period time)
- [x] Preserved-quirk log: Electron H1/H2→time mapping bug (absence-weekly-audit.md) NOT ported;
      period times are explicit strings (intentional fix)

## Analytics buckets

- [x] Half-open ratio buckets [min,max): 0–5/5–10/10–15/15–25/25–50/50%+
- [x] Preserved quirk: continuous ladder max = previous min − 0.01, display label max − 0.01
- [x] Guards: attendance rate divide-by-zero, zero-absence max(0, pool − absent)

## Correspondence

- [x] List by year / by student; save (school_year required); mark printed
- [x] Owner resolution: student_code first, student_id fallback; Arabic errors
- [x] Recipient candidates derive from annual justified/unjustified totals and a
      selectable minimum-hours threshold
- [x] Selected letters share one preview/print snapshot; batch drafts are
      idempotent by student, type, date and total hours, then marked printed only
      after the print dialog is submitted
- [ ] Attadbir `feuil_irsal` (outgoing) / `warid` (incoming) scenario comparison —
      pending P0.16 black-box scenarios from legal-legacy-refs package

## Open items

- Golden tests (§6 AbsenceRanges/analytics) need the GoldenGen fixtures (auth-import-tools).
- XAML views + page-registry wiring belong to shell-foundation navigation.
