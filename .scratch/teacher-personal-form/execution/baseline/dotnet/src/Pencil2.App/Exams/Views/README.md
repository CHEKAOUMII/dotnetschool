# Exams.Views

## Overview

Provides WPF user control views for examination management, covering examination room allocation, timetable schedules, and proctor assignments (`Pencil2.App.Exams.Views`).

## Interface

- `[ExamsRoomsView.xaml.cs:ExamsRoomsView]` — `public partial class ExamsRoomsView : UserControl` parameterless constructor.
- `[ExamsScheduleView.xaml.cs:ExamsScheduleView]` — `public partial class ExamsScheduleView : UserControl` parameterless constructor.
- `[ProctorsView.xaml.cs:ProctorsView]` — `public partial class ProctorsView : UserControl` parameterless constructor.

## Invariants

- `[ExamsRoomsView.xaml:ExamsRoomsView]` — Root layout enforces `FlowDirection="RightToLeft"`.
- `[ExamsScheduleView.xaml:ExamsScheduleView]` — Root layout enforces `FlowDirection="RightToLeft"`.
- `[ProctorsView.xaml:ProctorsView]` — Root layout enforces `FlowDirection="RightToLeft"`.

## Side Effects

- `[ExamsRoomsView.xaml.cs:ExamsRoomsView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[ExamsScheduleView.xaml.cs:ExamsScheduleView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[ProctorsView.xaml.cs:ProctorsView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
