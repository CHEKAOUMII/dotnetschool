// Staff-section rebuild plan §4.1 (0007_PerformanceInputs): teacher identity on
// `grades` (Q6). The base grades mapping is GradeLookupConfiguration (step-3 FK
// matrix, keep at merge); this additive configuration only maps the two new
// nullable columns — populated from the Electron import, NULL for rows whose
// source DB predates the columns — plus the legacy idx_grades_year_teacher index.

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Teachers;

namespace Pencil2.Infrastructure.Data;

public sealed class GradeTeacherIdentityConfiguration : IEntityTypeConfiguration<GradeRecord>
{
    public void Configure(EntityTypeBuilder<GradeRecord> builder)
    {
        builder.Property(e => e.TeacherId).HasColumnName("teacher_id");
        builder.Property(e => e.TeacherName).HasColumnName("teacher_name");
        builder.Property(e => e.TeacherResolution).HasColumnName("teacher_resolution");

        // Legacy idx_grades_year_teacher (schema.final.sql grades): the performance
        // page filters grades per teacher for one school year.
        builder.HasIndex(e => new { e.SchoolYear, e.TeacherId });

        builder.HasOne<Teacher>().WithMany()
            .HasForeignKey(e => new { e.TeacherId, e.SchoolYear })
            .HasPrincipalKey(t => new { t.Id, t.SchoolYear })
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
