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
- `[FetSectionMappingEntityConfiguration.cs:FetSectionMappingEntityConfiguration]` — `public sealed class FetSectionMappingEntityConfiguration : IEntityTypeConfiguration<FetSectionMapping>`.
- `[RuleChangeLogEntityConfiguration.cs:RuleChangeLogEntityConfiguration]` — `public sealed class RuleChangeLogEntityConfiguration : IEntityTypeConfiguration<RuleChangeLog>`.
- `[LookupSeedData.cs:LookupSeedData]` — `public static class LookupSeedData` exposing seed models and collections for official cycles, levels, subjects, and streams.
- `[LookupSeeder.cs:LookupSeedResult]` — `public sealed record LookupSeedResult(int Inserted, int Updated, int Skipped)`.
- `[LookupSeeder.cs:LookupSeeder]` — `public static class LookupSeeder` exposing `SeedAsync(Pencil2DbContext db, CancellationToken ct = default)`.
- `[ReferenceDataLoader.cs:ReferenceDataLoader]` — `public static class ReferenceDataLoader` exposing reference data loading routines.

## Invariants

- `[LookupSeeder.cs:LookupSeeder.SeedAsync]` — Enforces catalog seeding invariants: inserts missing official records; updates existing rows only when incoming `seed_version` strictly exceeds stored `seed_version`; never overrides `is_active` on existing rows; ignores soft-deleted rows without auto-resurrection; preserves user custom rows.
- `[LookupEntityConfigurations.cs:SectionEntityConfiguration]` — Enforces check constraints preventing wildcard `'*'` values in non-rule referrer columns (`level_code`, `stream_code`) and configures alternate natural key `(section_code, cycle_code, school_year)`.
- `[LookupEntityConfigurations.cs:LevelAliasEntityConfiguration]` / `[LookupEntityConfigurations.cs:SubjectAliasEntityConfiguration]` — Configures unique partial indexes on `(cycle_code, normalized_alias) WHERE deleted_at IS NULL`.

## Side Effects

- `[LookupSeeder.cs:LookupSeeder.SeedAsync]` — Inserts and updates official lookup catalog entities in the database via `db.SaveChangesAsync`.
- `[ReferenceDataLoader.cs:ReferenceDataLoader]` — Reads reference CSV files from disk or assembly resources.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj`
