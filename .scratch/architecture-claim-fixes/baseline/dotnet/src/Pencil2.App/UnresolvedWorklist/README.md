# UnresolvedWorklist

## Overview

Provides user controls and view-models for reviewing, resolving, accepting, or rejecting unmapped and ambiguous import values through the unresolved worklist (`Pencil2.App.UnresolvedWorklist`).

## Interface

- `[UnresolvedWorklistViewModel.cs:UnresolvedWorklistItemViewModel]` — `public sealed class UnresolvedWorklistItemViewModel` with required init properties `EntityType`, `EntityRowId`, `ColumnName`, `RawText`, optional init properties `SuggestedCanonical`, `Score`, and mutable `ScopeCycle`.
- `[UnresolvedWorklistViewModel.cs:UnresolvedWorklistViewModel]` — `public sealed class UnresolvedWorklistViewModel : PageViewModel` exposing `Items`, `IsEmpty`, `PendingCount`, `StatusMessage`, `RefreshAsync()`, `RefreshCommand`, `AcceptCommand`, `RejectCommand`, and `ReResolveCommand`.
- `[UnresolvedWorklistView.xaml.cs:UnresolvedWorklistView]` — `public partial class UnresolvedWorklistView : UserControl` parameterless constructor `UnresolvedWorklistView()`.

## Invariants

- `[UnresolvedWorklistView.xaml:UnresolvedWorklistView]` — Root layout enforces `FlowDirection="RightToLeft"` with a read-only single-selection `DataGrid` (`AutoGenerateColumns="False"`, `IsReadOnly="True"`, `CanUserAddRows="False"`, `SelectionMode="Single"`, with only `ScopeCycle` editable via template `TextBox`).
- `[UnresolvedWorklistViewModel.cs:UnresolvedWorklistViewModel]` — Execution of `RefreshCommand` and `ReResolveCommand` requires `!IsBusy`, while `AcceptCommand` and `RejectCommand` require `!IsBusy && parameter is UnresolvedWorklistItemViewModel`; `[UnresolvedWorklistViewModel.cs:OnPropertyChanged]` re-notifies all four commands when `IsBusy` changes.
- `[UnresolvedWorklistViewModel.cs:RefreshCoreAsync]` — Caps fetched rows at 200 (`_service.PendingAsync(200)`) while querying total `PendingCount` via `_service.PendingCountAsync()`, recomputes `IsEmpty` as `Items.Count == 0`, and skips updating `StatusMessage` on `ErrorKind.Cancelled`.
- `[UnresolvedWorklistViewModel.cs:AcceptAsync]` / `[UnresolvedWorklistViewModel.cs:RejectAsync]` — No-op on `null` item; resolves actor name from `_actor?.Current.Username` when non-whitespace, falling back to `Environment.UserName`.

## Side Effects

- `[UnresolvedWorklistView.xaml.cs:UnresolvedWorklistView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree; `[UnresolvedWorklistView.xaml:DataGridTemplateColumn]` two-way binds `ScopeCycle` with `UpdateSourceTrigger=PropertyChanged`.
- `[UnresolvedWorklistViewModel.cs:RefreshCoreAsync]` — Queries `UnresolvedWorklistService.PendingAsync(200)` and `PendingCountAsync()`, clears/repopulates `Items`, and updates `PendingCount`, `IsEmpty`, and `StatusMessage`.
- `[UnresolvedWorklistViewModel.cs:AcceptAsync]` / `RejectAsync` / `ReResolveAsync` — Persists lookup resolutions, rejections, and re-evaluations to SQLite via `UnresolvedWorklistService` and refreshes pending items.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
