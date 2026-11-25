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
- `[RulePackageDiagnostic.cs:RulePackageDiagnostic]` — `public sealed record RulePackageDiagnostic(string Code, string Path, string Message)`.
- `[RulePackageDiagnostic.cs:RulePackageDiagnosticCodes]` — `public static class RulePackageDiagnosticCodes`.
- `[RulePackageFormat.cs:RulePackageFormat]` — `public static class RulePackageFormat` defining format identities and bounds (`SupportedSchemaVersion = 1`, `SupportedAlgorithm = "pencil2.stage-rules/current-v1"`).
- `[RulePackageModel.cs:RulePackage]` — `public sealed record RulePackage`, `RulePackageSourceKinds`, and section records (`RulePackageApplicability`, `RulePackageSource`, `RulePackageBand`, `RulePackageGrading`, `RulePackageCoefficient`, `RulePackageExamCount`, `RulePackageSubjectWeight`, `RulePackageAbsenceRisk`).
- `[RulePackagePreview.cs:RulePackagePreview]` — `public sealed record RulePackagePreview` with diff records (`RulePackageChangeKind`, `RulePackageChange`) and `RulePackagePreviewBuilder`.
- `[RulePackageReader.cs:RulePackageReader]` — `internal static class RulePackageReader` (`Read`) validating strict JSON packages and canonicalizing via `RulePackageWriter`.
- `[RulePackageResult.cs:RulePackageResult]` — `public sealed record RulePackageResult(bool Ok, RulePackage? Package, string? ContentHash, IReadOnlyList<RulePackageDiagnostic> Diagnostics)` (`CanonicalJson`, `Success`, `Failure`).
- `[RulePackageValidationContext.cs:RulePackageValidationContext]` — `public sealed record RulePackageValidationContext` and `RulePackageLevelStreamAssociation`.

## Invariants

- `[RulePackageFormat.cs:RulePackageFormat]` — Restricts packages to `SupportedSchemaVersion = 1` and `SupportedAlgorithm = "pencil2.stage-rules/current-v1"`. Enforces `MaxInputChars = 1_000_000`, `MaxDepth = 16`, `MaxRowsPerSection = 500`, `MaxBandsPerList = 20`, `MaxTextLength = 200`, `MaxNoteLength = 500`, and `MaxDiagnostics = 100`.
- `[RulePackageReader.cs:RulePackageReader.Read]` — Rejects duplicate JSON properties, unknown fields, non-finite numbers, band gaps/overlaps, invalid catalog codes, and out-of-window applicability dates against `RulePackageValidationContext`; on any error returns diagnostics (`Ok = false`) and never a partially accepted package.
- `[RulePackageWriter.cs:RulePackageWriter.ContentHash]` — SHA-256 lowercase hex calculated over compact canonical UTF-8 bytes emitted in fixed schema order to guarantee deterministic binding.
- `[RulePackageCorrection.cs:RulePackageCorrection.For]` — Zeroes `Reason` before computing the SHA-256 `InputDigest` for `CorrectionTarget("RuleSet", ExpectedRuleSetId)` under `Capability.RuleEdit`.

## Side Effects

- `[IRulePackageService.cs:IRulePackageService]` — Implementations persist published rule package revisions and activation status in the database.
- `[RulePackageCodec.cs:RulePackageCodec]` — None (pure in-memory parsing, serialization, and cryptographic hashing).

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
