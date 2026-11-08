# Exporter handoff C2

Changed `dotnet/src/Pencil2.Application/Timetable/TimetableXmlExporter.cs` to emit comma-separated student group labels as separate XML elements. Changed `TimetableCsvChangeReportExporter.cs` to emit the UTF-8 preamble when requested and resolve known teacher keys to canonical names. Added BOM-off coverage in `dotnet/tests/Pencil2.Application.Tests/Timetable/TimetableCsvChangeReportExporterTests.cs`. Existing XML byte and parser regressions remain intact. These files were already untracked in the shared checkout; reviewed their relevant changes directly.

- `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj --filter "FullyQualifiedName~TimetableXmlExporterTests|FullyQualifiedName~TimetableCsvChangeReportExporterTests" --nologo`: 18 passed.
- `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj --filter FullyQualifiedName~TimetableXmlExporterIntegrationTests --nologo`: 2 passed.
- `dotnet build dotnet/Pencil2.sln -c Release --nologo`: succeeded, zero warnings/errors.

Next integration step: connect and verify output workflows and complete report metadata against ticket 11; this scoped work does not establish full export or printing acceptance. The document group parser recognizes plus separators; the XML export also splits commas in group original labels, so upstream group identity normalization should be reconciled separately.
