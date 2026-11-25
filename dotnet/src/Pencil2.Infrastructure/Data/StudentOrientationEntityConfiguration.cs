using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Profile;
using Pencil2.Domain.Students;

namespace Pencil2.Infrastructure.Data;

public sealed class StudentOrientationEntityConfiguration : IEntityTypeConfiguration<StudentOrientation>
{
    public void Configure(EntityTypeBuilder<StudentOrientation> builder)
    {
        builder.ToTable("student_orientation", t =>
        {
            t.HasCheckConstraint(
                "CK_student_orientation_decision_status",
                "decision_status IN ('no_request','under_review','approved')");
            t.HasCheckConstraint(
                "CK_student_orientation_cycle_nonempty",
                "length(trim(cycle_code)) > 0");
        });

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.StudentId).HasColumnName("student_id").IsRequired();
        builder.Property(e => e.StudentCode).HasColumnName("student_code").IsRequired();
        builder.Property(e => e.FullName).HasColumnName("full_name");
        builder.Property(e => e.Gender).HasColumnName("gender");
        builder.Property(e => e.Section).HasColumnName("section");
        builder.Property(e => e.Level).HasColumnName("level");
        builder.Property(e => e.OriginStream).HasColumnName("origin_stream").IsRequired();
        builder.Property(e => e.Choice1).HasColumnName("choice_1");
        builder.Property(e => e.Choice1Institution).HasColumnName("choice_1_institution");
        builder.Property(e => e.Choice2).HasColumnName("choice_2");
        builder.Property(e => e.Choice2Institution).HasColumnName("choice_2_institution");
        builder.Property(e => e.Choice3).HasColumnName("choice_3");
        builder.Property(e => e.Choice3Institution).HasColumnName("choice_3_institution");
        builder.Property(e => e.ExtraChoicesJson).HasColumnName("extra_choices_json");
        builder.Property(e => e.AssignedStream).HasColumnName("assigned_stream");
        builder.Property(e => e.ReceivingInstitution).HasColumnName("receiving_institution");
        builder.Property(e => e.DecisionStatus)
            .HasColumnName("decision_status")
            .IsRequired()
            .HasConversion(
                v => OrientationDecisionStatusCodes.ToCode(v),
                v => OrientationDecisionStatusCodes.Parse(v));
        builder.Property(e => e.DeviationReason).HasColumnName("deviation_reason");
        builder.Property(e => e.Average).HasColumnName("average");
        builder.Property(e => e.RankNum).HasColumnName("rank_num");
        builder.Property(e => e.Notes).HasColumnName("notes");
        builder.Property(e => e.SchoolYear).HasColumnName("school_year").IsRequired();
        builder.Property(e => e.CycleCode).HasColumnName("cycle_code").IsRequired();
        builder.Property(e => e.ApprovedByUserId).HasColumnName("approved_by_user_id");
        builder.Property(e => e.ApprovedByName).HasColumnName("approved_by_name");
        builder.Property(e => e.ApprovedAtUtc).HasColumnName("approved_at_utc");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at").IsConcurrencyToken();
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");

        builder.HasIndex(e => new { e.StudentCode, e.SchoolYear })
            .IsUnique()
            .HasFilter("deleted_at IS NULL");
        builder.HasIndex(e => new { e.SchoolYear, e.CycleCode, e.Section });
        builder.HasIndex(e => new { e.SchoolYear, e.CycleCode, e.DecisionStatus });
        builder.HasIndex(e => new { e.SchoolYear, e.OriginStream });

        builder.HasOne<Student>()
            .WithMany()
            .HasForeignKey(e => new { e.StudentId, e.SchoolYear })
            .HasPrincipalKey(s => new { s.Id, s.SchoolYear })
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Cycle>()
            .WithMany()
            .HasForeignKey(e => e.CycleCode)
            .HasPrincipalKey(c => c.Code)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
    }
}
