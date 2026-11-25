# Calendar

## Overview

Academic school-year calendar records, persisted row entity, format validation, current school year derivation (1 August through 31 July), lifecycle state evaluation, writability checks, and session default-year resolution (`Pencil2.Domain.Calendar`).

## Interface

- `[SchoolYearCalendar.cs:SchoolYearState]` — `public enum SchoolYearState` (`Preparing`, `Active`, `Closed`, `Reopened`).
- `[SchoolYearCalendar.cs:SchoolYearCalendar]` — `public sealed partial record SchoolYearCalendar` exposing `AcademicStartMonth` (`8`), `ParseYears(string)`, `ValidateSchoolYear(string)`, `GetFollowingYear(string)`, `GetPreviousYear(string)`, `FromDate(DateOnly)`, `TryToYearMonth(string?, int, out string?)`, `FromDateTime(DateTimeOffset)`, `FromTimeProvider(TimeProvider)`, `CreateDefault(string)`, and `EvaluateState(DateOnly, DateTime?)`.
- `[SchoolYearRow.cs:SchoolYearRow]` — `public sealed class SchoolYearRow : AuditableEntity, IAudited` (`SchoolYear`, `State`, `StartDate`, `EndDate`, `ClosedAt`, `ReopenedByUserId`, `ReopenedAt`, `ReopenUntil`, `ReopenReason`).
- `[SchoolYearStateEvaluator.cs:SchoolYearStateEvaluator]` — `public static class SchoolYearStateEvaluator` exposing `EvaluateState` overloads (`DateOnly`/`DateTime?`, `DateTimeOffset`, `TimeProvider`), `IsWritable(SchoolYearState)`, and `ResolveDefaultYear` overloads.

## Invariants

- `[SchoolYearCalendar.cs:SchoolYearCalendar.ParseYears]` — Requires non-whitespace trimmed strings matching `^\d{4}/\d{4}$` where `endYear == startYear + 1`, throwing `ArgumentException` otherwise (also enforced by `ValidateSchoolYear`, `GetFollowingYear`, `GetPreviousYear`, and `CreateDefault`).
- `[SchoolYearCalendar.cs:SchoolYearCalendar.FromDate]` — Resolves the current school year using the inclusive 1 August to 31 July boundary (`date.Month >= 8` maps to `Year/Year+1`; `date.Month < 8` maps to `Year-1/Year`); `CreateDefault` sets `StartDate = Aug 1` and `EndDate = Jul 31`.
- `[SchoolYearCalendar.cs:SchoolYearCalendar.TryToYearMonth]` — Converts a month in a data school year to `YYYY-MM` using `AcademicStartMonth = 8`: August–December use the first year, January–July the second. Returns `false` with a null output for an invalid month or malformed school year.
- `[SchoolYearStateEvaluator.cs:SchoolYearStateEvaluator.EvaluateState]` — Throws `ArgumentNullException` when `calendar` (or `clock`) is `null`, ignores `PersistedState`, and evaluates precedence strictly: (1) `ReopenUntil.HasValue` returns `Reopened` when `effectiveUtc < ReopenUntil.Value`, else `Closed`; (2) `ClosedAt.HasValue` returns `Closed` regardless of `today`; (3) `today > EndDate` returns `Closed`, `today < StartDate` returns `Preparing`, otherwise `Active`.
- `[SchoolYearStateEvaluator.cs:SchoolYearStateEvaluator.IsWritable]` — Returns `true` iff `state` is `Preparing`, `Active`, or `Reopened` (`false` for `Closed`).
- `[SchoolYearStateEvaluator.cs:SchoolYearStateEvaluator.ResolveDefaultYear]` — Matches `storedYear` case-insensitively (`StringComparer.OrdinalIgnoreCase`), retains writable stored years, rolls a `Closed` stored year forward to `GetFollowingYear` when present and `Preparing`/`Active`, and otherwise prioritizes latest `Active` `StartDate`, earliest `Preparing` `StartDate`, latest `Closed` `EndDate`, then `fallbackYear`.

## Side Effects

- None

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Domain.Tests/Pencil2.Domain.Tests.csproj`
