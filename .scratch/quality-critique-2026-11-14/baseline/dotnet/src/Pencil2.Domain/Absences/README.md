# Absences

## Overview

Student absence tracking, medical certificate range expansion, analytics aggregation ladders, attendance rate calculation, month format validation, class session status, correspondence letters, and school holidays (`Pencil2.Domain.Absences`).

## Interface

- `[Absence.cs:Absence]` — `public sealed class Absence : ISoftDeletable, ICycleScoped, IAudited` (`Id`, `StudentId`, `StudentCode`, `AbsenceDate`, `Month`, `AbsenceType`, `Hours`, `Days`, `Reason`, `SchoolYear`, `CycleCode`, `DeletedAt`, `CreatedAt`).
- `[AbsenceAnalytics.cs:AnalyticsBand]` — `public sealed record AnalyticsBand(string Key, string Label, double Min, double Max, int Count, double Ratio)`.
- `[AbsenceAnalytics.cs:AbsenceAnalytics]` — `public static class AbsenceAnalytics` exposing `BuildLadder`, `DisplayMaxLabel`, `BucketRatios`, `AttendanceRate`, and `ZeroAbsenceCount`.
- `[AbsenceDay.cs:AbsenceDay]` — `public sealed class AbsenceDay : ISoftDeletable, ICycleScoped, IAudited` (`Id`, `StudentId`, `StudentCode`, `AbsenceDate`, `IsFullDay`, `Slots`, `Hours`, `AbsenceType`, `Reason`, `Source`, `SchoolYear`, `CycleCode`, `DeletedAt`, `CreatedAt`).
- `[AbsenceMonth.cs:AbsenceMonth]` — `public static partial class AbsenceMonth` exposing `AnnualCanonical` (`"سنوي"`), `IsValid(string?)`, `Validate(string?)`, and `Canonicalize(string?)`.
- `[AbsenceRanges.cs:ExpandedAbsenceDay]` — `public sealed record ExpandedAbsenceDay(DateOnly Date, string MonthKey)`.
- `[AbsenceRanges.cs:AbsenceRanges]` — `public static class AbsenceRanges` exposing `Expand(DateOnly, DateOnly, ISet<DateOnly>?)`, `MergeOverlaps(IEnumerable<(DateOnly Start, DateOnly End)>)`, and `GroupByMonth(IEnumerable<ExpandedAbsenceDay>)`.
- `[AbsenceType.cs:AbsenceType]` — `public enum AbsenceType` (`Unjustified = 0`, `Justified = 1`).
- `[AbsenceType.cs:AbsenceTypeText]` — `public static class AbsenceTypeText` exposing `Justified` (`"justified"`), `Unjustified` (`"unjustified"`), `Parse(string?)`, and `ToText(AbsenceType)`.
- `[ClassSessionStatus.cs:ClassSessionStatus]` — `public sealed class ClassSessionStatus : ISoftDeletable, ICycleScoped, IAudited` (`Id`, `Section`, `SessionDate`, `Slot`, `Status`, `SchoolYear`, `CycleCode`, `DeletedAt`, `CreatedAt`) with constants `NotHeld` (`"not_held"`) and `NoAbsence` (`"no_absence"`).
- `[CorrespondenceLetter.cs:CorrespondenceLetter]` — `public sealed class CorrespondenceLetter : ISoftDeletable, ICycleScoped, IAudited` (`Id`, `StudentId`, `StudentCode`, `LetterType`, `LetterDate`, `TotalHours`, `SchoolYear`, `CycleCode`, `Printed`, `DeletedAt`, `CreatedAt`).
- `[MonthlyAbsenceWrite.cs:MonthlyAbsenceWrite]` — `public sealed record MonthlyAbsenceWrite(string StudentCode, string Month, AbsenceType AbsenceType, double Days, double Hours, bool IsCleared = false)`.
- `[MonthlyAbsenceWrite.cs:MonthlyAbsenceImportResult]` — `public sealed record MonthlyAbsenceImportResult(int Applied, int Cleared, int Skipped)`.
- `[SchoolHolidayRow.cs:SchoolHolidayRow]` — `public sealed class SchoolHolidayRow : AuditableEntity, IAudited` (`SchoolYear`, `HolidayDate`, `Label`).

## Invariants

- `[AbsenceMonth.cs:AbsenceMonth.Validate]` — Accepts empty/null, annual keyword (`"سنوي"`, `"annuel"`, `"annual"`), integers `1`–`12`, or `YYYY-MM` with month part `1`–`12`; throws `ArgumentException` otherwise.
- `[AbsenceMonth.cs:AbsenceMonth.Canonicalize]` — Normalizes annual keywords to `"سنوي"` and `YYYY-MM` or numeric strings to `1`–`12` integers; leaves non-matching or empty values as-is.
- `[AbsenceRanges.cs:AbsenceRanges.Expand]` — Inclusive bounds `[start, end]`; throws `ArgumentException` when `end < start`; skips Sundays (`DayOfWeek.Sunday`) and explicitly provided holiday dates; assigns `YYYY-MM` formatted month keys.
- `[AbsenceRanges.cs:AbsenceRanges.MergeOverlaps]` — Throws `ArgumentException` when `end < start`; merges overlapping or adjacent (`start <= prev.End.AddDays(1)`) ranges.
- `[AbsenceAnalytics.cs:AbsenceAnalytics.BuildLadder]` — Sets top rung upper bound to `scaleMax` (default `20.0`) and every subsequent rung upper bound to `previous.Min - 0.01`; counts items where `v >= rung.Min && (i == 0 || v <= max)`.
- `[AbsenceAnalytics.cs:AbsenceAnalytics.AttendanceRate]` — Guarded against division by zero using `Math.Max(expectedHours, 1.0)` and clamped to non-negative values via `Math.Max(0, ...)`.
- `[AbsenceAnalytics.cs:AbsenceAnalytics.ZeroAbsenceCount]` — Guarded via `Math.Max(0, Math.Max(studentPool, absentCount) - absentCount)`.
- `[AbsenceType.cs:AbsenceTypeText.Parse]` — Matches `"justified"` case-insensitively; all other inputs (including null and whitespace) parse to `AbsenceType.Unjustified`.

## Side Effects

- None

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Domain.Tests/Pencil2.Domain.Tests.csproj`
