# Absences

## Overview

Manages student attendance tracking, daily roll-call recording, weekly attendance grid sheets, absence analytics dashboards, and historical correction workflows (`Pencil2.App.Absences`).

## Interface

- `[AbsencesViewModel.cs:AbsencesViewModel]` — `public sealed class AbsencesViewModel : PageViewModel, IPageActivation` managing per-student absence CRUD, certificate expansion, and year replacement (`RefreshCommand`, `SaveSingleCommand`, `DeleteCommand`, `Rows`, `ActivateAsync`, `RefreshAsync`, `SaveSingleAsync`, `DeleteAsync`, `ExpandCertificate`, `ReplaceByYearAsync`).
- `[DailyAbsencesViewModel.cs:DailyAbsencesViewModel]` — `public sealed partial class DailyAbsencesViewModel : PageViewModel, IPageActivation` managing daily period slot recording across `SlotKeys` (`"8-9"`–`"18-19"`), filter switching, holiday/read-only state, and correction commands (`SaveCommand`, `RefreshCommand`, `ActivateAsync`, `LoadFiltersAsync`, `ValidateDate`, `LoadRosterAsync`, `SaveAsync`).
- `[DailyAbsencesViewModel.cs:ClassSessionSlotItem]` — `public sealed class ClassSessionSlotItem : ObservableObject`.
- `[DailyAbsencesViewModel.cs:DailySlotCell]` — `public sealed class DailySlotCell : ObservableObject`.
- `[DailyAbsencesViewModel.cs:DailyAbsenceStudentRow]` — `public sealed class DailyAbsenceStudentRow : ObservableObject`.
- `[DailyAbsencesViewModel.Correction.cs:AbsenceCorrectionSlot]` — `public sealed class AbsenceCorrectionSlot : ObservableObject`.
- `[DailyAbsencesViewModel.Correction.cs:AbsenceCorrectionEditor]` — `public sealed class AbsenceCorrectionEditor : ObservableObject`.
- `[DailyAbsencesViewModel.Correction.cs:DailyAbsencesViewModel]` — Correction partial exposing `SelectedCorrectionStudent`, `CorrectionEditor`, `CanCorrectAbsence`, `BeginAbsenceCorrectionCommand`, `ConfirmAbsenceCorrectionCommand`, and `CancelAbsenceCorrectionCommand`.
- `[AbsenceWeeklyViewModel.cs:WeeklySlot]` — `public sealed record WeeklySlot(string Day, string PeriodLabel, string StartTime, string Subject, string? Room)`.
- `[AbsenceWeeklyViewModel.cs:WeeklySheetRow]` — `public sealed record WeeklySheetRow(string StudentCode, string FullName, IReadOnlyList<string> DayMarks)`.
- `[AbsenceWeeklyViewModel.cs:AbsenceWeeklyViewModel]` — `public sealed class AbsenceWeeklyViewModel : PageViewModel, IPageActivation` exposing `WeekStart` (defaults to `NextMonday`), `Level`, `ClassName`, `Sheet`, `IsEmpty`, `Notice`, `RefreshCommand`, `ActivateAsync`, `Generate`, and `NextMonday`.
- `[AbsenceAnalyticsViewModel.cs:AbsenceAnalyticsViewModel]` — `public sealed class AbsenceAnalyticsViewModel : PageViewModel, IPageActivation` exposing `SchoolYear`, `Stats`, `RatioBuckets`, `IsEmpty`, `RefreshCommand`, `ActivateAsync`, `RefreshAsync`, and `AttendanceRate`.

## Invariants

- `[AbsencesViewModel.cs:AbsencesViewModel.SaveSingleAsync]` — Stamps `row.SchoolYear = SchoolYear` before persisting single-row updates.
- `[DailyAbsencesViewModel.cs:DailyAbsencesViewModel.ValidateDate]` — Sets `DateValidationError` and disables `CanSave` when holiday validation fails or `IHolidayQuery` raises `UnavailablePort`; revalidation clears the error once recovered while recording errors via `ErrorSink`.
- `[DailyAbsencesViewModel.cs:DailyAbsencesViewModel.ActivateAsync]` — Resolves the session school year via `ISchoolYearProvider` and evaluates `IAcademicWriteGuard` (`AcademicWriteIntent.ForAbsenceDate`) to set `IsReadOnly` and `ReadOnlyReason`.
- `[DailyAbsencesViewModel.cs:DailyAbsencesViewModel]` — Switching `SelectedLevel`, `SelectedSection`, or `Date` while `IsDirty` prompts confirmation via `IMessageService.ConfirmAsync` before discarding unsaved edits; `ClassSessionSlotItem.NotHeld` and `ClassSessionSlotItem.NoAbsence` are mutually exclusive; setting `DailyAbsenceStudentRow.IsFullDay` checks/locks all slots when `true` and clears/unlocks them when `false`; `ITimetableQuery.GetLessonsAsync` falls back to all `SlotKeys` when null/`UnavailablePort`/empty-for-class or `[]` on Sunday or weekdays without lessons.
- `[DailyAbsencesViewModel.Correction.cs:DailyAbsencesViewModel.CanCorrectAbsence]` — Requires non-disposed state, non-null correction services, `IsReadOnly == true`, non-empty `SelectedSection`, a selected student in `Students` with `StudentId > 0`, `CorrectionEligibility.CanCorrectHistoricalYear`, matching `SchoolYearCalendar.FromDate(Date)` and `_correctionSession.CorrectionStamp.SelectedYear`, and matching `actor.CycleCode`; `BeginAbsenceCorrectionAsync` and `ConfirmAbsenceCorrectionAsync` re-verify `IsCorrectionCurrent` and require a non-empty `Reason` plus user confirmation.
- `[AbsenceWeeklyViewModel.cs:AbsenceWeeklyViewModel]` — Enforces a 6-day school week (`Monday`–`Saturday`, `SchoolDays`/`SchoolDayNames`); unjustified `"غ"` takes precedence over justified `"م"` for the same student/day; `ActivateAsync` sets `Notice` and exits early if active `SchoolYear` is missing.
- `[AbsenceAnalyticsViewModel.cs:AbsenceAnalyticsViewModel.ActivateAsync]` — Aborts early if `SchoolYear` is empty and buckets student ratios via `AbsenceAnalytics.BucketRatios`.

## Side Effects

- `[AbsencesViewModel.cs:AbsencesViewModel]` — Persists, deletes, or replaces year absence records via `AbsenceService.SaveOneAsync`, `AbsenceService.DeleteByIdAsync`, and `AbsenceService.ReplaceByYearAsync`.
- `[DailyAbsencesViewModel.cs:DailyAbsencesViewModel.SaveAsync]` — Persists daily roll-call saves via `AbsenceService.RecordDailySaveAsync`.
- `[DailyAbsencesViewModel.Correction.cs:DailyAbsencesViewModel.ConfirmAbsenceCorrectionAsync]` — Executes historical day corrections through `CorrectionExecution.Prepare` and `ConfirmedCorrection.ExecuteAsync` (`AbsenceService.CorrectHistoricalDayAsync`), then reloads the roster via `LoadRosterAsync`.

## Subdirectories & Boundaries

- Views: [Views](./Views/README.md) — WPF user controls for daily entry, weekly summary, and analytics dashboards.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
