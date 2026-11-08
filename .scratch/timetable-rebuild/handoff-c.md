# Assignment C handoff

Partial implementation only. XML export now serializes through a UTF-8 stream so the declaration matches the exported bytes. Added a regression that parses actual bytes and checks Arabic and XML escaping. No Output facade or registration extension has been implemented; B cannot bind the contract yet. Native print/preview, save dialogs, report metadata and cancellation coverage remain outstanding.

Validation attempted: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj -c Release --filter FullyQualifiedName~Utf8ExportBytesDeclareTheirEncodingAndRoundTripArabic --nologo`. Compilation failed in A-owned FetTimetableCommitter.cs: missing CreateDocumentJson and BuildActivities, and incompatible source metadata type. The regression has not run. No native visual verification was performed.

Next: implement the exact Output contract in assignments-2026-11-03.md and its dedicated printing and file adapters, finish CSV/JSON metadata and focused tests, then run current-source tests and inspect native print preview. No cross-ownership code change is proposed beyond B registering and binding the documented extension.
