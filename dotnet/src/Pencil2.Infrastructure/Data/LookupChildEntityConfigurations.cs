// Step 3 (Enforcement), post-merge: FK-matrix child mappings — every matrix FK
// with Restrict, CHECK (<> '*') on non-rule referrers, alias UNIQUE scopes,
// NOT NULL on sections.level_code and every cycle_code in scope.
//
// Two shapes: FULL mappings (grades, teacher_teaching_assignments,
// teacher_cycle_affiliations — no step-2a counterpart exists) and ADDITIVE
// FK-only mappings that compose with the step-2a base configs (students,
// sections, rule rows, level/subject aliases, user_cycle_access,
// cycle_profile_assignments). section_aliases intentionally carries NO FK
// (fully mapped by step 2a).
//
// Skipped matrix rows (deliberate — see the FK matrix in
// docs/database-lookups-analysis.md): *.school_year (LAST with a no-go: the
// school_years master stays unbuilt) and grades.(section, level) (open row,
// recommendation: drop). The teacher-owned child rows now carry their
// teachers(id) FK in production (Phase 1a): teacher_aliases,
// teacher_cycle_affiliations and teacher_teaching_assignments all use Restrict.

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Identity;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;
using LookupCycleProfile = Pencil2.Domain.Lookups.CycleProfile;
using LookupCycleProfileAssignment = Pencil2.Domain.Lookups.CycleProfileAssignment;

namespace Pencil2.Infrastructure.Data;

public sealed class StudentLookupForeignKeyConfiguration : IEntityTypeConfiguration<Student>
{
    public void Configure(EntityTypeBuilder<Student> builder)
    {
        // --- STEP3-FK-BEGIN (owned by Step 3; keep at merge) ---
        builder.HasOne<Section>().WithMany()
            .HasForeignKey(e => new { e.Section, e.CycleCode, e.SchoolYear })
            .HasPrincipalKey(s => new { s.SectionCode, s.CycleCode, s.SchoolYear })
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Cycle>().WithMany()
            .HasForeignKey(e => e.CycleCode)
            .HasPrincipalKey(c => c.Code)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(e => e.CycleCode);
        builder.HasIndex(e => new { e.Section, e.CycleCode, e.SchoolYear });
        // --- STEP3-FK-END ---
    }
}

public sealed class GradeLookupConfiguration : IEntityTypeConfiguration<GradeRecord>
{
    public void Configure(EntityTypeBuilder<GradeRecord> builder)
    {
        builder.ToTable("grades", t => t.HasCheckConstraint("CK_grades_mark_absence",
            "(grade IS NULL OR (typeof(grade) IN ('integer','real') AND grade BETWEEN 0 AND CASE WHEN cycle_code = 'primary' THEN 10 ELSE 20 END)) " +
            "AND (absence IS NULL OR (absence = 'justified' AND grade IS NULL))"));
        builder.HasIndex(e => new { e.SchoolYear, e.CycleCode, e.Section, e.StudentCode, e.Subject, e.Semester })
            .HasFilter("deleted_at IS NULL");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.SchoolYear).HasColumnName("school_year").IsRequired();
        builder.Property(e => e.CycleCode).HasColumnName("cycle_code").IsRequired();
        builder.Property(e => e.StudentId).HasColumnName("student_id");
        builder.Property(e => e.StudentCode).HasColumnName("student_code").IsRequired();
        builder.Property(e => e.Section).HasColumnName("section");
        builder.Property(e => e.Subject).HasColumnName("subject").IsRequired();
        builder.Property(e => e.Grade).HasColumnName("grade");
        builder.Property(e => e.Semester).HasColumnName("semester");
        builder.Property(e => e.SubjectCode).HasColumnName("subject_code");
        builder.Property(e => e.Assessment).HasColumnName("assessment");
        builder.Property(e => e.Absence).HasColumnName("absence");
        builder.Property(e => e.MassarStudentId).HasColumnName("massar_student_id");
        builder.Property(e => e.SourceFileName).HasColumnName("source_file_name");
        builder.Property(e => e.SourceSha256).HasColumnName("source_sha256");
        builder.Property(e => e.ImportBatchId).HasColumnName("import_batch_id");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at").IsRequired();
        // DB-03 / ADR-0003: updated_at is the grade record revision token, the
        // same optimistic-concurrency convention as every other mutable entity.
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at").IsRequired().IsConcurrencyToken();
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");

