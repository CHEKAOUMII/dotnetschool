# Timetable

## Overview

Interactive timetable scheduling engine supporting weekly grid views for classes and teachers, slot conflicts, lesson redistribution, and schedule output generation (`Pencil2.App.Timetable`).

## Interface

- `[TimetableViewModel.cs:TimetableViewModel]` — `public sealed class TimetableViewModel : PageViewModel, IPageActivation, IDirtyAware, IDisposable` managing interactive weekly timetable operations.
- `[TimetableViewModel.cs:TimetableTab]` — `public enum TimetableTab` (`Classes`, `Teachers`, `Rooms`, `Issues`).
- `[ITimetableQuery.cs:TimetableViewKind]` — `public enum TimetableViewKind` (`Classes`, `Teachers`).
- `[ITimetableQuery.cs:ITimetableQuery]` — `public interface ITimetableQuery`.
- `[JsonTimetableQuery.cs:JsonTimetableQuery]` — `public sealed class JsonTimetableQuery : ITimetableQuery`.
- `[TimetableGridModel.cs:TimetableGridModel]` — `public sealed class TimetableGridModel` maintaining the multidimensional grid of lesson blocks.
- `[TimetableGridCellViewModel.cs:TimetableGridCellViewModel]` — `public sealed class TimetableGridCellViewModel : ObservableObject`.
- `[TimetableIssuePresentation.cs:TimetableIssueCategory]` — `public enum TimetableIssueCategory`.
- `[TimetableIssuePresentation.cs:TimetableIssueItem]` — `public sealed class TimetableIssueItem`.
- `[TimetableIssuePresentation.cs:TimetableIssueReport]` — `public sealed class TimetableIssueReport`.
- `[TimetableRedistributionViewModel.cs:TimetableRedistributionViewModel]` — `public sealed class TimetableRedistributionViewModel : PageViewModel, IPageActivation, IDirtyAware, IDisposable`.
- `[TimetableTeacherTabViewModel.cs:TimetableTeacherTabViewModel]` — `public sealed partial class TimetableTeacherTabViewModel : ObservableObject, IDisposable`.
- `[TimetableTeacherEditViewModel.cs:TimetableTeacherEditViewModel]` — `public sealed partial class TimetableTeacherEditViewModel : ObservableObject`.
- `[TimetableExitDialogHelper.cs:TimetableExitDialogHelper]` — `public static class TimetableExitDialogHelper` exposing `ConfirmExitWithDialogAsync`.

## Invariants

- `[TimetableExitDialogHelper.cs:TimetableExitDialogHelper.ConfirmExitWithDialogAsync]` — Intercepts navigation when timetable session has unsaved modifications (`IsDirty == true`), requiring user confirmation.
- `[TimetableGridModel.cs:TimetableGridModel]` — Validates slot constraints, ensuring no teacher or room has concurrent overlapping lessons.

## Side Effects

- `[TimetableViewModel.cs:TimetableViewModel.SaveAsync]` — Persists schedule grid blocks and lesson assignments to SQLite.

## Subdirectories & Boundaries

- Output: [Output](./Output/README.md) — Timetable FlowDocument builder, printing paginators, FET XML and change report exports.
- Views: [Views](./Views/README.md) — WPF user controls, interactive timetable grids, redistribution views, and teacher edit dialogs.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
