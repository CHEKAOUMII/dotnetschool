using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Students;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Audit;

namespace Pencil2.Infrastructure.Data;

internal sealed class StudentTransferConfiguration : IEntityTypeConfiguration<StudentTransfer>
{
    public void Configure(EntityTypeBuilder<StudentTransfer> builder)
    {
        builder.ToTable("student_massar_transfers");
        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.StudentCode).HasColumnName("student_code");
        builder.Property(e => e.FamilyName).HasColumnName("family_name");
        builder.Property(e => e.GivenName).HasColumnName("given_name");
        builder.Property(e => e.Direction).HasColumnName("direction");
        builder.Property(e => e.TransferDate).HasColumnName("transfer_date");
        builder.Property(e => e.TransferType).HasColumnName("transfer_type");
        builder.Property(e => e.OriginSchool).HasColumnName("origin_school");
        builder.Property(e => e.ReceivingSchool).HasColumnName("receiving_school");
        builder.Property(e => e.OtherDirectorate).HasColumnName("other_directorate");
        builder.Property(e => e.OtherAcademy).HasColumnName("other_academy");
        builder.Property(e => e.Level).HasColumnName("level");
        builder.Property(e => e.SchoolYear).HasColumnName("school_year");
        builder.Property(e => e.CycleCode).HasColumnName("cycle_code");
        builder.Property(e => e.MovementId).HasColumnName("movement_id");
        builder.Property(e => e.CertificateNumber).HasColumnName("certificate_number");
        builder.Property(e => e.CertificateDate).HasColumnName("certificate_date");
        builder.Property(e => e.RequestNumber).HasColumnName("request_number");
        builder.Property(e => e.RequestDate).HasColumnName("request_date");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");
        builder.HasOne<Cycle>().WithMany().HasForeignKey(t => t.CycleCode).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<StudentMovement>().WithMany()
            .HasForeignKey(t => new { t.MovementId, t.SchoolYear, t.CycleCode })
            .HasPrincipalKey(m => new { m.Id, m.SchoolYear, m.CycleCode })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(t => t.MovementId).IsUnique()
            .HasFilter("movement_id IS NOT NULL AND deleted_at IS NULL");
        builder.Property(t => t.StudentCode).IsAuditRedacted();
        builder.Property(t => t.FamilyName).IsAuditRedacted();
        builder.Property(t => t.GivenName).IsAuditRedacted();
        builder.Property(t => t.CertificateNumber).IsAuditRedacted();
        builder.Property(t => t.RequestNumber).IsAuditRedacted();
        builder.Property(t => t.OriginSchool).IsAuditRedacted();
        builder.Property(t => t.ReceivingSchool).IsAuditRedacted();
        builder.Property(t => t.OtherDirectorate).IsAuditRedacted();
        builder.Property(t => t.OtherAcademy).IsAuditRedacted();
        builder.HasIndex(t => new { t.SchoolYear, t.CycleCode, t.Direction, t.StudentCode, t.TransferDate })
            .IsUnique().HasFilter("deleted_at IS NULL");
        builder.Property(t => t.Direction).HasConversion(v => MovementTypeCodes.ToCode(v), v => MovementTypeCodes.Parse(v));
    }
}
