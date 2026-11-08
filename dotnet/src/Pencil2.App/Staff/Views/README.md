# Staff.Views

## Overview

Provides WPF user control views for staff administration, including compensation tracking, daily attendance reporting, administrative inspection records, staff performance scoring, and attendance logs (`Pencil2.App.Staff.Views`).

## Interface

- `[CompensationView.xaml.cs:CompensationView]` — `public partial class CompensationView : UserControl` parameterless constructor.
- `[DailyReportView.xaml.cs:DailyReportView]` — `public partial class DailyReportView : UserControl` parameterless constructor.
- `[InspectorsView.xaml.cs:InspectorsView]` — `public partial class InspectorsView : UserControl` parameterless constructor.
- `[PerformanceView.xaml.cs:PerformanceView]` — `public partial class PerformanceView : UserControl` parameterless constructor.
- `[StaffAttendanceView.xaml.cs:StaffAttendanceView]` — `public partial class StaffAttendanceView : UserControl` parameterless constructor.

## Invariants

- `[CompensationView.xaml:CompensationView]` — Root layout enforces `FlowDirection="RightToLeft"`.
- `[DailyReportView.xaml:DailyReportView]` — Root layout enforces `FlowDirection="RightToLeft"`.
- `[InspectorsView.xaml:InspectorsView]` — Root layout enforces `FlowDirection="RightToLeft"`.
- `[PerformanceView.xaml:PerformanceView]` — Root layout enforces `FlowDirection="RightToLeft"`.
- `[StaffAttendanceView.xaml:StaffAttendanceView]` — Root layout enforces `FlowDirection="RightToLeft"`.

## Side Effects

- `[CompensationView.xaml.cs:CompensationView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[DailyReportView.xaml.cs:DailyReportView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[InspectorsView.xaml.cs:InspectorsView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[PerformanceView.xaml.cs:PerformanceView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[StaffAttendanceView.xaml.cs:StaffAttendanceView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
