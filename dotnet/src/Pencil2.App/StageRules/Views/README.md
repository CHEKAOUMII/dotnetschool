# StageRules.Views

## Overview

Provides the WPF user control view for academic stage progression rules, evaluation criteria, age and repetition policy, and change history (`Pencil2.App.StageRules.Views`).

## Interface

- `[StageRulesView.xaml.cs:StageRulesView]` — `public partial class StageRulesView : UserControl` with parameterless constructor `StageRulesView()`.
- `[StageRulesView.xaml:StageRulesView]` — XAML view binding `StageRulesViewModel` page properties/commands (`SchoolYear`, `LoadCommand`, `RefreshCommand`, `RetrySectionCommand`, `IsBusy`, `ReadOnlyMessage`, `IsReadOnly`, `CanEdit`, `StatusMessage`, `ErrorCode`, `SelectedSectionIndex`), tabbed views (`Coefficients`, `ExamCounts`, `Weights`, `MissingRules`, `AgePolicy`, `ChangeLog`), and the shared rule edit panel (`ActiveEdit`, `SaveCommand`, `ResetCommand`, `CancelCommand`).

## Invariants

- `[StageRulesView.xaml.cs:StageRulesView]` — Does not subscribe to `Loaded`; data loading is driven by the shell via `IPageActivation` because WPF reuses this view instance across year/cycle switches.
- `[StageRulesView.xaml:UserControl]` — Root layout enforces `FlowDirection="RightToLeft"`, while numeric edit `TextBox` controls (`ActiveEdit.Value`, `ActiveEdit.ExamWeightPercent`, `ActiveEdit.ActivityWeightPercent`) override `FlowDirection="LeftToRight"` and set `ValidatesOnExceptions="True"`.
- `[StageRulesView.xaml:DataGrid]` — All six `DataGrid`s (`Coefficients`, `ExamCounts`, `Weights`, `MissingRules`, `AgePolicy.ExpectedAges`, `ChangeLog`) enforce `AutoGenerateColumns="False"`, `CanUserAddRows="False"`, `CanUserDeleteRows="False"`; the five rule/log grids also enforce `IsReadOnly="True"` and `SelectionMode="Single"`, while `AgePolicy.ExpectedAges` binds `IsReadOnly` to inverse `CanWrite`.
- `[StageRulesView.xaml:ui:FormField]` — `ActiveEdit.Reason` field is marked `IsRequired="True"`.
- `[StageRulesView.xaml:ui:InfoBar]` — Read-only `InfoBar` binds `IsOpen` (`Mode=OneWay`) to `IsReadOnly`; footer `InfoBar` switches severity to `Danger` when `ErrorCode` is non-empty.

## Side Effects

- `[StageRulesView.xaml.cs:StageRulesView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree (no direct I/O or code-behind event handlers).
- `[StageRulesView.xaml:UserControl]` — Two-way bindings and `Button.Command` bindings propagate user selections/edits and invoke bound `StageRulesViewModel` / `AgePolicySettingsViewModel` commands.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
