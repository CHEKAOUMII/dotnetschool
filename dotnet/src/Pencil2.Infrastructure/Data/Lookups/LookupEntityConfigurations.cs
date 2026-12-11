// Step 2a: lookup entity mappings, read-model first. Keys, §4 UNIQUE scopes, legacy
// CHECKs, and the '*' sentinel-hygiene CHECKs on non-rule referrers live here.
// Relationships (FKs) land in step 3 via separate configuration files; natural keys
// on surrogate-PK tables are alternate keys so step-3 FKs can target them.

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using LookupCycleProfile = Pencil2.Domain.Lookups.CycleProfile;
using LookupCycleProfileAssignment = Pencil2.Domain.Lookups.CycleProfileAssignment;

// NOTE: these plumbing configs are the base table mappings. The Step 3 FK
// configs (LookupChildEntityConfigurations.cs) compose with them additively
// (FKs, NOT NULL enforcement, alias scopes); section_aliases has no FK by design.
namespace Pencil2.Infrastructure.Data.Lookups;

public sealed class CycleEntityConfiguration : IEntityTypeConfiguration<Cycle>
{
    public void Configure(EntityTypeBuilder<Cycle> builder)
    {
        builder.ToTable("cycles", t =>
        {
            t.HasCheckConstraint("CK_cycles_is_active", "is_active IN (0, 1)");
            t.HasCheckConstraint("CK_cycles_source", "source IS NULL OR source IN ('official','custom')");
        });
        builder.HasKey(e => e.Code);
        builder.Property(e => e.Code).HasColumnName("code").IsRequired();
        builder.Property(e => e.LabelAr).HasColumnName("label_ar").IsRequired();
        builder.Property(e => e.LabelFr).HasColumnName("label_fr");
        builder.Property(e => e.SortOrder).HasColumnName("sort_order");
        builder.Property(e => e.IsActive).HasColumnName("is_active");
        builder.Property(e => e.Source).HasColumnName("source").HasConversion(
            v => v == null ? null : v == RuleSource.Custom ? "custom" : "official",
            v => v == null ? (RuleSource?)null : RuleSourceExtensions.Parse(v));
        builder.Property(e => e.SeedVersion).HasColumnName("seed_version");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");
        builder.HasIndex(e => new { e.IsActive, e.SortOrder });
    }
}

public sealed class EducationLevelEntityConfiguration : IEntityTypeConfiguration<EducationLevel>
{
    public void Configure(EntityTypeBuilder<EducationLevel> builder)
    {
        builder.ToTable("education_levels", t =>
        {
            t.HasCheckConstraint("CK_education_levels_is_active", "is_active IN (0, 1)");
            t.HasCheckConstraint("CK_education_levels_source", "source IS NULL OR source IN ('official','custom')");
        });
        builder.HasKey(e => new { e.LevelCode, e.CycleCode });
        builder.Property(e => e.LevelCode).HasColumnName("level_code").IsRequired();
        builder.Property(e => e.CycleCode).HasColumnName("cycle_code").IsRequired();
        builder.Property(e => e.LabelAr).HasColumnName("label_ar").IsRequired();
        builder.Property(e => e.LabelFr).HasColumnName("label_fr");
        builder.Property(e => e.SortOrder).HasColumnName("sort_order");
        builder.Property(e => e.IsActive).HasColumnName("is_active");
        builder.Property(e => e.IsWildcard).HasColumnName("is_wildcard");
        builder.Property(e => e.Source).HasColumnName("source").HasConversion(
            v => v == null ? null : v == RuleSource.Custom ? "custom" : "official",
            v => v == null ? (RuleSource?)null : RuleSourceExtensions.Parse(v));
        builder.Property(e => e.SeedVersion).HasColumnName("seed_version");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");
        builder.HasIndex(e => new { e.CycleCode, e.IsActive, e.SortOrder });
    }
}

