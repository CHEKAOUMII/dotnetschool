# Staff

## Overview

Educational and administrative staff operations, including inspector record tracking, staff attendance recording, compensation session monitoring, teacher performance analytics, tag note annotations with @-mentions, and daily operational reporting (`Pencil2.Application.Staff`).

## Interface

- `[StaffServiceContracts.cs:IInspectorService]` & `[InspectorService.cs:InspectorService]` — Inspector management (`InspectorFilter`, `InspectorRow`, `InspectorPage`, `InspectorSaveResult`, `SanitizeSpecialties`).
- `[StaffServiceContracts.cs:IStaffAttendanceService]` & `[StaffAttendanceService.cs:StaffAttendanceService]` — Staff attendance records, timetable-filtered dates, and impact preview (`StaffAttendanceSaveRequest`, `StaffAttendanceSaveOutcome`, `StaffAttendanceRow`, `StaffAttendancePage`, `StaffAbsenceImpact`, `StaffLostSession`).
- `[StaffServiceContracts.cs:ICompensationService]` & `[CompensationService.cs:CompensationService]` — Replacement and compensation session tracking (`CompensationRowGroup`, `CompensationPage`, `CompensationFilterOptions`).
- `[StaffServiceContracts.cs:IDailyReportService]` & `[DailyReportService.cs:DailyReportService]` — Daily school administrative reports (`DailyReportDto`, `DailyReportAbsenceRow`, `DailyReportSessionRow`, `DailyReportTardinessRow`, `DailyReportSectionHours`, `DailyReportCompensatedSessionRow`, `DailyReportStudentSectionRow`, `DailyReportTagRow`, `FormatCycleLabel`).
- `[StaffServiceContracts.cs:ITagNoteService]` & `[TagNoteService.cs:TagNoteService]` — Tag notes and annotations (`TagNoteSaveRequest`, `TagNoteGroup`).
- `[StaffServiceContracts.cs:ITeacherPerformanceService]` & `[TeacherPerformanceService.cs:TeacherPerformanceService]` — Teacher academic performance evaluations and CSV export (`PerformanceInputs`, `PerformanceTeacherOption`, `PerformanceAnalysis`, `TeacherPerformanceRow`, `InvalidateCache`, `ExportCsvAsync`).
- `[StaffPorts.cs:IInspectorRepository]`, `[StaffPorts.cs:IStaffAttendanceRepository]`, `[StaffPorts.cs:ICompensationRepository]`, `[StaffPorts.cs:ITagNoteRepository]`, `[StaffPorts.cs:ISupportSessionReader]`, `[StaffPorts.cs:ISchoolYearProvider]` — Persistence port contracts and DTOs (`InspectorStats`, `StaffAttendanceDuplicate`, `StaffAttendanceBatchOutcome`, `StaffAttendanceEntryFilter`, `StaffAttendanceMonthStats`, `CompensationSeedOutcome`, `CompensationFilter`, `CompensationStats`, `CompensationTopItem`, `CompensationDistinctField`).
- `[MentionIndex.cs:IMentionIndex]` & `[MentionIndex.cs:MentionIndex]` — Searchable mention candidates (`MentionCandidate`, `IStaffSectionCatalog`, `StudentSectionCatalog`).
- `[StaffTimetable.cs:IStaffTimetableReader]` & `[StaffTimetable.cs:NullStaffTimetableReader]` — Staff schedule inspection (`TeacherIdentity`, `StaffLesson`).
- `[SystemTagCatalog.cs:SystemTagTypes]`, `[SystemTagCatalog.cs:TagDetails]`, `[SystemTagCatalog.cs:MentionLimits]` — 18 fixed system tag types and mention bounds (`Teachers=8`, `Inspectors=4`, `Subjects=4`, `Students=6`, `Sections=int.MaxValue`).
- `[StaffOptions.cs:CompensationOptions]` & `[StaffOptions.cs:DailyReportOptions]`, `[StaffSessionIdentity.cs:StaffSessionIdentity]`, `[SectionNameNormalizer.cs:SectionNameNormalizer]`, `[TeacherNameSanitizer.cs:TeacherNameSanitizer]`, `[CompensationMerge.cs:CompensationMerge]`, `[AffectedSectionsResolver.cs:AffectedSectionsResolver]`, `[CsvExporter.cs:CsvExporter]`, `[Pagination.cs:Pagination]`.

## Invariants

- `[InspectorService.cs:InspectorService]` — Requires `Capability.InspectorsWrite` for mutations; validates non-whitespace `LastName`, `FirstName`, and `Specialty` before `AddAsync`/`UpdateAsync`, and filters spreadsheet junk names via `SanitizeSpecialties`.
- `[StaffAttendanceService.cs:StaffAttendanceService]` — Requires active school year and `Capability.StaffWrite` via `IAcademicWriteGuard` for `SaveAsync`/`UpdateAsync` (and `AccessPolicy` for `DeleteAsync`), verifies dates fall within `[startYear-08-01, endYear-07-31]`, validates `Late` arrival/duration bounds (`HH:mm`, `1..480`), requires timetable or `AcknowledgeNoTimetable = true` on save, and forbids deleting/reconciling already-compensated sessions.
- `[TagNoteService.cs:TagNoteService]` — Requires `Capability.StaffWrite` for writes, validates `TagKey` in `SystemTagTypes.Find`, requires `NoteText` or `Title`, clamps resolved mentions via `MentionLimits`, and only advances `Inspector.LastVisitDate` for `"inspection"` tags when strictly newer.
- `[CompensationService.cs:CompensationService]` — Requires `Capability.StaffWrite` (via `IAcademicWriteGuard` for `SeedFromAttendanceAsync` and `AccessPolicy` for `SetDoneAsync`); only `AttendanceType.Absence` seeds compensation rows, and `CompensationMerge.MergeConsecutive` groups and merges consecutive slots within the same half-day.
- `[TeacherPerformanceService.cs:TeacherPerformanceService]` — Resolves school year and cycle (failing closed if missing), drops null grades/invalid teachers via `TeacherNameSanitizer`, and escapes CSV string cells via `CsvExporter.EscapeCell` against formula injection (`=`, `+`, `-`, `@`, `\t`, `\r`).

## Side Effects

- `[InspectorService.cs:InspectorService]`, `[StaffAttendanceService.cs:StaffAttendanceService]`, `[CompensationService.cs:CompensationService]`, `[TagNoteService.cs:TagNoteService]` — Mutate records in `IInspectorRepository`, `IStaffAttendanceRepository`, `ICompensationRepository`, and `ITagNoteRepository` (with `StaffAttendanceService.UpdateAsync`/`DeleteAsync` reconciling pending compensation rows inside `IUnitOfWork.ExecuteAsync` and `TagNoteService` conditionally updating `Inspector.LastVisitDate`).
- `[DailyReportService.cs:DailyReportService.BuildAsync]` — Read-only aggregation in `administrative = true` mode, but on non-administrative calls with `sessions.Count > 0` and `Capability.StaffWrite` seeds compensation sessions via `_compensationService.SeedFromAttendanceAsync`.
- `[TeacherPerformanceService.cs:TeacherPerformanceService]` — Memoizes grade data in `_cachedData` under `_cacheLock` (`InvalidateCache` clears it); otherwise read-only analytics and CSV generation.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
