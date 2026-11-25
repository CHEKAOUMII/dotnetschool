# Teachers.Views

## Overview

Provides WPF user control views for teacher management, embedded profiles, workload review, documents, assignment editors, affiliation corrections, and staff directory listings (`Pencil2.App.Teachers.Views`).

## Interface

- `[TeacherAffiliationCorrectionEditorView.xaml.cs:TeacherAffiliationCorrectionEditorView]` — `public partial class TeacherAffiliationCorrectionEditorView : UserControl` parameterless constructor.
- `[TeacherAssignmentCorrectionEditorView.xaml.cs:TeacherAssignmentCorrectionEditorView]` — `public partial class TeacherAssignmentCorrectionEditorView : UserControl` parameterless constructor.
- `[TeacherDetailView.xaml.cs:TeacherDetailView]` — `public partial class TeacherDetailView : UserControl` parameterless constructor.
- `[TeacherEditorView.xaml.cs:TeacherEditorView]` — `public partial class TeacherEditorView : UserControl` parameterless constructor.
- `[TeachersView.xaml.cs:TeachersView]` — `public partial class TeachersView : UserControl` parameterless constructor.
- `[TeacherWorkspaceView.xaml.cs:TeacherWorkspaceView]` — `public partial class TeacherWorkspaceView : UserControl` parameterless constructor.

## Invariants

- `[TeacherAffiliationCorrectionEditorView.xaml:TeacherAffiliationCorrectionEditorView]` — Root layout enforces `FlowDirection="RightToLeft"`, while `ProposedHoursCount`, `ProposedStartDate`, and `ProposedEndDate` override `FlowDirection="LeftToRight"`.
- `[TeacherAssignmentCorrectionEditorView.xaml:TeacherAssignmentCorrectionEditorView]` — Root layout enforces `FlowDirection="RightToLeft"`, while `ProposedWeeklyHours`, `ProposedEffectiveFrom`, and `ProposedEffectiveTo` override `FlowDirection="LeftToRight"`.
- `[TeacherDetailView.xaml:TeacherDetailView]` — Root layout enforces `FlowDirection="RightToLeft"` (`Teacher.Code`, `Teacher.Phone`, `Teacher.Email`, `Teacher.HireDate` override to `LeftToRight`); `[TeacherDetailView.xaml:DataGrid]` enforces `AutoGenerateColumns="False"`, `CanUserAddRows="False"`, `IsReadOnly="True"`, `SelectionMode="Single"` on `Assignments`, `Affiliations`, `Absences`, `Replacements`, and `InspectionVisits`; `[TeacherDetailView.xaml:CanWrite/CanAssign]` gates edit/add/delete actions.
- `[TeacherEditorView.xaml:TeacherEditorView]` — Root layout enforces `FlowDirection="RightToLeft"`, while `Code`, `Phone`, `Email`, and `HireDate` override `FlowDirection="LeftToRight"`.
- `[TeachersView.xaml:TeachersView]` — Root layout enforces `FlowDirection="RightToLeft"`; `IsWorkspaceOpen` switches between `DirectoryPage` and the embedded `WorkspaceHost`. Row `OpenRowCommand` shows the profile within this page; the editor drawer remains for create/edit. `[TeachersView.xaml:DataGrid]` enforces `AutoGenerateColumns="False"`, `CanUserAddRows="False"`, `IsReadOnly="True"`, `SelectionMode="Single"`.
- `[TeacherWorkspaceView.xaml:TeacherWorkspaceView]` — The Teaching tab shows sections and weekly hours from the saved timetable. Save changes in «إعادة توزيع الحصص» and use «تحديث» in the teacher profile to reload them.

## Side Effects

- `[TeacherAffiliationCorrectionEditorView.xaml.cs:TeacherAffiliationCorrectionEditorView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[TeacherAssignmentCorrectionEditorView.xaml.cs:TeacherAssignmentCorrectionEditorView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[TeacherDetailView.xaml.cs:TeacherDetailView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[TeacherEditorView.xaml.cs:TeacherEditorView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[TeachersView.xaml.cs:TeachersView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[TeacherWorkspaceView.xaml.cs:TeacherWorkspaceView]` — Invokes `InitializeComponent()`. The profile's return button raises `CloseRequested` after checking for unsaved changes; its owning `TeachersViewModel` returns to the directory.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