public sealed class EducationSubjectEntityConfiguration : IEntityTypeConfiguration<EducationSubject>
{
    public void Configure(EntityTypeBuilder<EducationSubject> builder)
    {
        builder.ToTable("education_subjects", t =>
        {
            t.HasCheckConstraint("CK_education_subjects_is_active", "is_active IN (0, 1)");
            t.HasCheckConstraint("CK_education_subjects_source", "source IS NULL OR source IN ('official','custom')");
        });
        builder.HasKey(e => e.SubjectCode);
        builder.Property(e => e.SubjectCode).HasColumnName("subject_code").IsRequired();
        builder.Property(e => e.LabelAr).HasColumnName("label_ar").IsRequired();
        builder.Property(e => e.LabelFr).HasColumnName("label_fr");
        builder.Property(e => e.SortOrder).HasColumnName("sort_order");
        builder.Property(e => e.IsActive).HasColumnName("is_active");
        builder.Property(e => e.Source).HasColumnName("source").HasConversion(
            v => v == null ? null : v == RuleSource.Custom ? "custom" : "official",
            v => v == null ? (RuleSource?)null : RuleSourceExtensions.Parse(v));
        builder.Property(e => e.SeedVersion).HasColumnName("seed_version");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");
    }
}

public sealed class StreamMasterEntityConfiguration : IEntityTypeConfiguration<StreamMaster>
{
    public void Configure(EntityTypeBuilder<StreamMaster> builder)
    {
        builder.ToTable("stream_master", t =>
        {
            t.HasCheckConstraint("CK_stream_master_is_active", "is_active IN (0, 1)");
            t.HasCheckConstraint("CK_stream_master_source", "source IS NULL OR source IN ('official','custom')");
        });
        builder.HasKey(e => new { e.CycleCode, e.StreamCode });
        builder.Property(e => e.CycleCode).HasColumnName("cycle_code").IsRequired();
        builder.Property(e => e.StreamCode).HasColumnName("stream_code").IsRequired();
        builder.Property(e => e.LabelAr).HasColumnName("label_ar").IsRequired();
        builder.Property(e => e.IsActive).HasColumnName("is_active");
        builder.Property(e => e.IsWildcard).HasColumnName("is_wildcard");
        builder.Property(e => e.Source).HasColumnName("source").HasConversion(
            v => v == null ? null : v == RuleSource.Custom ? "custom" : "official",
            v => v == null ? (RuleSource?)null : RuleSourceExtensions.Parse(v));
        builder.Property(e => e.SeedVersion).HasColumnName("seed_version");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");
    }
}

public sealed class SectionEntityConfiguration : IEntityTypeConfiguration<Section>
{
    public void Configure(EntityTypeBuilder<Section> builder)
    {
        builder.ToTable("sections", t =>
        {
            t.HasCheckConstraint("CK_sections_is_active", "is_active IN (0, 1)");
            t.HasCheckConstraint("CK_sections_level_no_wildcard", "level_code IS NULL OR level_code <> '*'");
            t.HasCheckConstraint("CK_sections_stream_no_wildcard", "stream_code IS NULL OR stream_code <> '*'");
        });
        builder.HasKey(e => e.Id);
        builder.HasAlternateKey(e => new { e.SectionCode, e.CycleCode, e.SchoolYear });
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.SectionCode).HasColumnName("section_code").IsRequired();
        builder.Property(e => e.RawName).HasColumnName("raw_name").IsRequired();
        builder.Property(e => e.NormalizedName).HasColumnName("normalized_name").IsRequired();
        builder.Property(e => e.CycleCode).HasColumnName("cycle_code").IsRequired();
        builder.Property(e => e.LevelCode).HasColumnName("level_code");
        builder.Property(e => e.StreamCode).HasColumnName("stream_code");
        builder.Property(e => e.SchoolYear).HasColumnName("school_year").IsRequired();
        builder.Property(e => e.IsActive).HasColumnName("is_active");
        builder.Property(e => e.NormalizerVersion).HasColumnName("normalizer_version");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");
        builder.HasIndex(e => new { e.SchoolYear, e.CycleCode });
        builder.HasIndex(e => new { e.CycleCode, e.LevelCode, e.SchoolYear });
    }
}

