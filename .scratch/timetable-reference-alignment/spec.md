# Timetable page and tab alignment

Date: 2026-11-04
Owner: parent agent (planning, independent review, final verification)
Implementer: AGY-CHEKAOUMI-PRO / Gemini 3.8 Flash / high thinking

This is an implementation plan. Acceptance criteria below describe the required
result, not functionality already verified. The user authorized implementation
following the screenshot-based review and requested parent review afterward.

## 1. Goal and references

Make the existing WPF timetable page and its three tabs readable like the supplied
teacher and class timetable references, while preserving the existing shared
draft, editing, authorization, import, output, and save behavior.

Reference images are available locally:

- Current page: `C:/Users/cheka/.t3/userdata/attachments/401e781b-64f1-4c16-ad2b-ccb9c259848e-906b1b47-0a76-4896-ab8e-e0d27988ccee.png`
- Teacher reference: `C:/Users/cheka/.t3/userdata/attachments/401e781b-64f1-4c16-ad2b-ccb9c259848e-758110c6-0971-4b6d-b5fa-4cc0a33107c0.png`
- Class reference: `C:/Users/cheka/.t3/userdata/attachments/401e781b-64f1-4c16-ad2b-ccb9c259848e-6b81069b-29e1-492c-95ba-599e76fa3c89.png`

Preserve the references' information architecture: days down the right, time
periods across the top, contiguous lesson blocks, clear free periods, contextual
colors, and assignment summaries. Use the application's Arabic typography and
theme tokens rather than copying heavy black borders or inaccessible colors.

Audience and task for this change: Arabic-speaking school staff inspecting,
correcting, and printing weekly teacher, class, and room timetables. Keep the
presentation practical, readable, and consistent with this desktop application.

## 2. Working boundaries

- Read root `AGENTS.md`, `docs/agents/domain.md`, and `GLOSSARY.md` before work.
- Reuse the existing timetable contracts in `.scratch/timetable-rebuild/spec.md`.
  Its dated statements about missing implementation are historical; inspect the
  current source before making changes.
- The checkout already contains extensive tracked and untracked changes. Work in
  the shared checkout and preserve them. Do not reset, clean, stash, replace the
  checkout, stage, commit, push, create a PR, or modify user data/databases.
- Parent baseline: `.git/t3-review/timetable-reference-20261104/`. It contains
  original timetable files, source/test hashes, initial status, a patch of tracked
  changes, and baseline build output. Do not edit the baseline.
- Primary scope: `dotnet/src/Pencil2.App/Timetable/`, its tests under
  `dotnet/tests/Pencil2.App.Tests/Timetable/`, and this feature's planning/report
  files. Make minimal timetable-specific theme changes only if needed.
- Keep infrastructure, migrations, database contracts, import matching rules,
  redistribution algorithms, grade synchronization, and other pages unchanged.
  Reuse validation semantics; fix their presentation rather than weakening them.
- Student and room tabs remain read-only. All three project the same live draft.

## 3. Source map and confirmed problems

- `Views/TimetableView.xaml`: teacher tab renders 48 individual buttons in an
  eight-column UniformGrid, repeats day/time inside every cell, and always shows
  ten editing buttons. Four statistic cards and help consume vertical space.
- `Views/WeeklyTimetableGrid.xaml` and `TimetableGridModel.cs`: class and room
  grids put days in columns and times in rows. They already support some merged,
  subgroup, and conflict presentation, but must be adapted carefully.
- `TimetableViewModel.cs`: `ConflictCount` counts all validation violations.
  Informational unresolved identities are therefore mislabeled as conflicts.
- `TimetableTeacherTabViewModel.RefreshGrid`: every violation message is placed
  in `ConflictWarningText`; English mapping diagnostics obscure lesson details.
- `Output/TimetablePrintDocumentBuilder.cs`: printed schedules use time rows,
  repeat lessons for every occupied period, and lack the reference summaries.
- `Views/TimetableView.xaml.cs`: existing click, Ctrl-selection, double-click,
  drag, move-preview, clear-confirmation, and keyboard handlers must survive.

## 4. Implementation sequence

### Phase A — Separate schedule clashes from other notices

1. Build a small presentation projection of existing validation results.
   Scheduling clash kinds are TeacherOverlap, StudentGroupOverlap, and RoomOverlap.
   Informational unresolved identities are notices, not scheduling clashes.
