# LookupResolve

## Overview

Lookup resolution engine, catalog caching, fuzzy suggestion worklist, alias migration, and unresolved reference persistence for foreign keys and dimensions during database import (`Pencil2.Infrastructure.Importer.LookupResolve`).

## Interface

- `[LookupResolvePolicy.cs:LookupColumnPolicy]` — `public enum LookupColumnPolicy` (`Map`, `Quarantine`, `Reject`).
- `[LookupResolvePolicy.cs:SectionAliasSeed]` — `public sealed record SectionAliasSeed(string CycleCode, string RawAlias, string SectionCode)`.
- `[LookupResolvePolicy.cs:LookupResolvePolicy]` — `public sealed record LookupResolvePolicy` (`Default`, `ColumnPolicies`, `SubjectAliasCycles`, `LevelAliasCollisions`, `SubjectAliasCollisions`, `SectionAliasCollisions`, `SectionLevelMap`, `NameAliasHomes`, `SectionAliasSeeds`, `TeacherAliasRollover`, `ReviewedDrops`, `CollisionKey`, `EffectivePolicy`, `IsReviewedDrop`).
- `[LookupCatalog.cs:LookupCatalog]` — `public sealed class LookupCatalog` (`AddGlobalCode`, `AddScopedCode`, `AddLabel`, `AddAlias`, `RegisterCycle`, `GetCandidates`, `ResolveAlias`, `ResolveLabel`).
- `[LookupValueResolver.cs:LookupRules]` — `public static class LookupRules` (`Exact`, `Alias`, `NormalizedPrefix`, `EmptyToNull`, `Ambiguous`, `FuzzySuggestion`, `Unmatched`, `NullCycleInferred`, `NullCycleReview`, `ReviewedDrop`, `NormalizedCrossCycle`, `NormalizedNoScope`).
- `[LookupValueResolver.cs:LookupResolution]` — `public sealed record LookupResolution(string? ResolvedCode, string Rule, string? SuggestedCanonical, double? Score, bool Quarantine, bool Reject, string? Note)`.
- `[LookupValueResolver.cs:LookupValueResolver]` — `public sealed class LookupValueResolver` (`Resolve(string, BoundColumn, object?, IDictionary<string, object?>, string)`).
- `[LookupResolveTables.cs:LookupKinds]` — `public static class LookupKinds` (`Section`, `Level`, `Subject`, `Cycle`, `Stream`, `Teacher`).
- `[LookupResolveTables.cs:BoundColumn]` — `public sealed record BoundColumn(string Column, string Lookup, bool FactCritical)`.
- `[LookupResolveTables.cs:LookupResolveTables]` — `public static class LookupResolveTables` (`LookupPhaseTables`, `BoundColumns`, `IsLookupPhase`).
- `[LookupImportProvenance.cs:LookupProvenance]` / `[LookupImportProvenance.cs:LookupImportProvenance]` — Quarantine reason constants and helpers (`ToReject`, `IsLookupBoundColumn`, `QuarantineRow`, `FindQuarantineColumn`).
- `[LookupResolveStage.cs:ILookupResolveStage]` / `[LookupResolveStage.cs:LookupRowOutcome]` / `[LookupResolveStage.cs:LookupResolveStage]` — `public sealed class LookupResolveStage : ILookupResolveStage` (`MaxMappingEntries = 200_000`, `MaxUnresolvedRows = 200_000`, `OnLookupsLoadedAsync`, `OnTableCopiedAsync`, `ResolveRow`, `FlushUnresolvedAsync`, `CompleteAsync`, `MappingEntries`, `ReviewedList`, `SectionBackfillRecoveredRowKeys`, `UnresolvedBuffered`, `QuarantinedRows`, `IsCatalogLoaded`, `BufferedUnresolved`, `AliasMigration`, `SectionBackfill`, `UseCatalog`).
- `[MappingReport.cs:MappingReportEntry]` / `[MappingReport.cs:MappingReportWriter]` — `MappingReportWriter` (`JsonFileName`, `MarkdownFileName`, `WriteAsync`).
- `[UnresolvedReferenceStore.cs:UnresolvedReferenceRow]` / `[UnresolvedReferenceStore.cs:IUnresolvedReferenceSink]` / `[UnresolvedReferenceStore.cs:EfUnresolvedReferenceStore]` / `[UnresolvedReferenceStore.cs:InMemoryUnresolvedReferenceStore]` — Unresolved reference persistence (`UpsertAsync`, `UpsertBatchAsync`, `WithdrawForOwnerAsync`, `WithdrawForOwnersAsync`, `CountAsync`, `ListAsync`, `GetAsync`, `MarkReviewedAsync`).
- `[UnresolvedWorklistService.cs:UnresolvedWorklistItem]` / `[UnresolvedWorklistService.cs:IUnresolvedEntityWriter]` / `[UnresolvedWorklistService.cs:UnresolvedWorklistService]` — `public sealed class UnresolvedWorklistService` (`PendingCountAsync`, `CountByStatusAsync`, `PendingAsync`, `AcceptSuggestionAsync`, `RejectAsync`, `WithdrawForOwnerAsync`, `ReResolveAsync`).
- `[EfUnresolvedEntityWriter.cs:EfUnresolvedEntityWriter]` — `public sealed class EfUnresolvedEntityWriter : IUnresolvedEntityWriter` (`ApplyAsync`).
- `[AliasMigration.cs:IAliasWriter]` / `[AliasMigration.cs:ImportTargetAliasWriter]` / `[AliasMigration.cs:EfAliasWriter]` / `[AliasMigration.cs:AliasMigrationService]` / `[AliasMigration.cs:SubjectUsageAnalyzer]` — Legacy alias migration (`MigrateAsync`, `MigrateTableAsync`, `MigrateGlobalsAsync`, `MigrateSectionAliasesAsync`, `MigrateRetirementAsync`, `SubjectUsageAnalyzer.AnalyzeAsync`).
- `[SectionLevelBackfill.cs:ISectionLevelWriter]` / `[SectionLevelBackfill.cs:TargetSectionsLevelWriter]` / `[SectionLevelBackfill.cs:SqliteSectionLevelWriter]` / `[SectionLevelBackfill.cs:SectionLevelBackfillService]` — `SectionLevelBackfillService` (`PlanAsync`) and writers (`ApplyAsync`).
- `[SqliteLookupCatalogLoader.cs:LookupCatalogLoadResult]` / `[SqliteLookupCatalogLoader.cs:SqliteLookupCatalogLoader]` — `public static class SqliteLookupCatalogLoader` (`LoadAsync`).

