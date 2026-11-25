# Dashboard

## Overview

Provides executive overview metrics, student enrollment demographics, gender distributions, age pyramids, and school-year journey statistics (`Pencil2.App.Dashboard`).

## Interface

- `[DashboardViewModel.cs:BarPair]` — `public sealed record BarPair(string Label, int Boys, int Girls)`.
- `[DashboardViewModel.cs:DashboardViewModel]` — `public sealed class DashboardViewModel : PageViewModel, IPageActivation` exposing student count metrics, enrollment cards, and demographic charts.
- `[JourneyModels.cs:RiskLevel]` — `public enum RiskLevel` (`Low`, `Medium`, `High`).
- `[JourneyModels.cs:MilestoneKind]` — `public enum MilestoneKind`.
- `[JourneyModels.cs:AgeBucket]` — `public sealed record AgeBucket(int Age, int Males, int Females)`.
- `[SchoolYearService.cs:SchoolYearEntry]` — `public sealed record SchoolYearEntry(string Year, bool IsCurrent, bool IsArchived)`.
- `[SchoolYearService.cs:ISchoolYearService]` — `public interface ISchoolYearService` exposing `ListAsync` and `GetCurrentAsync`.
- `[SchoolYearService.cs:SchoolYearService]` — `public sealed class SchoolYearService : ISchoolYearService`.
- `[StudentDashboardQuery.cs:StudentDashboardQuery]` — `public sealed class StudentDashboardQuery : IDashboardQuery`.

## Invariants

- `[DashboardViewModel.cs:DashboardViewModel.ActivateAsync]` — Loads student and attendance metrics scoped to the active session school year.
- `[SchoolYearService.cs:SchoolYearService.ListAsync]` — Distinguishes current calendar school year from archived historical sessions.

## Side Effects

- None

## Subdirectories & Boundaries

- Views: [Views](./Views/README.md) — WPF user control view displaying statistical overview cards and charts.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
