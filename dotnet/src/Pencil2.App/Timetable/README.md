# Timetable

## Overview

Interactive timetable scheduling engine supporting weekly grid views for classes, teachers, and rooms, slot conflict validation, lesson redistribution, grid cell move/edit state, and schedule output generation (`Pencil2.App.Timetable`).

## Interface

- `[TimetableViewModel.cs:TimetableTab]` — `public enum TimetableTab { Teachers = 0, Students = 1, Rooms = 2 }`.
- `[TimetableViewModel.cs:TeacherLookupItem]` / `RoomBookingSummaryItem` — Public teacher lookup class and room booking summary record.
- `[TimetableViewModel.cs:TimetableViewModel]` — `public sealed class : PageViewModel, IPageActivation, INavigationTarget, IDirtyAware, IDisposable` managing weekly timetable loading, import, edit mode (`IsEditMode`), undo/redo, school rule toggles (`StrictRooms`, `DailyPeriodLimit`, `BlockInternalGaps`), keyboard shortcuts (`HandleShortcutKey`), `TeacherTab`, `IssueReport`, PDF preview (`PdfPreviewCommand`), printing (`PrintCommand`), and XML/CSV/JSON exports.
- `[ITimetableQuery.cs:TimetableViewKind]` — `public enum TimetableViewKind { Teacher, Room, Class }`.
- `[ITimetableQuery.cs:ITimetableQuery]` — `public interface ITimetableQuery` exposing `GetLessonsAsync(TimetableViewKind view, string key, CancellationToken ct = default)`.
- `[JsonTimetableQuery.cs:JsonTimetableQuery]` — `public sealed class JsonTimetableQuery : ITimetableQuery` loading persisted timetable JSON via `ITimetableDataStore`.
- `[TimetableAssignmentRoster.cs:SubjectTeacherAssignment]` — `public sealed record SubjectTeacherAssignment(string Subject, string Teacher)` (with internal `TimetableAssignmentRoster`: `AssignedClasses`, `ClassRows`, `ClassAssignments`, `ArrangeColumns`, `ClassHeading`, `TeacherHeading`).
- `[TimetableGridModel.cs:TimetableGridRow]` / `TimetableGridCell` / `TimetableLessonBlock` / `TimetableColorPair` / `TimetableLegendItem` / `TimetableCategoryPalette` / `TimetableGridModel` — Grid cell projection and builder (`FromTeacher`, `FromClass`, `FromRoom`, `CalculateRoomUtilization`, `CalculateStudentStats`, `PeriodToGridColumn`).
- `[TimetableGridCellViewModel.cs:TimetableGridCellViewModel]` — `public sealed class : ObservableObject` representing per-slot interactive/visual state (`SetLesson`, `SetLessons`, `ResetMoveState`).
- `[TimetableIssuePresentation.cs:TimetableIssueCategory]` / `TimetableIssueItem` / `TimetableIssueReport` — Validation clash/constraint report grouping and formatting (`Build`, `HasRoomOverlapClash`).
- `[TimetableRedistributionViewModel.cs:TimetableRedistributionRowItemViewModel]` / `TimetableRedistributionViewModel` — `public sealed class : PageViewModel, IPageActivation, IDirtyAware, IDisposable` managing filtered/paged assignment rows (`PageSize = 20`), batch teacher reassignment, undo/redo, optional grade sync (`ReviewGradesCommand`), PDF preview, printing, and exports.
- `[TimetableTeacherTabViewModel.cs:TimetableTeacherTabViewModel]` — `public sealed partial class : ObservableObject, IDisposable` managing teacher selection/filtering, move/drag preview/commit, add/edit/delete lesson dialogs, undo/redo, and `SyncGridModelStates`.
- `[TimetableTeacherEditViewModel.cs:SubjectOption]` / `TimetableTeacherEditViewModel` — `public sealed partial class : ObservableObject` modal editor view-model for creating/editing/deleting a single `TimetableActivity` (`SaveCommand`, `DeleteCommand`, `CancelCommand`, `RequestClose`).
- `[TimetableExitDialogHelper.cs:TimetableExitDialogHelper]` — `public static class` exposing `PromptExitChoiceAsync` and `ConfirmExitWithDialogAsync`.
- `[TimetableNavigationLeaveGuard.cs:TimetableNavigationLeaveGuard]` — `public sealed class : INavigationLeaveGuard` connecting timetable workspace exit behavior to the checked navigation pipeline.
- `[TimetableUiDispatcher.cs:TimetableUiDispatcher]` — Internal dispatcher helper (`Refresh(Action)`).
- Output: [Output](./Output/README.md) — Timetable FlowDocument builder, QuestPDF snapshot/document, printing paginators, FET XML and change report exports.
- Views: [Views](./Views/README.md) — WPF user controls, interactive timetable grids, redistribution views, and teacher edit dialogs.

## Invariants