public sealed class LevelAliasEntityConfiguration : IEntityTypeConfiguration<LevelAlias>
{
    public void Configure(EntityTypeBuilder<LevelAlias> builder)
    {
        builder.ToTable("level_aliases", t =>
            t.HasCheckConstraint("CK_level_aliases_level_no_wildcard", "level_code <> '*'"));
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.CycleCode).HasColumnName("cycle_code").IsRequired();
        builder.Property(e => e.RawAlias).HasColumnName("raw_alias").IsRequired();
        builder.Property(e => e.NormalizedAlias).HasColumnName("normalized_alias").IsRequired();
        builder.Property(e => e.LevelCode).HasColumnName("level_code").IsRequired();
        builder.Property(e => e.Source).HasColumnName("source");
        builder.Property(e => e.NormalizerVersion).HasColumnName("normalizer_version");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");
        builder.HasIndex(e => new { e.CycleCode, e.NormalizedAlias }).IsUnique()
            .HasFilter("deleted_at IS NULL");
    }
}

public sealed class SubjectAliasEntityConfiguration : IEntityTypeConfiguration<SubjectAlias>
{
    public void Configure(EntityTypeBuilder<SubjectAlias> builder)
    {
        builder.ToTable("subject_aliases");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.CycleCode).HasColumnName("cycle_code");
        builder.Property(e => e.RawAlias).HasColumnName("raw_alias").IsRequired();
        builder.Property(e => e.NormalizedAlias).HasColumnName("normalized_alias").IsRequired();
        builder.Property(e => e.SubjectCode).HasColumnName("subject_code").IsRequired();
        builder.Property(e => e.Source).HasColumnName("source");
        builder.Property(e => e.NormalizerVersion).HasColumnName("normalizer_version");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");
        builder.HasIndex(e => new { e.CycleCode, e.NormalizedAlias }).IsUnique()
            .HasFilter("deleted_at IS NULL");
    }
}

public sealed class TeacherAliasEntityConfiguration : IEntityTypeConfiguration<TeacherAlias>
{
    public void Configure(EntityTypeBuilder<TeacherAlias> builder)
    {
        builder.ToTable("teacher_aliases");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.TeacherId).HasColumnName("teacher_id");
        builder.Property(e => e.AliasName).HasColumnName("alias_name").IsRequired();
        builder.Property(e => e.AliasNormalized).HasColumnName("alias_normalized").IsRequired();
        builder.Property(e => e.Source).HasColumnName("source");
        builder.Property(e => e.SchoolYear).HasColumnName("school_year").IsRequired();
        builder.Property(e => e.NormalizerVersion).HasColumnName("normalizer_version");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");
        builder.HasIndex(e => new { e.TeacherId, e.SchoolYear, e.AliasNormalized }).IsUnique()
            .HasFilter("deleted_at IS NULL");
        builder.HasIndex(e => new { e.SchoolYear, e.AliasNormalized });
        builder.HasIndex(e => new { e.TeacherId, e.SchoolYear });
    }
}

public sealed class SectionAliasEntityConfiguration : IEntityTypeConfiguration<SectionAlias>
{
    public void Configure(EntityTypeBuilder<SectionAlias> builder)
    {
        // No FK by design (§4): year-less lookup-time resolution.
        builder.ToTable("section_aliases");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.CycleCode).HasColumnName("cycle_code").IsRequired();
        builder.Property(e => e.RawAlias).HasColumnName("raw_alias");
        builder.Property(e => e.NormalizedAlias).HasColumnName("normalized_alias").IsRequired();
        builder.Property(e => e.SectionCode).HasColumnName("section_code").IsRequired();
        builder.Property(e => e.Source).HasColumnName("source");
        builder.Property(e => e.NormalizerVersion).HasColumnName("normalizer_version");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");
        builder.HasIndex(e => new { e.CycleCode, e.NormalizedAlias }).IsUnique()
            .HasFilter("deleted_at IS NULL");
    }
}

