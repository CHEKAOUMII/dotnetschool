# Dashboard

## Overview

Provides executive overview metrics, student enrollment demographics, gender distributions, age pyramids, and school-year journey statistics (`Pencil2.App.Dashboard`).

## Interface

- `[DashboardViewModel.cs:BarPair]` — `public sealed record BarPair(string Label, string ValueText, double FirstHeight, double SecondHeight, string FirstTip, string SecondTip, string Description)`.
- `[DashboardViewModel.cs:SubjectRatioItem]` — `public sealed record SubjectRatioItem(...)`.
- `[DashboardViewModel.cs:LevelBreakdownItem]` — `public sealed record LevelBreakdownItem(...)`.
- `[DashboardViewModel.cs:DashboardViewModel]` — `public sealed class DashboardViewModel : PageViewModel, IPageActivation` exposing KPI text properties, level/age/subject filtering commands, `AgeBars`, `RatioBars`, `SubjectRatios`, `Risks`, `Milestones`, `Levels`, `RefreshCommand`, and `ActivateAsync(CancellationToken)`.
- `[JourneyModels.cs:RiskLevel]` — `public enum RiskLevel` (`Critical`, `Warning`, `Monitor`, `Stable`).
- `[JourneyModels.cs:MilestoneKind]` — `public enum MilestoneKind` (`Success`, `Primary`, `Danger`).
- `[JourneyModels.cs:AgeBucket]` — `public sealed record AgeBucket(int Age, int Males, int Females)`.
- `[JourneyModels.cs:SubjectRatio]` / `[JourneyModels.cs:RiskCohort]` / `[JourneyModels.cs:Milestone]` / `[JourneyModels.cs:LevelBreakdown]` / `[JourneyModels.cs:JourneySummary]` / `[JourneyModels.cs:DashboardSnapshot]` — Dashboard snapshot contracts.
- `[JourneyModels.cs:IDashboardQuery]` — `public interface IDashboardQuery` exposing `GetSnapshotAsync(string schoolYear, string cycleCode, CancellationToken)`.
- `[SchoolYearService.cs:SchoolYearEntry]` — `public sealed record SchoolYearEntry(string Year, bool IsCurrent, bool IsArchived)`.
- `[SchoolYearService.cs:ISchoolYearService]` — `public interface ISchoolYearService` exposing `ActiveYear`, `AvailableYears`, `SwitchYearAsync`, and `ActiveYearChanged`.
- `[SchoolYearService.cs:SchoolYearService]` — `public sealed class SchoolYearService : ISchoolYearService`.
- `[StudentDashboardQuery.cs:StudentDashboardQuery]` — `public sealed class StudentDashboardQuery : IDashboardQuery`.

## Invariants

- `[DashboardViewModel.cs:DashboardViewModel.ActivateAsync]` / `[DashboardViewModel.cs:DashboardViewModel.RefreshAsync]` — Guards against re-entrant activation while `IsBusy`; requires non-empty active `SchoolYear` (`ISchoolYearProvider`) and `CycleCode` (`ICycleProvider`), throwing `BusinessRuleException` otherwise.
- `[SchoolYearService.cs:SchoolYearService.SwitchYearAsync]` — Rejects unknown years and aborts when `_dirtyGuardAsync` returns `false`; persists the selection via `_persistAsync` before updating `ActiveYear` and raising `ActiveYearChanged`.
- `[StudentDashboardQuery.cs:StudentDashboardQuery.GetSnapshotAsync]` — Computes age distributions relative to `TimeProvider.GetLocalNow()`, excludes subjects in `ExcludedSubjects`, and degrades gracefully (returning empty `SubjectRatios`) when timetable data or subject aliases are unavailable.

## Side Effects

- `[DashboardViewModel.cs:DashboardViewModel.RefreshAsync]` — Dispatches `IDashboardQuery.GetSnapshotAsync` on a thread-pool task (`Task.Run`) and replaces UI-bound `ObservableCollection` items.
- `[SchoolYearService.cs:SchoolYearService.SwitchYearAsync]` — Invokes `_persistAsync` and raises `ActiveYearChanged`.

## Subdirectories & Boundaries

- Views: [Views](./Views/README.md) — WPF user control view displaying statistical overview cards and charts.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
