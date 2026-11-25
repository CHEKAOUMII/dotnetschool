using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Lookups;

namespace Pencil2.Infrastructure.Data;

public sealed class AbsenceDayEntityConfiguration : IEntityTypeConfiguration<AbsenceDay>
{
    public void Configure(EntityTypeBuilder<AbsenceDay> builder)
    {
        builder.ToTable("absence_days");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.StudentId).HasColumnName("student_id");
        builder.Property(e => e.StudentCode).HasColumnName("student_code").IsRequired();
        builder.Property(e => e.AbsenceDate).HasColumnName("absence_date").IsRequired();
        builder.Property(e => e.IsFullDay).HasColumnName("is_full_day").IsRequired();
        builder.Property(e => e.Slots).HasColumnName("slots").IsRequired();
        builder.Property(e => e.Hours).HasColumnName("hours").IsRequired();
        builder.Property(e => e.AbsenceType).HasColumnName("absence_type").IsRequired()
            .HasConversion(v => AbsenceTypeText.ToText(v), v => AbsenceTypeText.Parse(v));
        builder.Property(e => e.Reason).HasColumnName("reason");
        builder.Property(e => e.Source).HasColumnName("source").IsRequired();
        builder.Property(e => e.SchoolYear).HasColumnName("school_year").IsRequired();
        builder.Property(e => e.CycleCode).HasColumnName("cycle_code").IsRequired();
        builder.Property(e => e.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");

        builder.HasIndex(e => new { e.StudentCode, e.AbsenceDate, e.SchoolYear })
            .IsUnique()
            .HasFilter("deleted_at IS NULL");
        builder.HasIndex(e => new { e.SchoolYear, e.CycleCode, e.AbsenceDate });
        builder.HasOne<Cycle>().WithMany()
            .HasForeignKey(e => e.CycleCode)
            .HasPrincipalKey(c => c.Code)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
    }
}
