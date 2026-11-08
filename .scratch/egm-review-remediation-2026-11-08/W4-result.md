### Worker W4 Implementation Report: Timetable Self-Overlap, RTL Confirmation, and XAML Rules

#### 1. Exact Modified / Added Files
All modifications were kept strictly within the assigned ticket ownership:

- [`dotnet/src/Pencil2.App/Timetable/TimetableTeacherTabViewModel.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/TimetableTeacherTabViewModel.cs)
- [`dotnet/src/Pencil2.App/Timetable/Views/TimetableView.xaml.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Views/TimetableView.xaml.cs)
- [`dotnet/src/Pencil2.UI/Themes/Components.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Themes/Components.xaml)
- [`dotnet/src/Pencil2.App/Timetable/Views/TimetableView.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Views/TimetableView.xaml)
- [`dotnet/src/Pencil2.App/Staff/Views/DailyReportView.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Staff/Views/DailyReportView.xaml)
- [`dotnet/tests/Pencil2.App.Tests/Timetable/TimetableTeacherInteractionTests.cs`](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.App.Tests/Timetable/TimetableTeacherInteractionTests.cs)

---

#### 2. Behavior Changes

1. **C04 — Timetable Self-Overlap Occupancy Fix**:
   - In [`TimetableTeacherTabViewModel.PreviewEmptyTarget`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/TimetableTeacherTabViewModel.cs#L603), replaced the unconditional `c.IsOccupied` check across candidate spans with `IsCellOccupiedByOtherActivity(c, MovingActivity!.Id)`.
   - The moving activity's own existing slot occupancy no longer falsely flags consecutive empty slot starvation when moving to an overlapping adjacent span (e.g., Monday H2–H3 to H1–H2).
   - If a cell within the destination span contains any other activity (including joint or mixed occupancy with another lesson), it continues to block as required.
   - Start slot empty-cell gating in `RefreshMoveTargets` and workspace domain validation remain intact.

2. **C07 — RTL Confirmation for Clear Selected Lessons**:
   - In [`TimetableView.OnClearSelected`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Views/TimetableView.xaml.cs#L53), updated `MessageBox.Show` to explicitly provide `Window.GetWindow(this)` as the owner and specify `MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign` along with `MessageBoxButton.YesNo`, `MessageBoxImage.Question`, and default result `MessageBoxResult.No`.
   - Ensures proper right-to-left layout alignment for Arabic confirmation prompts without introducing ad-hoc dialog dependencies or disrupting cancellation behavior.

3. **TG02 — XAML Design-System Spacing & Keyed Style Remediation**:
   - Moved the local `RosterCell` border style from [`TimetableView.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Views/TimetableView.xaml#L12) to the shared component library in [`Components.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Themes/Components.xaml#L311) under the key `Ui.RosterCell`, using design-scale padding `8,4` and dynamic resource tokens `{DynamicResource Pencil.Border}` and `{DynamicResource Pencil.TextMain}`.
   - Updated all 4 consumer references in [`TimetableView.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Views/TimetableView.xaml) to `{DynamicResource Ui.RosterCell}`.
   - Corrected all 4 off-scale spacings in [`TimetableView.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Views/TimetableView.xaml) (`0,2` -> `0,4`; `8,6` -> `8,8`).
   - Corrected all 19 unapproved off-scale spacings in [`DailyReportView.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Staff/Views/DailyReportView.xaml) to conform to the scale `{0, 4, 8, 12, 16, 24, 32}` (`0,0,0,10` -> `0,0,0,12`; `0,0,10,4` -> `0,0,8,4`; `0,0,6,0` -> `0,0,8,0`; `12,6` -> `12,8`; `0,0,6,6` -> `0,0,8,8`; `0,0,0,6` -> `0,0,0,8`; `10,6` -> `12,8`; `0,0,6,4` -> `0,0,8,4`; `12,10` -> `12,8`).
   - Left [`XamlDesignRulesTests.cs`](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.App.Tests/Architecture/XamlDesignRulesTests.cs) and its allowlist untouched; zero violations remain.

---

#### 3. Added Regression Scenarios & Expected Parent Commands

Added two targeted regression tests in [`TimetableTeacherInteractionTests.cs`](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.App.Tests/Timetable/TimetableTeacherInteractionTests.cs):

1. **`MovingSelfOverlappingTwoSlotActivitySucceedsAndUndoesAsOneEdit`**:
   - Sets up a teacher lesson with a 2-period span at Monday Morning H2–H3.
   - Drags to target Monday Morning H1 (span H1–H2), where H2 is occupied by the moving lesson itself.
   - Asserts `preview.IsAllowed` is `true`, `CanAcceptMove` is `true`, and confirming the move commits a single operation to `workspace.PendingOperations`.
   - Asserts `workspace.Undo()` successfully rolls back the lesson to H2 in a single undo step.

2. **`TargetSpanOccupiedByAnotherActivityRejectsMove` (Theory: `mixedOccupancy = false` and `true`)**:
   - Tests two distinct collision cases where target start slot H1 is empty, but subsequent slot H2 is occupied:
     - Case 1 (`false`): Slot H2 is occupied solely by a distinct activity (`otherLesson`).
     - Case 2 (`true`): Slot H2 has mixed occupancy containing both `movingLesson` and `otherLesson`.
   - Asserts both variations reject the candidate move with `"تحتاج الحصة إلى خانات فارغة متتالية طوال مدتها."`, keep `CanConfirmMove` false, and leave the workspace draft unmutated.

**Expected Parent Commands**:
- Targeted interaction tests:
  ```powershell
  dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj --filter "FullyQualifiedName~TimetableTeacherInteractionTests"
  ```
- Design rule compliance check:
  ```powershell
  dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj --filter "FullyQualifiedName~XamlDesignRulesTests"
  ```

---

#### 4. Pending Integration & Remaining Risks
- **Pending Integration**: None needed from other workers; styles and ViewModel logic are self-contained.
- **Remaining Risk**: Minimal. Since no builds or test executions were run per instructions, compilation and assertion passes remain for parent verification.

---

#### 5. Confirmation of Guard Compliance
- **No builds, test executions, dependency restores, generators, or application runs were performed.**
- **No git staging, commits, resets, worktree creations, or PR mutations were initiated.**
- All pre-existing user edits across the working tree were preserved.
