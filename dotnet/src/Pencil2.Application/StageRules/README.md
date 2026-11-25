# StageRules

## Overview

Educational stage rules, academic calculation policy management, coefficient and subject weight resolution, branch and track detection, and historical rule correction services (`Pencil2.Application.StageRules`).

## Subdirectories & Boundaries

- Packages: [Packages/README.md](./Packages/README.md) - Offline rule-package format, serialization, hashing, and publication lifecycle.

## Interface

- `[BranchDetection.cs:BranchDetection]` — `public static class BranchDetection` (`DetectBranch`, `InferQualifiantLevel`) and `[BranchDetection.cs:CollegialLevels]` (`Levels`, `MatchFromSection`).
- `[CalculationPolicy.cs:CalculationPolicy]` — `public sealed record CalculationPolicy` (`IsPassing`, `Mention`, `Comment`, `Legacy`) with reference date configurations (`CalculationReferenceDateSelection`, `CalculationReferenceDate`, `PersistedCalculationPolicy`, `PersistedPolicyRecord`).
- `[GradingContext.cs:GradingContext]` — `public sealed record GradingContext`, `[GradingContext.cs:GradingContextInput]`, and `[GradingContext.cs:GradingContextBuilder]` (`Build`).
- `[ReferenceDataService.cs:IReferenceDataService]` — Rule configuration service contract (`RuleEditResult`, `CoefficientRuleView`, `ExamCountRuleView`, `SubjectWeightRuleView`, `MissingRuleView`, `MissingRuleKinds`, `LookupLabelView`, `RuleChangeLogView`, `ReferenceDataCatalogs`, `ReferenceDataOption`, `ReferenceDataSubjectOption`, `IRuleEditAuthorizer`, `ReferenceDataTables`).
- `[RuleCorrection.cs:RuleCorrection]` — Historical stage rule audit and correction helper (`Operation = "rules.publish"`, `For`, `RuleCorrectionKind`, `RuleCorrectionAction`, `RuleCorrectionChange`, `RuleCorrectionRequest`, `IRuleCorrectionService`).
- `[RuleSetPayload.cs:RuleSetPayload]` (`HasActiveSet`) & `[RuleSetPayload.cs:IStageRuleSetStore]` (`GetActiveAsync`, `GetForCalculationAsync`).
- `[StageRuleEditing.cs:StageRuleEditing]` — Validates coefficient, exam-count, and weight edits (`MinCoefficient = 1`, `MaxCoefficient = 20`, `MinExamCount = 1`, `MaxExamCount = 12`, `WeightTotalBps = 10000`, `DefaultExamCounts`, `Validate`, `CoefficientEdit`, `ExamCountEdit`, `SubjectWeightEdit`, `RuleSaveRequest`).
- `[StageRuleResolver.cs:StageRuleResolver]` — Resolves effective rules against active rule sets (`ResolveCoefficient`, `ResolveExamCount`, `ResolveWeights`, `CoefficientResolution`, `ExamCountResolution`, `WeightsResolution`).

## Invariants

- `[StageRuleResolver.cs:StageRuleResolver.ResolveCoefficient]` — Searches 4 specificity steps (`(Level, Stream)`, `(Level, "*")`, `("*", Stream)`, `("*", "*")`) with `RuleSource.Custom` taking precedence over `RuleSource.Official`; fails closed (`RulesUnavailable` when `HasActiveSet` is false or `CycleCode` is null; `MissingRule` when no rule matches).
- `[StageRuleEditing.cs:StageRuleEditing.Validate]` — Requires active target rule set, non-whitespace `Reason`, known `CycleCode`, coefficients in `1..20`, exam counts in `1..12`, and non-negative `ExamWeightBps`/`ActivityWeightBps` summing to `10,000` basis points (100.00%).
- `[CalculationPolicy.cs:CalculationReferenceDate.Resolve]` — Rejects invalid or future school years; explicit dates must fall inside the target school year (`SchoolYearCalendar.FromDate`).
- `[RuleCorrection.cs:RuleCorrection.For]` — Zeroes `Change.Reason` before computing the SHA-256 `InputDigest` for `Operation = "rules.publish"` (`Capability.RuleEdit`, `CorrectionTarget("RuleSet", ExpectedRuleSetId)`).

## Side Effects

- `[ReferenceDataService.cs:IReferenceDataService]`, `[RuleCorrection.cs:IRuleCorrectionService]` — Interface contracts for persisting rule edits, label overrides, and historical corrections (direct classes in `StageRules/` perform pure in-memory validation and resolution; see `./Packages/README.md` for `IRulePackageService`).

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
