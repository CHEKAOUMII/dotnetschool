// M2: correspondence table mapping (Electron schema.js + deleted_at).
// No FK to students: legacy refs are long-typed/code-based while Student.Id
// is int, so ownership is enforced in the repository, not the schema.

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Lookups;

namespace Pencil2.Infrastructure.Data;

public sealed class CorrespondenceLetterEntityConfiguration : IEntityTypeConfiguration<CorrespondenceLetter>
{
    public void Configure(EntityTypeBuilder<CorrespondenceLetter> builder)
    {
        builder.ToTable("correspondence");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.StudentId).HasColumnName("student_id");
        builder.Property(e => e.StudentCode).HasColumnName("student_code");
        builder.Property(e => e.LetterType).HasColumnName("letter_type");
        builder.Property(e => e.LetterDate).HasColumnName("letter_date");
        builder.Property(e => e.TotalHours).HasColumnName("total_hours");
        builder.Property(e => e.SchoolYear).HasColumnName("school_year");
        builder.Property(e => e.CycleCode).HasColumnName("cycle_code");
        builder.Property(e => e.Printed).HasColumnName("printed");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");
        builder.HasIndex(e => new { e.SchoolYear, e.CycleCode });
        builder.HasOne<Cycle>().WithMany()
            .HasForeignKey(e => e.CycleCode)
            .HasPrincipalKey(c => c.Code)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
