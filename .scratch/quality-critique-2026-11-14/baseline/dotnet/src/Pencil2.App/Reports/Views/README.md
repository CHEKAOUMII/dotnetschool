# Reports.Views

## Overview

Provides the WPF user control view for document reporting, export formatting, and print job configurations (`Pencil2.App.Reports.Views`).

## Interface

- `[ReportsView.xaml.cs:ReportsView]` — `public partial class ReportsView : UserControl` parameterless constructor.

## Invariants

- `[ReportsView.xaml:ReportsView]` — Root layout enforces `FlowDirection="RightToLeft"`.

## Side Effects

- `[ReportsView.xaml.cs:ReportsView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
