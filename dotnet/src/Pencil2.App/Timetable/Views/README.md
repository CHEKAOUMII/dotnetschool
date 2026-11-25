# Timetable.Views

## Overview

Provides WPF user controls, interactive timetable grid displays, session redistribution wizards, and teacher assignment editing dialogs (`Pencil2.App.Timetable.Views`).

## Interface

- `[TimetableRedistributionView.xaml.cs:TimetableRedistributionView]` — `public partial class TimetableRedistributionView : UserControl` parameterless constructor; binds redistribution filters, batch apply, undo/redo, grade sync, PDF/print/export, and pagination properties/commands in `[TimetableRedistributionView.xaml:TimetableRedistributionView]`.
- `[TimetableTeacherEditDialog.xaml.cs:TimetableTeacherEditDialog]` — `public partial class TimetableTeacherEditDialog : Window` parameterless constructor; binds `TimetableTeacherEditViewModel` slot/subject/class/room properties and `DeleteCommand`/`CancelCommand`/`SaveCommand` in `[TimetableTeacherEditDialog.xaml:TimetableTeacherEditDialog]`.
- `[TimetableView.xaml.cs:TimetableView]` — `public partial class TimetableView : UserControl` parameterless constructor; hosts three `WeeklyTimetableGrid` tabs (teachers, classes, rooms), `TeacherSearch`, `TeacherHelp`, and `TimetableViewModel` toolbar/rule/export bindings in `[TimetableView.xaml:TimetableView]`.
- `[WeeklyTimetableGrid.xaml.cs:WeeklyTimetableGrid]` — `public partial class WeeklyTimetableGrid : UserControl` exposing dependency properties `GridModelProperty`/`GridModel`, `TeacherTabProperty`/`TeacherTab`, `IsInteractiveProperty`/`IsInteractive`, and routed event `ClearRequestedEvent`/`ClearRequested`.
- `[WeeklyTimetableGrid.xaml.cs:DurationVisibilityConverter]` — `public sealed class DurationVisibilityConverter : IValueConverter`.
- `[WeeklyTimetableGrid.xaml.cs:HexToBrushConverter]` — `public sealed class HexToBrushConverter : IValueConverter`.

## Invariants

- `[TimetableRedistributionView.xaml:FlowDirection]` — Root layout enforces `FlowDirection="RightToLeft"`; `[TimetableRedistributionView.xaml:DataGrid]` disallows structural row edits (`AutoGenerateColumns="False"`, `CanUserAddRows="False"`, `CanUserDeleteRows="False"`, `CanUserResizeRows="False"`); `[TimetableRedistributionView.xaml:IsEnabled]` gates toolbar/pagination/sync actions on capability properties.
- `[TimetableTeacherEditDialog.xaml:Window]` — Enforces `FlowDirection="RightToLeft"`, `WindowStartupLocation="CenterOwner"`, `ShowInTaskbar="False"`, `MinWidth="450"`, `MinHeight="500"`; `[TimetableTeacherEditDialog.xaml:IsNewRoom]` toggles `AvailableRooms` vs `NewRoomLabel`; `[TimetableTeacherEditDialog.xaml.cs:OnDataContextChanged]` detaches `RequestClose` from any prior `_viewModel` before attaching to the new `TimetableTeacherEditViewModel`.
- `[TimetableView.xaml:FlowDirection]` — Root layout enforces `FlowDirection="RightToLeft"`; `[TimetableView.xaml:IsEditMode]` switches view/edit toolbars and gates edit/rule controls on `CanWriteTimetable`, `CanMutate`, and `CanEditSchoolRules`; `[TimetableView.xaml.cs:OnPreviewKeyDown]` ignores `Oem2` when focused in `TextBoxBase` and forwards shortcuts to `TimetableViewModel.HandleShortcutKey`; `[TimetableView.xaml.cs:OnClearSelected]` requires `MessageBoxResult.Yes` confirmation.
- `[WeeklyTimetableGrid.xaml:WeeklyTimetableGrid]` — Enforces `FlowDirection="RightToLeft"`; `[WeeklyTimetableGrid.xaml.cs:BuildEmptySlots]` lays out a 10x7 `MasterGrid` (`TimetableDays.StandardDays`, 4 slots per morning/afternoon period, midday break at Col 5); `[WeeklyTimetableGrid.xaml.cs:RefreshGridState]` runs UI sync on the control's `Dispatcher`; `[WeeklyTimetableGrid.xaml.cs:OnCellDragOver]` requires `TeacherTab.IsDragging`, matching `MovingActivity.Id`, unoccupied target (`IsOccupied: false`), `preview.IsAllowed`, and `DragDropEffects.Move` while occupied `[WeeklyTimetableGrid.xaml:LessonCardTemplate]` cells set `AllowDrop="False"`; `[WeeklyTimetableGrid.xaml.cs:DurationVisibilityConverter.Convert]` shows badges only for non-blank strings != `"1 س"`/`"1h"` or `int > 0`; `[WeeklyTimetableGrid.xaml.cs:HexToBrushConverter.Convert]` accepts only 7- or 9-character `#` hex strings (both converters throw `NotSupportedException` in `ConvertBack`).

## Side Effects

- `[TimetableRedistributionView.xaml.cs:TimetableRedistributionView]` — Invokes `InitializeComponent()`.
- `[TimetableTeacherEditDialog.xaml.cs:TimetableTeacherEditDialog]` — Invokes `InitializeComponent()`, subscribes/unsubscribes `TimetableTeacherEditViewModel.RequestClose`, and sets `DialogResult` + calls `Close()` in `[TimetableTeacherEditDialog.xaml.cs:OnRequestClose]`.
- `[TimetableView.xaml.cs:TimetableView]` — Invokes `InitializeComponent()`; `[TimetableView.xaml.cs:OnPreviewKeyDown]` / `[TimetableView.xaml.cs:OnToggleHelpClick]` / `[TimetableView.xaml.cs:OnExportButtonClick]` / `[TimetableView.xaml.cs:OnClearSelected]` toggle `TeacherHelp.IsExpanded`, focus `TeacherSearch`, open export `ContextMenu`, display modal confirmation `MessageBox`, or invoke `TimetableViewModel` commands.
- `[WeeklyTimetableGrid.xaml.cs:WeeklyTimetableGrid]` — Invokes `InitializeComponent()`, builds `MasterGrid.Children`, caches frozen `SolidColorBrush`es in `HexToBrushConverter`, attaches/detaches `TeacherTab` and drag/drop/keyboard/mouse handlers, initiates `DragDrop.DoDragDrop`, and mutates `TeacherTab` state.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
