// M6 teacher table mapping (staff-students reconstruction plan, Phase 1a).
// Teachers are core audited/soft-deletable rows: the base AuditableEntity columns
// participate in the global filter and the partial PPR unique index, so a deleted
// teacher never blocks re-importing the same PPR for the same school year.
//
// Legacy column names stay authoritative (schema.final.sql `teachers`); the only
// rename is FunctionCode -> source_function_code.

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Teachers;

namespace Pencil2.Infrastructure.Data;

public sealed class TeacherEntityConfiguration : IEntityTypeConfiguration<Teacher>
{
    public void Configure(EntityTypeBuilder<Teacher> builder)
    {
        builder.ToTable("teachers");
        builder.HasKey(e => e.Id);
        builder.HasAlternateKey(e => new { e.Id, e.SchoolYear });
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.SchoolYear).HasColumnName("school_year").IsRequired();
        builder.Property(e => e.FullName).HasColumnName("full_name").IsRequired();
        builder.Property(e => e.Ppr).HasColumnName("ppr");
        builder.Property(e => e.Subject).HasColumnName("subject");
        builder.Property(e => e.FunctionCode).HasColumnName("source_function_code");
        builder.Property(e => e.Phone).HasColumnName("phone");
        builder.Property(e => e.Email).HasColumnName("email");
        builder.Property(e => e.FullNameFr).HasColumnName("full_name_fr");
        builder.Property(e => e.Cin).HasColumnName("cin");
        builder.Property(e => e.Gender).HasColumnName("gender");
        builder.Property(e => e.Cadre).HasColumnName("cadre");
        builder.Property(e => e.Grade).HasColumnName("grade");
        builder.Property(e => e.Echelon).HasColumnName("echelon");
        builder.Property(e => e.FunctionTitle).HasColumnName("function_title");
        builder.Property(e => e.SpecialtySubject).HasColumnName("specialty_subject");
        builder.Property(e => e.BirthDate).HasColumnName("birth_date");
        builder.Property(e => e.BirthPlace).HasColumnName("birth_place");
        builder.Property(e => e.HireDate).HasColumnName("hire_date");
        builder.Property(e => e.MaritalStatus).HasColumnName("marital_status");
        builder.Property(e => e.Address).HasColumnName("address");
        builder.Property(e => e.Source).HasColumnName("source");
        builder.Property(e => e.IsSurplus).HasColumnName("is_surplus").HasDefaultValue(false);
        builder.Property(e => e.Position).HasColumnName("position");
        builder.Property(e => e.Statut).HasColumnName("statut");
        builder.Property(e => e.ScopeType).HasColumnName("scope_type");
        builder.Property(e => e.IsAssigned).HasColumnName("is_assigned").HasDefaultValue(false);
        builder.Property(e => e.Active).HasColumnName("active").HasDefaultValue(true);
        builder.Property(e => e.ArchivedAt).HasColumnName("archived_at");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at").IsConcurrencyToken();
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");

        // Legacy PPR identity is per school year, but only for live rows with a
        // real PPR (blank/null rows stay importable and never collide).
        builder.HasIndex(e => new { e.Ppr, e.SchoolYear })
            .IsUnique()
            .HasFilter("ppr IS NOT NULL AND ppr <> '' AND deleted_at IS NULL");
        builder.HasIndex(e => e.SchoolYear);
    }
}
