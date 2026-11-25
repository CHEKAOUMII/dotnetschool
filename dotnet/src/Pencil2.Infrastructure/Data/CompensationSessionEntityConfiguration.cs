// Staff-section rebuild plan §4.1 (0005_StaffOperations): legacy `compensation_tracking`
// table (schema.final.sql L33) plus the plan additions teacher_id, reason and cycle_code
// (NULL for imported rows). The legacy UNIQUE(absence_date, teacher_name, section,
// period_slot, school_year) becomes a partial unique index (deleted_at IS NULL): the
// insert-ignore seeding of CompensationService depends on it. Compensation rows are only
// ever toggled by the UI, but they are user data — audited + soft delete via
// AuditableEntity (PF-6), additive on top of the legacy created_at.

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;

namespace Pencil2.Infrastructure.Data;

public sealed class CompensationSessionEntityConfiguration : IEntityTypeConfiguration<CompensationSession>
{
    public void Configure(EntityTypeBuilder<CompensationSession> builder)
    {
        builder.ToTable("compensation_tracking");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.AbsenceDate).HasColumnName("absence_date").IsRequired();
        builder.Property(e => e.TeacherId).HasColumnName("teacher_id");
        builder.Property(e => e.TeacherName).HasColumnName("teacher_name").IsRequired();
        builder.Property(e => e.Section).HasColumnName("section").IsRequired();
        builder.Property(e => e.PeriodSlot).HasColumnName("period_slot").IsRequired();
        builder.Property(e => e.PeriodTime).HasColumnName("period_time");
        builder.Property(e => e.Subject).HasColumnName("subject");
        builder.Property(e => e.Compensated).HasColumnName("compensated").HasDefaultValue(false);
        builder.Property(e => e.CompensatedDate).HasColumnName("compensated_date");
        builder.Property(e => e.Reason).HasColumnName("reason");
        builder.Property(e => e.Notes).HasColumnName("notes");
        builder.Property(e => e.SchoolYear).HasColumnName("school_year").IsRequired();
        builder.Property(e => e.CycleCode).HasColumnName("cycle_code");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");

        // Legacy UNIQUE key, scoped to live rows so a soft-deleted compensation row
        // never blocks re-seeding the same lost session.
        builder.HasIndex(e => new
            {
                e.AbsenceDate,
                e.TeacherName,
                e.Section,
                e.PeriodSlot,
                e.SchoolYear,
            })
            .IsUnique()
            .HasFilter("deleted_at IS NULL");

        // Legacy idx_compensation_year_teacher.
        builder.HasIndex(e => new { e.SchoolYear, e.TeacherId });
        builder.HasOne<Teacher>().WithMany()
            .HasForeignKey(e => new { e.TeacherId, e.SchoolYear })
            .HasPrincipalKey(t => new { t.Id, t.SchoolYear })
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Cycle>().WithMany()
            .HasForeignKey(e => e.CycleCode)
            .HasPrincipalKey(c => c.Code)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
