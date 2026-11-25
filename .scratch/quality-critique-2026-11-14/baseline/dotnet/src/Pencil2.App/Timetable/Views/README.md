# Timetable.Views

## Overview

Provides WPF user controls, interactive timetable grid displays, session redistribution wizards, and teacher assignment editing dialogs (`Pencil2.App.Timetable.Views`).

## Interface

- `[TimetableRedistributionView.xaml.cs:TimetableRedistributionView]` — `public partial class TimetableRedistributionView : UserControl` parameterless constructor.
- `[TimetableTeacherEditDialog.xaml.cs:TimetableTeacherEditDialog]` — `public partial class TimetableTeacherEditDialog : Window` parameterless constructor.
- `[TimetableView.xaml.cs:TimetableView]` — `public partial class TimetableView : UserControl` parameterless constructor.
- `[WeeklyTimetableGrid.xaml.cs:WeeklyTimetableGrid]` — `public partial class WeeklyTimetableGrid : UserControl` exposing dependency properties `GridModel`, `TeacherTab`, `IsInteractive`, and routed event `ClearRequested`.
- `[WeeklyTimetableGrid.xaml.cs:DurationVisibilityConverter]` — `public sealed class DurationVisibilityConverter : IValueConverter`.
- `[WeeklyTimetableGrid.xaml.cs:HexToBrushConverter]` — `public sealed class HexToBrushConverter : IValueConverter`.

## Invariants

- `[TimetableRedistributionView.xaml:TimetableRedistributionView]` — Root layout enforces `FlowDirection="RightToLeft"`.
- `[TimetableTeacherEditDialog.xaml:TimetableTeacherEditDialog]` — Dialog window enforces `FlowDirection="RightToLeft"`.
- `[TimetableView.xaml:TimetableView]` — Root layout enforces `FlowDirection="RightToLeft"`.
- `[WeeklyTimetableGrid.xaml:WeeklyTimetableGrid]` — Layout enforces right-to-left weekday columns from Sunday/Monday through Thursday.

## Side Effects

- `[TimetableRedistributionView.xaml.cs:TimetableRedistributionView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[TimetableTeacherEditDialog.xaml.cs:TimetableTeacherEditDialog]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[TimetableView.xaml.cs:TimetableView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[WeeklyTimetableGrid.xaml.cs:WeeklyTimetableGrid]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
