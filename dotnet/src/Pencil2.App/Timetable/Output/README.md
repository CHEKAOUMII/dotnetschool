# Timetable.Output

## Overview

Provides frozen timetable output snapshots, QuestPDF preview documents, FlowDocument pagination, modal printing, and XML/CSV/JSON export services for `Pencil2.App.Timetable.Output`.

## Interface

- `[TimetablePdfSnapshot.cs:TimetablePdfSnapshot]` — immutable `IDocumentOutputSnapshot` for Teacher, Class, Room, and Redistribution output. `Capture(...)` copies selected activities, redistribution rows, filter context, branding inputs, utilization totals, teacher assignments, class assignments, and room bookings.
- `[TimetablePrintRequest.cs:TimetablePrintRequest]` — convenience input retained for existing callers, with `Validation`, `Branding`, `ShowSeal`, and `CapturedAt` init properties.
- `[TimetablePrintRequest.cs:ITimetablePrintService]` — exposes snapshot-based `PrintAsync(TimetablePdfSnapshot, ...)`; request-based `PrintAsync(TimetablePrintRequest, ...)` synchronously captures and forwards.
- `[TimetablePrintDocumentBuilder.cs:TimetablePrintDocumentBuilder]` — builds FlowDocuments from frozen snapshots while retaining a request-based forwarding overload.
- `[TimetablePrintPaginator.cs:TimetablePrintPaginator]` — repeats frozen document context on every physical page while retaining a request-based constructor.
- `[TimetablePdfDocument.cs:TimetablePdfDocument]` — renders the frozen snapshot through QuestPDF, exposes preview metadata/input size, supports seal toggling, and exposes `Snapshot` internally for `Pencil2.App.Tests` capture assertions.
- `[FlowDocumentTimetablePrintService.cs:FlowDocumentTimetablePrintService]` — builds a modal WPF preview and print paginator from a snapshot. Branding is resolved only when absent from the supplied snapshot.
- `[TimetableOutputService.cs:ITimetableOutputService]` — exposes snapshot and convenience-request printing, `PrintPreparedAsync`, `PreviewPdfAsync`, and the existing export methods.
- `[TimetableOutputService.cs:TimetableOutputService]` — prepares snapshots through `DocumentSnapshotFactory`, routes prepared print snapshots to `ITimetablePrintService`, and opens prepared PDF snapshots through `IDocumentOutputService`.
- `[TimetableOutputService.cs:TimetableSaveFilePicker]` — exposes the native save-file picker used by timetable exports.

## Invariants

- `TimetablePdfSnapshot.Capture` performs one synchronous selection freeze before any branding await and returns copied immutable rows and summaries.
- `TimetableOutputService.PrepareSnapshotAsync` uses `AllowEmpty = true` so a zero-activity timetable remains a valid six-day grid. For PDF output, `DocumentSnapshotFactory` checks the size of the frozen input, including its title and context, before branding.
- Snapshot branding uses `DocumentSchoolYear`; no renderer rereads `TimetableDocument`, redistribution selections, filters, or workspace dirty state.
- Print and PDF consume the same `TeacherAssignedClasses`, `ClassAssignments`, `RoomBookings`, utilization totals, resource heading, and context.
- `TimetablePrintDocumentBuilder.BuildDocument(TimetablePrintRequest, ...)` and `TimetablePrintPaginator(..., TimetablePrintRequest)` are compatibility adapters that delegate through `TimetablePdfSnapshot.Capture`.
- `TimetablePdfDocument` uses the snapshot's input size when rendering the frozen context.
- Redistribution headings use the operation label and include a custom resource label when supplied. FlowDocument printing groups rows into sets of ten.
- `TimetablePrintPaginator.GetPage` preserves `DocumentPage.Missing` and clamps its repeated heading width.

## Side Effects

- `FlowDocumentTimetablePrintService.PrintAsync` may read `ISchoolIdentityStore`, opens a modal WPF preview with `Window.ShowDialog()`, and remains independent of WebView2 preview admission.
- The print preview can toggle institutional seal visibility and opens the system `PrintDialog` only after the user requests printing.
- `TimetableOutputService.OpenPreparedPdfAsync` passes a copied `TimetablePdfDocument` to `IDocumentOutputService`; `PreviewAdmission.Closing` feedback remains a caller responsibility.
- Timetable XML/CSV/JSON exports continue to clone documents and use `TimetableExportWriter` for staged atomic writes.
- `TimetableSaveFilePicker.ChooseFile` opens a modal `SaveFileDialog`.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