2. Expose unambiguous school-wide and selected-resource scope. Use a compact
   school-wide summary and selected-resource issue details; update both on draft
   changes, selection changes, tab switches, policy changes, Undo/Redo, and reload.
3. Keep rule failures (daily workload, gaps, missing fields, etc.) visible in a
   separate category with their real severity. Do not discard existing messages
   or reclassify blocking rules as non-blocking.
4. Render short Arabic labels and actionable explanation in an issue list/details
   area. For an unresolved subject/teacher, explain that import mapping needs
   review and point to the existing import workflow. Do not create fake repair
   buttons or automatically replace the draft.
5. Remove raw English diagnostic prose from lesson bodies. Use a compact badge
   with an accessible name and details available without hover alone. Reserve
   conflict styling for actual scheduling clashes; show other notices distinctly.
6. Derive room overlap status from overlapping occupancy/validation rather than
   comparing booking count with occupied-period count.

Acceptance: a document containing unresolved identities and no overlap reports
zero scheduling clashes and still exposes the mapping notices. Actual teacher,
student-group, and room collisions remain visible and retain existing save rules.

### Phase B — One weekly layout across all three tabs

1. Use a shared grid control/layout model: header row with eight periods; six day
   rows Monday–Saturday; day label column on the right under RTL. Start with
   08:30–09:30 on the right, followed by the remaining morning and afternoon
   periods toward the left. Separate morning and afternoon at midday.
2. Put day/time labels in shared headers, not in each lesson. Isolate Latin class
   codes, times, and room codes with LTR flow where needed inside Arabic RTL UI.
3. Span a multi-period activity across its actual contiguous columns. Do not
   merge independent activities simply because labels match. Never extend a
   lesson across midday, into another day, or into slots it does not occupy.
4. Preserve every simultaneous lesson. Show parallel disjoint student groups
   distinctly, including more than two groups; whole-class/group overlaps remain
   conflicts. Handle unequal durations and partial overlap without stretching
   every lesson to the union of an overlap cluster or hiding later entries.
5. Teacher cells emphasize class/group and room. Class cells emphasize subject
   and room. Room cells emphasize class/group, subject, and teacher. Avoid
   repeating the selected resource's name in every lesson unnecessarily.
6. Apply stable, deterministic category colors: class in teacher view, subject in
   class view, and consistent categories in room view. Keep text labels, a compact
   legend, and legible foreground/background pairs in both existing themes.
   Color must not be the only signal of selection, conflict, or subgroup.
7. Render free slots as a quiet continuous table surface. Use clear occupied,
   selected, moving-source, allowed-target, blocked-target, and warning states.
   Keep horizontal scrolling available on small windows; do not shrink all
   content until unreadable or hide periods/actions.

Acceptance: every tab uses the reference orientation; a two-period lesson is
one correctly sized block, and a blank Saturday remains a complete row.

### Phase C — Preserve teacher editing and keyboard interaction

1. Connect the shared teacher grid to the existing teacher tab operations using
   stable activity IDs and explicit day/half-day/slot coordinates.
2. Preserve click selection, Ctrl multi-selection, blank-slot add, double-click
   edit, explicit add, whole-activity Clear, confirmation, Undo/Redo, and context
   selection when multiple activities occupy a position.
3. Preserve drag and explicit move flows: preview target, display allowed/blocked
   positions, confirm exactly once, or cancel without mutation. The continuation
   of a merged lesson still addresses the whole underlying activity correctly.
4. Retain existing keyboard shortcuts, input-field guards, and permission checks.
   Give cells useful automation names including day, time, and lesson identity;
   support keyboard selection and focus with visible focus indicators. Expose
   full details through a focusable panel as well as optional tooltips.
5. Keep the existing shared workspace/save/navigation boundary and projection
   refresh behavior. Do not create a second draft or bypass its validator.

Acceptance: read-only users cannot edit; denied/invalid/cancelled moves leave the
draft unchanged; a confirmed move and a Clear each remain one undoable action.

### Phase D — Reclaim space and add contextual summaries

1. Keep the three tab names/order and established sidebar/page naming.
2. Replace large repeated statistic cards with concise summaries. Keep selected
   resource identification and applicable weekly hours visible near its filters.
   Define hours/occupied periods, activity counts, and bookings consistently.
