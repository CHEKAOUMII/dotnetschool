# Reporting

## Overview

Report definition catalog, page geometry standards, required field validation, and the `IReportRenderer` port (`Pencil2.Infrastructure.Reporting`). `IReportRenderer` is a port only: the app composition registers no production renderer, so the `reports-forms` page is intentionally hidden and unimplemented.

## Interface

- `[ReportCatalog.cs:ReportPageSize]` — `public enum ReportPageSize` (`A4Portrait`, `A4Landscape`).
- `[ReportCatalog.cs:ReportDefinition]` — `public sealed record ReportDefinition(string Id, string TitleKey, ReportPageSize PageSize, bool UsesLetterhead, IReadOnlyList<string> RequiredFields)`.
- `[ReportCatalog.cs:ReportCatalog]` — `public static class ReportCatalog` exposing `All` and `Find(string id)`.
- `[ReportCatalog.cs:ReportData]` — `public sealed record ReportData(string ReportId, IReadOnlyDictionary<string, object?> Fields, string SchoolYear, string? CycleCode)`.
- `[ReportCatalog.cs:IReportRenderer]` — `public interface IReportRenderer` exposing `RenderPdfAsync(ReportData, CancellationToken)` and `RenderPreviewAsync(ReportData, int, CancellationToken)`.
- `[ReportCatalog.cs:ReportValidation]` — `public static class ReportValidation` exposing `MissingFields(ReportData data)`.

## Invariants

- `[ReportCatalog.cs:ReportValidation.MissingFields]` — Fails closed: checks that every field in `ReportDefinition.RequiredFields` is present and non-null in `ReportData.Fields`, returning missing field names or `unknown-report:<id>` prior to rendering.

## Side Effects

- None

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj`
