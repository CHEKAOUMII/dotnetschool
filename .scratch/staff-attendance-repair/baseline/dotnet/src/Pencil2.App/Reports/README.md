# Reports

## Overview

Manages document reporting catalog selection, dynamic report field validation, PDF rendering, and print export generation (`Pencil2.App.Reports`).

## Interface

- `[ReportsViewModel.cs:ReportsViewModel]` — `public sealed class ReportsViewModel : PageViewModel, IPageActivation` exposing `Definitions`, `Selected`, `FieldValues`, `SchoolYear`, `CycleCode`, `LastPdf`, `StatusKey`, and `RenderCommand`.

## Invariants

- `[ReportsViewModel.cs:ReportsViewModel.RenderAsync]` — Enforces fail-closed validation on required fields via `ReportValidation.MissingFields(data)` before invoking PDF rendering.
- `[ReportsViewModel.cs:ReportsViewModel.ActivateAsync]` — Automatically synchronizes active session school year and cycle code from their respective session providers.

## Side Effects

- `[ReportsViewModel.cs:ReportsViewModel.RenderAsync]` — Generates rendered PDF binary byte arrays via `IReportRenderer`.

## Subdirectories & Boundaries

- Views: [Views](./Views/README.md) — WPF user control view displaying document templates and preview controls.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
