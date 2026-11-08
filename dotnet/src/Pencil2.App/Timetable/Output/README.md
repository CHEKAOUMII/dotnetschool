# Timetable.Output

## Overview

Provides document generation, FlowDocument pagination, printing, and file export services for school timetables, FET XML exports, and schedule change reports (`Pencil2.App.Timetable.Output`).

## Interface

- `[TimetablePrintRequest.cs:TimetableOutputKind]` — `public enum TimetableOutputKind` (`MasterTimetable`, `TeacherTimetable`, `ClassTimetable`).
- `[TimetablePrintRequest.cs:TimetablePrintRequest]` — `public sealed record TimetablePrintRequest` capturing title, subtitle, school year, layout, timetable data, and optional `TimetableValidationResult`.
- `[TimetablePrintRequest.cs:ITimetablePrintService]` — `public interface ITimetablePrintService` exposing `Task<bool> PrintAsync(TimetablePrintRequest request, CancellationToken ct = default)`.
- `[FlowDocumentTimetablePrintService.cs:FlowDocumentTimetablePrintService]` — `public sealed class FlowDocumentTimetablePrintService : ITimetablePrintService`.
- `[TimetableOutputService.cs:TimetableChangeReportFormat]` — `public enum TimetableChangeReportFormat { Csv, Json }`.
- `[TimetableOutputService.cs:ITimetableSaveFilePicker]` — `public interface ITimetableSaveFilePicker` exposing `string? ChooseFile(string fileName, string filter)`.
- `[TimetableOutputService.cs:TimetableSaveFilePicker]` — `public sealed class TimetableSaveFilePicker : ITimetableSaveFilePicker`.
- `[TimetableOutputService.cs:ITimetableOutputService]` — `public interface ITimetableOutputService` exposing `PrintAsync`, `ExportTeachersXmlAsync`, and `ExportChangesAsync`.
- `[TimetableOutputService.cs:TimetableOutputService]` — `public sealed class TimetableOutputService : ITimetableOutputService`.
- `[TimetableOutputService.cs:TimetableOutputServiceCollectionExtensions]` — `public static class TimetableOutputServiceCollectionExtensions` exposing `AddTimetableOutputServices(this IServiceCollection services)`.
- `[TimetablePrintDocumentBuilder.cs:TimetablePrintDocumentBuilder]` — `public static class TimetablePrintDocumentBuilder` exposing `BuildDocument(TimetablePrintRequest request)`.
- `[TimetablePrintPaginator.cs:TimetablePrintPaginator]` — `public sealed class TimetablePrintPaginator : DocumentPaginator, IDocumentPaginatorSource`.

## Invariants

- `[TimetablePrintDocumentBuilder.cs:TimetablePrintDocumentBuilder.BuildDocument]` — Enforces A4 landscape dimensions (29.7cm x 21.0cm) and right-to-left `FlowDirection.RightToLeft` for master, teacher, and class timetable documents.
- `[TimetablePrintPaginator.cs:TimetablePrintPaginator.GetPage]` — Renders page header, running footer with page index/count, and clips timetable table cells within printable margins.
- `[TimetableOutputService.cs:TimetableOutputService.ExportChangesAsync]` — Formats schedule differences as either CSV or JSON using UTF-8 encoding based on `format`.

## Side Effects

- `[TimetableOutputService.cs:TimetableOutputService.ExportTeachersXmlAsync]` — Writes FET XML output files to the local filesystem via user file picker.
- `[TimetableOutputService.cs:TimetableOutputService.ExportChangesAsync]` — Writes difference audit logs to disk files.
- `[FlowDocumentTimetablePrintService.cs:FlowDocumentTimetablePrintService.PrintAsync]` — Opens WPF `PrintDialog` and transmits print queues to Windows spooler.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
