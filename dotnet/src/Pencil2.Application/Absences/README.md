# Absences

## Overview

Absence management services, including daily and monthly student absence recording, batch imports, historical correction workflows with state snapshots and cryptographic fingerprinting, statistics reporting, and administrative correspondence tracking (`Pencil2.Application.Absences`).

## Interface

- `[AbsenceService.cs:AbsenceService]` — `public sealed class AbsenceService` providing absence lifecycle operations (`GetHistoricalCorrectionSnapshotAsync`, `CorrectHistoricalDayAsync`, `ImportMonthlyAsync`, `CountAsync`, `ListByYearAsync`, `GetByStudentCodeAsync`, `GetStatsAsync`, `GetSummaryByStudentAsync`, `DeleteByIdAsync`, `DeleteByYearAsync`, `ListDaysAsync`, `GetDaysByStudentCodeAsync`, `ValidateDailyDate`, `SaveDailyAbsencesAsync`, `RecordDailySaveAsync`, `GetSessionStatusesAsync`, `SaveSessionStatusesAsync`, `SaveOneAsync`, `SaveBulkAsync`, `ReplaceByYearAsync`, `ValidateRow`).
- `[AbsenceService.cs:IAbsenceStudentResolver]` — `public interface IAbsenceStudentResolver` (`ResolveAsync`, `ResolveManyAsync`, `FindByIdAsync`).
- `[AbsenceService.cs:AbsenceStudentOwner]` — `public sealed record AbsenceStudentOwner(long Id, string Code, string CycleCode, bool ForeignCycle)`.
- `[AbsenceService.cs:AbsenceValidationException]` — `public sealed class AbsenceValidationException : UserFacingException` (`Code`).
- `[CorrespondenceService.cs:CorrespondenceService]` — `public sealed class CorrespondenceService` managing parent notifications and warning letters (`ListByYearAsync`, `ListByStudentAsync`, `SaveAsync`, `MarkPrintedAsync`).
- `[IAbsenceRepository.cs:IAbsenceRepository]` — `public interface IAbsenceRepository` defining persistent storage queries and mutations.
- `[ICorrespondenceRepository.cs:ICorrespondenceRepository]` — `public interface ICorrespondenceRepository` and `[ICorrespondenceRepository.cs:CorrespondenceLetterDto]`.
- `[IHolidayProvider.cs:IHolidayProvider]` — `public interface IHolidayProvider` and `[IHolidayProvider.cs:ConfiguredHolidayProvider]`.
- `[AbsenceCorrection.cs:AbsenceCorrection]` — `public static class AbsenceCorrection` (`Operation`, `Fingerprint`, `For`, `Validate`, `CreateRequest`, `CalculateImpact`) and historical audit records (`AbsenceDayCorrectionState`, `MonthlyAbsenceCorrectionState`, `AbsenceCorrectionSnapshot`, `AbsenceDayCorrectionProposal`, `AbsenceCorrectionRequest`, `AbsenceMonthlyImpact`, `IAbsenceCorrectionStore`).
- `[AbsenceDtos.cs:AbsenceDto]` — Data transfer records (`AbsenceDto`, `AbsenceStatsDto`, `SectionAbsenceDto`, `MonthAbsenceDto`, `TopAbsenteeDto`, `StudentAbsenceSummaryDto`, `SkippedRowDto`, `BulkAbsenceResultDto`).

## Invariants

- `[AbsenceService.cs:AbsenceService.MaxBatchSize]` — Hard cap of 5,000 rows per batch in `SaveBulkAsync` and `ReplaceByYearAsync` (`MaxBatchSize = 5000`).
- `[AbsenceService.cs:AbsenceService.ValidateRow]` — Requires non-whitespace `StudentCode` and `SchoolYear`, valid `AbsenceMonth`, and non-null `AbsenceDate` or non-whitespace `Month`; daily rows require finite `Hours` in `0..24` and `Days` in `0..31`, whereas monthly rows require finite `Hours` in `0..300` and `Days` in `0..31` in multiples of `0.5`.
- `[AbsenceService.cs:AbsenceService.RecordDailySaveAsync]` — Requires `Capability.AbsencesWrite` and open school year via `IAcademicWriteGuard`; writes `SaveDailyAbsencesAsync` before reading `GetByStudentCodesAsync` inside `IUnitOfWork.ExecuteAsync` so the exclusive SQLite write lock prevents concurrent monthly/daily overwrites, and sets `IsCleared = true` when both monthly totals are `<= 0.0`.
- `[AbsenceService.cs:AbsenceService.CorrectHistoricalDayAsync]` — Requires `Capability.AbsencesWrite` and `Capability.YearReopen`, historical year (`< currentYear`), `ICorrectionSession.CorrectionStamp.SelectedYear == year`, confirmed operation match via `ConfirmedCorrection.Current`, valid non-foreign `AbsenceStudentOwner`, and `AbsenceDate <= today`.
- `[AbsenceCorrection.cs:AbsenceCorrection.Validate]` — Requires `SchoolYearCalendar.FromDate(AbsenceDate) == SchoolYear`, finite `Hours` in `0..24`, and at most 11 unique comma-separated slots in `"8-9".."18-19"` when `!IsFullDay`.
- `[CorrespondenceService.cs:CorrespondenceService.SaveAsync]` — Requires `Capability.CorrespondenceWrite` via `IAcademicWriteGuard`, resolves student ownership by trimmed `StudentCode` then `StudentId > 0`, and rejects missing or foreign-cycle students.

## Side Effects

- `[AbsenceService.cs:AbsenceService]` — Modifies daily, monthly, and session-status absence tables via `IAbsenceRepository` and `IAbsenceCorrectionStore` inside `IUnitOfWork.ExecuteAsync`.
- `[CorrespondenceService.cs:CorrespondenceService]` — Writes correspondence and print-status tracking records via `ICorrespondenceRepository` inside `IUnitOfWork.ExecuteAsync`.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
