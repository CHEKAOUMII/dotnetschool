# StageRules.Views

## Overview

Provides the WPF user control view for academic stage progression rules, evaluation criteria, and passing thresholds (`Pencil2.App.StageRules.Views`).

## Interface

- `[StageRulesView.xaml.cs:StageRulesView]` — `public partial class StageRulesView : UserControl` parameterless constructor.

## Invariants

- `[StageRulesView.xaml:StageRulesView]` — Root layout enforces `FlowDirection="RightToLeft"`.

## Side Effects

- `[StageRulesView.xaml.cs:StageRulesView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
