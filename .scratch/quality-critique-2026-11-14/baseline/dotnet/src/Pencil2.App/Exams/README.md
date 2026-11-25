# Exams

## Overview

Manages examination administration, room seating allocations, timetable exam scheduling, and proctor assignments (`Pencil2.App.Exams`).

## Interface

- `[ExamsRoomsViewModel.cs:ExamsRoomsViewModel]` — `public sealed class ExamsRoomsViewModel : PageViewModel` managing room capacity and desk allocations.
- `[ExamsScheduleViewModel.cs:ExamsScheduleViewModel]` — `public sealed class ExamsScheduleViewModel : PageViewModel, IPageActivation` managing examination session schedules.
- `[ProctorsViewModel.cs:ProctorsViewModel]` — `public sealed class ProctorsViewModel : PageViewModel` managing teacher invigilation assignments.

## Invariants

- `[ExamsScheduleViewModel.cs:ExamsScheduleViewModel.ActivateAsync]` — Loads examination periods and subject listings for the active cycle and school year.
- `[ExamsRoomsViewModel.cs:ExamsRoomsViewModel]` — Enforces seating capacity boundaries when assigning student batches to rooms.

## Side Effects

- `[ExamsScheduleViewModel.cs:ExamsScheduleViewModel]` — Saves exam timetables and room assignments to the database.

## Subdirectories & Boundaries

- Views: [Views](./Views/README.md) — WPF user controls for room seating, schedule timelines, and proctor lists.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
