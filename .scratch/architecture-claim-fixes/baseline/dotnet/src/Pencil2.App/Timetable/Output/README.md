# Timetable.Output

## Overview

Provides document generation, QuestPDF snapshot/document composition, FlowDocument pagination, printing, and file export services for school timetables, FET XML exports, and schedule change reports (`Pencil2.App.Timetable.Output`).

## Interface

- `[TimetablePrintRequest.cs:TimetableOutputKind]` — `public enum TimetableOutputKind { Teacher, Class, Room, Redistribution }`.
- `[TimetablePrintRequest.cs:TimetablePrintRequest]` — `public sealed record TimetablePrintRequest(string SchoolYear, string CycleCode, bool HasUnsavedChanges, TimetableOutputKind Kind, string ResourceLabel, TimetableDocument Document, IReadOnlyList<TimetableRedistributionRow> RedistributionRows)` with `Validation`, `Branding`, `ShowSeal`, and `CapturedAt` init properties.
- `[TimetablePrintRequest.cs:ITimetablePrintService]` — `public interface ITimetablePrintService` exposing `Task<bool> PrintAsync(TimetablePrintRequest request, CancellationToken ct = default)`.
- `[TimetablePdfSnapshot.cs:TimetablePdfActivity]` — `public sealed record TimetablePdfActivity(...)`.
- `[TimetablePdfSnapshot.cs:TimetablePdfRedistributionRow]` — `public sealed record TimetablePdfRedistributionRow(...)`.
- `[TimetablePdfSnapshot.cs:TimetablePdfSnapshot]` — `public sealed record TimetablePdfSnapshot(...)` exposing static `Capture(TimetablePrintRequest request, DateTimeOffset capturedAt)`.
- `[TimetablePdfDocument.cs:TimetablePdfDocument]` — `public sealed class TimetablePdfDocument(TimetablePdfSnapshot snapshot, string? context = null) : IDocument, ISealToggleablePdfDocument` exposing `Metadata`, `InputSize`, `CanToggleSeal`, `WithSeal(bool showSeal)`, `AssignTracks(IEnumerable<TimetablePdfActivity>)`, and `Compose(IDocumentContainer container)`.
- `[FlowDocumentTimetablePrintService.cs:ITimetablePrintDialog]` — `public interface ITimetablePrintDialog` exposing `ShowDialog()` and `PrintDocument(DocumentPaginator, string)`.
- `[FlowDocumentTimetablePrintService.cs:WpfTimetablePrintDialog]` — `public sealed class WpfTimetablePrintDialog : ITimetablePrintDialog`.
- `[FlowDocumentTimetablePrintService.cs:FlowDocumentTimetablePrintService]` — `public sealed class FlowDocumentTimetablePrintService(ISchoolIdentityStore? identityStore = null) : ITimetablePrintService` exposing `PrintAsync`.
- `[TimetableOutputService.cs:TimetableChangeReportFormat]` — `public enum TimetableChangeReportFormat { Csv, Json }`.
- `[TimetableOutputService.cs:ITimetableSaveFilePicker]` — `public interface ITimetableSaveFilePicker` exposing `string? ChooseFile(string fileName, string filter)`.
- `[TimetableOutputService.cs:TimetableSaveFilePicker]` — `public sealed class TimetableSaveFilePicker : ITimetableSaveFilePicker`.
- `[TimetableOutputService.cs:ITimetableOutputService]` — `public interface ITimetableOutputService` exposing `PrintAsync`, `ExportTeachersXmlAsync`, and `ExportChangesAsync`.
- `[TimetableOutputService.cs:TimetableOutputService]` — `public sealed class TimetableOutputService : ITimetableOutputService`.
- `[TimetableOutputService.cs:TimetableOutputServiceCollectionExtensions]` — `public static class TimetableOutputServiceCollectionExtensions` exposing `AddTimetableOutputServices(this IServiceCollection services)`.
- `[TimetablePrintDocumentBuilder.cs:TimetablePrintDocumentBuilder]` — `public static class TimetablePrintDocumentBuilder` exposing `BuildDocument(TimetablePrintRequest request, DocumentBrandingSnapshot? branding = null)`.
- `[TimetablePrintPaginator.cs:TimetablePrintPaginator]` — `public sealed class TimetablePrintPaginator : DocumentPaginator, IDocumentPaginatorSource`.

