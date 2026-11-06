using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Issuance;
using Pencil2.Infrastructure.Audit;

namespace Pencil2.Infrastructure.Data.Issuance;

public sealed class CalculationIssuanceConfiguration : IEntityTypeConfiguration<CalculationIssuanceRecord>
{
    public void Configure(EntityTypeBuilder<CalculationIssuanceRecord> builder)
    {
        builder.ToTable("calculation_issuances");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.IssuanceKey).HasColumnName("issuance_key").IsRequired();
        builder.Property(x => x.DocumentSchoolYear).HasColumnName("document_school_year").IsRequired();
        builder.Property(x => x.DataSchoolYear).HasColumnName("data_school_year").IsRequired();
        builder.Property(x => x.CycleCode).HasColumnName("cycle_code").IsRequired();
        builder.Property(x => x.StudentCode).HasColumnName("student_code").IsRequired();
        builder.Property(x => x.StudentId).HasColumnName("student_id");
        builder.Property(x => x.StudentName).HasColumnName("student_name");

        builder.Property(x => x.RuleSetId).HasColumnName("rule_set_id");
        builder.Property(x => x.RuleRevision).HasColumnName("rule_revision");
        builder.Property(x => x.Algorithm).HasColumnName("algorithm");

        builder.Property(x => x.ReferenceDate).HasColumnName("reference_date");
        builder.Property(x => x.ReferenceDateSource).HasColumnName("reference_date_source");
        builder.Property(x => x.ReferenceDateLabel).HasColumnName("reference_date_label");

        builder.Property(x => x.Status).HasColumnName("status").IsRequired().IsConcurrencyToken();
        builder.Property(x => x.IsBlank).HasColumnName("is_blank").IsRequired();
        builder.Property(x => x.IsLegacy).HasColumnName("is_legacy").IsRequired();
        builder.Property(x => x.IsProvisional).HasColumnName("is_provisional").IsRequired();

        builder.Property(x => x.GeneralAverage).HasColumnName("general_average");
        builder.Property(x => x.Term1Average).HasColumnName("term1_average");
        builder.Property(x => x.Term2Average).HasColumnName("term2_average");
        builder.Property(x => x.PassingText).HasColumnName("passing_text");
        builder.Property(x => x.Mention).HasColumnName("mention");

        builder.Property(x => x.GradingSnapshotJson).HasColumnName("grading_snapshot_json").IsRequired().IsAuditRedacted();
        builder.Property(x => x.GradingSnapshotHash).HasColumnName("grading_snapshot_hash").IsRequired();

        builder.Property(x => x.Destination).HasColumnName("destination");
        builder.Property(x => x.ActorUserId).HasColumnName("actor_user_id").IsRequired();
        builder.Property(x => x.ActorName).HasColumnName("actor_name");

        builder.Property(x => x.PreparedAt).HasColumnName("prepared_at").IsRequired();
        builder.Property(x => x.SubmittedAt).HasColumnName("submitted_at");
        builder.Property(x => x.FailureReason).HasColumnName("failure_reason");

        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").IsConcurrencyToken();
        builder.Property(x => x.DeletedAt).HasColumnName("deleted_at");

        builder.HasIndex(x => x.IssuanceKey)
            .IsUnique()
            .HasDatabaseName("IX_calculation_issuances_issuance_key")
            .HasFilter("deleted_at IS NULL");

        builder.HasIndex(x => new { x.StudentCode, x.DocumentSchoolYear })
            .HasDatabaseName("IX_calculation_issuances_student_code_document_school_year")
            .HasFilter("deleted_at IS NULL");
    }
}
