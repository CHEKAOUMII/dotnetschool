// Staff-section rebuild plan §4.1 (0007_PerformanceInputs): read-only copy of the
// legacy `support_sessions` table (schema.final.sql L705), removed from the importer
// DROP set by Q7. The performance page only reads it: no audit columns, no soft
// delete, plain POCO like the other transient import copies. Legacy CHECK
// (attendance_status IN ('full','partial','absent')) stays a domain default, not a
// DB constraint, so odd legacy values import with a report entry instead of failing.

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Teachers;

namespace Pencil2.Infrastructure.Data;

public sealed class SupportSessionEntityConfiguration : IEntityTypeConfiguration<SupportSession>
{
    public void Configure(EntityTypeBuilder<SupportSession> builder)
    {
        builder.ToTable("support_sessions");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.TeacherId).HasColumnName("teacher_id");
        builder.Property(e => e.TeacherName).HasColumnName("teacher_name");
        builder.Property(e => e.Subject).HasColumnName("subject").IsRequired();
        builder.Property(e => e.Section).HasColumnName("section").IsRequired();
        builder.Property(e => e.Room).HasColumnName("room");
        builder.Property(e => e.SessionDate).HasColumnName("session_date").IsRequired();
        builder.Property(e => e.TimeFrom).HasColumnName("time_from").IsRequired();
        builder.Property(e => e.TimeTo).HasColumnName("time_to").IsRequired();
        builder.Property(e => e.DurationHours).HasColumnName("duration_hours");
        builder.Property(e => e.AttendanceStatus).HasColumnName("attendance_status").IsRequired();
        builder.Property(e => e.SchoolYear).HasColumnName("school_year").IsRequired();

        // No legacy indexes beyond the primary key: the performance page reads one
        // school year at a time and aggregates in memory.
    }
}
