# Reports

## Overview

Reporting page for document catalog selection, dynamic report field validation, and a PDF render command over the `IReportRenderer` port (`Pencil2.App.Reports`). No production renderer is registered (`UnavailablePort`), so the page is intentionally hidden from the sidebar and not offered by shell navigation; it renders nothing until an adapter is supplied.

## Interface

- `[ReportsViewModel.cs:ReportsViewModel]` — `public sealed class ReportsViewModel : PageViewModel, IPageActivation` exposing `Definitions`, `Selected`, `FieldValues`, `SchoolYear`, `CycleCode`, `LastPdf`, `StatusKey`, `RenderCommand`, and `ActivateAsync(CancellationToken)`.

## Invariants

- `[ReportsViewModel.cs:ReportsViewModel.RenderAsync]` — Disables `RenderCommand` when `IsBusy` or `Selected is null`; enforces fail-closed validation on required fields via `ReportValidation.MissingFields(data)` (setting `StatusKey = "Reports_MissingFields"` and aborting before rendering).
- `[ReportsViewModel.cs:ReportsViewModel.ActivateAsync]` — Synchronizes active session `SchoolYear` (`ISchoolYearProvider`) and `CycleCode` (`ICycleProvider`).

## Side Effects

- `[ReportsViewModel.cs:ReportsViewModel.RenderAsync]` — Invokes `IReportRenderer.RenderPdfAsync` and stores the resulting byte array in `LastPdf`; with the unavailable production port the call fails closed (`ModuleNotAvailableException`) before any bytes are stored.

## Subdirectories & Boundaries

- Views: [Views](./Views/README.md) — WPF user control view displaying document templates and preview controls.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
