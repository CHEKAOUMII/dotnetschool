// Step 2b: unresolved_reference table mapping (contract C3). UNIQUE on
// (entity_type, entity_row_id, column_name) backs the status-preserving upsert.
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Lookups;

namespace Pencil2.Infrastructure.Data;

public sealed class UnresolvedReferenceEntityConfiguration : IEntityTypeConfiguration<UnresolvedReference>
{
    public void Configure(EntityTypeBuilder<UnresolvedReference> builder)
    {
        builder.ToTable("unresolved_reference");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.EntityType).HasColumnName("entity_type").IsRequired();
        builder.Property(e => e.EntityRowId).HasColumnName("entity_row_id").IsRequired();
        builder.Property(e => e.ColumnName).HasColumnName("column_name").IsRequired();
        builder.Property(e => e.RawText).HasColumnName("raw_text").IsRequired();
        builder.Property(e => e.SuggestedCanonical).HasColumnName("suggested_canonical");
        builder.Property(e => e.Score).HasColumnName("score");
        builder.Property(e => e.Status).HasColumnName("status").IsRequired();
        builder.Property(e => e.ReviewedBy).HasColumnName("reviewed_by");
        builder.Property(e => e.ReviewedAt).HasColumnName("reviewed_at");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");
        builder.HasIndex(e => new { e.EntityType, e.EntityRowId, e.ColumnName })
            .IsUnique()
            .HasFilter("deleted_at IS NULL");
        builder.HasIndex(e => e.Status);
    }
}