- `[TimetableExitDialogHelper.cs:ConfirmExitWithDialogAsync]` — Intercepts navigation when `session.IsDirty` is `true`; `[TimetableExitDialogHelper.cs:PromptExitChoiceAsync]` maps button indices (`0 -> Save`, `1 -> Discard`, other `-> Stay`).
- `[TimetableNavigationLeaveGuard.cs:TimetableNavigationLeaveGuard.EvaluateAsync]` — Returns `Continue` for a clean session or an accepted Save/Discard exit, `Allow` for a dirty internal hop so the default `IDirtyAware` prompt is suppressed, and `Block` when the user chooses Stay or a save fails.
- `[TimetableViewModel.cs:TimetableViewModel]` — Gates mutations on `CanMutate` (`CanWriteTimetable && !IsBusy && Workspace?.IsSaving != true`), `IsEditMode` on `CanWriteTimetable`, and `DailyPeriodLimit` (`1..8`)/`BlockInternalGaps` on `CanEditSchoolRules`. `HandleShortcutKey` ignores `Z`/`Y` when `isSourceTextBox` is true. `RefreshRoomGrid` derives `RoomHasConflicts` from `TimetableIssueReport.HasRoomOverlapClash` over a 48-period week.
- `PrintActiveTabAsync` and `PreviewPdfAsync` hold `BeginBusy` and use `TimetableOutputService` to capture the selected teacher, section or room and filter context before branding. `ShowSeal` starts false. `DocumentPreviewFeedback` updates `StatusMessage` and shows a warning when the PDF preview is closing.
- `[JsonTimetableQuery.cs:GetLessonsAsync]` — Queries all cycles for the active year only when `view != TimetableViewKind.Class`, filters day indices to `[0, 5]`, and returns empty for ambiguous positive `TeacherIds`.
- `[TimetableGridModel.cs:TimetableGridModel]` — Maps day indices `[0, 5]` and period columns (`Morning` `[1, 4]`, `Afternoon` `[6, 9]`), clamps `ColumnSpan`, flags clashes/notices, and clusters split-group class cells.
- `[TimetableTeacherTabViewModel.cs:TimetableTeacherTabViewModel]` — Guards editing operations on `CanEdit` (`CanWrite && IsEditMode && !_workspace.IsSaving`), enforces `IsEditMode == false` when `!CanWrite`, and blocks moves overlapping another activity or blocking clash.
- `[TimetableTeacherEditViewModel.cs:Save]` — Validates subject/students/span before mutating `_workspace` via `AddLesson`/`EditLesson`, preserving `SourceMetadata`, `ExtensionData`, and `LegacyLessonExtensionData`.
- `[TimetableRedistributionViewModel.cs:TimetableRedistributionViewModel]` — Forces `SyncGrades = false` unless `CanSyncGrades` (`GradeEntry`/`GradesWrite` + `TimetableWrite`), invalidates grade review (`_reviewVersion`) on selection/draft/semester changes, requires `_gradeReviewValid` when `SyncGrades` is true, and clamps pagination (`PageSize = 20`).
- Redistribution `PrintAsync` and `PreviewPdfAsync` hold `BeginBusy` and capture all filtered rows, target teachers, filter context, and draft state before branding. `DocumentPreviewFeedback` updates `ValidationSummary` and shows a warning when the PDF preview is closing.
- Timetable print and PDF output receive one frozen `TimetablePdfSnapshot` with the same activities/redistribution rows, `DocumentSchoolYear`, heading, context, and summaries. Modal WPF print remains independent of `IDocumentOutputService` preview admission and page closing state.

## Side Effects

- `[TimetableViewModel.cs:TimetableViewModel]` — Loads/saves workspace via `ITimetableWorkspaceSession` and `ITimetableSaveService`, updates `Workspace` school policy/rules, subscribes/detaches `DraftChanged`, opens PDF previews via `IDocumentOutputService`, prints/exports via `ITimetableOutputService`, and navigates to `"settings-imports"`.
- `[JsonTimetableQuery.cs:GetLessonsAsync]` — Reads active school year/cycle and persisted timetable JSON from `ITimetableDataStore`.
- `[TimetableTeacherTabViewModel.cs:TimetableTeacherTabViewModel]` — Opens modal `TimetableTeacherEditDialog`, mutates `ITimetableWorkspace` draft activities, and updates `GridCells` / `TimetableGridModel` selection and move states.
- `[TimetableRedistributionViewModel.cs:TimetableRedistributionViewModel]` — Evaluates grade reassignment impacts (`GradeReassignmentReviewService`), applies batch `TimetableChangeSet`s, persists saves, and dispatches print/PDF/XML/CSV/JSON outputs.

## Subdirectories & Boundaries

- Output: [Output](./Output/README.md) — Timetable FlowDocument builder, QuestPDF snapshot/document, printing paginators, FET XML and change report exports.
- Views: [Views](./Views/README.md) — WPF user controls, interactive timetable grids, redistribution views, and teacher edit dialogs.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
