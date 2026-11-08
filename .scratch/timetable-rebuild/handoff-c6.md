# C6 handoff

Added `dotnet/src/Pencil2.App/Timetable/Output/TimetableOutputService.cs`: facade, native save picker and DI extension. Parent must call `services.AddTimetableOutputServices()` and bind commands. Exports render bytes before prompting, confirm dirty drafts, and propagate write failures; JSON uses the current actor and workspace destination.

Release solution build succeeded (0 warnings/errors). Existing focused print output tests passed (5). No new facade tests were completed: cancellation, real-file XML/CSV/JSON and write-failure regression coverage remains required before accepting this assignment. Native dialog behavior was not verified interactively. This handoff does not claim feature completion.
