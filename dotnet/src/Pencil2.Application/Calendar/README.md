# Calendar

## Overview

School-year calendar lifecycle services, coordinating close and reopen workflows, academic date boundaries, snapshot caching, and default session-year resolution (`Pencil2.Application.Calendar`).

## Interface

- `[ISchoolCalendar.cs:ISchoolCalendar]` — `public interface ISchoolCalendar` providing cached snapshot access and refresh (`Snapshot`, `CurrentSnapshot`, `RefreshAsync`).
- `[ISchoolYearCalendarRepository.cs:ISchoolYearCalendarRepository]` — `public interface ISchoolYearCalendarRepository` defining persistent calendar storage (`ListAsync`, `GetByYearAsync`, `SaveAsync`, `CloseAsync`, `ReopenAsync`).
- `[ISchoolYearCalendarSnapshot.cs:ISchoolYearCalendarSnapshot]` — Interface (`Years`, `FindYear`, `GetState`, `IsWritable`, `IsClosed`, `ResolveDefaultYear`) and `[ISchoolYearCalendarSnapshot.cs:SchoolYearCalendarSnapshot]` record.
- `[PermissiveSchoolYearCalendarSnapshot.cs:PermissiveSchoolYearCalendarSnapshot]` — Permissive test/default snapshot implementation (`Instance`, `IsClosed => false`).
- `[SchoolCalendarErrorCodes.cs:SchoolCalendarErrorCodes]` — Error code constants (`ReopenReasonRequired`, `ReopenUntilInvalid`, `YearDatesLocked`, `InvalidYearDates`).
- `[SchoolCalendarService.cs:SchoolCalendarService]` — `public sealed class SchoolCalendarService` (`ReopenYearAsync`, `CloseYearAsync`, `UpdateYearDatesAsync`).

## Invariants

- `[SchoolCalendarService.cs:SchoolCalendarService.ReopenYearAsync]` — Requires `Capability.YearReopen`, a non-empty reason (`SchoolCalendarErrorCodes.ReopenReasonRequired`), and a future expiration date (`SchoolCalendarErrorCodes.ReopenUntilInvalid`), defaulting to 7 days and clamped to a maximum of 30 days (`MaxReopenDays = 30`).
- `[SchoolCalendarService.cs:SchoolCalendarService.CloseYearAsync]` — Requires `Capability.YearReopen`; idempotent when already closed without an active `ReopenUntil`.
- `[SchoolCalendarService.cs:SchoolCalendarService.UpdateYearDatesAsync]` — Requires `Capability.SchoolSettingsWrite`, enforces `startDate < endDate` (`SchoolCalendarErrorCodes.InvalidYearDates`), and forbids updating dates of already-closed school years (`SchoolCalendarErrorCodes.YearDatesLocked`).
- `[ISchoolYearCalendarSnapshot.cs:SchoolYearCalendarSnapshot.GetState]` — Indexes years case-insensitively (`OrdinalIgnoreCase`), falls back to `SchoolYearCalendar.CreateDefault(schoolYear)` when absent, and returns `SchoolYearState.Closed` if `CreateDefault` throws `ArgumentException`.

## Side Effects

- `[SchoolCalendarService.cs:SchoolCalendarService]` — Updates school-year calendar records in persistence (`_repo.ReopenAsync`, `_repo.CloseAsync`, `_repo.SaveAsync`) and triggers snapshot cache refreshes (`_calendar.RefreshAsync`).

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
