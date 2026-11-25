# Students.Views

## Overview

Provides WPF user control views, reusable column sort headers, and dialog windows for student roster management, student card printing, student editing forms, archival file tracking, registration status changes, and movement history with correction dialogs (`Pencil2.App.Students.Views`).

## Interface

- `[StudentCardDialog.xaml.cs:StudentCardDialog]` — `public partial class StudentCardDialog : Window` parameterless constructor.
- `[StudentEditorView.xaml.cs:StudentEditorView]` — `public partial class StudentEditorView : UserControl` parameterless constructor.
- `[StudentFileCorrectionEditorView.xaml.cs:StudentFileCorrectionEditorView]` — `public partial class StudentFileCorrectionEditorView : UserControl` parameterless constructor.
- `[StudentFilesView.xaml.cs:StudentFilesView]` — `public partial class StudentFilesView : UserControl` parameterless constructor.
- `[StudentMovementCorrectionEditorView.xaml.cs:StudentMovementCorrectionEditorView]` — `public partial class StudentMovementCorrectionEditorView : UserControl` parameterless constructor.
- `[StudentMovementsView.xaml.cs:StudentMovementsView]` — `public partial class StudentMovementsView : UserControl` parameterless constructor.
- `[StudentsListView.xaml.cs:StudentsListView]` — `public partial class StudentsListView : UserControl` parameterless constructor; exposes named `[StudentsListView.xaml:SearchBox]` and `[StudentsListView.xaml:StudentsGrid]`.
- `[StudentSortHeader.xaml.cs:StudentSortHeader]` — `public partial class StudentSortHeader : Button` with parameterless constructor `StudentSortHeader()`, dependency properties `SortKeyProperty`, `LabelProperty`, and CLR wrappers `SortKey` and `Label`.
- `[StudentsStatusView.xaml.cs:StudentsStatusView]` — `public partial class StudentsStatusView : UserControl` parameterless constructor; exposes named `[StudentsStatusView.xaml:RowsGrid]`.

## Invariants

- `[StudentCardDialog.xaml:StudentCardDialog]` — Window enforces `FlowDirection="RightToLeft"`; `[StudentCardDialog.xaml.cs:OnDataContextChanged]` unsubscribes `CloseRequested` and `FullProfileRequested` from the previous `StudentCardViewModel` before subscribing to the new instance.
- `[StudentEditorView.xaml:SchoolYear]` — `SchoolYear` `TextBox` is `IsReadOnly="True"`.
- `[StudentFilesView.xaml:SchoolYear]` — `SchoolYear` `TextBox` is `IsReadOnly="True"` and `[StudentFilesView.xaml:Rows]` `DataGrid` sets `CanUserAddRows="False"`, `IsReadOnly="True"`.
- `[StudentMovementsView.xaml:SchoolYear]` — `SchoolYear` `TextBox` is `IsReadOnly="True"`, `[StudentMovementsView.xaml:CanAddMovement]` gates new-movement card `IsEnabled`, and `[StudentMovementsView.xaml:Rows]` `DataGrid` sets `SelectionMode="Single"`, `CanUserAddRows="False"`, `IsReadOnly="True"`.
- `[StudentsListView.xaml.cs:StudentsListView]` — Does not subscribe to `Loaded` (data loading is driven by shell via `IPageActivation`); `[StudentsListView.xaml.cs:OnGridDoubleClick]` runs `OpenCardCommand` only when `Selected` is non-null and `CanExecute` is true; `[StudentsListView.xaml.cs:OnSearchBoxKeyDown]` runs `SearchCommand` on `Enter` when `CanExecute` is true; `[StudentsListView.xaml:StudentsGrid]` is read-only single-selection delegating sorting to `StudentSortHeader` (`index`, `massar_code`, `full_name`, `class_name`, `gender`, `birth_date`); `[StudentsListView.xaml:ProgressBar]` sets `Maximum="20"`.
- `[StudentSortHeader.xaml:Button]` — Expects an ancestor `UserControl` whose `DataContext` exposes `SortCommand`, `SortColumn`, and `SortDescending`.
- `[StudentsStatusView.xaml:RowsGrid]` — Read-only extended full-row-selection grid (`SelectionMode="Extended"`, `SelectionUnit="FullRow"`, `AutoGenerateColumns="False"`, `CanUserAddRows="False"`, `IsReadOnly="True"`); `[StudentsStatusView.xaml.cs:OnSelectionChanged]` forwards selected rows only when `DataContext` is `StudentsStatusViewModel`; `[StudentsStatusView.xaml:PageScaffold]` marks `SchoolYear` `IsReadOnly="True"` and uses `FlowDirection="RightToLeft"` (`SchoolYear`, `TargetStatus`, `ExportPath` override to `LeftToRight`).

## Side Effects

- `[StudentCardDialog.xaml.cs:StudentCardDialog]` — Invokes `InitializeComponent()`; `[StudentCardDialog.xaml.cs:OnDataContextChanged]` subscribes to `CloseRequested`/`FullProfileRequested` and asynchronously executes `_viewModel.LoadCommand.ExecuteAsync(null)`; `[StudentCardDialog.xaml.cs:OnCloseRequested]` and `[StudentCardDialog.xaml.cs:OnFullProfileRequested]` close the window via `Close()`.
- `[StudentEditorView.xaml.cs:StudentEditorView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[StudentFileCorrectionEditorView.xaml.cs:StudentFileCorrectionEditorView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[StudentFilesView.xaml.cs:StudentFilesView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[StudentMovementCorrectionEditorView.xaml.cs:StudentMovementCorrectionEditorView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[StudentMovementsView.xaml.cs:StudentMovementsView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[StudentsListView.xaml.cs:StudentsListView]` — Invokes `InitializeComponent()` and attaches `PreviewKeyDown` (`Ctrl+F` focuses/selects `SearchBox`), `SearchBox.KeyDown`, and `StudentsGrid.MouseDoubleClick` handlers.
- `[StudentSortHeader.xaml.cs:StudentSortHeader]` — Invokes `InitializeComponent()`; clicking `[StudentSortHeader.xaml:Button]` invokes ancestor `SortCommand` with `SortKey`.
- `[StudentsStatusView.xaml.cs:StudentsStatusView]` — Invokes `InitializeComponent()`; `[StudentsStatusView.xaml.cs:OnSelectionChanged]` mutates `StudentsStatusViewModel` selection via `SetSelectedRows(...)`.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
