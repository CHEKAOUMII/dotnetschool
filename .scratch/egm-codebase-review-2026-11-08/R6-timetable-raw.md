# Review Report: Reviewer R6 (Timetable & WPF Behavior)

## 1. Read Evidence

### Required Baseline Reads (in stated order)
1. [`AGENTS.md`](file:///D:/Projects/dotnetschool/AGENTS.md): Agent navigation rules, issue tracking conventions, triage labels, and single-context domain layout requirements.
2. [`docs/agents/domain.md`](file:///D:/Projects/dotnetschool/docs/agents/domain.md): Domain documentation structure, vocabulary rules, ADR precedence, and conflict reporting.
3. [`GLOSSARY.md`](file:///D:/Projects/dotnetschool/GLOSSARY.md): Definitive Moroccan academic domain terminology (*Session school year*, *Current school year*, *Data school year*, *Document school year*).
4. [`docs/adr/0001-import-boundary-and-raw-row-provenance.md`](file:///D:/Projects/dotnetschool/docs/adr/0001-import-boundary-and-raw-row-provenance.md): Import boundary separation, source adapter isolation, raw row provenance, and student decoupling.
5. [`docs/adr/0002-import-attempt-lifecycle-and-raw-retention.md`](file:///D:/Projects/dotnetschool/docs/adr/0002-import-attempt-lifecycle-and-raw-retention.md): Durable attempt states, transaction cut points, policy-selected evidence retention, and rollback boundaries.
6. [`README.md`](file:///D:/Projects/dotnetschool/README.md): Desktop system overview, global persistence/encryption invariants, single-instance mutex gating, and RTL cultural requirements (`FlowDirection = RightToLeft`).
7. [`dotnet/src/README.md`](file:///D:/Projects/dotnetschool/dotnet/src/README.md): .NET 10 clean architecture layers and project dependencies.
8. Scoped Module Documentation:
   - [`dotnet/src/Pencil2.Application/Timetable/README.md`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Timetable/README.md)
   - [`dotnet/src/Pencil2.App/Timetable/README.md`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/README.md)
   - [`dotnet/src/Pencil2.App/Timetable/Output/README.md`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/README.md)
   - [`dotnet/src/Pencil2.App/Timetable/Views/README.md`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Views/README.md)
   - [`dotnet/src/Pencil2.UI/README.md`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/README.md)
9. Persona & Standard Documents:
   - `C:/Users/cheka/.codex/plugins/cache/egm/egm/0.1.1/agents/design_critic.md` (Read via shell inspection: hostile design critic persona, skeptical evidence-based review protocol).
   - `C:/Users/cheka/.codex/plugins/cache/egm/egm/0.1.1/resources/document_standards/implementation-readiness-standard.md` (Read via shell inspection: zero-decision standard, phasing, and strict file boundaries).

### Inspected Source and Test Files
- `dotnet/src/Pencil2.Application/Timetable/`:
  - [`TimetableValidator.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Timetable/TimetableValidator.cs)
  - [`TimetableWorkspace.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Timetable/TimetableWorkspace.cs)
  - [`TimetableWorkspaceSession.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Timetable/TimetableWorkspaceSession.cs)
  - [`ITimetableWorkspaceSession.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Timetable/ITimetableWorkspaceSession.cs)
  - [`OtherCycleOccupancy.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Timetable/OtherCycleOccupancy.cs)
  - [`StudentGroupReference.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Timetable/StudentGroupReference.cs)
  - [`TimetableDocument.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Timetable/TimetableDocument.cs)
  - [`TimetableDocumentCodec.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Timetable/TimetableDocumentCodec.cs)
  - [`TimetableActivity.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Timetable/TimetableActivity.cs)
  - [`TimetableViolation.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Timetable/TimetableViolation.cs)
- `dotnet/src/Pencil2.App/Timetable/`:
  - [`TimetableViewModel.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/TimetableViewModel.cs)
  - [`TimetableTeacherTabViewModel.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/TimetableTeacherTabViewModel.cs)
  - [`TimetableGridModel.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/TimetableGridModel.cs)
  - [`TimetableGridCellViewModel.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/TimetableGridCellViewModel.cs)
  - [`TimetableAssignmentRoster.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/TimetableAssignmentRoster.cs)
  - [`TimetableIssuePresentation.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/TimetableIssuePresentation.cs)
  - [`TimetableExitDialogHelper.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/TimetableExitDialogHelper.cs)
  - [`Output/TimetablePrintDocumentBuilder.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintDocumentBuilder.cs)
  - [`Views/WeeklyTimetableGrid.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Views/WeeklyTimetableGrid.xaml) & [`.xaml.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Views/WeeklyTimetableGrid.xaml.cs)
  - [`Views/TimetableView.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Views/TimetableView.xaml) & [`.xaml.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Views/TimetableView.xaml.cs)
- `dotnet/src/Pencil2.App/Session & Navigation`:
  - [`Navigation.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Navigation/Navigation.cs)
  - [`ShellViewModel.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Shell/ShellViewModel.cs)
  - [`Session.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/Session.cs)
  - [`SessionContracts.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/Session/SessionContracts.cs)
- Test Suites Inspected:
  - [`TimetableTeacherInteractionTests.cs`](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.App.Tests/Timetable/TimetableTeacherInteractionTests.cs)
  - [`TimetableParentReviewTests.cs`](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.App.Tests/Timetable/TimetableParentReviewTests.cs)
  - [`TimetablePrintDocumentBuilderTests.cs`](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.App.Tests/Timetable/TimetablePrintDocumentBuilderTests.cs)
  - [`TimetableWorkspaceTests.cs`](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.Application.Tests/Timetable/TimetableWorkspaceTests.cs)
  - [`TimetableValidatorPerformanceParityTests.cs`](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.Application.Tests/Timetable/TimetableValidatorPerformanceParityTests.cs)

### Commands Used
- `git status -s`
- `git diff --name-status`
- `git diff --stat dotnet/src/Pencil2.Application/Timetable/ dotnet/src/Pencil2.App/Timetable/`
- `git log -n 5 --oneline`
- `git grep` bounded pattern queries for handlers, properties, and symbols.
- `Get-Content` (PowerShell) for persona and standard paths outside workspace boundary.

### Unavailable Reads
None. All required baseline files and out-of-workspace persona/standard files were read and verified.

---

## 2. Initial Zoom Out

The Timetable subsystem is responsible for interactive weekly scheduling across classes, teachers, and rooms for Moroccan secondary/middle cycles. It bridges pure computational domain engines (`Pencil2.Application.Timetable`) with an interactive WPF desktop UI (`Pencil2.App.Timetable`) built with Arabic RTL layout, custom lesson blocks, drag-and-drop mechanics, and printing paginators.

### Major Boundaries
1. **Computational Invariant Boundary**: [`TimetableValidator`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Timetable/TimetableValidator.cs) evaluates hard scheduling collisions (room double-bookings, teacher overlaps, student group clashes, cross-cycle conflicts via [`OtherCycleOccupancy`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Timetable/OtherCycleOccupancy.cs)) and policy constraints (maximum daily workload, half-day internal gaps, duplicate subjects).
2. **Session & Persistence Boundary**: [`TimetableWorkspaceSession`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Timetable/TimetableWorkspaceSession.cs) and [`NavigationService`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Navigation/Navigation.cs) guard dirty state during page navigation, logout, cycle switches, and session school year updates.
3. **Presentation & Interaction Boundary**: [`WeeklyTimetableGrid`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Views/WeeklyTimetableGrid.xaml.cs) renders a measured 10-column, 6-day grid with dynamic empty slot borders, drag-and-drop move previews, and contextual lesson card layouts.
4. **Document Generation Boundary**: [`TimetablePrintDocumentBuilder`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintDocumentBuilder.cs) projects in-memory timetable drafts into FlowDocument structures for Windows printing and XPS generation.

### Risks Investigated
- Move simulation false positives or false negatives under scoped validation.
- Consistency between on-screen grid lesson listings and printed document summaries.
- WPF XAML binding failures, template suppression, and RTL presentation flaws.
- UI modal dialogs bypassing application messaging abstractions (`IMessageService`).
- Lifecycle memory retention and event handler unsubscription across workspace instances.

---

## 3. Comprehension

The timetable editing workflow centers on [`TimetableWorkspace`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Timetable/TimetableWorkspace.cs), which maintains an immutable baseline document and a mutable draft document. Edits are staged through [`TimetableChangeSet`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Timetable/TimetableChangeSet.cs) records supporting linear Undo/Redo stacks.

During drag-and-drop or manual slot selection on the Teacher Tab:
1. When a user begins dragging a lesson card, [`WeeklyTimetableGrid.xaml.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Views/WeeklyTimetableGrid.xaml.cs#L490-L525) initiates a WPF drag operation and notifies [`TimetableTeacherTabViewModel`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/TimetableTeacherTabViewModel.cs#L547-L556) via `StartDrag(activity)`.
2. `StartDrag` pre-evaluates empty candidate cells using `RefreshMoveTargets()`, caching preview outcomes in `_moveTargets`.
3. As the pointer crosses slots, `OnCellDragOver` queries `HoverMoveTarget()`. When dropped onto an allowed empty slot, `ConfirmMove()` executes `_workspace.MoveActivity(...)`, applying a `TimetableChangeSet.MoveLesson` that mutates the draft document and triggers `DraftChanged`.
4. [`WeeklyTimetableGrid`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Views/WeeklyTimetableGrid.xaml.cs#L250-L295) listens to `DraftChanged` and rebuilds occupied cards via `CreateLessonCard()` while dynamically restyling background slot borders in `RefreshEmptySlotStates()`.
5. Printed reports transform the active draft into a paginated `FlowDocument` with a weekly schedule table and a contextual footer summary.

---

## 4. Critic Findings

### Finding R6-F1: Multi-period lesson moves falsely blocked by `PreviewEmptyTarget` checking its own occupied slots
- **Severity**: Major
- **Affected Scope**: [`dotnet/src/Pencil2.App/Timetable/TimetableTeacherTabViewModel.cs#L601-L619`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/TimetableTeacherTabViewModel.cs#L601-L619)
- **Quoted Evidence**:
```csharp
    private TimetableMovePreviewResult PreviewEmptyTarget(TimetableGridCellViewModel cell)
    {
        var preview = _workspace.PreviewMove(MovingActivity!, cell.Day, cell.Period, cell.SlotKey);
        if (preview.TargetSpan is { } span && GridCells.Any(c => c.IsOccupied
            && c.Day == span.Day && span.ContainsSlot(c.Period, c.SlotKey)))
        {
            return TimetableMovePreviewResult.Blocked("تحتاج الحصة إلى خانات فارغة متتالية طوال مدتها.", span);
        }
```
- **Reachable Trigger & Impact**:
  When a user moves a multi-period lesson (duration $\ge 2$, e.g., Monday Morning H2..H3) to an adjacent slot that overlaps part of its current span (e.g., shifting 1 period earlier to H1..H2):
  1. Slot H1 is empty, so `RefreshMoveTargets()` calls `PreviewEmptyTarget(H1)`.
  2. `_workspace.PreviewMove` correctly evaluates that `MovingActivity` is being relocated to H1..H2, vacating H3 and freeing H2, and returns `IsAllowed = true`.
  3. However, `PreviewEmptyTarget` checks `GridCells.Any(c => c.IsOccupied && c.Day == span.Day && span.ContainsSlot(c.Period, c.SlotKey))`. For cell H2, `c.IsOccupied` is `true` because `c.Lesson` is `MovingActivity` itself.
  4. Because `PreviewEmptyTarget` fails to exclude `MovingActivity` from `c.IsOccupied`, it overrides the valid workspace result and marks H1 as blocked with `"تحتاج الحصة إلى خانات فارغة متتالية طوال مدتها."`.
  5. The UI renders slot H1 in red (`Pencil.DangerSoft`), sets `CanAcceptMove = false`, and rejects any drop or move into H1.
- **Call-Chain Reasoning**:
  `WeeklyTimetableGrid.OnCellMouseMove` $\rightarrow$ `TimetableTeacherTabViewModel.StartDrag` $\rightarrow$ `StartMove` $\rightarrow$ `RefreshMoveTargets` $\rightarrow$ `PreviewEmptyTarget(cell)` $\rightarrow$ `GridCells.Any(...)` evaluates `true` against the active draft's unvacated cells $\rightarrow$ `TimetableMovePreviewResult.Blocked` $\rightarrow$ `_moveTargets[H1].IsAllowed = false` $\rightarrow$ `OnCellDragOver` sets `DragDropEffects.None`.
- **Counterargument & Verification**:
  *Counterargument*: The check was introduced to quickly inform the UI if a 2-hour lesson lacks room in consecutive slots for the current teacher.
  *Rebuttal*: While valid for other lessons, checking `c.IsOccupied` without checking `c.Lessons.Any(l => l.Id != MovingActivity.Id)` treats the lesson's *own existing slots* as collisions. Multi-period shifts of $\pm 1$ period are primary scheduling gestures and are falsely blocked.
- **Fix Direction**:
  Update `PreviewEmptyTarget` to exclude the moving activity:
  ```csharp
  if (preview.TargetSpan is { } span && GridCells.Any(c => c.IsOccupied
      && c.Lessons.Any(l => l.Id != MovingActivity!.Id)
      && c.Day == span.Day && span.ContainsSlot(c.Period, c.SlotKey)))
  ```
- **Verification Plan**:
  In [`TimetableTeacherInteractionTests.cs`](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.App.Tests/Timetable/TimetableTeacherInteractionTests.cs), create a 2-hour lesson at `(Monday, Morning, H2..H3)`, call `tab.StartDrag(lesson)`, and assert `tab.HoverMoveTarget(Monday, Morning, "H1")?.IsAllowed == true`.
- **Confidence**: High (verified by trace and code review).

---

### Finding R6-F2: Printed teacher timetable drops lessons and assigned classes due to strict `TeacherKey` equality mismatching interactive grid resolution
- **Severity**: Major
- **Affected Scope**: [`dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintDocumentBuilder.cs#L348-L354`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintDocumentBuilder.cs#L348-L354)
- **Quoted Evidence**:
```csharp
    private static bool Matches(TimetableActivity activity, TimetablePrintRequest request) => request.Kind switch
    {
        TimetableOutputKind.Teacher => string.Equals(activity.TeacherKey, request.ResourceLabel, StringComparison.OrdinalIgnoreCase),
        TimetableOutputKind.Class => activity.StudentGroups.Any(g => g.Overlaps(StudentGroupReference.Parse(request.ResourceLabel))),
        TimetableOutputKind.Room => activity.Room.NormalizedKey == RoomIdentity.NormalizeRoomKey(request.ResourceLabel),
        _ => false,
    };
```
Compare with [`dotnet/src/Pencil2.Application/Timetable/TimetableWorkspace.cs#L716-L728`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Timetable/TimetableWorkspace.cs#L716-L728):
```csharp
    public IReadOnlyList<TimetableActivity> GetTeacherLessons(string teacherKey)
    {
        if (string.IsNullOrWhiteSpace(teacherKey)) return [];
        string trimmed = teacherKey.Trim();
        return DraftDocument.Activities
            .Where(a => string.Equals(a.TeacherKey, trimmed, StringComparison.OrdinalIgnoreCase)
                     || (a.Teacher is not null && (
                         string.Equals(a.Teacher.TeacherKey, trimmed, StringComparison.OrdinalIgnoreCase)
                         || string.Equals(a.Teacher.DisplayName, trimmed, StringComparison.OrdinalIgnoreCase)
                         || string.Equals(a.Teacher.TeacherName, trimmed, StringComparison.OrdinalIgnoreCase))))
            .ToList();
    }
```
- **Reachable Trigger & Impact**:
  When a teacher has activities with alternative key aliases or display representations resolved through [`TimetableDocument.ResolveTeacher`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Timetable/TimetableDocument.cs):
  1. The on-screen UI (`RefreshTeacherGrid`) retrieves activities via `Workspace.GetTeacherLessons(SelectedTeacher.Key)`, displaying all matching lessons in the grid and aggregating their hours into `TeacherWeeklyHours` and `TeacherAssignedClassesText`.
  2. When the user executes `PrintCommand` (Ctrl+P), `PrintActiveTabAsync` passes `ActiveResource` (`SelectedTeacher.Key`) to `TimetablePrintDocumentBuilder.BuildDocument`.
  3. `TimetablePrintDocumentBuilder.Matches` executes strict equality: `string.Equals(activity.TeacherKey, request.ResourceLabel)`.
  4. Any lesson whose `activity.TeacherKey` differs from `request.ResourceLabel` (even though its resolved `Teacher.TeacherKey` or `TeacherId` matches) is omitted from `activities`.
  5. The printed FlowDocument renders a weekly grid missing those lessons, prints a lower `totalHours` in the header, and passes the truncated activity list to `TimetableAssignmentRoster.AssignedClasses(activities)`, generating an incomplete assigned class list in the document footer.
- **Call-Chain Reasoning**:
  `TimetableViewModel.PrintActiveTabAsync` $\rightarrow$ `TimetablePrintDocumentBuilder.BuildDocument` $\rightarrow$ `AddWeeklySchedule` $\rightarrow$ `Matches(activity, request)` ignores `activity.Teacher` and document metadata $\rightarrow$ Truncated lesson list passed to `AddTeacherSummary` and grid layout.
- **Counterargument & Verification**:
  *Counterargument*: `request.ResourceLabel` is expected to be the canonical `TeacherKey`.
  *Rebuttal*: `TimetableActivity.TeacherKey` often stores raw external source identifiers from FET imports. Clean architecture requires document generation parity with `Workspace.GetTeacherLessons` and `TimetableValidator.SharesTeacher` (`TeacherId` or resolved key match).
- **Fix Direction**:
  Update `Matches` for `TimetableOutputKind.Teacher` to match the resolution logic in `GetTeacherLessons`:
  ```csharp
  TimetableOutputKind.Teacher =>
      string.Equals(activity.TeacherKey, request.ResourceLabel, StringComparison.OrdinalIgnoreCase)
      || (activity.Teacher is not null && (
          string.Equals(activity.Teacher.TeacherKey, request.ResourceLabel, StringComparison.OrdinalIgnoreCase)
          || string.Equals(activity.Teacher.DisplayName, request.ResourceLabel, StringComparison.OrdinalIgnoreCase)))
      || (request.Document.ResolveTeacher(request.ResourceLabel) is { IsResolved: true } resolved
          && (activity.Teacher ?? request.Document.ResolveTeacher(activity.TeacherKey)) is { IsResolved: true } actTeacher
          && resolved.TeacherId == actTeacher.TeacherId),
  ```
- **Verification Plan**:
  In [`TimetablePrintDocumentBuilderTests.cs`](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.App.Tests/Timetable/TimetablePrintDocumentBuilderTests.cs), create an activity with `TeacherKey = "T1_ALIAS"` where `doc.ResolveTeacher("T1_ALIAS")` resolves to `TeacherId = 5`. Request print for `ResourceLabel = "T1"` (`TeacherId = 5`), and assert the lesson and its class appear in the generated FlowDocument.
- **Confidence**: High.

---

### Finding R6-F3: Class roster column headers in `TimetableView.xaml` fail to render due to `ContentControl` null content template suppression
- **Severity**: Major
- **Affected Scope**: [`dotnet/src/Pencil2.App/Timetable/Views/TimetableView.xaml#L407-L411`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Views/TimetableView.xaml#L407-L411)
- **Quoted Evidence**:
```xml
                  <UniformGrid Columns="3">
                    <ContentControl ContentTemplate="{StaticResource RosterColumnHeadings}" />
                    <ContentControl ContentTemplate="{StaticResource RosterColumnHeadings}" />
                    <ContentControl ContentTemplate="{StaticResource RosterColumnHeadings}" />
                  </UniformGrid>
```
Defined at lines 19-32:
```xml
    <DataTemplate x:Key="RosterColumnHeadings">
      <Grid Background="{DynamicResource Pencil.SurfaceAlt}" TextBlock.FontWeight="Bold">
        <Grid.ColumnDefinitions>
          <ColumnDefinition Width="*" />
          <ColumnDefinition Width="2*" />
        </Grid.ColumnDefinitions>
        <Border Grid.Column="0" Style="{StaticResource RosterCell}">
          <TextBlock Text="المادة" />
        </Border>
        <Border Grid.Column="1" Style="{StaticResource RosterCell}">
          <TextBlock Text="الأستاذ" />
        </Border>
      </Grid>
    </DataTemplate>
```
- **Reachable Trigger & Impact**:
  In WPF, a `ContentControl` delegates rendering to its internal `ContentPresenter`. When `ContentControl.Content` is omitted, its value is `null`. By WPF design, `ContentPresenter` suppresses evaluation of `ContentTemplate` when `Content == null` (because there is no data object to template).
  Consequently, all three `<ContentControl ContentTemplate="{StaticResource RosterColumnHeadings}" />` elements in the class tab roster produce empty visual elements. The table headers ("المادة", "الأستاذ") are completely absent from the UI, rendering the 3-column roster data rows beneath without column headers.
- **Call-Chain Reasoning**:
  XAML instantiation of `TimetableView` $\rightarrow$ `ContentControl` initialized with `Content = null` $\rightarrow$ `ContentPresenter.PrepareContentPresenter` detects null content $\rightarrow$ `ContentTemplate` is ignored $\rightarrow$ Zero visual children created for headers.
- **Counterargument & Verification**:
  *Counterargument*: Could WPF instantiate `DataTemplate` without content if `DataContext` is inherited?
  *Rebuttal*: No. In WPF, `ContentControl.ContentTemplate` is only applied to `ContentControl.Content`. If `Content` is `null`, `ContentTemplate` is never instantiated regardless of ambient `DataContext`.
- **Fix Direction**:
  Provide non-null content: `<ContentControl Content="{Binding}" ContentTemplate="{StaticResource RosterColumnHeadings}" />`, or declare the header columns directly in the `UniformGrid`.
- **Verification Plan**:
  In [`TimetableParentReviewTests.cs`](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.App.Tests/Timetable/TimetableParentReviewTests.cs), load `TimetableView`, switch to the Student Tab, update layout, and assert that descendants contain TextBlocks with text "المادة" and "الأستاذ".
- **Confidence**: High (fundamental WPF framework behavior).

---

### Finding R6-F4: Hardcoded Win32 `MessageBox.Show` in `TimetableView.xaml.cs` bypasses `IMessageService` and violates Arabic RTL design invariants
- **Severity**: Major
- **Affected Scope**: [`dotnet/src/Pencil2.App/Timetable/Views/TimetableView.xaml.cs#L49-L55`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Views/TimetableView.xaml.cs#L49-L55)
- **Quoted Evidence**:
```csharp
    private void OnClearSelected(object sender, RoutedEventArgs e)
    {
        if (DataContext is TimetableViewModel { TeacherTab: { } tab } && tab.ClearSelectedLessonsCommand.CanExecute(null)
            && MessageBox.Show("مسح الحصص المحددة بالكامل؟", "تأكيد", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
        {
            tab.ClearSelectedLessonsCommand.Execute(null);
        }
    }
```
- **Reachable Trigger & Impact**:
  When a user selects lessons on the Teacher Tab and clicks "مسح المحدد" or presses Delete:
  1. `WeeklyTimetableGrid` raises `ClearRequestedEvent`, invoking `OnClearSelected`.
  2. The handler invokes `System.Windows.MessageBox.Show(...)`.
  3. This displays a synchronous, un-themed Win32 dialog with OS-default LTR text alignment and system-language buttons ("Yes" / "No" on English Windows or "Oui" / "Non" on French Windows).
  4. This directly violates the global project invariant: *"RTL Presentation & Cultural Invariants: All WPF windows, pages, dialogs, and exported documents enforce Right-to-Left layout (`FlowDirection = RightToLeft`) for Arabic typography"*.
  5. Furthermore, it bypasses the application's injected [`IMessageService`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/README.md), preventing unit tests and headless harnesses from intercepting or automating the action and blocking the UI dispatcher thread.
- **Call-Chain Reasoning**:
  User clicks "مسح المحدد" $\rightarrow$ `WeeklyTimetableGrid.OnGridKeyDown` / button click $\rightarrow$ `ClearRequestedEvent` $\rightarrow$ `TimetableView.OnClearSelected` $\rightarrow$ synchronous Win32 `MessageBox.Show` modal loop blocks dispatcher.
- **Counterargument & Verification**:
  *Counterargument*: `MessageBox.Show` is standard WPF for quick confirmation.
  *Rebuttal*: Pencil2 defines strict architectural invariants prohibiting raw Win32 message boxes: `IMessageService.ConfirmAsync` and `ActionAsync` exist specifically to provide styled Arabic RTL dialogs with custom affirmative/negative labels ("مسح", "إلغاء").
- **Fix Direction**:
  Handle the confirmation asynchronously using `IMessageService.ConfirmAsync`:
  ```csharp
  var confirm = await _messageService.ConfirmAsync(new ConfirmRequest(
      "تأكيد المسح",
      "هل تريد مسح الحصص المحددة بالكامل؟",
      ConfirmType.Warning), ct);
  if (confirm.Confirmed)
  {
      tab.ClearSelectedLessonsCommand.Execute(null);
  }
  ```
- **Verification Plan**:
  Invoke the clear workflow in unit tests with a mock `IMessageService`, asserting that `ConfirmAsync` is invoked and the deletion respects the confirmation result without modal blocking.
- **Confidence**: High.

---

### Finding R6-F5: Event subscription leak in `TimetableViewModel.Dispose` across workspace replacement and resets
- **Severity**: Nit
- **Affected Scope**: [`dotnet/src/Pencil2.App/Timetable/TimetableViewModel.cs#L887-L889`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/TimetableViewModel.cs#L887-L889) and [`#L1285-L1292`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/TimetableViewModel.cs#L1285-L1292)
- **Quoted Evidence**:
```csharp
            var workspace = await _session.GetOrLoadWorkspaceAsync(schoolYear, cycleCode, ct).ConfigureAwait(true);
            workspace.DraftChanged -= OnWorkspaceDraftChanged;
            workspace.DraftChanged += OnWorkspaceDraftChanged;
...
    public override void Dispose()
    {
        _teacherTab?.Dispose();
        if (_session?.CurrentWorkspace is { } ws)
        {
            ws.DraftChanged -= OnWorkspaceDraftChanged;
        }
        base.Dispose();
    }
```
- **Reachable Trigger & Impact**:
  In `ActivateAsync`, `TimetableViewModel` subscribes to the specific `workspace` instance returned by `GetOrLoadWorkspaceAsync`.
  If the active school year or cycle is switched via the top-bar selector, or if an import replaces the active workspace via `_session.ResetWorkspace()`, `_session.CurrentWorkspace` transitions to a new workspace instance (or `null`).
  When `Dispose()` is subsequently called on the discarded `TimetableViewModel`, `_session?.CurrentWorkspace` no longer references the original `workspace` that was subscribed to.
  Consequently, `ws.DraftChanged -= OnWorkspaceDraftChanged` unhooks from the wrong workspace (or does nothing), leaving the original workspace holding a strong reference to `OnWorkspaceDraftChanged`. The discarded view-model is leaked in memory and continues to receive background draft change dispatches.
- **Call-Chain Reasoning**:
  `TimetableViewModel.ActivateAsync` attaches to `WS_Old` $\rightarrow$ Session switches year/cycle $\rightarrow$ `_session.CurrentWorkspace` becomes `WS_New` $\rightarrow$ `TimetableViewModel.Dispose` queries `_session.CurrentWorkspace` and attempts to unhook from `WS_New` $\rightarrow$ `WS_Old.DraftChanged` remains hooked to `TimetableViewModel.OnWorkspaceDraftChanged`.
- **Counterargument & Verification**:
  *Counterargument*: The garbage collector might reclaim both if `WS_Old` is discarded.
  *Rebuttal*: `TimetableWorkspaceSession` caches workspaces and `TimetableSaveService` participants retain references; retaining the event reference prevents garbage collection of the entire WPF ViewModel and UI dispatcher closures.
- **Fix Direction**:
  Maintain a private field `private ITimetableWorkspace? _subscribedWorkspace;` in `TimetableViewModel`. In `ActivateAsync`, unsubscribe from `_subscribedWorkspace` before attaching to the new workspace, and in `Dispose()` unsubscribe directly from `_subscribedWorkspace`.
- **Verification Plan**:
  In a unit test, activate `TimetableViewModel`, trigger a workspace reset on `_session`, dispose `TimetableViewModel`, and verify that `_subscribedWorkspace.DraftChanged` invocation does not trigger callbacks on the disposed instance.
- **Confidence**: High.

---

## 5. Intermediate Zoom Out

### Model Reconsideration Against Detailed Evidence
Detailed inspection of [`TimetableValidator.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Timetable/TimetableValidator.cs) and [`TimetableWorkspace.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Timetable/TimetableWorkspace.cs) showed that the mathematical core of timetable scheduling is well engineered. The validator's pre-indexing of slots into `TimetableDaySchedule` and `OtherCycleOccupancy` dictionary buckets solves $O(N^2)$ scaling bottlenecks, and baseline violation correlation preserves pre-existing scheduling defects without penalizing benign moves.

However, the primary vulnerabilities lie in **presentation-layer impedance mismatches**:
- Heuristics introduced in `TimetableTeacherTabViewModel` (`PreviewEmptyTarget`) over-constrained the problem space and broke legitimate moves that `TimetableWorkspace` had validated.
- Report generation in `TimetablePrintDocumentBuilder` regressed from domain identity resolution to strict raw string equality, diverging from the interactive screen.
- WPF XAML nuances (`ContentControl` without `Content`) created silent UI rendering failures that went undetected by shallow smoke tests.

### Rejected Suspicions
1. *Suspected race condition in `TimetableWorkspace.ValidateMove` concurrency*:
   *Investigation*: `ValidateMove` constructs a scoped `TimetableDocument` on the caller thread. `BaselineCache` is accessed via `ConditionalWeakTable` locked by a private `SyncRoot`. No shared mutable state is modified during preview calculations; draft state remains unaltered until `MoveActivity` commits via `ApplyChangeSet`.
2. *Suspected missing RTL alignment in `WeeklyTimetableGrid` master columns*:
   *Investigation*: `WeeklyTimetableGrid.xaml` defines `FlowDirection="RightToLeft"` on the root control. Column 0 (Day labels) sits on the visual right, followed by Morning H1..H4, Midday Break, and Afternoon H1..H4. Card positioning via `PeriodToGridColumn` correctly assigns grid column coordinates that WPF's RTL layout engine mirrors accurately.

---

## 6. Release Readiness

### Supported by Evidence
- Pure timetable collision algorithms in [`TimetableValidator`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Timetable/TimetableValidator.cs) (teacher, room, student group, and other-cycle overlaps) are sound and verified by parity tests.
- Change tracking, Undo/Redo operations, and optimistic concurrency tokens in [`TimetableWorkspace`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Timetable/TimetableWorkspace.cs) function deterministically.
- Interactive drag initiation, mouse capture handling, and drag release cancellation in [`WeeklyTimetableGrid.xaml.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Views/WeeklyTimetableGrid.xaml.cs) prevent stuck mouse capture.

### Untested & Verification Gaps
1. **Multi-period move boundary tests**: Existing interaction tests only cover 1-period moves or shifts into completely unoccupied target days; shifting multi-period lessons within the same half-day across overlapping slots was not tested, allowing R6-F1 to remain latent.
2. **Class roster UI rendering assertions**: Existing WPF UI tests checked only that `TimetableView` loads without throwing; they did not inspect the visual tree of `ClassTeacherRosterRows` to verify that `ContentControl` rendered column headers.
3. **Print document identity parity tests**: Existing print builder tests verified identical teacher keys, leaving unresolved alias and multi-key teacher print generation untested.

### Overall Assessment
The Timetable module exhibits robust algorithmic foundations in its core domain library, but contains critical regressions and presentation flaws in the ViewModel, XAML, and print paginator layers (R6-F1 through R6-F4). These issues directly compromise lesson repositioning, UI header visibility, cultural RTL compliance, and print fidelity. Resolution of findings R6-F1 through R6-F4 is required prior to production release readiness.