public sealed class CycleProfileEntityConfiguration : IEntityTypeConfiguration<LookupCycleProfile>
{
    public void Configure(EntityTypeBuilder<LookupCycleProfile> builder)
    {
        builder.ToTable("cycle_profiles", t =>
        {
            t.HasCheckConstraint("CK_cycle_profiles_uses_coefficients", "uses_coefficients IN (0, 1)");
            t.HasCheckConstraint("CK_cycle_profiles_assessment_model",
                "assessment_model IN ('exams','continuous','exams_activities')");
            t.HasCheckConstraint("CK_cycle_profiles_is_official", "is_official IN (0, 1)");
        });
        builder.HasKey(e => e.Id);
        builder.HasAlternateKey(e => new { e.CycleCode, e.ProfileVersion });
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.CycleCode).HasColumnName("cycle_code").IsRequired();
        builder.Property(e => e.ProfileVersion).HasColumnName("profile_version").IsRequired();
        builder.Property(e => e.UsesCoefficients).HasColumnName("uses_coefficients");
        builder.Property(e => e.AssessmentModel).HasColumnName("assessment_model").IsRequired();
        builder.Property(e => e.IsOfficial).HasColumnName("is_official");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");
    }
}

public sealed class CycleProfileAssignmentEntityConfiguration : IEntityTypeConfiguration<LookupCycleProfileAssignment>
{
    public void Configure(EntityTypeBuilder<LookupCycleProfileAssignment> builder)
    {
        builder.ToTable("cycle_profile_assignments");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.SchoolYear).HasColumnName("school_year").IsRequired();
        builder.Property(e => e.CycleCode).HasColumnName("cycle_code").IsRequired();
        builder.Property(e => e.ProfileVersion).HasColumnName("profile_version").IsRequired();
        builder.Property(e => e.RuleSetId).HasColumnName("rule_set_id");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");
        builder.HasIndex(e => new { e.SchoolYear, e.CycleCode }).IsUnique()
            .HasFilter("deleted_at IS NULL");
    }
}

public sealed class RuleSetEntityConfiguration : IEntityTypeConfiguration<RuleSet>
{
    public void Configure(EntityTypeBuilder<RuleSet> builder)
    {
        builder.ToTable("stage_rule_sets", t =>
            t.HasCheckConstraint("CK_stage_rule_sets_status", "status IN ('draft','active','closed')"));
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.SchoolYear).HasColumnName("school_year").IsRequired();
        builder.Property(e => e.Revision).HasColumnName("revision");
        builder.Property(e => e.Status).HasColumnName("status").IsRequired();
        builder.Property(e => e.CreatedBy).HasColumnName("created_by");
        builder.Property(e => e.Reason).HasColumnName("reason").IsRequired();
        builder.Property(e => e.SeedVersion).HasColumnName("seed_version");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");
        builder.HasIndex(e => new { e.SchoolYear, e.Revision }).IsUnique()
            .HasFilter("deleted_at IS NULL");
        builder.HasIndex(e => e.SchoolYear);
    }
}

public sealed class CoefficientRuleEntityConfiguration : IEntityTypeConfiguration<CoefficientRule>
{
    public void Configure(EntityTypeBuilder<CoefficientRule> builder)
    {
        builder.ToTable("subject_coefficients", t =>
        {
            t.HasCheckConstraint("CK_subject_coefficients_range", "coefficient BETWEEN 1 AND 20");
            t.HasCheckConstraint("CK_subject_coefficients_source", "source IN ('official','custom')");
        });
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.RuleSetId).HasColumnName("rule_set_id");
        builder.Property(e => e.CycleCode).HasColumnName("cycle_code").IsRequired();
        builder.Property(e => e.LevelCode).HasColumnName("level_code").IsRequired();
        builder.Property(e => e.StreamCode).HasColumnName("stream_code").IsRequired();
        builder.Property(e => e.SubjectCode).HasColumnName("subject_code").IsRequired();
        builder.Property(e => e.Coefficient).HasColumnName("coefficient");
        builder.Property(e => e.Source).HasColumnName("source").IsRequired().HasConversion(
            v => v == RuleSource.Custom ? "custom" : "official",
            v => RuleSourceExtensions.Parse(v));
        builder.Property(e => e.UpdatedBy).HasColumnName("updated_by");
        builder.Property(e => e.Reason).HasColumnName("reason");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");
        builder.HasIndex(e => new { e.RuleSetId, e.CycleCode, e.LevelCode, e.StreamCode, e.SubjectCode, e.Source })
            .IsUnique()
            .HasFilter("deleted_at IS NULL");
    }
}

