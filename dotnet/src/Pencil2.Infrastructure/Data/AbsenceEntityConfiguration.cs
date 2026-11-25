// M2: absences table mapping (Electron schema.js + deleted_at).
// Upsert identity (student_code, month, school_year, absence_type) is a partial
// index. No FK to students: legacy refs are long-typed/code-based while
// Student.Id is int, so ownership is enforced in the repository, not the schema.

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Lookups;

namespace Pencil2.Infrastructure.Data;

public sealed class AbsenceEntityConfiguration : IEntityTypeConfiguration<Absence>
{
    public void Configure(EntityTypeBuilder<Absence> builder)
    {
        builder.ToTable("absences");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.StudentId).HasColumnName("student_id");
        builder.Property(e => e.StudentCode).HasColumnName("student_code");
        builder.Property(e => e.AbsenceDate).HasColumnName("absence_date");
        builder.Property(e => e.Month).HasColumnName("month");
        builder.Property(e => e.AbsenceType).HasColumnName("absence_type")
            .HasConversion(v => AbsenceTypeText.ToText(v), v => AbsenceTypeText.Parse(v));
        builder.Property(e => e.Hours).HasColumnName("hours");
        builder.Property(e => e.Days).HasColumnName("days");
        builder.Property(e => e.Reason).HasColumnName("reason");
        builder.Property(e => e.SchoolYear).HasColumnName("school_year");
        builder.Property(e => e.CycleCode).HasColumnName("cycle_code").IsRequired();
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");
        builder.HasIndex(e => new { e.StudentCode, e.Month, e.SchoolYear, e.AbsenceType }).IsUnique().HasFilter("deleted_at IS NULL");
        builder.HasIndex(e => new { e.SchoolYear, e.CycleCode });
        builder.HasOne<Cycle>().WithMany()
            .HasForeignKey(e => e.CycleCode)
            .HasPrincipalKey(c => c.Code)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
    }
}
