# Staff

## Overview

Manages staff attendance tracking, daily administrative reports, compensation and overtime accounting, performance evaluations, inspector visits, and staff printing services (`Pencil2.App.Staff`).

## Interface

- `[CompensationViewModel.cs:CompensationViewModel]` — `public sealed class CompensationViewModel : PageViewModel, IPageActivation`.
- `[DailyReportViewModel.cs:DailyReportViewModel]` — `public sealed class DailyReportViewModel : PageViewModel, IPageActivation`.
- `[InspectorsViewModel.cs:InspectorsViewModel]` — `public sealed class InspectorsViewModel : PageViewModel, IPageActivation`.
- `[StaffAttendanceViewModel.cs:StaffAttendanceViewModel]` — `public sealed class StaffAttendanceViewModel : PageViewModel, IPageActivation`.
- `[PerformanceViewModel.cs:PerformanceViewModel]` — `public sealed class PerformanceViewModel : PageViewModel, IPageActivation, IDisposable`.
- `[DailyReportPrintService.cs:DailyReportPrintRequest]` — `public sealed record DailyReportPrintRequest(...)`.
- `[DailyReportPrintService.cs:IDailyReportPrintService]` — `public interface IDailyReportPrintService`.
- `[DailyReportPrintService.cs:FlowDocumentDailyReportPrintService]` — `public sealed class FlowDocumentDailyReportPrintService : IDailyReportPrintService`.
- `[PerformancePrintService.cs:PerformancePrintRequest]` — `public sealed record PerformancePrintRequest(...)`.
- `[PerformancePrintService.cs:IPerformancePrintService]` — `public interface IPerformancePrintService`.
- `[PerformancePrintService.cs:FlowDocumentPerformancePrintService]` — `public sealed class FlowDocumentPerformancePrintService : IPerformancePrintService`.
- `[CompensationPrintService.cs:CompensationPrintRequest]` — `public sealed record CompensationPrintRequest(...)`.
- `[CompensationPrintService.cs:ICompensationPrintService]` — `public interface ICompensationPrintService`.
- `[CompensationPrintService.cs:FlowDocumentCompensationPrintService]` — `public sealed class FlowDocumentCompensationPrintService : ICompensationPrintService`.

## Invariants

- `[DailyReportViewModel.cs:DailyReportViewModel.ActivateAsync]` — Aggregates staff attendance, replacement coverage, and classroom inspections for the specified date.
- `[CompensationViewModel.cs:CompensationViewModel.ActivateAsync]` — Reconciles hours worked against official timetable allocations.

## Side Effects

- `[DailyReportViewModel.cs:DailyReportViewModel.SaveAsync]` — Persists daily report records to SQLite.
- `[StaffAttendanceViewModel.cs:StaffAttendanceViewModel.SaveAsync]` — Writes staff attendance records to the database.
- `[DailyReportPrintService.cs:FlowDocumentDailyReportPrintService.PrintAsync]` — Dispatches print jobs to the operating system printer spooler.

## Subdirectories & Boundaries

- Views: [Views](./Views/README.md) — WPF user controls for compensation, daily reports, inspectors, performance, and attendance.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
