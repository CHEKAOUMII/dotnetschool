# Profile

## Overview

Student profile tab schemas, Arabic field-option catalogs, orientation error definitions and transition metadata, multi-layer risk assessment records, and persisted profile/risk snapshot entities (`Pencil2.Domain.Profile`).

## Interface

- `[OrientationErrors.cs:OrientationSeverity]` — `public enum OrientationSeverity` (`Info`, `Warning`, `Error`).
- `[OrientationErrors.cs:OrientationErrorDefinition]` — `public sealed record OrientationErrorDefinition(string Code, string Message, OrientationSeverity Severity, bool Retryable, string Classification, string Section, bool ExpectsDetails)`.
- `[OrientationErrors.cs:OrientationErrors]` — `public static class OrientationErrors` exposing `MaxSkipReasons = 40`, `HardMaxSkipReasons = 80`, `UnknownMessage`, `InternalErrorCode`, `LockedSharedCodes`, `Shared`, `PageOnly`, `GetDefinition(string?)`, `IsShared(string?)`, and `IsPageOnly(string?)`.
- `[OrientationErrors.cs:OrientationRecord]` — `public sealed record OrientationRecord(string StudentCode, string SchoolYear, string? OriginStream, string? TargetStream, double? Average, int? Rank)`.
- `[OrientationErrors.cs:TransitionTypes]` — `public static class TransitionTypes` exposing `InterYear` (`"inter_year_progression"`), `IntraYear` (`"intra_year_reclassification"`), and `RealignableChildTables`.
- `[ProfileFieldOptions.cs:ProfileFieldOption]` — `public sealed record ProfileFieldOption(string Value, string LabelAr, string Tone)`.
- `[ProfileFieldOptions.cs:ProfileFieldOptions]` — `public static class ProfileFieldOptions` exposing `ScaleLabels` and `Groups`.
- `[ProfileTabs.cs:ProfileTabs]` — `public static class ProfileTabs` exposing `MaxJsonLength = 16000`, `Keys`, `Allowlist`, and `IsKnownTab(string?)`.
- `[Risk.cs:RiskLevel]` — `public enum RiskLevel` (`Normal = 0`, `Risk = 1`, `Critical = 2`).
- `[Risk.cs:RiskLevelLabels]` — `public static class RiskLevelLabels` exposing `Ar` and `Label(RiskLevel)`.
- `[Risk.cs:RiskConfig]` — `public sealed record RiskConfig` with `RiskConfig.Default` and configurable axis weights and cut-off thresholds.
- `[Risk.cs:RiskInputs]` — `public sealed record RiskInputs` along with input/output records `[Risk.cs:RiskSocialInputs]`, `[Risk.cs:RiskEconomicInputs]`, `[Risk.cs:RiskHealthInputs]`, `[Risk.cs:RiskGuidanceInputs]`, `[Risk.cs:RiskCriterion]`, `[Risk.cs:RiskAxisScore]`, `[Risk.cs:RiskLayer1]`, `[Risk.cs:RiskLayer2]`, `[Risk.cs:RiskFinal]`, and `[Risk.cs:RiskAssessment]`.
- `[Risk.cs:BmAxis]` — `public enum BmAxis` (`Economic`, `Social`, `Health`, `Followup`, `Socioeconomic`, `Guidance`) and `[Risk.cs:BmScore]` (`public sealed record BmScore`).
- `[StudentProfileData.cs:StudentProfileData]` — `public sealed class StudentProfileData : AuditableEntity` (`StudentId`, `StudentCode`, `TabKey`, `DataJson`, `SchoolYear`, `CycleCode`, `UpdatedBy`).
- `[StudentProfileData.cs:StudentRiskSnapshot]` — `public sealed class StudentRiskSnapshot : AuditableEntity` (`StudentId`, `StudentCode`, `SchoolYear`, `RiskScore`, `RiskLevel`, `UpdatedBy`).

## Invariants

- `[OrientationErrors.cs:OrientationErrors.LockedSharedCodes]` — Shared error codes (`INVALID_SCHOOL_YEAR`, `INVALID_RECORD`, `DATABASE_ERROR`, `IMPORT_ROLLBACK`, `LIST_LOAD_ERROR`, `STATS_LOAD_ERROR`, `SYNC_ERROR`, `SCHOOL_YEAR_MISMATCH`) are locked against renaming; `Shared` and `PageOnly` use `StringComparer.Ordinal` over disjoint keys.
- `[OrientationErrors.cs:TransitionTypes.RealignableChildTables]` — Stage-transition child table list is fixed to `grades`, `absences`, `correspondence`, `student_files`, `student_movements`, and `student_profile_data`.
- `[ProfileTabs.cs:ProfileTabs.Allowlist]` — Recognizes exactly five ordinal tab keys (`economic`, `social`, `health`, `followup`, `guidance`) with `MaxJsonLength = 16000`; `IsKnownTab` rejects `null` or unlisted keys.
- `[Risk.cs:RiskLevelLabels.Label]` — Indexes directly into the 3-element `RiskLevelLabels.Ar` array by `(int)level`, requiring `RiskLevel` ordinals to remain `0`, `1`, and `2`.
- `[Risk.cs:RiskConfig]` — Default layer-2 axis weights `WeightA`..`WeightF` sum to `1.0`, `AbsenceWeight` (`0.6`) + `DisciplineWeight` (`0.4`) = `1.0`, and composite thresholds partition `0–30` (`Normal`), `31–60` (`CompositeRiskFrom = 31`), and `61–100` (`CompositeCriticalFrom = 61`).
- `[StudentProfileData.cs:StudentProfileData]` — Defaults `DataJson` to `"{}"` and omits `IAudited` so sensitive profile notes are excluded from generic audit payloads.

## Side Effects

- None

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Domain.Tests/Pencil2.Domain.Tests.csproj`
