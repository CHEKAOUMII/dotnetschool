# Exams

## Overview

Manages examination schedule viewing, room proctor invitation viewing, and proctor assignment computation (`Pencil2.App.Exams`).

## Interface

- `[ExamsRoomsViewModel.cs:ExamsRoomsViewModel]` — `public sealed class ExamsRoomsViewModel : PageViewModel` exposing `Invitations`, `IsEmpty`, `SelectedSession`, and `LoadCommand`.
- `[ExamsScheduleViewModel.cs:ExamsScheduleViewModel]` — `public sealed class ExamsScheduleViewModel : PageViewModel, IPageActivation` exposing `Sessions`, `CycleCode`, `SchoolYear`, `IsEmpty`, `LoadCommand`, and `ActivateAsync(CancellationToken)`.
- `[ProctorsViewModel.cs:ProctorsViewModel]` — `public sealed class ProctorsViewModel : PageViewModel` exposing `Needs`, `Candidates`, `Rows`, `LoadSummary`, `Unfilled`, `Version`, `StatusKey`, `StatusLabel`, `IsEmpty`, and `ComputeCommand`.

## Invariants

- `[ExamsRoomsViewModel.cs:ExamsRoomsViewModel.LoadAsync]` — Disables `LoadCommand` when `IsBusy` or `SelectedSession is null`, and orders loaded `Invitations` by `RoomId` then `TeacherName`.
- `[ExamsScheduleViewModel.cs:ExamsScheduleViewModel.ActivateAsync]` — Reads active `SchoolYear` (`ISchoolYearProvider`) and `CycleCode` (`ICycleProvider`) before loading sessions ordered by `Date` then `StartsAt`.
- `[ProctorsViewModel.cs:ProctorsViewModel.ComputeAsync]` — Executes `ProctorAssignmentService.Assign` and `SummarizeLoad` in-memory over `Needs` and `Candidates`; sets `StatusKey` to `"Proctors_NotComputed"` when `Needs.Count == 0`, `"Proctors_Complete"` when `Unfilled.Count == 0`, or `"Proctors_Partial"` otherwise.

## Side Effects

- `[ExamsRoomsViewModel.cs:ExamsRoomsViewModel.LoadAsync]` / `[ExamsScheduleViewModel.cs:ExamsScheduleViewModel.LoadAsync]` — Queries `IExamScheduleService` (`GetInvitationsAsync`, `GetSessionsAsync`) and mutates observable view-model collections.

## Subdirectories & Boundaries

- Views: [Views](./Views/README.md) — WPF user controls for room seating, schedule timelines, and proctor lists.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
