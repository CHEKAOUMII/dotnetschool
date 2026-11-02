// Staff-section rebuild plan §4.1 (0005_StaffOperations): daily-log tag/note rows in
// the v3 shape (schema.final.sql system_tags_v3 L844 — the legacy migration ends with
// system_tags_v3 RENAME TO system_tags, so the final legacy table carries exactly these
// columns). One general row per note plus one row per @mention sharing note_group; notes
// are removed by group through the audit machinery, so the columns below stay additive:
// created_at/updated_at/deleted_at from AuditableEntity with the global filter. Indexes
// per the rebuild plan: (school_year, tag_date) for the day log and note_group for the
// group replace/delete statements. No unique index: the repository enforces group
// semantics (legacy's partial standalone/note unique indexes are app-level here).

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Teachers;

namespace Pencil2.Infrastructure.Data;

public sealed class SystemTagEntityConfiguration : IEntityTypeConfiguration<SystemTag>
{
    public void Configure(EntityTypeBuilder<SystemTag> builder)
    {
        builder.ToTable("system_tags");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.TagDate).HasColumnName("tag_date").IsRequired();
        builder.Property(e => e.EntityType).HasColumnName("entity_type").IsRequired();
        builder.Property(e => e.EntityId).HasColumnName("entity_id");
        builder.Property(e => e.EntityName).HasColumnName("entity_name").IsRequired();
        builder.Property(e => e.TagKey).HasColumnName("tag_key").IsRequired();
        builder.Property(e => e.TagLabel).HasColumnName("tag_label").IsRequired();
        builder.Property(e => e.Details).HasColumnName("details");
        builder.Property(e => e.SchoolYear).HasColumnName("school_year").IsRequired();
        builder.Property(e => e.NoteGroup).HasColumnName("note_group");
        builder.Property(e => e.NoteText).HasColumnName("note_text");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");

        // Legacy idx_system_tags_date.
        builder.HasIndex(e => new { e.SchoolYear, e.TagDate });
        // Group delete/replace resolves every row of a note in one statement.
        builder.HasIndex(e => e.NoteGroup);
    }
}
