# UnresolvedWorklist

## Overview

Provides user controls and view-models for reviewing, resolving, accepting, or rejecting unmapped and ambiguous import values through the unresolved worklist (`Pencil2.App.UnresolvedWorklist`).

## Interface

- `[UnresolvedWorklistViewModel.cs:UnresolvedWorklistItemViewModel]` — `public sealed class UnresolvedWorklistItemViewModel` exposing entity metadata, column name, raw text, suggested canonical match, match score, and scope cycle.
- `[UnresolvedWorklistViewModel.cs:UnresolvedWorklistViewModel]` — `public sealed class UnresolvedWorklistViewModel : PageViewModel` exposing `Items`, `IsEmpty`, `PendingCount`, `StatusMessage`, `RefreshCommand`, `AcceptCommand`, `RejectCommand`, and `ReResolveCommand`.
- `[UnresolvedWorklistView.xaml.cs:UnresolvedWorklistView]` — `public partial class UnresolvedWorklistView : UserControl` parameterless constructor.

## Invariants

- `[UnresolvedWorklistView.xaml:UnresolvedWorklistView]` — Root layout enforces `FlowDirection="RightToLeft"`.
- `[UnresolvedWorklistViewModel.cs:UnresolvedWorklistViewModel]` — Execution of `RefreshCommand`, `AcceptCommand`, `RejectCommand`, and `ReResolveCommand` is disabled while `IsBusy == true`.
- `[UnresolvedWorklistViewModel.cs:UnresolvedWorklistViewModel.AcceptAsync]` — Employs `IActorProvider.Current.Username` or falls back to `Environment.UserName` as the resolution actor.

## Side Effects

- `[UnresolvedWorklistView.xaml.cs:UnresolvedWorklistView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[UnresolvedWorklistViewModel.cs:UnresolvedWorklistViewModel]` — Persists lookup resolutions and status updates to SQLite database via `UnresolvedWorklistService`.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
