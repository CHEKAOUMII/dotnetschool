# Lookups

## Overview

Entity Framework Core mapping configurations, seed data catalogs, startup seeder, and CSV reference data loaders for academic cycles, levels, subjects, streams, sections, and aliases (`Pencil2.Infrastructure.Data.Lookups`).

## Interface

- `[LookupEntityConfigurations.cs:CycleEntityConfiguration]` — `public sealed class CycleEntityConfiguration : IEntityTypeConfiguration<Cycle>`.
- `[LookupEntityConfigurations.cs:EducationLevelEntityConfiguration]` — `public sealed class EducationLevelEntityConfiguration : IEntityTypeConfiguration<EducationLevel>`.
- `[LookupEntityConfigurations.cs:EducationSubjectEntityConfiguration]` — `public sealed class EducationSubjectEntityConfiguration : IEntityTypeConfiguration<EducationSubject>`.
- `[LookupEntityConfigurations.cs:StreamMasterEntityConfiguration]` — `public sealed class StreamMasterEntityConfiguration : IEntityTypeConfiguration<StreamMaster>`.
- `[LookupEntityConfigurations.cs:SectionEntityConfiguration]` — `public sealed class SectionEntityConfiguration : IEntityTypeConfiguration<Section>`.
- `[LookupEntityConfigurations.cs:LevelAliasEntityConfiguration]` — `public sealed class LevelAliasEntityConfiguration : IEntityTypeConfiguration<LevelAlias>`.
- `[LookupEntityConfigurations.cs:SubjectAliasEntityConfiguration]` — `public sealed class SubjectAliasEntityConfiguration : IEntityTypeConfiguration<SubjectAlias>`.
- `[LookupEntityConfigurations.cs:TeacherAliasEntityConfiguration]` — `public sealed class TeacherAliasEntityConfiguration : IEntityTypeConfiguration<TeacherAlias>`.
- `[LookupEntityConfigurations.cs:SectionAliasEntityConfiguration]` — `public sealed class SectionAliasEntityConfiguration : IEntityTypeConfiguration<SectionAlias>`.
- `[LookupEntityConfigurations.cs:CycleProfileEntityConfiguration]` — `public sealed class CycleProfileEntityConfiguration : IEntityTypeConfiguration<CycleProfile>`.
- `[LookupEntityConfigurations.cs:CycleProfileAssignmentEntityConfiguration]` — `public sealed class CycleProfileAssignmentEntityConfiguration : IEntityTypeConfiguration<CycleProfileAssignment>`.
- `[LookupEntityConfigurations.cs:RuleSetEntityConfiguration]` — `public sealed class RuleSetEntityConfiguration : IEntityTypeConfiguration<RuleSet>`.
- `[LookupEntityConfigurations.cs:CoefficientRuleEntityConfiguration]` — `public sealed class CoefficientRuleEntityConfiguration : IEntityTypeConfiguration<CoefficientRule>`.
- `[LookupEntityConfigurations.cs:ExamCountRuleEntityConfiguration]` — `public sealed class ExamCountRuleEntityConfiguration : IEntityTypeConfiguration<ExamCountRule>`.
- `[LookupEntityConfigurations.cs:SubjectWeightRuleEntityConfiguration]` — `public sealed class SubjectWeightRuleEntityConfiguration : IEntityTypeConfiguration<SubjectWeightRule>`.
- `[FetSectionMappingEntityConfiguration.cs:FetSectionMappingEntityConfiguration]` — `public sealed class FetSectionMappingEntityConfiguration : IEntityTypeConfiguration<FetSectionMapping>`.
- `[RuleChangeLogEntityConfiguration.cs:RuleChangeLogEntityConfiguration]` — `public sealed class RuleChangeLogEntityConfiguration : IEntityTypeConfiguration<RuleChangeLog>`.
- `[LookupSeedData.cs:LookupSeedData]` — `public static class LookupSeedData` exposing `SeedVersion`, `WildcardCode`, seed records (`CycleSeed`, `LevelSeed`, `SubjectSeed`, `StreamSeed`), and static collections (`Cycles`, `Levels`, `Subjects`, `Streams`).
- `[LookupSeeder.cs:LookupSeedResult]` — `public sealed record LookupSeedResult(int Inserted, int Updated, int Skipped)`.
- `[LookupSeeder.cs:LookupSeeder]` — `public static class LookupSeeder` exposing `SeedAsync(Pencil2DbContext db, CancellationToken ct = default)`.
- `[ReferenceDataLoader.cs:ReferenceDataSnapshot]` / `[ReferenceDataLoader.cs:ReferenceDataException]` — Seed row records (`LevelSeedRow`, `StreamSeedRow`, `CoefficientSeed`, `SubjectWeightSeed`, `ExamCountSeed`), `ReferenceDataSnapshot`, and `ReferenceDataException`.
- `[ReferenceDataLoader.cs:ReferenceDataLoader]` — `public static class ReferenceDataLoader` exposing `SeedVersion`, `Load()`, and `Parse(IEnumerable<(string Name, string Text)>)`.

## Invariants

- `[LookupSeeder.cs:LookupSeeder.SeedAsync]` — Enforces catalog seeding invariants: inserts missing official records; updates existing rows only when incoming `seed_version` strictly exceeds stored `seed_version` (unless `source` is `null`); never overrides `is_active` or custom rows (`RuleSource.Custom`); ignores soft-deleted rows without auto-resurrection.
- `[LookupEntityConfigurations.cs:SectionEntityConfiguration]` — Enforces check constraints preventing wildcard `'*'` values in non-rule referrer columns (`level_code`, `stream_code`) and configures alternate natural key `(section_code, cycle_code, school_year)`.
- `[LookupEntityConfigurations.cs:LevelAliasEntityConfiguration]` / `[LookupEntityConfigurations.cs:SubjectAliasEntityConfiguration]` / `[LookupEntityConfigurations.cs:SectionAliasEntityConfiguration]` — Configures unique partial indexes on `(cycle_code, normalized_alias) WHERE deleted_at IS NULL`.
- `[LookupEntityConfigurations.cs:CoefficientRuleEntityConfiguration]` / `[LookupEntityConfigurations.cs:ExamCountRuleEntityConfiguration]` / `[LookupEntityConfigurations.cs:SubjectWeightRuleEntityConfiguration]` — Enforce range and sum check constraints (`coefficient BETWEEN 1 AND 20`, `exam_count BETWEEN 1 AND 12`, `exam_weight_bps + activity_weight_bps = 10000`) and partial unique indexes `WHERE deleted_at IS NULL`.
- `[ReferenceDataLoader.cs:ReferenceDataLoader.Parse]` — Requires all five CSV files (`levels.csv`, `streams.csv`, `coefficients.csv`, `weights.csv`, `exam-counts.csv`) with exact headers, consistent wildcard flags (`code == "*"`), valid cycle/level/stream/subject references, and duplicate-free keys, throwing `ReferenceDataException` on invalid rows.

## Side Effects

- `[LookupSeeder.cs:LookupSeeder.SeedAsync]` — Inserts and updates official lookup catalog entities in the database via `db.SaveChangesAsync`.
- `[ReferenceDataLoader.cs:ReferenceDataLoader.Load]` — Lazily reads embedded `reference-data/*.csv` assembly manifest resources via `GetManifestResourceStream` and caches the parsed `ReferenceDataSnapshot` in `ReferenceDataLoader.Cached`.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj`
