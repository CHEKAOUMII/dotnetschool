# Correspondence.Views

## Overview

Provides the WPF user control view for student correspondence, letters, and administrative communications (`Pencil2.App.Correspondence.Views`).

## Interface

- `[CorrespondenceView.xaml.cs:CorrespondenceView]` — `public partial class CorrespondenceView : UserControl` parameterless constructor.

## Invariants

- `[CorrespondenceView.xaml:CorrespondenceView]` — Root layout enforces `FlowDirection="RightToLeft"`.

## Side Effects

- `[CorrespondenceView.xaml.cs:CorrespondenceView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
