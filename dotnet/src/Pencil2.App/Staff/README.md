# Staff

## Overview

Manages staff attendance tracking, daily administrative reports, compensation and overtime accounting, performance evaluations, inspector visits, and staff printing services (`Pencil2.App.Staff`).

## Interface

- `[CompensationViewModel.cs:CompensationGridRow]` / `CompensationStatusOption` — Public records projecting grouped compensation rows and status filters (`"pending"`, `"done"`, `"all"`).
- `[CompensationViewModel.cs:CompensationViewModel]` — `public sealed class CompensationViewModel : PageViewModel, IPageActivation, IDisposable` (`DefaultPageSize = 20`, `DebounceMs = 300`).
- `[CompensationPrintService.cs:CompensationPrintRow]` / `CompensationPrintRequest` / `ICompensationPrintService` / `FlowDocumentCompensationPrintService` — Print request/service for `"الحصص التعويضية"`.
- `[DailyReportViewModel.cs:MentionSuggestion]` / `AbsenceRowView` / `SessionRowView` / `HoursRowView` / `CompensatedSessionRowView` / `StudentSectionRowView` / `TagRowView` — Public projection records for daily report sections and `@mention` autocomplete.
- `[DailyReportViewModel.cs:DailyReportViewModel]` — `public sealed class DailyReportViewModel : PageViewModel, IPageActivation, IDisposable` (`DebounceMs = 200`) managing daily absences, tardiness, compensations, student hours, and tag notes.
- `[DailyReportPrintService.cs:DailyReportPrintRequest]` / `IDailyReportPrintService` / `FlowDocumentDailyReportPrintService` — Print request/service for `"التقرير اليومي"`.
- `[InspectorsViewModel.cs:InspectorRowView]` / `InspectorsViewModel` — `public sealed class InspectorsViewModel : PageViewModel, IPageActivation, IDisposable` (`DefaultPageSize = 20`, `DebounceMs = 250`) managing inspector CRUD, filtering, and pagination.
- `[PerformanceViewModel.cs:PerformanceActivityRow]` / `PerformanceViewModel` — `public sealed class PerformanceViewModel : PageViewModel, IPageActivation, IDisposable` (`DebounceMs = 200`) managing teacher performance rankings, charts, CSV export, and printing.
- `[PerformancePrintService.cs:PerformancePrintRequest]` / `IPerformancePrintService` / `FlowDocumentPerformancePrintService` — Print request/service for `"متابعة الأداء"`.
- `[StaffAttendanceViewModel.cs:PeriodOption]` / `AttendanceTypeOption` / `ReasonOption` / `StaffAttendanceGridRow` / `AbsenceImpactRow` — Public records for staff attendance/tardiness form options, timetable impact previews, and registry rows.
- `[StaffAttendanceViewModel.cs:StaffAttendanceViewModel]` (split across `.Form.cs`, `.Impact.cs`, `.Registry.cs`) — `public sealed partial class StaffAttendanceViewModel : PageViewModel, IPageActivation, IDisposable` (`DefaultPageSize = 20`, `DebounceMs = 150`, `DisplayDateFormat = "dd/MM/yyyy"`) managing staff absence/tardiness CRUD, field-level validation, collapsible form state, `IAcademicWriteGuard` read-only enforcement, timetable impact preview, teacher/date/type filtering, and pagination.
- Views: [Views](./Views/README.md) — WPF user controls for compensation, daily reports, inspectors, performance, and attendance.

## Invariants

