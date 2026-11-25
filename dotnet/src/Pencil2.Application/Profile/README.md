# Profile

## Overview

Comprehensive student profile services, covering sanitized tab persistence, student risk scoring, behavioral and guidance analysis, orientation preferences, stage transitions, and historical profile corrections (`Pencil2.Application.Profile`).

## Interface

- `[BmScoringEngine.cs:BmScoringEngine]` — `public static class BmScoringEngine` computing behavioral/axis risk scores (`Compute`, `ComputeEconomic`, `ComputeSocial`, `ComputeHealth`, `ComputeFollowup`, `ComputeSocioeconomic`, `ComputeGuidance`).
- `[GuidanceAnalysis.cs:GuidanceAnalysis]` — `public static class GuidanceAnalysis` (`StreamForSection`, `MatchSubjects`, `Analyze`, `GuidanceSubjectMatch`, `GuidanceResult`).
- `[OrientationService.cs:OrientationService]` — `public sealed class OrientationService` managing student stream orientations (`List`, `BulkUpsert`, `ClearYear`, `Delete`, `OrientationFailure`, `OrientationErrorContract`, `OrientationImportResult`, `IOrientationRepository`, `OrientationImportValidator`).
- `[OrientationService.cs:StageTransitionService]` — `public sealed class StageTransitionService` handling level transitions (`Apply`, `StageTransitionRequest`, `StageTransitionResult`, `IStageTransitionRepository`, `StageTransitionValidator`).
- `[ProfileCorrection.cs:ProfileCorrection]` — Historical profile correction helper (`Operation`, `For`, `Fingerprint`, `FingerprintAbsent`, `Validate`, `GetTabLabel`, `GetFieldLabel`, `FormatFieldValue`) and contracts (`ProfileCorrectionRequest`, `ProfileCorrectionSnapshot`, `IProfileCorrectionStore`).
- `[ProfileService.cs:ProfileTabService]` — `public sealed class ProfileTabService` (`GetAllTabsAsync`, `SaveTabAsync`, `SaveRiskSnapshotAsync`, `GetTabCorrectionSnapshotAsync`, `CorrectHistoricalTabAsync`, `ProfileTabRow`, `SaveTabRequest`, `SaveTabStatus`, `SaveTabOutcome`, `SaveTabResult`, `SaveRiskSnapshotRequest`, `IProfileRepository`, `ProfileTabSanitizer`).
- `[RiskInputsBuilder.cs:RiskInputsBuilder]` — `public static class RiskInputsBuilder` (`Build`, `ActiveFlags`) aggregating grade, absence, and discipline inputs for risk models.
- `[StudentProfileQuery.cs:StudentProfileQuery]` — `public sealed class StudentProfileQuery : IStudentProfileQuery` (`BuildAsync` overloads, `StudentProfileDto`, `ProfileAbsenceMonth`, `ProfileEnrollment`).
- `[StudentRiskEngine.cs:StudentRiskEngine]` — `public static class StudentRiskEngine` (`Compute`) computing academic and dropout risk indicators.

## Invariants

- `[ProfileService.cs:ProfileTabService.SaveTabAsync]` — Requires `Capability.ProfileWrite` via `IAcademicWriteGuard` (`AcademicWriteIntent.ForYear`), sanitizes data payloads through `ProfileTabSanitizer.Sanitize`, and maps `SaveTabStatus.Conflict` to `"CONCURRENT_CHANGE"`.
- `[ProfileService.cs:ProfileTabSanitizer.Sanitize]` — Strictly whitelists allowed schema properties per known `tabKey`, rejects payloads exceeding `ProfileTabs.MaxJsonLength` or non-object roots, and rejects nested arrays/objects (`TryConvertValue`).
- `[ProfileService.cs:ProfileTabService.CorrectHistoricalTabAsync]` & `[ProfileCorrection.cs:ProfileCorrection.Validate]` — Restricts corrections to historical years (`< currentYear`), requires `ProfileTabSanitizer`-canonical JSON byte-for-byte, and enforces `_guard.Require` with SHA-256 `Target.InputDigest` and matching actor cycle.
- `[OrientationService.cs:OrientationService]` & `[OrientationService.cs:StageTransitionService]` — Require `Capability.OrientationWrite` (via `IAcademicWriteGuard`) for orientation writes and `Capability.StudentsWrite` plus `FromYear`/`ToYear` write-guard checks for stage transitions.
- `[StudentProfileQuery.cs:StudentProfileQuery.BuildAsync]` — Requires non-whitespace `studentCode` and `AccessPolicy.RequireCycle`; catches non-cancellation store failures into `*Available = false` flags, and marks grade averages `Incomplete = true` / `OfficialExportBlocked = true` (`RulesUnavailable`) when active calculation rules are absent.

## Side Effects

- `[ProfileService.cs:ProfileTabService]` — Reads and persists sanitized student profile tab payloads, risk snapshots, and historical tab corrections via `IProfileRepository` and `IProfileCorrectionStore`.
- `[OrientationService.cs:OrientationService]`, `[OrientationService.cs:StageTransitionService]` — Mutates orientation records and educational stage transition entries in `IOrientationRepository` and `IStageTransitionRepository`.
- `[StudentProfileQuery.cs:StudentProfileQuery.BuildAsync]` — Read-only queries (`[ReadOnlyOperation]`) across `IStudentRepository`, `IGradeStore`, `IStageRuleSetStore`, and `IAbsenceRepository`.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
