# Students.Views

## Overview

Provides WPF user control views and dialog windows for student roster management, student card printing, student editing forms, archival file tracking, registration status changes, and movement history with correction dialogs (`Pencil2.App.Students.Views`).

## Interface

- `[StudentCardDialog.xaml.cs:StudentCardDialog]` — `public partial class StudentCardDialog : Window` parameterless constructor.
- `[StudentEditorView.xaml.cs:StudentEditorView]` — `public partial class StudentEditorView : UserControl` parameterless constructor.
- `[StudentFileCorrectionEditorView.xaml.cs:StudentFileCorrectionEditorView]` — `public partial class StudentFileCorrectionEditorView : UserControl` parameterless constructor.
- `[StudentFilesView.xaml.cs:StudentFilesView]` — `public partial class StudentFilesView : UserControl` parameterless constructor.
- `[StudentMovementCorrectionEditorView.xaml.cs:StudentMovementCorrectionEditorView]` — `public partial class StudentMovementCorrectionEditorView : UserControl` parameterless constructor.
- `[StudentMovementsView.xaml.cs:StudentMovementsView]` — `public partial class StudentMovementsView : UserControl` parameterless constructor.
- `[StudentsListView.xaml.cs:StudentsListView]` — `public partial class StudentsListView : UserControl` parameterless constructor.
- `[StudentsStatusView.xaml.cs:StudentsStatusView]` — `public partial class StudentsStatusView : UserControl` parameterless constructor.

## Invariants

- `[StudentCardDialog.xaml:StudentCardDialog]` — Window enforces `FlowDirection="RightToLeft"`.
- `[StudentEditorView.xaml:StudentEditorView]` — Root layout enforces `FlowDirection="RightToLeft"`.
- `[StudentFileCorrectionEditorView.xaml:StudentFileCorrectionEditorView]` — Root layout enforces `FlowDirection="RightToLeft"`.
- `[StudentFilesView.xaml:StudentFilesView]` — Root layout enforces `FlowDirection="RightToLeft"`.
- `[StudentMovementCorrectionEditorView.xaml:StudentMovementCorrectionEditorView]` — Root layout enforces `FlowDirection="RightToLeft"`.
- `[StudentMovementsView.xaml:StudentMovementsView]` — Root layout enforces `FlowDirection="RightToLeft"`.
- `[StudentsListView.xaml:StudentsListView]` — Root layout enforces `FlowDirection="RightToLeft"`.
- `[StudentsStatusView.xaml:StudentsStatusView]` — Root layout enforces `FlowDirection="RightToLeft"`.

## Side Effects

- `[StudentCardDialog.xaml.cs:StudentCardDialog]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[StudentEditorView.xaml.cs:StudentEditorView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[StudentFileCorrectionEditorView.xaml.cs:StudentFileCorrectionEditorView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[StudentFilesView.xaml.cs:StudentFilesView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[StudentMovementCorrectionEditorView.xaml.cs:StudentMovementCorrectionEditorView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[StudentMovementsView.xaml.cs:StudentMovementsView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[StudentsListView.xaml.cs:StudentsListView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[StudentsStatusView.xaml.cs:StudentsStatusView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
