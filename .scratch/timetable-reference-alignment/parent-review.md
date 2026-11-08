# Parent review — first implementation

Date: 2026-11-04
Disposition: changes required; implementation is not accepted yet.

This records the first-pass findings. The correction pass and subsequent parent
fixes are covered by [the final review](final-review.md).

## Independent verification

- Compared all 1,058 baseline source/test hashes: delegate changes were confined
  to ten timetable source files plus one new timetable test file. No unrelated
  source/test file changed or disappeared.
- Independently built Release: zero warnings and zero errors.
- Independently ran the delegate's App timetable suite: all 46 tests passed.
- Added `TimetableParentReviewTests.cs` with real-document, print, theme-loading,
  and WPF-arranged-card regression cases. These expose gaps the 46 tests missed.
- Initial four tests all failed: page loading, omitted printed overlap, one-sided
  issue scoping, and a false room clash for a proven joint activity.
- After the parent's small resource/key/binding fixes and three rendered geometry
  cases: one passes (page loads) and six fail. All three tab layouts obscure the
  third simultaneous lesson. Exact output is in
  `.git/t3-review/timetable-reference-20261104/parent-rendered-regressions.log`.

## Small fixes already applied by the parent

1. Registered the missing `DurationToVis` converter in `TimetableView.xaml`.
   Without it, constructing the page threw XamlParseException despite the build
   and every delegate test passing.
2. Corrected nonexistent `Ui.InvertedBoolToVisibility` to the actual application
   resource key `Ui.InverseBoolToVisibility`.
3. Corrected Monday blank-slot tags from `الإثنين` to canonical `الاثنين`.
4. Corrected legend bindings to `Colors.BackgroundLight`, `Colors.BorderLight`,
   `Colors.TextLight`, and `SubjectName`, matching `TimetableLegendItem`.

## Required corrections

### P1 — Printed overlaps are lost or assigned the wrong duration

`TimetablePrintDocumentBuilder.AddHalfDayCells` only visits activities starting at
the current slot, then skips by the first activity's duration. An H1 two-period
lesson causes a distinct H2 lesson to disappear from the weekly grid. Simultaneous
activities with unequal durations are all placed inside the first activity's
span. The new print regression fails even though summary text still mentions the
omitted lesson. Preserve every activity at its actual interval using a coherent
track/row layout; do not merely repeat all lessons in every slot. Preserve subgroup
labels and show actual conflict status. Check pagination/context repetition with
real FlowDocument pagination, not just TextRange strings.

### P1 — Three tracks overlap, and partial class overlaps ignore one another

In `TimetableGridModel` each track after index zero uses the same bottom alignment
and 35-pixel height. Tracks two and three therefore occupy identical rectangles
in all three views (reproduced by three arranged WPF geometry tests). Even two
tracks have insufficient room for the normal three-line card. In class view,
`ClusterParallelSubgroups` groups by identical start/duration before assigning
tracks: overlapping activities with different starts/durations are placed in
separate full-height clusters and obscure each other. Allocate actual row/track
positions with sufficient adaptive height across the complete day/half-day.
Keep shared header/background rows aligned with the occupied-cell layer.

Use `OverlapsStudentGroups` to establish disjoint groups rather than comparing the
number of distinct subgroup labels with activity count. Multiple groups inside
one activity and whole-class/group combinations need correct treatment. Preserve
three or more parallel groups and visible conflict/notice badges in split layouts.

### P1 — New teacher grid interactions do not preserve the workflow

`WeeklyTimetableGrid.xaml/.cs` has the following integration defects:

- Blank slots are nonfocusable Borders with only PreviewMouseDown. They have no
  AllowDrop, DragOver, or Drop wiring, so dragging to a normal free slot cannot
  preview or drop there. They have no bound selection/target/blocked state.
- Occupied Borders are Focusable but have no keyboard activation/navigation
  handlers or visible focus treatment. Focus alone does not select a lesson;
  blank-slot keyboard add is inaccessible. IsInteractive is declared but unused.
- Every occupied-card action resolves a coordinate to `tab.GetCell(...)` and
  operates on its first lesson. Clicking, double-clicking, or dragging the second
  overlapping card can therefore act on the first activity. Resolve the displayed
  activity's stable ID, including context-menu actions and Clear/Move behavior.
