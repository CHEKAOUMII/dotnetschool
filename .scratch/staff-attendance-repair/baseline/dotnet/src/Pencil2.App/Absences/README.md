# Absences

## Overview

Manages student attendance tracking, daily roll-call recording, weekly attendance grid sheets, absence analytics dashboards, and correction workflows (`Pencil2.App.Absences`).

## Interface

- `[AbsencesViewModel.cs:AbsencesViewModel]` — `public sealed class AbsencesViewModel : PageViewModel, IPageActivation` managing navigation between absence views.
- `[DailyAbsencesViewModel.cs:DailyAbsencesViewModel]` — `public sealed partial class DailyAbsencesViewModel : PageViewModel, IPageActivation, IDirtyAware` managing daily attendance recording and period slot statuses.
- `[DailyAbsencesViewModel.cs:ClassSessionSlotItem]` — `public sealed class ClassSessionSlotItem : ObservableObject`.
- `[DailyAbsencesViewModel.cs:DailySlotCell]` — `public sealed class DailySlotCell : ObservableObject`.
- `[DailyAbsencesViewModel.cs:DailyAbsenceStudentRow]` — `public sealed class DailyAbsenceStudentRow : ObservableObject`.
- `[DailyAbsencesViewModel.Correction.cs:AbsenceCorrectionSlot]` — `public sealed class AbsenceCorrectionSlot : ObservableObject`.
- `[DailyAbsencesViewModel.Correction.cs:AbsenceCorrectionEditor]` — `public sealed class AbsenceCorrectionEditor : ObservableObject`.
- `[AbsenceWeeklyViewModel.cs:WeeklySlot]` — `public sealed record WeeklySlot(string Day, string PeriodLabel, string StartTime, string Subject, string? Room)`.
- `[AbsenceWeeklyViewModel.cs:WeeklySheetRow]` — `public sealed record WeeklySheetRow(string StudentCode, string FullName, IReadOnlyList<string> DayMarks)`.
- `[AbsenceWeeklyViewModel.cs:AbsenceWeeklyViewModel]` — `public sealed class AbsenceWeeklyViewModel : PageViewModel, IPageActivation`.
- `[AbsenceAnalyticsViewModel.cs:AbsenceAnalyticsViewModel]` — `public sealed class AbsenceAnalyticsViewModel : PageViewModel, IPageActivation`.

## Invariants

- `[DailyAbsencesViewModel.cs:DailyAbsencesViewModel.ActivateAsync]` — Resolves active school year from `ISchoolYearProvider` and resets dirty state flags upon loading.
- `[DailyAbsencesViewModel.Correction.cs:DailyAbsencesViewModel.OpenCorrectionEditor]` — Verifies correction eligibility via `ICorrectionSession.IsEligible` before displaying historical edit dialogs.
- `[AbsenceWeeklyViewModel.cs:AbsenceWeeklyViewModel.ActivateAsync]` — Enforces 5-day school week slot structure matching timetable configuration.

## Side Effects

- `[DailyAbsencesViewModel.cs:DailyAbsencesViewModel.SaveAsync]` — Persists updated absence events to the SQLite database.
- `[DailyAbsencesViewModel.Correction.cs:DailyAbsencesViewModel.ApplyCorrectionAsync]` — Dispatches audit correction proposals through `ICorrectionStore`.

## Subdirectories & Boundaries

- Views: [Views](./Views/README.md) — WPF user controls for daily entry, weekly summary, and analytics dashboards.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
