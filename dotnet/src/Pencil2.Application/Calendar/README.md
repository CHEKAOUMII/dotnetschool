# Calendar

## Overview

School-year calendar lifecycle services, coordinating close and reopen workflows, academic date boundaries, snapshot caching, and default session-year resolution (`Pencil2.Application.Calendar`).

## Interface

- `[ISchoolCalendar.cs:ISchoolCalendar]` — `public interface ISchoolCalendar` providing cached year queries and refreshes (`CurrentSchoolYear`, `CurrentSnapshot`, `ResolveDefaultYearAsync`, `RefreshAsync`, `IsWritableAsync`, `ListAsync`).
- `[ISchoolYearCalendarRepository.cs:ISchoolYearCalendarRepository]` — `public interface ISchoolYearCalendarRepository` defining persistent calendar storage (`GetByYearAsync`, `ListAsync`, `SaveAsync`, `CloseAsync`, `ReopenAsync`).
- `[ISchoolYearCalendarSnapshot.cs:ISchoolYearCalendarSnapshot]` — Interface and `[ISchoolYearCalendarSnapshot.cs:SchoolYearCalendarSnapshot]` record.
- `[PermissiveSchoolYearCalendarSnapshot.cs:PermissiveSchoolYearCalendarSnapshot]` — Permissive test/default snapshot implementation.
- `[SchoolCalendarErrorCodes.cs:SchoolCalendarErrorCodes]` — Error code constants (`ReopenReasonRequired`, `ReopenUntilInvalid`, `InvalidYearDates`, `YearDatesLocked`).
- `[SchoolCalendarService.cs:SchoolCalendarService]` — `public sealed class SchoolCalendarService` (`ReopenYearAsync`, `CloseYearAsync`, `UpdateYearDatesAsync`).

## Invariants

- `[SchoolCalendarService.cs:SchoolCalendarService.ReopenYearAsync]` — Requires `Capability.YearReopen`, a non-empty reason (`SchoolCalendarErrorCodes.ReopenReasonRequired`), and a future expiration date (`SchoolCalendarErrorCodes.ReopenUntilInvalid`), clamped to a maximum of 30 days (`MaxReopenDays = 30`).
- `[SchoolCalendarService.cs:SchoolCalendarService.UpdateYearDatesAsync]` — Requires `Capability.SchoolSettingsWrite`, enforces `startDate < endDate` (`SchoolCalendarErrorCodes.InvalidYearDates`), and forbids updating dates of already-closed school years (`SchoolCalendarErrorCodes.YearDatesLocked`).

## Side Effects

- `[SchoolCalendarService.cs:SchoolCalendarService]` — Updates school-year calendar records in persistence (`_repo.ReopenAsync`, `_repo.CloseAsync`, `_repo.SaveAsync`) and triggers snapshot cache refreshes (`_calendar.RefreshAsync`).

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
