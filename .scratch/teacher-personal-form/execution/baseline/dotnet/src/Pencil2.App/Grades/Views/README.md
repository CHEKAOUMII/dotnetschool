# Grades.Views

## Overview

Provides WPF user control views for academic grade reporting, score entry sheets, and teacher grade correction dialogs (`Pencil2.App.Grades.Views`).

## Interface

- `[GradesResultsView.xaml.cs:GradesResultsView]` — `public partial class GradesResultsView : UserControl` parameterless constructor.
- `[GradesSheetsView.xaml.cs:GradesSheetsView]` — `public partial class GradesSheetsView : UserControl` parameterless constructor.
- `[GradeTeacherCorrectionEditorView.xaml.cs:GradeTeacherCorrectionEditorView]` — `public partial class GradeTeacherCorrectionEditorView : UserControl` parameterless constructor.

## Invariants

- `[GradesResultsView.xaml:GradesResultsView]` — Root layout enforces `FlowDirection="RightToLeft"`.
- `[GradesSheetsView.xaml:GradesSheetsView]` — Root layout enforces `FlowDirection="RightToLeft"`.
- `[GradeTeacherCorrectionEditorView.xaml:GradeTeacherCorrectionEditorView]` — Root layout enforces `FlowDirection="RightToLeft"`.

## Side Effects

- `[GradesResultsView.xaml.cs:GradesResultsView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[GradesSheetsView.xaml.cs:GradesSheetsView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[GradeTeacherCorrectionEditorView.xaml.cs:GradeTeacherCorrectionEditorView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
