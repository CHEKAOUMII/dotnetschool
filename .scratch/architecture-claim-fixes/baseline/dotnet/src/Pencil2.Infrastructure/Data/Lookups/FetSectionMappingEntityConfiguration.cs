using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Lookups;

namespace Pencil2.Infrastructure.Data.Lookups;

public sealed class FetSectionMappingEntityConfiguration : IEntityTypeConfiguration<FetSectionMapping>
{
    public void Configure(EntityTypeBuilder<FetSectionMapping> builder)
    {
        builder.ToTable("fet_section_mappings");
        builder.HasKey(e => e.Id);
        builder.HasOne<Section>()
            .WithMany()
            .HasForeignKey(e => new { e.SectionCode, e.CycleCode, e.SchoolYear })
            .HasPrincipalKey(e => new { e.SectionCode, e.CycleCode, e.SchoolYear })
            .OnDelete(DeleteBehavior.Restrict);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.SchoolYear).HasColumnName("school_year").IsRequired();
        builder.Property(e => e.CycleCode).HasColumnName("cycle_code").IsRequired();
        builder.Property(e => e.SourceName).HasColumnName("source_name").IsRequired();
        builder.Property(e => e.SectionCode).HasColumnName("section_code").IsRequired();
        builder.Property(e => e.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at").IsRequired();
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");

        builder.HasIndex(e => new { e.SchoolYear, e.CycleCode, e.SourceName })
            .IsUnique()
            .HasFilter("deleted_at IS NULL");
    }
}
