# Staff

## Overview

Staff attendance and absence-period enumerations and canonical persistence code formatters/parsers (`Pencil2.Domain.Staff`).

## Interface

- `[StaffEnums.cs:AttendanceType]` — `public enum AttendanceType` (`Absence = 0`, `Late = 1`).
- `[StaffEnums.cs:AttendanceTypeCodes]` — `public static class AttendanceTypeCodes` exposing constants `Absence` (`"absence"`), `Late` (`"late"`), `Format(AttendanceType)`, and `Parse(string?)`.
- `[StaffEnums.cs:AbsencePeriod]` — `public enum AbsencePeriod` (`FullDay = 0`, `Morning = 1`, `Afternoon = 2`).
- `[StaffEnums.cs:AbsencePeriodCodes]` — `public static class AbsencePeriodCodes` exposing constants `FullDay` (`"full_day"`), `Morning` (`"morning"`), `Afternoon` (`"afternoon"`), `Format(AbsencePeriod)`, and `Parse(string?)`.

## Invariants

- `[StaffEnums.cs:AttendanceTypeCodes.Format]` — Maps `AttendanceType.Absence` to `"absence"` and `AttendanceType.Late` to `"late"`; throws `ArgumentOutOfRangeException` for undefined enum values.
- `[StaffEnums.cs:AttendanceTypeCodes.Parse]` — Trims non-empty input and matches `"absence"` or `"late"` case-insensitively (`StringComparison.OrdinalIgnoreCase`); returns `null` for `null`, whitespace, or unrecognized strings.
- `[StaffEnums.cs:AbsencePeriodCodes.Format]` — Maps `AbsencePeriod.FullDay` to `"full_day"`, `AbsencePeriod.Morning` to `"morning"`, and `AbsencePeriod.Afternoon` to `"afternoon"`; throws `ArgumentOutOfRangeException` for undefined enum values.
- `[StaffEnums.cs:AbsencePeriodCodes.Parse]` — Trims non-empty input and matches `"full_day"`, `"morning"`, or `"afternoon"` case-insensitively (`StringComparison.OrdinalIgnoreCase`); returns `null` for `null`, whitespace, or unrecognized strings.

## Side Effects

- None

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Domain.Tests/Pencil2.Domain.Tests.csproj`