## Invariants

- `[TimetablePrintDocumentBuilder.cs:BuildDocument]` — Throws `ArgumentNullException` on null `request`; configures an RTL `FlowDocument` with fixed A4 landscape size (`1122.52 x 793.70`, `ColumnWidth = 1050`); `[TimetablePrintDocumentBuilder.cs:AssignActivitiesToTracks]` avoids overlapping spans on the same track; `[TimetablePrintDocumentBuilder.cs:AddTrackHalfDayCells]` clamps column spans to `[1, 4 - slot + 1]`; `[TimetablePrintDocumentBuilder.cs:AddRedistribution]` chunks rows into batches of 10 per section.
- `[TimetablePrintPaginator.cs:GetPage]` — Preserves `DocumentPage.Missing` when returned by the inner paginator and clamps header `MaxTextWidth` to `Math.Max(1, page.Size.Width - 72)`.
- `[TimetablePdfSnapshot.cs:TimetablePdfSnapshot.Capture]` — Validates non-null `request` and enforces `DocumentOutputService.CheckInputSize` before building the immutable snapshot.
- `[TimetablePdfDocument.cs:TimetablePdfDocument]` — Validates non-null `snapshot`; `[TimetablePdfDocument.cs:AssignTracks]` prevents overlapping `[StartPeriodIndex, StartPeriodIndex + Duration)` intervals per track; `[TimetablePdfDocument.cs:AddTrack]` clamps spans to `[1, 5 - slot]`; `[TimetablePdfDocument.cs:AddSummary]` computes room utilization against a 48-slot week.
- `[FlowDocumentTimetablePrintService.cs:PrintAsync]` — Snapshots `request.Document.Clone()`, copies `RedistributionRows`, resolves `Branding` and `CapturedAt`, and `[FlowDocumentTimetablePrintService.cs:Print]` forces `PrintTicket` to `ISOA4` `Landscape` before and after `PrintDialog.ShowDialog()`.
- `[TimetableOutputService.cs:TimetableOutputService]` — Clones `workspace.DraftDocument` before exporting, checks cancellation, throws `ArgumentOutOfRangeException` on unsupported `TimetableChangeReportFormat`, and requires confirmation via `IMessageService.ConfirmAsync` when `dirty` is `true` in `SaveAsync`.

## Side Effects

- `[FlowDocumentTimetablePrintService.cs:PrintAsync]` — Reads `ISchoolIdentityStore.GetAsync` and `TimeProvider.System.GetLocalNow()`, opens a modal WPF preview `Window` (`preview.ShowDialog()`), and `[FlowDocumentTimetablePrintService.cs:Print]` displays `PrintDialog`, mutates `PrintTicket`, and prints `"استعمال الزمن"`.
- `[TimetableOutputService.cs:TimetableSaveFilePicker.ChooseFile]` — Opens a modal `SaveFileDialog`.
- `[TimetableOutputService.cs:SaveAsync]` — Displays confirmation prompt when dirty, invokes file picker, and writes bytes to disk via `File.WriteAllBytesAsync`.
- `[TimetableOutputService.cs:TimetableOutputServiceCollectionExtensions.AddTimetableOutputServices]` — Registers transient `ITimetablePrintService`, `ITimetableSaveFilePicker`, and `ITimetableOutputService` in `IServiceCollection`.
- `[TimetablePrintDocumentBuilder.cs:BuildDocument]` — Reads `Application.Current?.TryFindResource("Pencil.FontMain")` and `TimeProvider.System.GetLocalNow()`.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
