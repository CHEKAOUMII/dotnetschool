# Redistribution handoff

Partial implementation only. Added optional actor, review-service and output constructor dependencies, timetable-write checks on mutation commands and direct apply/save/undo/redo/cancel paths, plus output commands and toolbar buttons. Printing snapshots every filtered row with its selected target and the draft document. Grade synchronization is not implemented; the optional review service is not yet used. No grade intents are created.

The current ITimetableWorkspace.ApplyChangeSet(TimetableChangeSet) has no grade-intent argument. An atomic API must accept the reviewed intents with the change set and capture both in one undo entry; separate Record intent calls do not satisfy the requirement. Complete review/semester UI, invalidation, permission and busy notifications, and real interaction tests before shipping. Recheck all mutation paths and output command busy behavior.

Focused Release command: dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj -c Release --no-restore --filter Timetable --verbosity quiet. Build blocked by IDE0011 in separately owned TimetableViewModel.cs lines 249, 264, 279. No tests ran. No commit made.
