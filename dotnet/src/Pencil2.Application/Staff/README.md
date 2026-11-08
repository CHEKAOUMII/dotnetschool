# Staff

## Overview

Educational and administrative staff operations, including inspector record tracking, staff attendance recording, compensation session monitoring, teacher performance analytics, tag note annotations with @-mentions, and daily operational reporting (`Pencil2.Application.Staff`).

## Interface

- `[StaffServiceContracts.cs:IInspectorService]` & `[InspectorService.cs:InspectorService]` — Inspector management (`InspectorFilter`, `InspectorRow`, `InspectorPage`, `InspectorSaveResult`).
- `[StaffServiceContracts.cs:IStaffAttendanceService]` & `[StaffAttendanceService.cs:StaffAttendanceService]` — Staff attendance records and statistics (`StaffAttendanceSaveRequest`, `StaffAttendanceRow`, `StaffAttendancePage`).
- `[StaffServiceContracts.cs:ICompensationService]` & `[CompensationService.cs:CompensationService]` — Replacement and compensation session tracking (`CompensationRowGroup`, `CompensationPage`, `CompensationFilterOptions`).
- `[StaffServiceContracts.cs:IDailyReportService]` & `[DailyReportService.cs:DailyReportService]` — Daily school administrative reports (`DailyReportDto`, `DailyReportAbsenceRow`, `DailyReportSessionRow`).
- `[StaffServiceContracts.cs:ITagNoteService]` & `[TagNoteService.cs:TagNoteService]` — Tag notes and annotations (`TagNoteSaveRequest`, `TagNoteGroup`).
- `[StaffServiceContracts.cs:ITeacherPerformanceService]` & `[TeacherPerformanceService.cs:TeacherPerformanceService]` — Teacher academic performance evaluations (`PerformanceAnalysis`, `TeacherPerformanceRow`).
- `[StaffPorts.cs:IInspectorRepository]`, `[StaffPorts.cs:IStaffAttendanceRepository]`, `[StaffPorts.cs:ICompensationRepository]`, `[StaffPorts.cs:ITagNoteRepository]`, `[StaffPorts.cs:ISupportSessionReader]`, `[StaffPorts.cs:ISchoolYearProvider]` — Persistence port contracts.
- `[MentionIndex.cs:IMentionIndex]` & `[MentionIndex.cs:MentionIndex]` — Searchable mention candidates (`MentionCandidate`, `IStaffSectionCatalog`).
- `[StaffTimetable.cs:IStaffTimetableReader]` & `[StaffTimetable.cs:NullStaffTimetableReader]` — Staff schedule inspection.
- `[SystemTagCatalog.cs:SystemTagTypes]`, `TagDetails`, `MentionLimits` — System tag types and mention bounds.
- `[TeacherNameSanitizer.cs:TeacherNameSanitizer]`, `[CompensationMerge.cs:CompensationMerge]`, `[AffectedSectionsResolver.cs:AffectedSectionsResolver]`, `[CsvExporter.cs:CsvExporter]`, `[Pagination.cs:Pagination]`.

## Invariants

- `[InspectorService.cs:InspectorService]` — Requires `Capability.InspectorsWrite` and validates non-empty names and cycles.
- `[StaffAttendanceService.cs:StaffAttendanceService]` — Requires `Capability.StaffWrite` and verifies attendance dates within the active school year.
- `[TagNoteService.cs:TagNoteService]` — Enforces allowed system tags (`SystemTagTypes`) and clamps candidate mention limits (`MentionLimits`).
- `[CompensationService.cs:CompensationService]` — Requires `Capability.StaffWrite` and merges identical replacement session records via `CompensationMerge`.

## Side Effects

- `[InspectorService.cs:InspectorService]`, `[StaffAttendanceService.cs:StaffAttendanceService]`, `[CompensationService.cs:CompensationService]`, `[TagNoteService.cs:TagNoteService]` — Mutates records in `IInspectorRepository`, `IStaffAttendanceRepository`, `ICompensationRepository`, and `ITagNoteRepository`.
- `[DailyReportService.cs:DailyReportService]`, `[TeacherPerformanceService.cs:TeacherPerformanceService]` — Read-only analytical aggregations.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
