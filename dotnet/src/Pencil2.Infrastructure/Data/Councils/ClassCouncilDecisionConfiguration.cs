using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Councils;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;

namespace Pencil2.Infrastructure.Data.Councils;

public sealed class ClassCouncilDecisionConfiguration : IEntityTypeConfiguration<ClassCouncilDecision>
{
    public void Configure(EntityTypeBuilder<ClassCouncilDecision> builder)
    {
        builder.ToTable("class_council_decisions", t =>
        {
            t.HasCheckConstraint("ck_class_council_decisions_term_code", "term_code IN ('1', '2')");
            t.HasCheckConstraint("ck_class_council_decisions_status", "status IN ('draft', 'approved', 'superseded')");
            t.HasCheckConstraint("ck_class_council_decisions_revision", "revision >= 1");
            t.HasCheckConstraint("ck_class_council_decisions_cycle_not_wildcard", "cycle_code <> '*'");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();

        builder.Property(x => x.SchoolYear).HasColumnName("school_year").IsRequired();
        builder.Property(x => x.CycleCode).HasColumnName("cycle_code").IsRequired();
        builder.Property(x => x.TermCode).HasColumnName("term_code").IsRequired();

        builder.Property(x => x.StudentId).HasColumnName("student_id");
        builder.Property(x => x.StudentCode).HasColumnName("student_code").IsRequired();
        builder.Property(x => x.StudentName).HasColumnName("student_name").IsRequired();
        builder.Property(x => x.SectionCode).HasColumnName("section_code").IsRequired();
        builder.Property(x => x.LevelCode).HasColumnName("level_code");

        builder.Property(x => x.Revision).HasColumnName("revision").IsRequired();
        builder.Property(x => x.SupersedesDecisionId).HasColumnName("supersedes_decision_id");
        builder.Property(x => x.IsCurrent).HasColumnName("is_current").IsRequired().IsConcurrencyToken();
        builder.Property(x => x.Status).HasColumnName("status").IsRequired().IsConcurrencyToken();

        builder.Property(x => x.RuleSetId).HasColumnName("rule_set_id");
        builder.Property(x => x.RuleRevision).HasColumnName("rule_revision");
        builder.Property(x => x.Algorithm).HasColumnName("algorithm");

        builder.Property(x => x.ReferenceDate).HasColumnName("reference_date");
        builder.Property(x => x.ReferenceDateSource).HasColumnName("reference_date_source");
        builder.Property(x => x.ReferenceDateLabel).HasColumnName("reference_date_label");

        builder.Property(x => x.Term1Average).HasColumnName("term1_average");
        builder.Property(x => x.Term2Average).HasColumnName("term2_average");
        builder.Property(x => x.GeneralAverage).HasColumnName("general_average");

        builder.Property(x => x.ClassRank).HasColumnName("class_rank");
        builder.Property(x => x.ClassCohortSize).HasColumnName("class_cohort_size").IsRequired();
        builder.Property(x => x.IsClassTie).HasColumnName("is_class_tie").IsRequired();

        builder.Property(x => x.LevelRank).HasColumnName("level_rank");
        builder.Property(x => x.LevelCohortSize).HasColumnName("level_cohort_size").IsRequired();
        builder.Property(x => x.IsLevelTie).HasColumnName("is_level_tie").IsRequired();

        builder.Property(x => x.Mention).HasColumnName("mention");
        builder.Property(x => x.Comment).HasColumnName("comment");
        builder.Property(x => x.PassingText).HasColumnName("passing_text");
        builder.Property(x => x.IsProvisional).HasColumnName("is_provisional").IsRequired();
        builder.Property(x => x.MissingDataSummary).HasColumnName("missing_data_summary");

        builder.Property(x => x.SuggestedDecisionCode).HasColumnName("suggested_decision_code");
        builder.Property(x => x.SuggestedDecisionLabel).HasColumnName("suggested_decision_label");
        builder.Property(x => x.DecisionCode).HasColumnName("decision_code");
        builder.Property(x => x.DecisionLabel).HasColumnName("decision_label").IsRequired();
        builder.Property(x => x.IsOverride).HasColumnName("is_override").IsRequired();
        builder.Property(x => x.OverrideReason).HasColumnName("override_reason");
        builder.Property(x => x.CouncilNote).HasColumnName("council_note");

        builder.Property(x => x.InputSnapshotHash).HasColumnName("input_snapshot_hash").IsRequired();
        builder.Property(x => x.SnapshotJson).HasColumnName("snapshot_json").IsRequired().IsAuditRedacted();
        builder.Property(x => x.SnapshotHash).HasColumnName("snapshot_hash").IsRequired();

        builder.Property(x => x.ReviewedByUserId).HasColumnName("reviewed_by_user_id");
        builder.Property(x => x.ReviewedByName).HasColumnName("reviewed_by_name");
        builder.Property(x => x.ReviewedAt).HasColumnName("reviewed_at");

        builder.Property(x => x.ApprovedByUserId).HasColumnName("approved_by_user_id");
        builder.Property(x => x.ApprovedByName).HasColumnName("approved_by_name");
        builder.Property(x => x.ApprovedAt).HasColumnName("approved_at");

        builder.Property(x => x.RevisionReason).HasColumnName("revision_reason");

        builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").IsRequired().IsConcurrencyToken();
        builder.Property(x => x.DeletedAt).HasColumnName("deleted_at");

        builder.HasIndex(x => new { x.SchoolYear, x.CycleCode, x.TermCode, x.StudentCode })
            .IsUnique()
            .HasDatabaseName("ix_class_council_decisions_current_active")
            .HasFilter("is_current = 1 AND deleted_at IS NULL");

        builder.HasIndex(x => new { x.SchoolYear, x.CycleCode, x.TermCode, x.StudentCode, x.Revision })
            .IsUnique()
            .HasDatabaseName("ix_class_council_decisions_revision_active")
            .HasFilter("deleted_at IS NULL");

        builder.HasIndex(x => new { x.SchoolYear, x.CycleCode, x.TermCode, x.SectionCode })
            .HasDatabaseName("ix_class_council_decisions_section_term")
            .HasFilter("deleted_at IS NULL");

        builder.HasOne<Cycle>().WithMany()
            .HasForeignKey(x => x.CycleCode)
            .HasPrincipalKey(c => c.Code)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Student>().WithMany()
            .HasForeignKey(x => new { x.StudentId, x.SchoolYear })
            .HasPrincipalKey(s => new { s.Id, s.SchoolYear })
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<ClassCouncilDecision>().WithMany()
            .HasForeignKey(x => x.SupersedesDecisionId)
            .HasPrincipalKey(d => d.Id)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
