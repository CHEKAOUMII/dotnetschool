// M1: students table mapping (Electron schema.js + soft-delete/audit columns).
// Logical unique key (code, school_year) is a partial index so a deleted row
// never blocks re-creating the same code (P0.18).

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;

namespace Pencil2.Infrastructure.Data;

public sealed class StudentEntityConfiguration : IEntityTypeConfiguration<Student>
{
    public void Configure(EntityTypeBuilder<Student> builder)
    {
        builder.ToTable("students");
        builder.HasKey(e => e.Id);
        builder.HasAlternateKey(e => new { e.Id, e.SchoolYear });
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.Code).HasColumnName("code").IsRequired().IsAuditRedacted();
        builder.Property(e => e.FullName).HasColumnName("full_name").IsRequired().IsAuditRedacted();
        builder.Property(e => e.FamilyName).HasColumnName("family_name").IsAuditRedacted();
        builder.Property(e => e.NormalizedFullName).HasColumnName("normalized_full_name").IsAuditRedacted();
        builder.Property(e => e.NormalizerVersion).HasColumnName("normalizer_version");
        builder.Property(e => e.BirthDate).HasColumnName("birth_date").IsAuditRedacted();
        builder.Property(e => e.BirthPlace).HasColumnName("birth_place").IsAuditRedacted();
        builder.Property(e => e.Gender).HasColumnName("gender");
        builder.Property(e => e.Section).HasColumnName("section");
        builder.Property(e => e.Level).HasColumnName("level");
        builder.Property(e => e.SchoolName).HasColumnName("school_name");
        builder.Property(e => e.SchoolYear).HasColumnName("school_year");
        builder.Property(e => e.Status).HasColumnName("status")
            .HasConversion(v => StudentStatusCodes.ToCode(v), v => StudentStatusCodes.Parse(v));
        builder.Property(e => e.RegistrationType).HasColumnName("registration_type");
        builder.Property(e => e.CycleCode).HasColumnName("cycle_code");
        builder.Property(e => e.ArchivedAt).HasColumnName("archived_at");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at").IsConcurrencyToken();
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");
        builder.HasIndex(e => new { e.Code, e.SchoolYear }).IsUnique().HasFilter("deleted_at IS NULL");
        // (school_year, cycle_code) removed at merge: leftmost-subsumed by the
        // step-3 (school_year, cycle_code, section) composite.
        builder.HasIndex(e => new { e.SchoolYear, e.CycleCode, e.NormalizedFullName });
    }
}