        // The assessment key is unique among new-style rows; legacy suffix rows keep
        // subject_code NULL and stay outside the filter (design §6.1).
        builder.HasIndex(e => new
            {
                e.SchoolYear,
                e.StudentCode,
                e.SubjectCode,
                e.Assessment,
                e.Semester,
            })
            .IsUnique()
            .HasFilter("subject_code IS NOT NULL AND assessment IS NOT NULL AND semester IS NOT NULL AND deleted_at IS NULL")
            .HasDatabaseName("ix_grades_identity_active");

        builder.HasIndex(e => new
            {
                e.SchoolYear,
                e.StudentCode,
                e.SubjectCode,
                e.Assessment,
            })
            .IsUnique()
            .HasFilter("subject_code IS NOT NULL AND assessment IS NOT NULL AND semester IS NULL AND deleted_at IS NULL")
            .HasDatabaseName("ix_grades_identity_null_semester_active");

        builder.HasIndex(g => new
            {
                g.SchoolYear,
                g.StudentCode,
                g.Subject,
                g.Semester,
            })
            .IsUnique()
            .HasFilter("subject_code IS NULL AND semester IS NOT NULL AND deleted_at IS NULL")
            .HasDatabaseName("ix_grades_legacy_active");

        builder.HasIndex(g => new
            {
                g.SchoolYear,
                g.StudentCode,
                g.Subject,
            })
            .IsUnique()
            .HasFilter("subject_code IS NULL AND semester IS NULL AND deleted_at IS NULL")
            .HasDatabaseName("ix_grades_legacy_null_semester_active");
        builder.HasIndex(e => new { e.SchoolYear, e.CycleCode, e.SubjectCode, e.Semester });
        builder.HasIndex(e => e.ImportBatchId);

        builder.HasOne<GradeImportBatch>().WithMany()
            .HasForeignKey(e => e.ImportBatchId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<EducationSubject>().WithMany()
            .HasForeignKey(e => e.SubjectCode)
            .HasPrincipalKey(s => s.SubjectCode)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Student>().WithMany()
            .HasForeignKey(e => new { e.StudentId, e.SchoolYear })
            .HasPrincipalKey(s => new { s.Id, s.SchoolYear })
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);

        // --- STEP3-FK-BEGIN (owned by Step 3; keep at merge) ---
        // No FK on (section, level): open matrix row, recommendation is drop
        // (GradeRecord carries no level).
        builder.HasOne<EducationSubject>().WithMany()
            .HasForeignKey(e => e.Subject)
            .HasPrincipalKey(s => s.SubjectCode)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Cycle>().WithMany()
            .HasForeignKey(e => e.CycleCode)
            .HasPrincipalKey(c => c.Code)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(e => e.Subject);
        builder.HasIndex(e => e.CycleCode);
        builder.HasIndex(e => new { e.SchoolYear, e.CycleCode });
        // --- STEP3-FK-END ---
    }
}

public sealed class GradeImportBatchConfiguration : IEntityTypeConfiguration<GradeImportBatch>
{
    public void Configure(EntityTypeBuilder<GradeImportBatch> builder)
    {
        builder.ToTable("grade_import_batches");
        builder.HasKey(e => e.Id);
        builder.HasAlternateKey(e => new { e.Id, e.SchoolYear, e.CycleCode });
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.SchoolYear).HasColumnName("school_year").IsRequired();
        builder.Property(e => e.CycleCode).HasColumnName("cycle_code").IsRequired();
        builder.Property(e => e.Section).HasColumnName("section");
        builder.Property(e => e.SubjectCode).HasColumnName("subject_code").IsRequired();
        builder.Property(e => e.Semester).HasColumnName("semester");
        builder.Property(e => e.FileName).HasColumnName("file_name").IsRequired();
        builder.Property(e => e.SourceSha256).HasColumnName("source_sha256");
        builder.Property(e => e.ActorUserId).HasColumnName("actor_user_id");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(e => e.Inserted).HasColumnName("inserted").IsRequired();
        builder.Property(e => e.Updated).HasColumnName("updated").IsRequired();
        builder.Property(e => e.UndoneAt).HasColumnName("undone_at");