- OnCellDrop immediately calls ConfirmMove, changing the former preview followed
  by explicit confirmation. Keep the required preview/confirm/cancel boundary.
- `SyncGridModelStates` is called by mouse handlers but not when toolbar commands,
  Escape, or other keyboard paths change selection/move state; highlights become
  stale. Synchronize reactively and include empty slots/continuations.
- A merged card resolves all target clicks/drops to its start slot; pointer
  position must identify the actual destination period when applicable.
- Verify actual context-menu binding and menu clicks against the selected
  activity as part of control integration coverage, not just view-model methods.

Add meaningful WPF/command integration coverage for these paths. The existing
view-model-only tests do not exercise the new control's event wiring.

### P1 — Selected-resource issue scope loses the second activity

`TimetableIssueItem` retains ActivityId but drops ConflictingActivityId. Resource
filtering resolves only the first activity, so a room clash between T1 and T2 is
absent when T2 is selected (reproduced by the parent test). Carry both identities
and match teacher, full-class/subgroup, and normalized room resources accurately.
Do not compare unrelated resource keys across kinds (a room name matching a
teacher key must not attach unrelated issues). Diagnostics lacking direct
activity IDs still need appropriate selected-resource visibility.

### P1 — Joint lessons are falsely labeled as room clashes

`HasRoomOverlapClash`'s fallback treats every intersecting pair as a clash even
when `IsSameJointActivity` proves it is one shared lesson. Parent regression uses
two teacher projections of the same FET activity ID: validation is empty, but the
room is incorrectly marked conflicted. Honor the existing joint-activity contract
and cross-cycle validation context; do not silently override validator semantics.

### P2 — Notices, color categories, and theme treatment remain incomplete

- All grid constructors infer notices only from a `placeholder_` teacher key.
  Actual unresolved subjects/teachers under other keys get no badge. Derive from
  the structured validation result, including both referenced activity IDs.
- `TimetableIssueItem.Message` still exposes raw English validator prose and enum
  names in the visible details. Provide concise Arabic user-facing descriptions
  and context/advice while preserving underlying diagnostics for developer use.
  Keep rule severity and baseline/worsened status understandable.
- Teacher coloring still uses subject rather than the plan's class category.
  `GetHashCode` fallback colors change between processes, and Math.Abs can overflow
  on int.MinValue. Use a deterministic bounded category mapping and matching
  legend labels. Avoid broad substring matches such as `Contains("ar")` treating
  arbitrary class names as Arabic subjects.
- The palette always uses hardcoded light colors; split-card text instead inherits
  theme foreground on a hardcoded light background. Verify contrast in both
  themes and ensure split badges/colors match their lessons.
- HexToBrushConverter silently swallows every exception; remove broad catch/fake
  transparent success. Remove unused event handlers and duplicated scaffolding.
- Strict room checking was moved into the school-rule admin-only disabled parent;
  preserve its former CanMutate enablement independently of admin-only rules.

## Verification expected for the correction pass

1. Keep the seven parent regression cases and make them pass without weakening
   their behavioral guarantees. Implementation-specific selectors may be updated
   if markup changes, while preserving the real visibility assertions.
2. Extend coverage for partial unequal class spans, stable-ID editing, keyboard
   blank-slot add, empty-slot drag preview/confirmation/cancel, live highlights,
   and print pagination. Use existing `TestSupport/WpfTestApp` and its UI test
   collection; a real WPF layout can be arranged in this environment.
3. Run Release build, App timetable tests including parent regressions, and
   Application timetable tests. Bound full suites as described in the plan.
4. Obtain actual offscreen WPF/FlowDocument renders using RenderTargetBitmap (no
   live user database required). Inspect normal, overlapping/group, small-width,
   light/dark, and printed output. Record evidence and any untested interactions.
5. Replace unsupported completion claims in the implementation report with actual
   verified behavior. The first report incorrectly claims full keyboard support,
   identity-safe editing, complete rendering verification, stable theme-compatible
   colors, and preservation of every printed overlap.
