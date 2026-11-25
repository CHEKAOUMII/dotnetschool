# Teacher documents: final review

Date: 2026-11-15

The implementation was delegated through the installed CommandCode CLI using
`deepseek/deepseek-v4.1-flash` (latest) with `--effort max`. Its resumed run
reached the 300-turn limit after producing `handoff.md`. The root reviewer
completed the corrections and final verification below.

## Corrections verified

- Document output requires actual agreement between confirmed assignments and
  the saved timetable. The warning text now directs users to correct records
  and recheck them.
- Pending personal-form edits must be saved before output, refresh, or opening
  the core editor. Scalar fields and qualification/service row edits are covered.
- The real output capture clones the teacher, profile child lists, teaching
  rows, institution structure, and lessons. Later edits cannot alter an issued
  document.
- Spouse PPR is saved only when ministry employment is confirmed.
- Reopening a minimized teacher window restores it. Each window owns a DI
  scope that is disposed on close.
- Direct printing uses full page width, paired fields, and compact tables.
  Normal populated data produces two pages at both 793.7 x 1122.5 DIP and
  740 x 1060 DIP printable areas. PDF timetable text is 8 pt.
- All teacher-window tabs were laid out with a populated view-model. This
  caught read-only state properties incorrectly bound to two-way InfoBar
  controls; the bindings now explicitly use OneWay. A regression test covers
  every tab.
- Personal and professional information appear side by side; administrative
  information uses two columns, following the existing spacing rules.

## Final checks

- Solution build: passed, zero warnings and errors.
- Final App checks (documents, output gating, populated tab bindings, both-theme
  view smoke check, architecture rules): **50 passed**.
- Final Application teacher/architecture checks: **149 passed**.
- Earlier broader verification by CommandCode: App **1343**, Application
  **2083**, Infrastructure **1150**, Domain **254** passed. These earlier totals
  precede the last reviewer changes; the final affected checks above cover
  those changes.
- Baseline comparison: changes are confined to the teacher feature and its
  composition, timetable read contract, persistence/migration, documentation,
  and tests. See `review-delta-paths.txt`.

## Output inspection

`sample-personal-form.pdf` contains fictional teacher/institution data, visibly
labelled as a test sample. It has two A4 pages and no text blocks outside either
page. Both pages were rendered and inspected. Direct-print pages were also
rendered, and the populated workspace was inspected in light and dark themes.

Physical printer hardware and a live-data session were not exercised. Large
service/qualification lists can continue onto additional pages rather than
being truncated. The migration is included in source; no live database was
migrated during this task.
