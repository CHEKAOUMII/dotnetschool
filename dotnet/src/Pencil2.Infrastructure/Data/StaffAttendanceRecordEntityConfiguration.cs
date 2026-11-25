// Staff-section rebuild plan §4.1 (0005_StaffOperations): legacy `staff_attendance`
// table (schema.final.sql L471). Legacy has NO unique key — the repository applies
// the application-level conflict check (teacher identity + date + type, plus
// absence_period for absences) and reports duplicates (StaffPorts.cs), so the only
// indexes here are the non-unique lookup indexes. Attendance rows are user data:
// audited + soft delete via AuditableEntity (PF-6), an additive extension of the
// legacy shape (legacy kept only created_at). Enum columns store the legacy TEXT
// codes ("absence"/"late", "full_day"/"morning"/"afternoon").

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;

namespace Pencil2.Infrastructure.Data;

public sealed class StaffAttendanceRecordEntityConfiguration : IEntityTypeConfiguration<StaffAttendanceRecord>
{
    public void Configure(EntityTypeBuilder<StaffAttendanceRecord> builder)
    {
        builder.ToTable("staff_attendance");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.TeacherId).HasColumnName("teacher_id");
        builder.Property(e => e.TeacherName).HasColumnName("teacher_name");
        builder.Property(e => e.Subject).HasColumnName("subject");
        builder.Property(e => e.AttendanceDate).HasColumnName("attendance_date").IsRequired();
        builder.Property(e => e.Type).HasColumnName("type").IsRequired().HasConversion(
            v => AttendanceTypeCodes.Format(v),
            v => ParseAttendanceType(v));
        builder.Property(e => e.AbsencePeriod).HasColumnName("absence_period").IsRequired().HasConversion(
            v => AbsencePeriodCodes.Format(v),
            v => ParseAbsencePeriod(v));
        builder.Property(e => e.ArrivalTime).HasColumnName("arrival_time");
        builder.Property(e => e.LateDuration).HasColumnName("late_duration");
        builder.Property(e => e.Reason).HasColumnName("reason");
        builder.Property(e => e.Notes).HasColumnName("notes");
        builder.Property(e => e.SchoolYear).HasColumnName("school_year").IsRequired();
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");

        // Legacy idx_staff_attendance_year/idx_staff_attendance_date, folded into
        // one non-unique lookup index per the rebuild plan (no DB unique key).
        builder.HasIndex(e => new { e.SchoolYear, e.AttendanceDate });
        builder.HasOne<Teacher>().WithMany()
            .HasForeignKey(e => new { e.TeacherId, e.SchoolYear })
            .HasPrincipalKey(t => new { t.Id, t.SchoolYear })
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);
    }

    private static AttendanceType ParseAttendanceType(string? v) =>
        AttendanceTypeCodes.Parse(v) ?? throw new InvalidOperationException($"Invalid staff attendance type: '{v}'");

    private static AbsencePeriod ParseAbsencePeriod(string? v) =>
        AbsencePeriodCodes.Parse(v) ?? throw new InvalidOperationException($"Invalid staff absence period: '{v}'");
}