- `[CompensationViewModel.cs:CompensationViewModel]` — Requires `AccessPolicy.IsAllowed(_actor.Current, Capability.StaffWrite)` for `CanWrite` (`ToggleDoneCommand`), `Rows.Count > 0` for `CanPrint`, valid `to >= from` date range (`TryParseRange`), and marks a merged row `IsDone` only when all sessions in the group have `Compensated == true`.
- `[DailyReportViewModel.cs:DailyReportViewModel]` — Gates note mutations on `Capability.StaffWrite`, printing on non-null `Report` with non-zero items, and `SaveNoteAsync` on non-whitespace `NoteText` or `NoteTitle`; triggers `@mention` search only when `@` is followed by non-whitespace text without spaces.
- `[InspectorsViewModel.cs:InspectorsViewModel]` — Gates `SaveCommand`, `DeleteRowCommand`, and `EditRow` on `CanWrite` (`Capability.StaffWrite`) and `LastName`/`FirstName` non-blank validation (`SaveAsync` enforces valid `LastVisitDate` if set).
- `[PerformanceViewModel.cs:PerformanceViewModel]` — Clamps chart/bar points to `0..20` scale, gates `PrintCommand`/`ExportCsvCommand` on `Rows.Count > 0` (plus non-null `Analysis` for print), and builds `PerformanceAnalysis` on filter changes after activation.
- `[StaffAttendanceViewModel.cs:StaffAttendanceViewModel]` — Gates writes/edits/deletes on `Capability.StaffWrite` and `IAcademicWriteGuard` (`IsReadOnlyYear`); parses dates strictly via `TryParseExact` (`dd/MM/yyyy`, `d/M/yyyy`, `yyyy-MM-dd`) and formats UI dates as `dd/MM/yyyy`; distinguishes absence (`IsAbsence`: `FromDate <= ToDate`, range allowed only on create) vs tardiness (`IsLate`: `HH:mm` `ArrivalTime` and `1..480` `LateMinutes`); requires timetable acknowledgment when `ShowNoTimetableAck` is shown; separates `IsLoadingList` from `IsSaving` and confirmation prompts; clamps `Page` before computing row offsets; filters `Rows` with `PageSize = 20`.
- `[CompensationPrintService.cs:FlowDocumentCompensationPrintService]`, `[DailyReportPrintService.cs:FlowDocumentDailyReportPrintService]`, `[PerformancePrintService.cs:FlowDocumentPerformancePrintService]` — Reject null requests, check cancellation, and build RTL `FlowDocument`s.

## Side Effects

- `[CompensationViewModel.cs:CompensationViewModel]` — Seeds compensation sessions from attendance via `ICompensationService.SeedFromAttendanceAsync`, toggles completion via `SetDoneAsync`, runs 300ms debounced refreshes, and calls `ICompensationPrintService.PrintAsync`.
- `[DailyReportViewModel.cs:DailyReportViewModel]` — Queries `IDailyReportService`, creates/updates/deletes tag notes via `ITagNoteService` (with confirmation on delete), queries `IMentionIndex`, and calls `IDailyReportPrintService.PrintAsync`.
- `[InspectorsViewModel.cs:InspectorsViewModel]` — Queries/creates/updates/deletes inspector records via `IInspectorService` with confirmation on delete and debounced filter reloads.
- `[PerformanceViewModel.cs:PerformanceViewModel]` — Queries `IPerformanceService`, exports CSV files via `SaveFileDialog` / `File.WriteAllTextAsync`, and calls `IPerformancePrintService.PrintAsync`.
- `[StaffAttendanceViewModel.cs:StaffAttendanceViewModel]` — Queries/creates/updates/deletes attendance entries via `IStaffAttendanceService` (using `StaffAttendanceReasons`), previews timetable impacts via `PreviewAbsenceImpactAsync`, raises `FocusFieldRequested` and `LiveAnnouncement` for view accessibility hooks, and disposes debouncers on `Dispose()`.
- `[CompensationPrintService.cs:FlowDocumentCompensationPrintService.PrintAsync]`, `[DailyReportPrintService.cs:FlowDocumentDailyReportPrintService.PrintAsync]`, `[PerformancePrintService.cs:FlowDocumentPerformancePrintService.PrintAsync]` — Read `ISchoolIdentityStore` branding when omitted and dispatch WPF `PrintDialog` jobs to the Windows printer spooler.

## Subdirectories & Boundaries

- Views: [Views](./Views/README.md) — WPF user controls for compensation, daily reports, inspectors, performance, and attendance.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
