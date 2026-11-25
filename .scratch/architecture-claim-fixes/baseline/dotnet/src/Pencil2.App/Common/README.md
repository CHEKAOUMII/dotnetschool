# Common

## Overview

Shared UI infrastructure providing exception triage, user confirmation prompts, print preview generation, value converters, and MVVM utilities across Pencil2.App (`Pencil2.App.Common`).

## Interface

- `[ExceptionTriage.cs:ExceptionTriage]` — `public static class ExceptionTriage` exposing `IsRecoverable(Exception exception)`.
- `[IUserPrompts.cs:IUserPrompts]` — `public interface IUserPrompts` exposing `ConfirmAsync(...)` and `Toast(...)`.
- `[PrintPreviewService.cs:PrintPreviewRequest]` — `public sealed record PrintPreviewRequest(...)`.
- `[PrintPreviewService.cs:PrintPreviewOutcome]` — `public sealed record PrintPreviewOutcome(bool Ok, string? Error, byte[]? Pdf = null)`.
- `[PrintPreviewService.cs:PrintPreviewService]` — `public sealed class PrintPreviewService` exposing `EmptyRowsError`, `BuildReportData(...)`, `PreviewAsync(...)`, and `ExportPdfAsync(...)`.
- `[SharedBlocksComposition.cs:SharedBlocksComposition]` — `public static class SharedBlocksComposition` exposing `AddStaffSharedBlocks(this IServiceCollection services)`.
- `[SharedConverters.cs:GradeColorConverter]` — `public sealed class GradeColorConverter : IValueConverter` exposing `BandKey(double)`, `FallbackColor(double)`, `Convert(...)`, and `ConvertBack(...)`.
- `[SharedConverters.cs:GenderLabelConverter]` — `public sealed class GenderLabelConverter : IValueConverter` exposing `ToLabel(string?)`, `Convert(...)`, and `ConvertBack(...)`.

## Invariants

- `[ExceptionTriage.cs:ExceptionTriage.IsRecoverable]` — Enforces non-null exception (`ArgumentNullException.ThrowIfNull`); deems an exception recoverable when classified as any kind other than `ErrorKind.Unexpected`.
- `[PrintPreviewService.cs:PrintPreviewService.PreviewAsync]` / `[PrintPreviewService.cs:PrintPreviewService.ExportPdfAsync]` — Rejects empty `request.Rows` with `PrintPreviewOutcome(false, EmptyRowsError)` and converts non-cancellation failures via `ICommandErrorSink.Describe`.
- `[PrintPreviewService.cs:PrintPreviewService.BuildReportData]` — Preserves `request.SchoolYear` as the `"schoolYear"` field even if `request.ExtraFields` contains `"schoolYear"`.
- `[SharedConverters.cs:GradeColorConverter]` / `[SharedConverters.cs:GenderLabelConverter]` — One-way converters (`ConvertBack` throws `NotSupportedException`); `GradeColorConverter` maps unparsable inputs to the lowest grade band and falls back to frozen theme brushes.

## Side Effects

- `[PrintPreviewService.cs:PrintPreviewService.PreviewAsync]` / `[PrintPreviewService.cs:PrintPreviewService.ExportPdfAsync]` — Queries `ISchoolIdentityStore.GetAsync` and invokes `IReportRenderer` (`RenderPreviewAsync` / `RenderPdfAsync`) to produce PDF byte buffers.
- `[SharedBlocksComposition.cs:SharedBlocksComposition.AddStaffSharedBlocks]` — Registers `IStaffTimetableReader` (`NullStaffTimetableReader.Instance`) as singleton and `PrintPreviewService` as transient in DI.

## Subdirectories & Boundaries

- Documents: [Documents](./Documents/README.md) — Shared PDF preview, QuestPDF theming, FlowDocument branding/printing, WebView2 viewer hosting, and atomic PDF saving.
- Errors: [Errors](./Errors/README.md) — Exception triage, classification, and localized user-error presentation.
- Mvvm: [Mvvm](./Mvvm/README.md) — View-model bases, busy scope tracking, debouncers, and command error reporting.
- Session: [Session](./Session/README.md) — Session-level service contracts for destination switching, cycle selection, and active year management.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