public sealed class ExamCountRuleEntityConfiguration : IEntityTypeConfiguration<ExamCountRule>
{
    public void Configure(EntityTypeBuilder<ExamCountRule> builder)
    {
        builder.ToTable("exam_count_rules", t =>
        {
            t.HasCheckConstraint("CK_exam_count_rules_range", "exam_count BETWEEN 1 AND 12");
            t.HasCheckConstraint("CK_exam_count_rules_source", "source IN ('official','custom')");
        });
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.RuleSetId).HasColumnName("rule_set_id");
        builder.Property(e => e.CycleCode).HasColumnName("cycle_code").IsRequired();
        builder.Property(e => e.LevelCode).HasColumnName("level_code").IsRequired();
        builder.Property(e => e.SubjectCode).HasColumnName("subject_code").IsRequired();
        builder.Property(e => e.ExamCount).HasColumnName("exam_count");
        builder.Property(e => e.Source).HasColumnName("source").IsRequired().HasConversion(
            v => v == RuleSource.Custom ? "custom" : "official",
            v => RuleSourceExtensions.Parse(v));
        builder.Property(e => e.UpdatedBy).HasColumnName("updated_by");
        builder.Property(e => e.Reason).HasColumnName("reason");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");
        builder.HasIndex(e => new { e.RuleSetId, e.CycleCode, e.LevelCode, e.SubjectCode, e.Source })
            .IsUnique()
            .HasFilter("deleted_at IS NULL");
    }
}

public sealed class SubjectWeightRuleEntityConfiguration : IEntityTypeConfiguration<SubjectWeightRule>
{
    public void Configure(EntityTypeBuilder<SubjectWeightRule> builder)
    {
        builder.ToTable("subject_weight_rules", t =>
        {
            t.HasCheckConstraint("CK_subject_weight_rules_range",
                "exam_weight_bps BETWEEN 0 AND 10000 AND activity_weight_bps BETWEEN 0 AND 10000");
            t.HasCheckConstraint("CK_subject_weight_rules_sum", "exam_weight_bps + activity_weight_bps = 10000");
            t.HasCheckConstraint("CK_subject_weight_rules_source", "source IN ('official','custom')");
        });
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.RuleSetId).HasColumnName("rule_set_id");
        builder.Property(e => e.CycleCode).HasColumnName("cycle_code").IsRequired();
        builder.Property(e => e.LevelCode).HasColumnName("level_code").IsRequired().HasDefaultValue("*");
        builder.Property(e => e.SubjectCode).HasColumnName("subject_code").IsRequired();
        builder.Property(e => e.ExamWeightBps).HasColumnName("exam_weight_bps");
        builder.Property(e => e.ActivityWeightBps).HasColumnName("activity_weight_bps");
        builder.Property(e => e.Source).HasColumnName("source").IsRequired().HasConversion(
            v => v == RuleSource.Custom ? "custom" : "official",
            v => RuleSourceExtensions.Parse(v));
        builder.Property(e => e.UpdatedBy).HasColumnName("updated_by");
        builder.Property(e => e.Reason).HasColumnName("reason");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");
        builder.HasIndex(e => new { e.RuleSetId, e.CycleCode, e.LevelCode, e.SubjectCode, e.Source })
            .IsUnique()
            .HasFilter("deleted_at IS NULL");
    }
}
