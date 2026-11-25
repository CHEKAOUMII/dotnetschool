# StageRules

## Overview

Entity Framework Core stage rule set stores, reference data services, rule package services, revision publishers, rule provisioners, and published revision immutability guards (`Pencil2.Infrastructure.Data.StageRules`).

## Interface

- `[EfReferenceDataService.cs:EfReferenceDataService]` — `public sealed partial class EfReferenceDataService : IReferenceDataService` (`GetCatalogsAsync`, `GetCoefficientsAsync`, `GetExamCountsAsync`, `GetWeightsAsync`, `GetMissingRulesAsync`, `GetLabelsAsync`, `GetChangeLogAsync`, `UpsertCustomCoefficientAsync`, `UpsertCustomExamCountAsync`, `UpsertCustomWeightAsync`, `ResetCoefficientToOfficialAsync`, `ResetExamCountToOfficialAsync`, `ResetWeightToOfficialAsync`, `UpdateLabelAsync`, `ResetLabelAsync`) and `[EfReferenceDataService.Correction.cs:EfReferenceDataService.CorrectAsync]`.
- `[EfRulePackageService.cs:EfRulePackageService]` — `public sealed partial class EfRulePackageService : IRulePackageService` (`PreviewAsync`, `PublishAsync`, `PublishHistoricalAsync`, `Cancel`, `ListRevisionsAsync`, `ExportAsync`).
- `[EfStageRuleSetStore.cs:EfStageRuleSetStore]` — `public sealed class EfStageRuleSetStore : IStageRuleSetStore` (`GetActiveAsync`, `GetForCalculationAsync`).
- `[PublishedRuleRowGuard.cs:PublishedRuleRowGuard]` — `internal static class PublishedRuleRowGuard` exposing `ThrowIfBlocked(Pencil2DbContext db)`.
- `[RuleCorrectionPlan.cs:RuleCorrectionPlan]` — `internal sealed class RuleCorrectionPlan` managing `AsyncLocal` scope and post-save verification for historical `RuleSet` corrections.
- `[RuleCyclePolicy.cs:RuleCyclePolicy]` — `public sealed class RuleCyclePolicy : AuditableEntity` (`RuleSetId`, `CycleCode`, `Algorithm`, `EffectiveFrom`, `EffectiveTo`, `SourceKind`, `MemoRef`, `SourceNote`, `GradingJson`) and `internal sealed class RuleCyclePolicyConfiguration : IEntityTypeConfiguration<RuleCyclePolicy>`.
- `[RulePackageCorrectionPlan.cs:RulePackageCorrectionPlan]` — `internal sealed class RulePackageCorrectionPlan` managing `AsyncLocal` scope and strict multiset verification for historical rule-package publications.
- `[RulePolicyWriteGuard.cs:RulePolicyWriteGuard]` — `internal static class RulePolicyWriteGuard` exposing `ThrowIfBlocked(Pencil2DbContext db, Func<ISchoolYearCalendarSnapshot?>? snapshotAccessor, TimeProvider clock)`.
- `[RuleProvisioner.cs:RuleProvisionResult]` — `public sealed record RuleProvisionResult(int RuleSetId, int Inserted, int Updated, int Deleted, bool CreatedSet, int SeedVersion)` with `SkipReason`.
- `[RuleProvisioner.cs:RuleProvisionMode]` — `public enum RuleProvisionMode { CreateOrSync, CreateOnly }`.
- `[RuleProvisioner.cs:RuleProvisionSkips]` — `public static class RuleProvisionSkips` (`Unmanaged`, `CreateOnly`).
- `[RuleProvisioner.cs:RuleProvisioner]` — `public static class RuleProvisioner` exposing `EnsureYearAsync` overloads.
- `[RuleRevisionPublisher.cs:RuleRevisionPublisher]` — `internal static class RuleRevisionPublisher` exposing `InTransactionAsync`, `CreateDraftAsync`, `CloneDraftAsync`, and `PublishAsync`.

## Invariants

- `[PublishedRuleRowGuard.cs:PublishedRuleRowGuard.ThrowIfBlocked]` — Prohibits returning published or closed rule revisions to draft status (`status IN ('active', 'closed')`); prevents direct additions, modifications, or deletions on published `CoefficientRule`, `ExamCountRule`, `SubjectWeightRule`, or `RuleCyclePolicy` rows, throwing `InvalidOperationException`.
- `[RulePolicyWriteGuard.cs:RulePolicyWriteGuard.RequireYear]` — Requires modified `RuleCyclePolicy` rows to target the current open school year, or validates against an active confirmed correction plan (`RuleCorrectionPlan` or `RulePackageCorrectionPlan`), throwing `BusinessRuleException` on closed historical years.
- `[RuleProvisioner.cs:RuleProvisioner.ProvisionAsync]` — Refuses to sync unmanaged sets without a `SeedVersion` or sets whose `SeedVersion >= snapshot.SeedVersion`; in `RuleProvisionMode.CreateOnly`, provisions missing sets only and leaves existing sets untouched.
- `[EfRulePackageService.cs:EfRulePackageService.PreviewAsync]` / `[EfRulePackageService.cs:EfRulePackageService.PublishAsync]` — Rejects packages with non-null `AbsenceRisk`, caps pending in-memory `_reviews` at 128, and verifies `RuleSetId`, `Revision`, `CatalogHash`, and `ContentHash` before publishing.
- `[EfStageRuleSetStore.cs:EfStageRuleSetStore.GetForCalculationAsync]` — Requires `SchoolYearCalendar.FromDate(referenceDate) == schoolYear.Trim()` and `EffectiveFrom <= referenceDate <= EffectiveTo` for persisted calculation policies.

## Side Effects

- `[EfReferenceDataService.cs:EfReferenceDataService]` / `[EfRulePackageService.cs:EfRulePackageService]` — Clones draft rule sets, writes custom/package rule rows and `RuleChangeLogs` or `AuditLogEntry` records, and publishes successor revisions in SQLite via `RuleRevisionPublisher`.
- `[EfRulePackageService.cs:EfRulePackageService.PreviewAsync]` / `[EfRulePackageService.cs:EfRulePackageService.Cancel]` — Mutates the in-memory `_reviews` `ConcurrentDictionary`.
- `[RuleProvisioner.cs:RuleProvisioner.EnsureYearAsync]` — Seeds, updates, and soft-deletes official `CoefficientRule`, `ExamCountRule`, and `SubjectWeightRule` rows and inserts `RuleChangeLogs` in the database within a transaction.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj`
