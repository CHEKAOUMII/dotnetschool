# StageRules

## Overview

Educational stage rules, academic calculation policy management, coefficient and subject weight resolution, branch and track detection, and historical rule correction services (`Pencil2.Application.StageRules`).

## Subdirectories & Boundaries

- Packages: [Packages/README.md](./Packages/README.md) - Offline rule-package format, serialization, hashing, and publication lifecycle.

## Interface

- `[BranchDetection.cs:BranchDetection]` — `public static class BranchDetection` and `[BranchDetection.cs:CollegialLevels]` detecting track branches.
- `[CalculationPolicy.cs:CalculationPolicy]` — `public sealed record CalculationPolicy` with reference date configurations (`CalculationReferenceDateSelection`, `CalculationReferenceDate`, `PersistedCalculationPolicy`, `PersistedPolicyRecord`).
- `[GradingContext.cs:GradingContext]` — `public sealed record GradingContext` and `[GradingContext.cs:GradingContextBuilder]`.
- `[ReferenceDataService.cs:IReferenceDataService]` — Rule configuration service (`RuleEditResult`, `CoefficientRuleView`, `ExamCountRuleView`, `SubjectWeightRuleView`, `MissingRuleView`, `MissingRuleKinds`, `LookupLabelView`, `RuleChangeLogView`, `ReferenceDataCatalogs`, `ReferenceDataOption`, `ReferenceDataSubjectOption`, `IRuleEditAuthorizer`, `ReferenceDataTables`).
- `[RuleCorrection.cs:RuleCorrection]` — Historical stage rule audit and correction service (`RuleCorrectionKind`, `RuleCorrectionAction`, `RuleCorrectionChange`, `RuleCorrectionRequest`, `IRuleCorrectionService`).
- `[RuleSetPayload.cs:RuleSetPayload]` & `[RuleSetPayload.cs:IStageRuleSetStore]`.
- `[StageRuleEditing.cs:StageRuleEditing]` — Validates coefficient and weight edits (`CoefficientEdit`, `ExamCountEdit`, `SubjectWeightEdit`, `RuleSaveRequest`).
- `[StageRuleResolver.cs:StageRuleResolver]` — Resolves effective rules against active rule sets (`CoefficientResolution`, `ExamCountResolution`, `WeightsResolution`).

## Invariants

- `[StageRuleResolver.cs:StageRuleResolver.ResolveCoefficient]` — Resolves rules by specificity (exact level and stream, level wildcard, cycle fallback); fails closed when no rule covers the context.
- `[StageRuleEditing.cs:StageRuleEditing.Validate]` — Coefficients must be positive integers; exam and continuous assessment activity weights must sum to exactly 10,000 basis points (100.00%).
- `[RuleCorrection.cs:RuleCorrection]` — Verifies active `ConfirmedCorrection` session and valid reason before permitting edits to historical rule sets.

## Side Effects

- `[ReferenceDataService.cs:IReferenceDataService]`, `[RuleCorrection.cs:IRuleCorrectionService]` — Inserts and updates rule records, coefficients, and audit logs in `IStageRuleSetStore`.
- `[StageRuleResolver.cs:StageRuleResolver]`, `[BranchDetection.cs:BranchDetection]` — None (pure resolution algorithms).

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
