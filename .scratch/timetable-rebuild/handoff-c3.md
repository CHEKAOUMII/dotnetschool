# C3 printing handoff

Only the request, output kind and print-service port were added in `dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintRequest.cs`. The native service, preview, pagination and tests remain unimplemented. No build or visual inspection was performed.

After the service exists, the parent can register `ITimetablePrintService` to its concrete implementation and pass a captured `TimetablePrintRequest` from the active timetable tab. Do not wire the port until the implementation and tests are complete.
