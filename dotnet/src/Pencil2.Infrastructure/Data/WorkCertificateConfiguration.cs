using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Audit;

namespace Pencil2.Infrastructure.Data;

internal sealed class WorkCertificateConfiguration : IEntityTypeConfiguration<WorkCertificate>
{
    public void Configure(EntityTypeBuilder<WorkCertificate> builder)
    {
        builder.ToTable("work_certificates", t =>
        {
            t.HasCheckConstraint("CK_work_certificates_number", "typeof(number) = 'integer' AND number BETWEEN 1 AND 999999999");
            t.HasCheckConstraint("CK_work_certificates_language", "language IN ('Arabic','French')");
        });
        builder.HasOne<Teacher>().WithMany()
            .HasForeignKey(row => new { row.TeacherId, row.SchoolYear })
            .HasPrincipalKey(teacher => new { teacher.Id, teacher.SchoolYear })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasColumnName("id");
        builder.Property(row => row.SchoolYear).HasColumnName("school_year");
        builder.Property(row => row.Number).HasColumnName("number");
        builder.Property(row => row.Language).HasColumnName("language").HasConversion<string>();
        builder.Property(row => row.IssueDate).HasColumnName("issue_date");
        builder.Property(row => row.TeacherId).HasColumnName("teacher_id");
        builder.Property(row => row.EmployeeName).HasColumnName("employee_name").IsAuditRedacted();
        builder.Property(row => row.Gender).HasColumnName("gender").IsAuditRedacted();
        builder.Property(row => row.Ppr).HasColumnName("ppr").IsAuditRedacted();
        builder.Property(row => row.Cin).HasColumnName("cin").IsAuditRedacted();
        builder.Property(row => row.Cadre).HasColumnName("cadre");
        builder.Property(row => row.Function).HasColumnName("function");
        builder.Property(row => row.HireDate).HasColumnName("hire_date");
        builder.Property(row => row.CreatedAt).HasColumnName("created_at");
        builder.Property(row => row.UpdatedAt).HasColumnName("updated_at");
        builder.Property(row => row.DeletedAt).HasColumnName("deleted_at");
        builder.HasIndex(row => new { row.SchoolYear, row.Number, row.Language }).IsUnique();
    }
}