        builder.HasIndex(e => new { e.SchoolYear, e.CycleCode, e.SubjectCode, e.Semester });
        builder.HasIndex(e => e.CreatedAt);
        builder.HasOne<Cycle>().WithMany()
            .HasForeignKey(e => e.CycleCode)
            .HasPrincipalKey(c => c.Code)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<EducationSubject>().WithMany()
            .HasForeignKey(e => e.SubjectCode)
            .HasPrincipalKey(s => s.SubjectCode)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class GradeImportChangeConfiguration : IEntityTypeConfiguration<GradeImportChange>
{
    private static readonly string[] ValuePrefixes = ["old", "new"];

    public void Configure(EntityTypeBuilder<GradeImportChange> builder)
    {
        string allowedActions = string.Join(",", GradeImportChangeActions.All.Select(a => "'" + a + "'"));
        builder.ToTable("grade_import_changes", t =>
        {
            t.HasCheckConstraint("CK_grade_import_changes_action", $"action IN ({allowedActions})");
            foreach (string prefix in ValuePrefixes)
            {
                string grade = prefix + "_grade";
                string absence = prefix + "_absence";
                t.HasCheckConstraint($"CK_grade_import_changes_{prefix}_value",
                    $"({grade} IS NULL OR (typeof({grade}) IN ('integer','real') AND {grade} BETWEEN 0 AND 20)) " +
                    $"AND ({absence} IS NULL OR ({absence} = 'justified' AND {grade} IS NULL))");
            }
        });
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.BatchId).HasColumnName("batch_id").IsRequired();
        builder.Property(e => e.GradeId).HasColumnName("grade_id").IsRequired();
        builder.Property(e => e.Action).HasColumnName("action").IsRequired();
        builder.Property(e => e.OldGrade).HasColumnName("old_grade");
        builder.Property(e => e.OldAbsence).HasColumnName("old_absence");
        builder.Property(e => e.NewGrade).HasColumnName("new_grade");
        builder.Property(e => e.NewAbsence).HasColumnName("new_absence");

        builder.HasOne<GradeImportBatch>().WithMany()
            .HasForeignKey(e => e.BatchId)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<GradeRecord>().WithMany()
            .HasForeignKey(e => e.GradeId)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(e => e.BatchId);
        builder.HasIndex(e => e.GradeId);
    }
}

public sealed class TeacherAssignmentLookupConfiguration : IEntityTypeConfiguration<TeacherTeachingAssignment>
{
    public void Configure(EntityTypeBuilder<TeacherTeachingAssignment> builder)
    {
        builder.ToTable("teacher_teaching_assignments");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.TeacherId).HasColumnName("teacher_id").IsRequired();
        builder.Property(e => e.SchoolYear).HasColumnName("school_year").IsRequired();
        builder.Property(e => e.CycleCode).HasColumnName("cycle_code").IsRequired();
        builder.Property(e => e.LevelCode).HasColumnName("level_code");
        builder.Property(e => e.Section).HasColumnName("section");
        builder.Property(e => e.SubjectCode).HasColumnName("subject_code");
        builder.Property(e => e.SubjectLabel).HasColumnName("subject_label");
        builder.Property(e => e.Source).HasColumnName("source").IsRequired();
        builder.Property(e => e.SourceFileName).HasColumnName("source_file_name");
        builder.Property(e => e.DecisionSource).HasColumnName("decision_source")
            .HasDefaultValue(AssignmentDecisionSource.ImportSuggestion).IsRequired();
        builder.Property(e => e.DecidedByUserId).HasColumnName("decided_by_user_id");
        builder.Property(e => e.DecidedAt).HasColumnName("decided_at");
        builder.Property(e => e.Confidence).HasColumnName("confidence")
            .HasDefaultValue(AssignmentConfidence.ReviewRequired).IsRequired();
        builder.Property(e => e.IsActive).HasColumnName("is_active");
        // Unique scope (including NULL columns) is enforced in SQLite DDL via
        // ix_teacher_teaching_assignments_unique_scope (IFNULL expression index in 0025).
        builder.HasIndex(e => new { e.CycleCode, e.SchoolYear });
        builder.HasIndex(e => new { e.TeacherId, e.SchoolYear });
        builder.HasIndex(e => new { e.CycleCode, e.SchoolYear, e.Confidence, e.IsActive });

