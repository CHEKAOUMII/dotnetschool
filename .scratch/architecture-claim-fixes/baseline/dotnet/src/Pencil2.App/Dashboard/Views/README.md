# Dashboard.Views

## Overview

Provides the WPF user control view for the main dashboard display, showcasing student journeys, academic statistics, and quick navigation actions (`Pencil2.App.Dashboard.Views`).

## Interface

- `[DashboardView.xaml.cs:DashboardView]` — `public partial class DashboardView : UserControl` parameterless constructor.

## Invariants

- `[DashboardView.xaml:DashboardView]` — Root layout enforces `FlowDirection="RightToLeft"`.

## Side Effects

- `[DashboardView.xaml.cs:DashboardView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
