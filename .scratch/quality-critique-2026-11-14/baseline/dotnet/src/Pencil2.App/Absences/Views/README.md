# Absences.Views

## Overview

Provides WPF user control views for absence tracking, including overview dashboard tabs, analytics charts, daily roll-call entry, and weekly summaries (`Pencil2.App.Absences.Views`).

## Interface

- `[AbsenceAnalyticsView.xaml.cs:AbsenceAnalyticsView]` — `public partial class AbsenceAnalyticsView : UserControl` parameterless constructor.
- `[AbsenceWeeklyView.xaml.cs:AbsenceWeeklyView]` — `public partial class AbsenceWeeklyView : UserControl` parameterless constructor.
- `[AbsencesView.xaml.cs:AbsencesView]` — `public partial class AbsencesView : UserControl` parameterless constructor.
- `[DailyAbsencesView.xaml.cs:DailyAbsencesView]` — `public partial class DailyAbsencesView : UserControl` parameterless constructor.

## Invariants

- `[AbsenceAnalyticsView.xaml:AbsenceAnalyticsView]` — Root layout enforces `FlowDirection="RightToLeft"`.
- `[AbsenceWeeklyView.xaml:AbsenceWeeklyView]` — Root layout enforces `FlowDirection="RightToLeft"`.
- `[AbsencesView.xaml:AbsencesView]` — Root layout enforces `FlowDirection="RightToLeft"`.
- `[DailyAbsencesView.xaml:DailyAbsencesView]` — Root layout enforces `FlowDirection="RightToLeft"`.

## Side Effects

- `[AbsenceAnalyticsView.xaml.cs:AbsenceAnalyticsView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[AbsenceWeeklyView.xaml.cs:AbsenceWeeklyView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[AbsencesView.xaml.cs:AbsencesView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[DailyAbsencesView.xaml.cs:DailyAbsencesView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
