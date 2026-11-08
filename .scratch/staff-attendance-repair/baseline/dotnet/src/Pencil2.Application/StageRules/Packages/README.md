# StageRules.Packages

## Overview

Offline academic stage rule-package serialization, JSON codec validation, deterministic preview comparison, canonical hashing, and publication lifecycle contracts (`Pencil2.Application.StageRules.Packages`).

## Interface

- `[IRulePackageService.cs:IRulePackageService]` — `public interface IRulePackageService` exposing `ListRevisionsAsync`, `PreviewAsync`, `PublishAsync`, `PublishHistoricalAsync`, `Cancel`, and `ExportAsync`.
- `[IRulePackageService.cs:RulePackageReview]` — `public sealed record RulePackageReview(Guid? Token, RulePackagePreview? Preview, IReadOnlyList<RulePackageDiagnostic> Diagnostics, bool LegacyPolicyUnavailable, string? CanonicalJson, RulePackageCorrectionRequest? CorrectionRequest)`.
- `[IRulePackageService.cs:RulePackageExport]` — `public sealed record RulePackageExport(int RuleSetId, int Revision, string? CanonicalJson, bool LegacyPolicyUnavailable, IReadOnlyList<RulePackageDiagnostic> Diagnostics)`.
- `[IRulePackageService.cs:RulePackageRevision]` — `public sealed record RulePackageRevision(int RuleSetId, int Revision, bool IsActive)`.
- `[RulePackageCodec.cs:RulePackageCodec]` — `public static class RulePackageCodec` providing `Parse`, `Serialize`, and `ContentHash`.
- `[RulePackageCorrection.cs:RulePackageCorrectionRequest]` — `public sealed record RulePackageCorrectionRequest(string Reason, string Author, string ApprovedBy, string TicketReference, bool Confirmed)`.
- `[RulePackageCorrection.cs:RulePackageCorrection]` — `public static class RulePackageCorrection` enforcing historical edit requirements.
- `[RulePackageDefaults.cs:RulePackageDefaults]` — `public static class RulePackageDefaults` providing default seed templates and bands.
- `[RulePackageDiagnostic.cs:RulePackageDiagnostic]` — `public sealed record RulePackageDiagnostic(string Code, string Message, string? Path, bool IsWarning)`.
- `[RulePackageDiagnostic.cs:RulePackageDiagnosticCodes]` — `public static class RulePackageDiagnosticCodes`.
- `[RulePackageFormat.cs:RulePackageFormat]` — `public static class RulePackageFormat` defining format identities and bounds (`SupportedSchemaVersion = 1`, `SupportedAlgorithm = "pencil2.stage-rules/current-v1"`).
- `[RulePackageModel.cs:RulePackage]` — `public sealed record RulePackage` and associated section records (`RulePackageApplicability`, `RulePackageSource`, `RulePackageBand`, `RulePackageGrading`, `RulePackageCoefficient`, `RulePackageExamCount`, `RulePackageSubjectWeight`, `RulePackageAbsenceRisk`).
- `[RulePackagePreview.cs:RulePackagePreview]` — `public sealed record RulePackagePreview` with diff records (`RulePackageChangeKind`, `RulePackageChange`) and `RulePackagePreviewBuilder`.
- `[RulePackageResult.cs:RulePackageResult]` — `public sealed record RulePackageResult(RulePackage? Package, string? ContentHash, IReadOnlyList<RulePackageDiagnostic> Diagnostics, bool Success)`.
- `[RulePackageValidationContext.cs:RulePackageValidationContext]` — `public sealed record RulePackageValidationContext` and `RulePackageLevelStreamAssociation`.

## Invariants

- `[RulePackageFormat.cs:RulePackageFormat]` — Restricts packages to `SupportedSchemaVersion = 1` and `SupportedAlgorithm = "pencil2.stage-rules/current-v1"`. Enforces `MaxInputChars = 1_000_000`, `MaxDepth = 16`, `MaxRowsPerSection = 500`, and `MaxBandsPerList = 20`.
- `[RulePackageCodec.cs:RulePackageCodec.Parse]` — Strictly validates JSON structure and semantic consistency against `RulePackageValidationContext`; on any error returns diagnostics and never a partially accepted package.
- `[RulePackageCodec.cs:RulePackageCodec.ContentHash]` — SHA-256 lowercase hex calculated over compact canonical UTF-8 bytes to guarantee deterministic binding.

## Side Effects

- `[IRulePackageService.cs:IRulePackageService]` — Implementations persist published rule package revisions and activation status in the database.
- `[RulePackageCodec.cs:RulePackageCodec]` — None (pure in-memory parsing, serialization, and cryptographic hashing).

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
