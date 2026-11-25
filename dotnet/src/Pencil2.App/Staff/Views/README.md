# Staff.Views

## Overview

Provides WPF user control views for staff administration, including compensation tracking, daily attendance reporting, administrative inspection records, staff performance scoring, and attendance logs (`Pencil2.App.Staff.Views`).

## Interface

- `[CompensationView.xaml.cs:CompensationView]` — `public partial class CompensationView : UserControl` with parameterless constructor `CompensationView()`; binds `CompensationViewModel` filter/pagination/summary/row properties and commands (`ClearFiltersCommand`, `PrintCommand`, `RefreshCommand`, `PrevPageCommand`, `NextPageCommand`, `GoToPageCommand`, `ToggleDoneCommand`) in `[CompensationView.xaml:x:Class]`.
- `[DailyReportView.xaml.cs:DailyReportView]` — `public partial class DailyReportView : UserControl` with parameterless constructor `DailyReportView()`; binds `DailyReportViewModel` daily summary, absence/tardiness/compensation/student-section/tag grids, note editor properties, and commands (`PrintCommand`, `RefreshCommand`, `PreviousDayCommand`, `NextDayCommand`, `TodayCommand`, `OpenQuickNoteCommand`, `CancelNoteCommand`, `InsertMentionCommand`, `SaveNoteCommand`, `EditNoteCommand`, `DeleteNoteCommand`) in `[DailyReportView.xaml:x:Class]`.
- `[InspectorsView.xaml.cs:InspectorsView]` — `public partial class InspectorsView : UserControl` with parameterless constructor `InspectorsView()`; binds `InspectorsViewModel` form, filter, pagination, and inspector registry properties/commands (`ClearFiltersCommand`, `RefreshCommand`, `PrevPageCommand`, `NextPageCommand`, `GoToPageCommand`, `CancelEditCommand`, `SaveCommand`, `EditRowCommand`, `DeleteRowCommand`) in `[InspectorsView.xaml:x:Class]`.
- `[PerformanceView.xaml.cs:PerformanceView]` — `public partial class PerformanceView : UserControl` with parameterless constructor `PerformanceView()`; binds `PerformanceViewModel` filter/KPI/chart/ranking/activity properties and commands (`PrintCommand`, `ExportCsvCommand`, `RefreshCommand`) in `[PerformanceView.xaml:PerformanceView]`.
- `[StaffAttendanceView.xaml.cs:StaffAttendanceView]` — `public partial class StaffAttendanceView : UserControl` with parameterless constructor `StaffAttendanceView()`; binds `StaffAttendanceViewModel` collapsible contextual form (`ui:LookupPicker`, `ui:DateRangePicker`), impact preview, registry filters (`ui:SearchBox`, `DatePicker`, type), and pagination properties/commands (`RefreshCommand`, `ToggleFormCommand`, `ShowFormCommand`, `PrevPageCommand`, `NextPageCommand`, `GoToPageCommand`, `SaveCommand`, `CancelEditCommand`, `ClearFiltersCommand`, `EditRowCommand`, `DeleteRowCommand`) plus `F5`/`Ctrl+S`/`Esc` input bindings in `[StaffAttendanceView.xaml:StaffAttendanceView]`.

## Invariants

- `[CompensationView.xaml:FlowDirection]` — Root layout enforces `FlowDirection="RightToLeft"` (date `TextBox` inputs override to `LeftToRight`); `[CompensationView.xaml:DataGrid]` enforces `IsReadOnly="True"`, `CanUserAddRows="False"`, `CanUserSortColumns="False"`, `SelectionMode="Single"`; `[CompensationView.xaml:CanWrite]` gates row `ToggleDoneCommand` `IsEnabled` and `Visibility` on `DataContext.CanWrite`.
- `[DailyReportView.xaml:FlowDirection]` — Root layout enforces `FlowDirection="RightToLeft"` (`ReportDate` and `NoteEventTime` override to `LeftToRight`); `[DailyReportView.xaml:DataGrid]` configures all five `DataGrid`s as read-only (`IsReadOnly="True"`, `CanUserAddRows="False"`, `CanUserSortColumns="False"`); `[DailyReportView.xaml:CanWrite]` gates quick-add, note editor, edit, and delete actions on `CanWrite`; `[DailyReportView.xaml:OpenQuickNoteCommand]` passes fixed keys (`"educational_activity"`, `"inspection"`, `"disciplinary_council"`, `"meeting"`).
- `[InspectorsView.xaml:FlowDirection]` — Root layout enforces `FlowDirection="RightToLeft"` (`Phone`, `Email`, `LastVisitDate` override to `LeftToRight`); `[InspectorsView.xaml:DataGrid]` enforces `IsReadOnly="True"`, `CanUserAddRows="False"`, `CanUserSortColumns="False"`, `SelectionMode="Single"`; `[InspectorsView.xaml:CanWrite]` gates form/row edit/delete on `CanWrite`; `[InspectorsView.xaml:StatusBadge]` styles `"نشط"` as success and defaults others to `Ui.Chip.Danger`; `[InspectorsView.xaml:StatusFilter]` restricts filter tags to `""`, `"نشط"`, `"غير نشط"`.
- `[PerformanceView.xaml:UserControl]` — Root layout enforces `FlowDirection="RightToLeft"`; `[PerformanceView.xaml:DataGrid]` configures ranking and activity `DataGrid`s with `AutoGenerateColumns="False"`, `IsReadOnly="True"`, `CanUserAddRows="False"`, `CanUserSortColumns="False"`; `[PerformanceView.xaml:BarChart]` and `[PerformanceView.xaml:GroupedBarChart]` cap `MaxValue="20"`.
- `[StaffAttendanceView.xaml:UserControl]` — Root layout enforces `FlowDirection="RightToLeft"` (`ArrivalTime`, `LateMinutesText`, `DatePicker`, time/section cells override to `LeftToRight`); `[StaffAttendanceView.xaml:FormCard]` collapses when `!ShowFormCard`, marks edit mode via `ui:Selection.IsSelected`, swaps absence-period vs late-time fields contextually via `IsAbsence`/`IsLate`, binds field-level `FormField.Error`, and uses `ui:FocusRecovery.FallbackTarget`; `[StaffAttendanceView.xaml:DataGrid]` fills remaining vertical height (`RowDefinition Height="*"`) with read-only grids (`SelectionMode="Single"` on registry) and `ClipboardContentBinding` on templated columns.

## Side Effects

- `[CompensationView.xaml.cs:CompensationView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[DailyReportView.xaml.cs:DailyReportView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[InspectorsView.xaml.cs:InspectorsView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[PerformanceView.xaml.cs:PerformanceView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[StaffAttendanceView.xaml.cs:StaffAttendanceView]` — Invokes `InitializeComponent()`, dispatches field focus requests (`FocusFieldRequested`), and announces status updates via `LiveAnnouncer.Announce`.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
