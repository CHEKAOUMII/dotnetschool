# Fet

## Overview

FET timetable XML parser and schedule day/hour mapping utilities for full-day and morning/afternoon schedules (`Pencil2.Infrastructure.ImportCenter.Readers.Fet`).

## Interface

- `[FetDayMap.cs:FetDayPeriod]` — `public enum FetDayPeriod` (`Morning`, `Afternoon`).
- `[FetDayMap.cs:FetDay]` — `public sealed record FetDay(string Name, int Index, DayOfWeek RealDay, FetDayPeriod? Period)`.
- `[FetDayMap.cs:FetDayMap]` — `public static class FetDayMap` exposing `MapDays(string mode, IReadOnlyList<string> dayNames, IReadOnlyList<string> realDayNames, int hoursPerDay)`, `HasPeriodSuffix(string dayName)`, `SplitPeriodSuffix(string dayName)`, `GetPeriod(FetDay day, string mode, int hourIndex)`, `GetSlotKey(string mode, int hourIndex)`, and `LastHourOfHalfDay(string mode, int hourIndex, int hoursPerDay)`.
- `[FetDocumentParser.cs:FetGroup]` — `public sealed record FetGroup(string Name, IReadOnlyList<string> Subgroups)`.
- `[FetDocumentParser.cs:FetYear]` — `public sealed record FetYear(string Name, IReadOnlyList<FetGroup> Groups)`.
- `[FetDocumentParser.cs:FetActivity]` — `public sealed record FetActivity` (`Id`, `Teachers`, `Subject`, `Tag`, `Students`, `Duration`, `ActivityGroupId`, `Active`).
- `[FetDocumentParser.cs:FetPlacement]` — `public sealed record FetPlacement(string Day, string Hour, string? Room)`.
- `[FetDocumentParser.cs:FetTimetableSlot]` — `public sealed record FetTimetableSlot` (`Teacher`, `ActivityId`, `Day`, `Period`, `SlotKey`, `Subject`, `Tag`, `Students`, `Room`).
- `[FetDocumentParser.cs:FetProject]` — `public sealed record FetProject` (`Version`, `Mode`, `InstitutionName`, `Comments`, `Format`, `Days`, `Hours`, `Teachers`, `Subjects`, `Rooms`, `Years`, `Activities`, `Placements`, `Slots`).
- `[FetDocumentParser.cs:FetDocumentParseException]` — `public sealed class FetDocumentParseException : Exception` exposing `Code`.
- `[FetDocumentParser.cs:FetDocumentParser]` — `public static class FetDocumentParser` exposing `Parse(XDocument projectDocument, XDocument? activitiesCompanion = null)`.

## Invariants

- `[FetDayMap.cs:FetDayMap.MapDays]` — Enforces non-null day lists and `hoursPerDay > 0`; selects `MapHalfDays` when `mode` is `"Mornings_Afternoons"` (validating `hoursPerDay <= 4` and requiring either uniform `_m`/`_s` suffixes or a 2:1 paired day-to-real-day ratio) or `MapFullDays` (validating `hoursPerDay == 8` and prohibiting period suffixes).
- `[FetDayMap.cs:FetDayMap.GetPeriod]` / `[FetDayMap.cs:FetDayMap.LastHourOfHalfDay]` — Validates hour indices in standard full-day mode against `1..8` (mapping `1..4` to `Morning` and `5..8` to `Afternoon`), throwing `FetDocumentParseException` (`"FET_HOUR_OUT_OF_RANGE"`) when out of range.
- `[FetDocumentParser.cs:FetDocumentParser.Parse]` — Requires non-null `projectDocument` with a root element matching `<fet>` or `<Teachers_Timetable>`; when parsing companion XML, enforces root `<Activities_Timetable>` and validates activity IDs, days, hours, and rooms against the parent `.fet` project (throwing `FetDocumentParseException` `"FET_COMPANION_MISMATCH"` on drift).
- `[FetDocumentParser.cs:FetDocumentParser.ReadActivities]` — Requires unique activity IDs across the project, throwing `InvalidDataException` on duplicates.
- `[FetDocumentParser.cs:FetDocumentParser.EnsureDurationFits]` — Ensures activity duration does not exceed the last hour of its half-day (throwing `FetDocumentParseException` `"FET_HOUR_OUT_OF_RANGE"`).

## Side Effects

- None

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj`