        // --- STEP3-FK-BEGIN (owned by Step 3; keep at merge) ---
        builder.HasOne<Teacher>().WithMany()
            .HasForeignKey(e => new { e.TeacherId, e.SchoolYear })
            .HasPrincipalKey(t => new { t.Id, t.SchoolYear })
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<EducationLevel>().WithMany()
            .HasForeignKey(e => new { e.LevelCode, e.CycleCode })
            .HasPrincipalKey(l => new { l.LevelCode, l.CycleCode })
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<EducationSubject>().WithMany()
            .HasForeignKey(e => e.SubjectCode)
            .HasPrincipalKey(s => s.SubjectCode)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Section>().WithMany()
            .HasForeignKey(e => new { e.Section, e.CycleCode, e.SchoolYear })
            .HasPrincipalKey(s => new { s.SectionCode, s.CycleCode, s.SchoolYear })
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Cycle>().WithMany()
            .HasForeignKey(e => e.CycleCode)
            .HasPrincipalKey(c => c.Code)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(e => new { e.LevelCode, e.CycleCode });
        builder.HasIndex(e => e.SubjectCode);
        builder.HasIndex(e => new { e.Section, e.CycleCode, e.SchoolYear });
        builder.HasIndex(e => e.CycleCode);
        builder.ToTable(t => t.HasCheckConstraint(
            "CK_teacher_teaching_assignments_level_no_wildcard", "level_code <> '*'"));
        // --- STEP3-FK-END ---
    }
}

public sealed class TeacherAffiliationLookupConfiguration : IEntityTypeConfiguration<TeacherCycleAffiliation>
{
    public void Configure(EntityTypeBuilder<TeacherCycleAffiliation> builder)
    {
        builder.ToTable("teacher_cycle_affiliations");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.TeacherId).HasColumnName("teacher_id").IsRequired();
        builder.Property(e => e.SchoolYear).HasColumnName("school_year").IsRequired();
        builder.Property(e => e.CycleCode).HasColumnName("cycle_code").IsRequired();
        builder.Property(e => e.Source).HasColumnName("source")
            .HasConversion(
                v => v == AffiliationSource.Manual ? "manual" : "ministry",
                v => string.Equals(v, "manual", StringComparison.Ordinal)
                    ? AffiliationSource.Manual
                    : AffiliationSource.Ministry);
        builder.Property(e => e.IsActive).HasColumnName("is_active");
        builder.Property(e => e.Reason).HasColumnName("reason");
        builder.Property(e => e.Note).HasColumnName("note");
        builder.HasIndex(e => new { e.TeacherId, e.SchoolYear, e.CycleCode }).IsUnique();

        // --- STEP3-FK-BEGIN (owned by Step 3; keep at merge) ---
        builder.HasOne<Teacher>().WithMany()
            .HasForeignKey(e => new { e.TeacherId, e.SchoolYear })
            .HasPrincipalKey(t => new { t.Id, t.SchoolYear })
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Cycle>().WithMany()
            .HasForeignKey(e => e.CycleCode)
            .HasPrincipalKey(c => c.Code)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(e => e.CycleCode);
        // --- STEP3-FK-END ---
    }
}

