# Absences

## Overview

Absence management services, including daily and monthly student absence recording, batch imports, historical correction workflows with state snapshots and cryptographic fingerprinting, statistics reporting, and administrative correspondence tracking (`Pencil2.Application.Absences`).

## Interface

- `[AbsenceService.cs:AbsenceService]` — `public sealed class AbsenceService` providing absence lifecycle operations (`ImportMonthlyAsync`, `CountAsync`, `ListByYearAsync`, `GetByStudentCodeAsync`, `GetStatsAsync`, `GetSummaryByStudentAsync`, `DeleteByIdAsync`, `DeleteByYearAsync`, `ListDaysAsync`, `GetDaysByStudentCodeAsync`, `CorrectHistoricalDayAsync`, `GetHistoricalCorrectionSnapshotAsync`, `ValidateDailyDate`, `SaveSessionStatusesAsync`).
- `[AbsenceService.cs:IAbsenceStudentResolver]` — `public interface IAbsenceStudentResolver` (`ResolveAsync`, `ResolveManyAsync`, `FindByIdAsync`).
- `[AbsenceService.cs:AbsenceStudentOwner]` — `public sealed record AbsenceStudentOwner(long Id, string Code, string CycleCode, bool ForeignCycle)`.
- `[AbsenceService.cs:AbsenceValidationException]` — `public class AbsenceValidationException : BusinessRuleException`.
- `[CorrespondenceService.cs:CorrespondenceService]` — `public sealed class CorrespondenceService` managing parent notifications and warning letters (`ListByYearAsync`, `ListByStudentAsync`).
- `[IAbsenceRepository.cs:IAbsenceRepository]` — `public interface IAbsenceRepository` defining persistent storage queries and mutations.
- `[ICorrespondenceRepository.cs:ICorrespondenceRepository]` — `public interface ICorrespondenceRepository` and `[ICorrespondenceRepository.cs:CorrespondenceLetterDto]`.
- `[IHolidayProvider.cs:IHolidayProvider]` — `public interface IHolidayProvider` and `[IHolidayProvider.cs:ConfiguredHolidayProvider]`.
- `[AbsenceCorrection.cs:AbsenceCorrection]` — `public static class AbsenceCorrection` and historical audit records (`AbsenceDayCorrectionState`, `MonthlyAbsenceCorrectionState`, `AbsenceCorrectionSnapshot`, `AbsenceDayCorrectionProposal`, `AbsenceCorrectionRequest`, `AbsenceMonthlyImpact`, `IAbsenceCorrectionStore`).
- `[AbsenceDtos.cs:AbsenceDto]` — Data transfer records (`AbsenceDto`, `AbsenceStatsDto`, `SectionAbsenceDto`, `MonthAbsenceDto`, `TopAbsenteeDto`, `StudentAbsenceSummaryDto`, `SkippedRowDto`, `BulkAbsenceResultDto`).

## Invariants

- `[AbsenceService.cs:AbsenceService.MaxBatchSize]` — Hard cap of 5,000 rows per batch import (`MaxBatchSize = 5000`).
- `[AbsenceService.cs:AbsenceService.ImportMonthlyAsync]` — Requires `Capability.AbsencesWrite` and open school year evaluated by `IAcademicWriteGuard`; validates days (0..31) and hours (0..24).
- `[AbsenceService.cs:AbsenceService.CorrectHistoricalDayAsync]` — Requires `Capability.AbsencesWrite` and `Capability.YearReopen`, confirmed operation match via `ConfirmedCorrection.Current`, valid non-future date, and active correction session.
- `[CorrespondenceService.cs:CorrespondenceService]` — Resolves student ownership by code then ID; throws when student is in a foreign cycle or unknown.

## Side Effects

- `[AbsenceService.cs:AbsenceService]` — Modifies daily and monthly absence tables via `IAbsenceRepository` and `IAbsenceCorrectionStore` inside `IUnitOfWork.ExecuteAsync`.
- `[CorrespondenceService.cs:CorrespondenceService]` — Writes correspondence and print-status tracking records via `ICorrespondenceRepository` inside `IUnitOfWork.ExecuteAsync`.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
