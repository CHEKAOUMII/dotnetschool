// Staff-section rebuild plan §4.1 (0004_Inspectors): legacy `inspectors` table
// (schema.final.sql L236: first_name, last_name, specialty, phone, email, status,
// last_visit_date, notes, school_year + created_at). Inspectors are user data, so
// they take the full AuditableEntity columns + global soft-delete filter (Q5) —
// an additive extension of the legacy shape, which only had created_at. There is
// no legacy unique key; re-imports are idempotent on the primary key.

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Teachers;

namespace Pencil2.Infrastructure.Data;

public sealed class InspectorEntityConfiguration : IEntityTypeConfiguration<Inspector>
{
    public void Configure(EntityTypeBuilder<Inspector> builder)
    {
        builder.ToTable("inspectors");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.SchoolYear).HasColumnName("school_year").IsRequired();
        builder.Property(e => e.FirstName).HasColumnName("first_name").IsRequired();
        builder.Property(e => e.LastName).HasColumnName("last_name").IsRequired();
        builder.Property(e => e.Specialty).HasColumnName("specialty").IsRequired();
        builder.Property(e => e.Phone).HasColumnName("phone");
        builder.Property(e => e.Email).HasColumnName("email");
        builder.Property(e => e.Status).HasColumnName("status").IsRequired();
        builder.Property(e => e.LastVisitDate).HasColumnName("last_visit_date");
        builder.Property(e => e.Notes).HasColumnName("notes");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");

        builder.HasIndex(e => e.SchoolYear);
    }
}