3. Keep print directly accessible; group XML/CSV/JSON output under a labeled
   export menu. Keep existing commands and enablement semantics.
4. In view mode, show the edit entry only when allowed. In edit mode, show add,
   Save, discard, Undo/Redo, Clear, and Move in sensible groups. Show move
   confirmation/cancellation only during a move, with an explicit mode indicator.
5. Collapse lengthy instructions and advanced rules by default. Keep an issue
   summary discoverable even when help is collapsed. Avoid layout jumps that
   obscure the selected lesson.
6. Below the teacher grid, show assigned classes/groups. Below the class grid,
   show a structured subject–teacher–room assignment table. Room view keeps
   occupancy/utilization and clashes visible. Summaries update with the draft.

Acceptance: the timetable appears promptly below a compact filter/action area;
basic viewing does not expose inactive editing/move controls.

### Phase E — Align selected-resource printing

1. Retain the existing print service and selected-resource filtering. Use A4
   landscape, the same day-row/time-column orientation, and real activity spans.
2. Include selected resource, document school year, cycle, draft/saved marker,
   and clearly defined weekly hours. The document school year must come from the
   printed data/request, never today's date or another session selection.
3. Include assigned classes for teachers and subject–teacher assignments for
   classes. Include room identification and useful occupancy information for rooms.
4. Preserve simultaneous entries, subgroup labels, conflicts, Arabic text, and
   LTR codes. Prefer one readable page for ordinary schedules. If content cannot
   fit, paginate deliberately with context/headers rather than clip or drop it.
5. Preserve redistribution printing and current XML/change-report export behavior.

Acceptance: normal teacher/class/room output resembles the supplied references
structurally, does not repeat a two-period lesson as two independent lessons,
and contains only the selected resource's activities.

### Phase F — Regression checks and handoff

Add focused behavioral tests for the actual risks, using real document/workspace
objects and existing fixtures. Avoid snapshot/string-literal tests that merely
mirror XAML or mock internal models. Cover:

- Notices without clashes; real overlaps; school-wide versus selected scope;
  selection/draft/Undo refresh; room conflicts with multi-period activities.
- Exact span coordinates at first/last morning and afternoon slots, distinct
  neighboring activities, partial overlaps, disjoint groups, and 3+ groups.
- Existing edit/move/Clear/permission regressions with the new grid integration.
- Teacher/class/room print filtering, merged spans, summaries, document school
  year, unsaved marker, and pagination when needed. Preserve redistribution tests.

Run from repository root:

```powershell
dotnet build dotnet/Pencil2.sln --no-restore -c Release
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj --no-build -c Release --filter "FullyQualifiedName~Timetable"
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj --no-build -c Release --filter "FullyQualifiedName~Timetable"
dotnet test dotnet/Pencil2.sln --no-build -c Release
```

The baseline Release build passed with zero warnings/errors before dispatch.
All 37 App timetable tests passed. The full baseline run passed all 85 Domain
and 1,650 Application tests, but App and Infrastructure execution stalled and
the parent stopped that run before dispatch. For subsequent full-suite runs use
`--blame-hang --blame-hang-timeout 60s` with results outside tracked source,
record timeouts/failures honestly, and do not spend unbounded time on pre-existing
unrelated hangs. Record command results and distinguish these from regressions.
Do not weaken/delete tests or change unrelated behavior to make gates pass.

For visual verification use existing local WPF test/STA facilities or an isolated
non-user-data render harness if available. Check all tabs, RTL, long labels,
empty schedules, subgroup/conflict layouts, small windows, both themes, edit and
move modes, and print pagination. Do not start browser previews for this native
WPF task. Report honestly if native rendering could not be performed.

Write `.scratch/timetable-reference-alignment/implementation-report.md` with:
changed paths, completed acceptance criteria, design choices, commands and exact
results, visual evidence if obtained, and remaining limitations. Do the work
yourself without delegating further. Finish with a concise handoff to the parent.

## 5. Parent review after implementation

The parent will compare source/test hashes and the preserved file baseline,
review the actual implementation rather than accepting its report, inspect
behavioral coverage, and independently rerun the Release build and relevant
tests. It will fix small findings directly. Larger incomplete work may receive a
new explicitly scoped implementation task on the same requested provider/model.
No success claim until the implementation and review are complete.
