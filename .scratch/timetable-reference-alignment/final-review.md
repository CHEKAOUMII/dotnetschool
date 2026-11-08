# Timetable alignment — final parent review

Date: 2026-11-04
Disposition: implementation and parent review complete for the scoped changes.
Full-solution verification remains limited by the baseline App/Infrastructure
suite stalls described below; this is not a claim that the full suite passed.

## Delivered behavior

- All three timetable tabs use days down the right and eight periods across the
  top, separated at midday. Multi-period activities occupy their actual spans.
- Overlapping activities use separate visible tracks, including three or more
  entries and unequal durations. Shared row sizing keeps cards, day labels,
  backgrounds, and time headers aligned. Parallel disjoint groups retain labels.
- Teacher cells emphasize the class/group and use stable class category colors;
  class cells emphasize the subject. Both light and dark renders were inspected.
- Scheduling clashes are separated from mapping notices and other rule failures.
  Selected-resource issues include both sides of a clash, and proven joint
  activities are not falsely reported as room clashes. Visible issue explanations
  use Arabic and indicate severity/existing-baseline status.
- Compact filters and mode-aware controls replace the large statistic cards and
  always-visible editing toolbar. Assignment summaries appear below each grid.
- Activity selection, Move, and Clear use stable activity IDs, so selecting the
  second overlapping lesson does not act on the first. Clear remains undoable.
- Blank slots support keyboard add and move targeting; occupied cards support
  focus/edit/move. Empty destinations have visible target/blocked/selection states.
  Dropping previews a move; explicit confirmation applies it. Keyboard Delete
  routes through the page's existing Clear confirmation instead of bypassing it.
- Grid state subscriptions detach on unload and marshal workspace-driven updates
  to the UI dispatcher. Toolbar cancellation clears highlights reactively.
- Selected-resource A4 landscape printing preserves overlaps, actual spans,
  subgroup labels, assignment summaries, document school year, saved/draft state,
  and supplied validation clash markers. Class/room occupied hours are not doubled
  by simultaneous subgroup activities. Time headers preserve LTR numeric order.

## Review and corrections

Implementation was delegated twice to AGY-CHEKAOUMI-PRO, Gemini 3.8 Flash with
high thinking. The parent independently reviewed the actual source delta,
reproduced regressions, rejected the first pass, and reviewed the correction pass.

Parent fixes after delegation included:

- Missing XAML resources that prevented page construction, broken legend
  bindings, and a noncanonical Monday blank-slot key.
- Header/day/card row alignment identified in an actual rendered image.
- Identity-safe toolbar Move/Clear, whole-activity selection, keyboard deletion
  confirmation, blank-slot state/focus updates, and subscription lifecycle.
- Print subgroup labels, structured clash markers, occupied-hour accounting,
  and LTR time headers.
- XAML typography and spacing violations discovered by the broader test run;
  these now use existing tokens and the established spacing scale. No design-rule
  allowlist was expanded and no test was disabled to make the changes pass.

## Independent verification

Final commands from the repository root:

```powershell
dotnet build dotnet/Pencil2.sln --no-restore -c Release
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj --no-build -c Release --filter "FullyQualifiedName~Timetable|FullyQualifiedName~XamlDesignRulesTests" --blame-hang --blame-hang-timeout 60s
```

- Final Release build: passed, zero warnings and zero errors.
- Final App timetable and XAML design-rule selection: 68 passed, zero failed.
  This includes 61 timetable cases and 7 design-rule cases.
- Independently run Application timetable selection: 223 passed, zero failed.
- The broader independent solution run completed Domain (85 passed) and
  Application (1,650 passed). App/Infrastructure stalled as before delegation, so
  that run was stopped. It exposed the timetable XAML design-rule failure noted
  above; the final focused run verifies that correction. The unfinished suites
  are not recorded as passing.
- `git diff --check` passed for the modified tracked timetable files.
- Baseline source/test hash comparison found only scoped timetable source and
  test changes, with no unrelated source/test modification or deletion.

Logs remain under `.git/t3-review/timetable-reference-20261104/`:
`final-build.log`, `final-focused.log`, `final-suite.log`, and the earlier failing
parent regression logs. Original baseline copies and manifest remain preserved.

Regression coverage includes constructing and arranging every page tab, a print
lesson beginning inside another lesson's span, both sides of room clashes,
proven joint activity handling, three-card geometry and containment within the
correct day row, partial class spans, reactive cancellation, identity-safe
Move/Clear with Undo, actual routed keyboard activation, printed group labels and
occupied totals, and multi-page output with an accessible final page.

## Visual evidence and limits

The parent inspected regenerated WPF and FlowDocument images under [renders](renders/):

- [Normal weekly grid](renders/normal_week_grid.png)
- [Overlapping tracks](renders/overlapping_tracks_grid.png)
- [Parallel groups](renders/split_groups_grid.png)
- [Dark-theme groups](renders/dark_split_groups_grid.png)
- [Small-width grid with scrolling](renders/small_width_grid.png)
- [Landscape print output](renders/printed_flow_document.png)

Evidence uses synthetic documents and offscreen WPF rendering. No user database
was changed. A physical printer and a complete manual mouse/drag walkthrough
against live school data were not exercised. Full App/Infrastructure suite stalls
remain a broader verification limitation, rather than a verified timetable
regression. Changes remain uncommitted; no staging, push, or PR was performed.
