# Reports

## Overview

Manages document reporting catalog selection, dynamic report field validation, PDF rendering, and print export generation (`Pencil2.App.Reports`).

## Interface

- `[ReportsViewModel.cs:ReportsViewModel]` — `public sealed class ReportsViewModel : PageViewModel, IPageActivation` exposing `Definitions`, `Selected`, `FieldValues`, `SchoolYear`, `CycleCode`, `LastPdf`, `StatusKey`, `RenderCommand`, and `ActivateAsync(CancellationToken)`.

## Invariants

- `[ReportsViewModel.cs:ReportsViewModel.RenderAsync]` — Disables `RenderCommand` when `IsBusy` or `Selected is null`; enforces fail-closed validation on required fields via `ReportValidation.MissingFields(data)` (setting `StatusKey = "Reports_MissingFields"` and aborting before rendering).
- `[ReportsViewModel.cs:ReportsViewModel.ActivateAsync]` — Synchronizes active session `SchoolYear` (`ISchoolYearProvider`) and `CycleCode` (`ICycleProvider`).

## Side Effects

- `[ReportsViewModel.cs:ReportsViewModel.RenderAsync]` — Invokes `IReportRenderer.RenderPdfAsync` and stores the resulting byte array in `LastPdf`.

## Subdirectories & Boundaries

- Views: [Views](./Views/README.md) — WPF user control view displaying document templates and preview controls.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
