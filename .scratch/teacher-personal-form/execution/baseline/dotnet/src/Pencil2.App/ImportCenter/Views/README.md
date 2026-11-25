# ImportCenter.Views

## Overview

Provides the WPF `UserControl` view for the Import Center page, rendering the right-to-left import card grid, batch staging sections, and file drag-and-drop drop zones bound to `ImportCenterViewModel`.

## Interface

- `public partial class ImportCenterView : UserControl` — WPF view for the Import Center screen with parameterless constructor `ImportCenterView()` (`[ImportCenterView.xaml.cs:ImportCenterView]`, `[ImportCenterView.xaml:ImportCenterView]`).
- `internal ImportCenterRoot`, `GradesBatchSection`, `AbsencesBatchSection`, `ReviewSection`, `FetMappingSection`, `DepartedStudentsSection`, `RecentImportsExpander`, `RecentImportsSection` — XAML-named root `UserControl`, `Expander`, and conditional section `ContentControl` fields (`[ImportCenterView.xaml:ImportCenterRoot]`, `[ImportCenterView.xaml:GradesBatchSection]`, `[ImportCenterView.xaml:AbsencesBatchSection]`, `[ImportCenterView.xaml:ReviewSection]`, `[ImportCenterView.xaml:FetMappingSection]`, `[ImportCenterView.xaml:DepartedStudentsSection]`, `[ImportCenterView.xaml:RecentImportsExpander]`, `[ImportCenterView.xaml:RecentImportsSection]`).

## Invariants

- Drop-zone drag-over accepts only `DataFormats.FileDrop` payloads (`DragDropEffects.Copy`) and rejects all other drag formats (`DragDropEffects.None`) (`[ImportCenterView.xaml.cs:DropZone_DragOver]`).
- Dropped file paths are forwarded only when `DataFormats.FileDrop` is present and `DataContext` is an `ImportCenterViewModel` instance (`[ImportCenterView.xaml.cs:DropZone_Drop]`).
- Root layout enforces right-to-left presentation via `FlowDirection="RightToLeft"` (`[ImportCenterView.xaml:ImportCenterRoot]`).

## Side Effects

- `ImportCenterView()` invokes `InitializeComponent()` to inflate the XAML visual tree (`[ImportCenterView.xaml.cs:ImportCenterView]`).
- `DropZone_DragEnter` and `DropZone_DragOver` set attached property `Selection.IsSelected` to `true` on the sender `DependencyObject`, while `DropZone_DragLeave` and `DropZone_Drop` reset `Selection.IsSelected` to `false` (`[ImportCenterView.xaml.cs:DropZone_DragEnter]`, `[ImportCenterView.xaml.cs:DropZone_DragOver]`, `[ImportCenterView.xaml.cs:DropZone_DragLeave]`, `[ImportCenterView.xaml.cs:DropZone_Drop]`).
- `DropZone_DragOver` mutates `DragEventArgs.Effects` and sets `DragEventArgs.Handled = true` (`[ImportCenterView.xaml.cs:DropZone_DragOver]`).
- `DropZone_Drop` extracts dropped file paths and calls `ImportCenterViewModel.HandleFileDrop(string[])` (`[ImportCenterView.xaml.cs:DropZone_Drop]`).

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
