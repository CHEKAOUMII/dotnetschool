// M1: student_files table mapping (Electron schema.js + audit columns).
// Unique key (student_id, doc_key, school_year) is partial so a deleted row
// never blocks re-adding the same checklist cell.

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Students;

namespace Pencil2.Infrastructure.Data;

public sealed class StudentFileEntityConfiguration : IEntityTypeConfiguration<StudentFile>
{
    public void Configure(EntityTypeBuilder<StudentFile> builder)
    {
        builder.ToTable("student_files");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.StudentId).HasColumnName("student_id").IsRequired();
        builder.Property(e => e.DocKey).HasColumnName("doc_key").IsRequired();
        builder.Property(e => e.IsPresent).HasColumnName("is_present");
        builder.Property(e => e.SchoolYear).HasColumnName("school_year").IsRequired();
        builder.Property(e => e.CycleCode).HasColumnName("cycle_code");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");
        builder.HasIndex(e => new { e.StudentId, e.DocKey, e.SchoolYear }).IsUnique().HasFilter("deleted_at IS NULL");
        builder.HasOne<Student>().WithMany()
            .HasForeignKey(e => new { e.StudentId, e.SchoolYear })
            .HasPrincipalKey(s => new { s.Id, s.SchoolYear })
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
    }
}
