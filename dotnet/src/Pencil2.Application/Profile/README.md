# Profile

## Overview

Comprehensive student profile services, covering sanitized tab persistence, student risk scoring, behavioral and guidance analysis, orientation preferences, stage transitions, and historical profile corrections (`Pencil2.Application.Profile`).

## Interface

- `[BmScoringEngine.cs:BmScoringEngine]` — Behavioral score calculation engine.
- `[GuidanceAnalysis.cs:GuidanceAnalysis]` — `public static class GuidanceAnalysis` (`Evaluate`, `GuidanceSubjectMatch`, `GuidanceResult`).
- `[OrientationService.cs:OrientationService]` — `public class OrientationService` managing student stream orientations (`OrientationFailure`, `OrientationErrorContract`, `OrientationImportResult`, `IOrientationRepository`, `OrientationImportValidator`).
- `[OrientationService.cs:StageTransitionService]` — `public class StageTransitionService` handling level transitions (`StageTransitionRequest`, `StageTransitionResult`, `IStageTransitionRepository`, `StageTransitionValidator`).
- `[ProfileCorrection.cs:ProfileCorrection]` — Historical profile correction records and audit store (`ProfileCorrectionRequest`, `ProfileCorrectionSnapshot`, `IProfileCorrectionStore`).
- `[ProfileService.cs:ProfileTabService]` — `public class ProfileTabService` (`ListTabsAsync`, `SaveTabAsync`, `SaveRiskSnapshotAsync`, `ProfileTabRow`, `SaveTabRequest`, `SaveTabStatus`, `SaveTabOutcome`, `SaveTabResult`, `SaveRiskSnapshotRequest`, `IProfileRepository`, `ProfileTabSanitizer`).
- `[RiskInputsBuilder.cs:RiskInputsBuilder]` — Aggregates grade, absence, and discipline inputs for risk models.
- `[StudentProfileQuery.cs:StudentProfileQuery]` — `public class StudentProfileQuery : IStudentProfileQuery` assembling `StudentProfileDto` (`ProfileAbsenceMonth`, `ProfileEnrollment`).
- `[StudentRiskEngine.cs:StudentRiskEngine]` — `public static class StudentRiskEngine` computing academic and dropout risk indicators.

## Invariants

- `[ProfileService.cs:ProfileTabService.SaveTabAsync]` — Requires `Capability.ProfileWrite`, validates school year writability via `IAcademicWriteGuard` (or active correction session), sanitizes data payloads through `ProfileTabSanitizer`, and detects concurrency conflicts against `expectedUpdatedAt`.
- `[ProfileService.cs:ProfileTabSanitizer]` — Strictly whitelists allowed schema properties per tab key, discarding untrusted fields.
- `[OrientationService.cs:OrientationService]` — Requires `Capability.OrientationWrite` and verifies valid track and stream transition prerequisites.

## Side Effects

- `[ProfileService.cs:ProfileTabService]` — Inserts and updates student profile tab payloads and calculated risk snapshots in `IProfileRepository`.
- `[OrientationService.cs:OrientationService]`, `[OrientationService.cs:StageTransitionService]` — Mutates orientation choices and educational stage transition entries in `IOrientationRepository` and `IStageTransitionRepository`.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
