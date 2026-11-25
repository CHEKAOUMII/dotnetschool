using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Profile;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;

namespace Pencil2.Infrastructure.Data;

public sealed class StudentProfileDataConfiguration : IEntityTypeConfiguration<StudentProfileData>
{
    public void Configure(EntityTypeBuilder<StudentProfileData> builder)
    {
        builder.ToTable("student_profile_data", t => t.HasCheckConstraint("ck_profile_tab_key", "tab_key IN ('economic','social','health','followup','guidance')"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.StudentId).HasColumnName("student_id");
        builder.Property(x => x.StudentCode).HasColumnName("student_code").IsRequired();
        builder.Property(x => x.TabKey).HasColumnName("tab_key").IsRequired();
        // Health/psych/social notes live in data_json and must never reach audit_log.
        builder.Property(x => x.DataJson).HasColumnName("data_json").IsRequired().IsAuditRedacted();
        builder.Property(x => x.SchoolYear).HasColumnName("school_year").IsRequired();
        builder.Property(x => x.CycleCode).HasColumnName("cycle_code").IsRequired();
        builder.Property(x => x.UpdatedBy).HasColumnName("updated_by");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").IsConcurrencyToken();
        builder.Property(x => x.DeletedAt).HasColumnName("deleted_at");
        builder.HasIndex(x => new { x.StudentCode, x.TabKey, x.SchoolYear }).IsUnique().HasFilter("deleted_at IS NULL");
        builder.HasOne<Student>().WithMany()
            .HasForeignKey(x => new { x.StudentId, x.SchoolYear })
            .HasPrincipalKey(s => new { s.Id, s.SchoolYear })
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class StudentRiskSnapshotConfiguration : IEntityTypeConfiguration<StudentRiskSnapshot>
{
    public void Configure(EntityTypeBuilder<StudentRiskSnapshot> builder)
    {
        builder.ToTable("student_risk_snapshot");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.StudentId).HasColumnName("student_id");
        builder.Property(x => x.StudentCode).HasColumnName("student_code").IsRequired();
        builder.Property(x => x.SchoolYear).HasColumnName("school_year").IsRequired();
        builder.Property(x => x.RiskScore).HasColumnName("risk_score");
        builder.Property(x => x.RiskLevel).HasColumnName("risk_level");
        builder.Property(x => x.UpdatedBy).HasColumnName("updated_by");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");
        builder.Property(x => x.DeletedAt).HasColumnName("deleted_at");
        builder.HasIndex(x => new { x.StudentCode, x.SchoolYear }).IsUnique().HasFilter("deleted_at IS NULL");
        builder.HasOne<Student>().WithMany()
            .HasForeignKey(x => new { x.StudentId, x.SchoolYear })
            .HasPrincipalKey(s => new { s.Id, s.SchoolYear })
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
    }
}
