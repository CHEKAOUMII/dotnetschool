# StageRules

## Overview

Entity Framework Core stage rule set stores, reference data services, rule package services, revision publishers, rule provisioners, and published revision immutability guards (`Pencil2.Infrastructure.Data.StageRules`).

## Interface

- `[EfReferenceDataService.cs:EfReferenceDataService]` — `public sealed partial class EfReferenceDataService : IReferenceDataService, IRuleCorrectionService`.
- `[EfRulePackageService.cs:EfRulePackageService]` — `public sealed partial class EfRulePackageService : IRulePackageService, IRulePackageCorrectionService`.
- `[EfStageRuleSetStore.cs:EfStageRuleSetStore]` — `public sealed class EfStageRuleSetStore : IStageRuleSetStore` (`GetActiveAsync`, `GetForCalculationAsync`, `GetActiveForCalculationAsync`, `GetActivePayloadAsync`).
- `[PublishedRuleRowGuard.cs:PublishedRuleRowGuard]` — `internal static class PublishedRuleRowGuard` exposing `ThrowIfBlocked(Pencil2DbContext db)`.
- `[RuleCorrectionPlan.cs:RuleCorrectionPlan]` — `public sealed class RuleCorrectionPlan : ICorrectionPlan`.
- `[RuleCyclePolicy.cs:RuleCyclePolicy]` — `public sealed class RuleCyclePolicy : AuditableEntity, IAudited` (`RuleSetId`, `CycleCode`, `AnnualPolicy`, `SemesterPolicy`, `DecisionMode`, `SuccessRule`).
- `[RulePackageCorrectionPlan.cs:RulePackageCorrectionPlan]` — `public sealed class RulePackageCorrectionPlan : ICorrectionPlan`.
- `[RulePolicyWriteGuard.cs:RulePolicyWriteGuard]` — `internal static class RulePolicyWriteGuard` exposing `ThrowIfBlocked(Pencil2DbContext db, Func<ISchoolYearCalendarSnapshot?>? snapshotAccessor, TimeProvider clock)`.
- `[RuleProvisioner.cs:RuleProvisionResult]` — `public sealed record RuleProvisionResult(int RuleSetId, int Inserted, int Updated, int Deleted, bool CreatedSet, int SeedVersion)`.
- `[RuleProvisioner.cs:RuleProvisionMode]` — `public enum RuleProvisionMode { CreateOrSync, CreateOnly }`.
- `[RuleProvisioner.cs:RuleProvisionSkips]` — `public static class RuleProvisionSkips` (`Unmanaged`, `CreateOnly`).
- `[RuleProvisioner.cs:RuleProvisioner]` — `public static class RuleProvisioner` exposing `EnsureYearAsync`, `EnsureSessionYearAsync`, and `SyncActiveSetAsync`.
- `[RuleRevisionPublisher.cs:RuleRevisionPublisher]` — `public static class RuleRevisionPublisher` exposing `PublishSuccessorAsync`.

## Invariants

- `[PublishedRuleRowGuard.cs:PublishedRuleRowGuard.ThrowIfBlocked]` — Prohibits returning published or closed rule revisions to draft status (`status IN ('active', 'closed')`); prevents direct modifications or deletions to published rule rows, throwing `InvalidOperationException` and requiring a successor revision.
- `[RulePolicyWriteGuard.cs:RulePolicyWriteGuard.ThrowIfBlocked]` — Requires modified rule cycle policies to target the current open school year, or validates against an active confirmed correction plan (`RuleCorrectionPlan` or `RulePackageCorrectionPlan`), throwing `BusinessRuleException` on closed historical years.
- `[RuleProvisioner.cs:RuleProvisioner.EnsureYearAsync]` — Refuses to sync unmanaged sets without a seed version; in `CreateOnly` mode, only provisions missing sets and leaves historical configurations untouched.

## Side Effects

- `[EfReferenceDataService.cs:EfReferenceDataService]` / `[EfRulePackageService.cs:EfRulePackageService]` — Writes cloned successor rule revisions and inserts audit logs in SQLite database.
- `[RuleProvisioner.cs:RuleProvisioner.EnsureYearAsync]` — Seeds and synchronizes rule sets, coefficients, exam counts, weights, and cycle policies in the database.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj`
