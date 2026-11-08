# Teachers.Views

## Overview

Provides WPF user control views for teacher management, teacher profiles, assignment editors, affiliation corrections, and staff directory listings (`Pencil2.App.Teachers.Views`).

## Interface

- `[TeacherAffiliationCorrectionEditorView.xaml.cs:TeacherAffiliationCorrectionEditorView]` — `public partial class TeacherAffiliationCorrectionEditorView : UserControl` parameterless constructor.
- `[TeacherAssignmentCorrectionEditorView.xaml.cs:TeacherAssignmentCorrectionEditorView]` — `public partial class TeacherAssignmentCorrectionEditorView : UserControl` parameterless constructor.
- `[TeacherDetailView.xaml.cs:TeacherDetailView]` — `public partial class TeacherDetailView : UserControl` parameterless constructor.
- `[TeacherEditorView.xaml.cs:TeacherEditorView]` — `public partial class TeacherEditorView : UserControl` parameterless constructor.
- `[TeachersView.xaml.cs:TeachersView]` — `public partial class TeachersView : UserControl` parameterless constructor.

## Invariants

- `[TeacherAffiliationCorrectionEditorView.xaml:TeacherAffiliationCorrectionEditorView]` — Root layout enforces `FlowDirection="RightToLeft"`.
- `[TeacherAssignmentCorrectionEditorView.xaml:TeacherAssignmentCorrectionEditorView]` — Root layout enforces `FlowDirection="RightToLeft"`.
- `[TeacherDetailView.xaml:TeacherDetailView]` — Root layout enforces `FlowDirection="RightToLeft"`.
- `[TeacherEditorView.xaml:TeacherEditorView]` — Root layout enforces `FlowDirection="RightToLeft"`.
- `[TeachersView.xaml:TeachersView]` — Root layout enforces `FlowDirection="RightToLeft"`.

## Side Effects

- `[TeacherAffiliationCorrectionEditorView.xaml.cs:TeacherAffiliationCorrectionEditorView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[TeacherAssignmentCorrectionEditorView.xaml.cs:TeacherAssignmentCorrectionEditorView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[TeacherDetailView.xaml.cs:TeacherDetailView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[TeacherEditorView.xaml.cs:TeacherEditorView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[TeachersView.xaml.cs:TeachersView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
