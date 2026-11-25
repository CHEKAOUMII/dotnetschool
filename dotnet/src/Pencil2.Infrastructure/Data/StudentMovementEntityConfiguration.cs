// M1: student_movements table mapping (Electron schema.js + audit columns).

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Students;

namespace Pencil2.Infrastructure.Data;

public sealed class StudentMovementEntityConfiguration : IEntityTypeConfiguration<StudentMovement>
{
    public void Configure(EntityTypeBuilder<StudentMovement> builder)
    {
        builder.ToTable("student_movements");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.StudentId).HasColumnName("student_id").IsRequired();
        builder.Property(e => e.MovementType).HasColumnName("movement_type")
            .HasConversion(v => MovementTypeCodes.ToCode(v), v => MovementTypeCodes.Parse(v));
        builder.Property(e => e.FromSection).HasColumnName("from_section");
        builder.Property(e => e.ToSection).HasColumnName("to_section");
        builder.Property(e => e.MovementDate).HasColumnName("movement_date");
        builder.Property(e => e.Notes).HasColumnName("notes");
        builder.Property(e => e.SchoolYear).HasColumnName("school_year").IsRequired();
        builder.Property(e => e.CycleCode).HasColumnName("cycle_code");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");
        builder.HasIndex(e => new { e.SchoolYear, e.CycleCode });
        builder.HasOne<Student>().WithMany()
            .HasForeignKey(e => new { e.StudentId, e.SchoolYear })
            .HasPrincipalKey(s => new { s.Id, s.SchoolYear })
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
    }
}
