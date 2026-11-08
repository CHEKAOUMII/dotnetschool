# Timetable print service handoff

Implemented `FlowDocumentTimetablePrintService` in `dotnet/src/Pencil2.App/Timetable/Output`. Register `ITimetablePrintService` to `FlowDocumentTimetablePrintService` in the composition root. The caller must invoke it on the WPF UI thread. Preview uses the builder document and a native A4 landscape print dialog; closing or cancelling returns false, and successful submission returns true. Visual/printer verification remains for the parent.

Checks:
- `dotnet build dotnet/Pencil2.sln -c Release --no-restore` — passed, zero warnings/errors.
- `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj -c Release --filter 'FullyQualifiedName~TimetablePrintDocumentBuilderTests|FullyQualifiedName~FlowDocumentTimetablePrintServiceTests'` — passed, 5 tests, including pre-cancellation.