## Invariants

- `[LookupResolvePolicy.cs:LookupResolvePolicy.EffectivePolicy]` — Maps unconfigured bound columns to `LookupColumnPolicy.Quarantine` when `FactCritical == true`, else `LookupColumnPolicy.Map`.
- `[LookupValueResolver.cs:LookupValueResolver.Resolve]` — Enforces strict resolution order (exact → alias → normalized); rejects ambiguous matches by counting candidates; fuzzy matches never auto-apply (yielding suggestion-only unresolved rows).
- `[LookupResolveStage.cs:LookupResolveStage.MaxUnresolvedRows]` / `[LookupResolveStage.cs:LookupResolveStage.MaxMappingEntries]` — Caps in-memory `UnresolvedBuffered` at `MaxUnresolvedRows = 200,000` (throwing `InvalidOperationException` on overflow) and collected mapping entries at `MaxMappingEntries = 200,000`.
- `[EfUnresolvedEntityWriter.cs:EfUnresolvedEntityWriter.ApplyAsync]` — Validates target table and column against `LookupResolveTables.BoundColumns` whitelist, refusing arbitrary updates; respects global soft-delete filter when loading tracked entities and only populates empty/null target properties.
- `[UnresolvedReferenceStore.cs:EfUnresolvedReferenceStore.UpsertCoreAsync]` — Enforces status-preservation: pending rows refresh evidence columns; accepted, rejected, or withdrawn rows are immutable.

## Side Effects

- `[EfUnresolvedEntityWriter.cs:EfUnresolvedEntityWriter.ApplyAsync]` — Mutates entity columns in SQLite database via EF Core `SaveChangesAsync` or raw SQL update.
- `[UnresolvedReferenceStore.cs:EfUnresolvedReferenceStore]` — Writes, updates, and withdraws unresolved reference records in SQLite database (`unresolved_reference`).
- `[LookupResolveStage.cs:LookupResolveStage.FlushUnresolvedAsync]` / `[LookupResolveStage.cs:LookupResolveStage.CompleteAsync]` — Batches unresolved reference writes into target database transaction or sink in chunks of 500 and emits mapping reports.
- `[MappingReport.cs:MappingReportWriter.WriteAsync]` — Creates target directory and writes `mapping-report.json` and `mapping-report.md` artifacts to the filesystem.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj`