public sealed class TeacherAliasLookupConfiguration : IEntityTypeConfiguration<TeacherAlias>
{
    public void Configure(EntityTypeBuilder<TeacherAlias> builder)
    {
        // Base table mapping is the step-2a TeacherAliasEntityConfiguration; this
        // adds the deferred teacher FK now that the teachers module is mapped.
        builder.HasOne<Teacher>().WithMany()
            .HasForeignKey(e => new { e.TeacherId, e.SchoolYear })
            .HasPrincipalKey(t => new { t.Id, t.SchoolYear })
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class CoefficientRuleLookupConfiguration : IEntityTypeConfiguration<CoefficientRule>
{
    public void Configure(EntityTypeBuilder<CoefficientRule> builder)
    {
        // --- STEP3-FK-BEGIN (owned by Step 3; keep at merge) ---
        // Base table mapping is the step-2a CoefficientRuleEntityConfiguration.
        // Rule tables are exempt from the <> '*' CHECKs: the resolver matches '*'
        // against real sentinel rows in the catalogs (§4 sentinel hygiene).
        builder.HasOne<EducationLevel>().WithMany()
            .HasForeignKey(e => new { e.LevelCode, e.CycleCode })
            .HasPrincipalKey(l => new { l.LevelCode, l.CycleCode })
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<StreamMaster>().WithMany()
            .HasForeignKey(e => new { e.StreamCode, e.CycleCode })
            .HasPrincipalKey(s => new { s.StreamCode, s.CycleCode })
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<EducationSubject>().WithMany()
            .HasForeignKey(e => e.SubjectCode)
            .HasPrincipalKey(s => s.SubjectCode)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Cycle>().WithMany()
            .HasForeignKey(e => e.CycleCode)
            .HasPrincipalKey(c => c.Code)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<RuleSet>().WithMany()
            .HasForeignKey(e => e.RuleSetId)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        // --- STEP3-FK-END ---
    }
}

public sealed class ExamCountRuleLookupConfiguration : IEntityTypeConfiguration<ExamCountRule>
{
    public void Configure(EntityTypeBuilder<ExamCountRule> builder)
    {
        // --- STEP3-FK-BEGIN (owned by Step 3; keep at merge) ---
        // Base table mapping is the step-2a ExamCountRuleEntityConfiguration.
        builder.HasOne<EducationLevel>().WithMany()
            .HasForeignKey(e => new { e.LevelCode, e.CycleCode })
            .HasPrincipalKey(l => new { l.LevelCode, l.CycleCode })
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<EducationSubject>().WithMany()
            .HasForeignKey(e => e.SubjectCode)
            .HasPrincipalKey(s => s.SubjectCode)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Cycle>().WithMany()
            .HasForeignKey(e => e.CycleCode)
            .HasPrincipalKey(c => c.Code)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<RuleSet>().WithMany()
            .HasForeignKey(e => e.RuleSetId)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        // --- STEP3-FK-END ---
    }
}

public sealed class SubjectWeightRuleLookupConfiguration : IEntityTypeConfiguration<SubjectWeightRule>
{
    public void Configure(EntityTypeBuilder<SubjectWeightRule> builder)
    {
        // --- STEP3-FK-BEGIN (owned by Step 3; keep at merge) ---
        // Base table mapping is the step-2a SubjectWeightRuleEntityConfiguration.
        builder.HasOne<EducationLevel>().WithMany()
            .HasForeignKey(e => new { e.LevelCode, e.CycleCode })
            .HasPrincipalKey(l => new { l.LevelCode, l.CycleCode })
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<EducationSubject>().WithMany()
            .HasForeignKey(e => e.SubjectCode)
            .HasPrincipalKey(s => s.SubjectCode)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Cycle>().WithMany()
            .HasForeignKey(e => e.CycleCode)
            .HasPrincipalKey(c => c.Code)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<RuleSet>().WithMany()
            .HasForeignKey(e => e.RuleSetId)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        // --- STEP3-FK-END ---
    }
}

public sealed class SectionLookupConfiguration : IEntityTypeConfiguration<Section>
{
    public void Configure(EntityTypeBuilder<Section> builder)
    {
        // --- STEP3-FK-BEGIN (owned by Step 3; keep at merge) ---
        // Base table mapping is the step-2a SectionEntityConfiguration; this adds
        // the §4 NOT NULL enforcement on level_code plus the FK matrix rows. The
        // step-2a NULL-tolerant '*' CHECKs stay as written: under NOT NULL they
        // are equivalent to the strict form (same constraint names).
        builder.Property(e => e.LevelCode).IsRequired();
        builder.HasOne<EducationLevel>().WithMany()
            .HasForeignKey(e => new { e.LevelCode, e.CycleCode })
            .HasPrincipalKey(l => new { l.LevelCode, l.CycleCode })
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<StreamMaster>().WithMany()
            .HasForeignKey(e => new { e.StreamCode, e.CycleCode })
            .HasPrincipalKey(s => new { s.StreamCode, s.CycleCode })
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Cycle>().WithMany()
            .HasForeignKey(e => e.CycleCode)
            .HasPrincipalKey(c => c.Code)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        // --- STEP3-FK-END ---
    }
}

public sealed class LevelAliasLookupConfiguration : IEntityTypeConfiguration<LevelAlias>
{
    public void Configure(EntityTypeBuilder<LevelAlias> builder)
    {
        // --- STEP3-FK-BEGIN (owned by Step 3; keep at merge) ---
        // Base table mapping is the step-2a LevelAliasEntityConfiguration
        // (UNIQUE scope + '*' CHECK already there).
        // The legacy idx_level_aliases_lookup(cycle_code, normalized_alias) is a
        // verbatim duplicate of the UNIQUE backing index: dropped, not recreated.
        builder.HasOne<EducationLevel>().WithMany()
            .HasForeignKey(e => new { e.LevelCode, e.CycleCode })
            .HasPrincipalKey(l => new { l.LevelCode, l.CycleCode })
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        // --- STEP3-FK-END ---
    }
}

public sealed class SubjectAliasLookupConfiguration : IEntityTypeConfiguration<SubjectAlias>
{
    public void Configure(EntityTypeBuilder<SubjectAlias> builder)
    {
        // --- STEP3-FK-BEGIN (owned by Step 3; keep at merge) ---
        // Base table mapping is the step-2a SubjectAliasEntityConfiguration.
        // §4 scope change: UNIQUE is per (cycle_code, normalized_alias); legacy
        // global UNIQUE on normalized_alias widens to a plain lookup index.
        builder.Property(e => e.CycleCode).IsRequired();
        builder.HasOne<EducationSubject>().WithMany()
            .HasForeignKey(e => e.SubjectCode)
            .HasPrincipalKey(s => s.SubjectCode)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Cycle>().WithMany()
            .HasForeignKey(e => e.CycleCode)
            .HasPrincipalKey(c => c.Code)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(e => e.NormalizedAlias);
        // --- STEP3-FK-END ---
    }
}

public sealed class UserCycleAccessLookupConfiguration : IEntityTypeConfiguration<UserCycleAccessRow>
{
    public void Configure(EntityTypeBuilder<UserCycleAccessRow> builder)
    {
        // --- STEP3-FK-BEGIN (owned by Step 3; keep at merge) ---
        builder.HasOne<Cycle>().WithMany()
            .HasForeignKey(e => e.CycleCode)
            .HasPrincipalKey(c => c.Code)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(e => new { e.CycleCode, e.UserId });
        // --- STEP3-FK-END ---
    }
}

public sealed class CycleProfileAssignmentLookupConfiguration : IEntityTypeConfiguration<LookupCycleProfileAssignment>
{
    public void Configure(EntityTypeBuilder<LookupCycleProfileAssignment> builder)
    {
        // --- STEP3-FK-BEGIN (owned by Step 3; keep at merge) ---
        // Base table mapping is the step-2a
        // CycleProfileAssignmentEntityConfiguration.
        builder.HasOne<LookupCycleProfile>().WithMany()
            .HasForeignKey(e => new { e.CycleCode, e.ProfileVersion })
            .HasPrincipalKey(p => new { p.CycleCode, p.ProfileVersion })
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<RuleSet>().WithMany()
            .HasForeignKey(e => e.RuleSetId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);
        // --- STEP3-FK-END ---
    }
}
