// Staff-section rebuild plan §4.1 (0006_TimetableData): interim read-only copy of the
// legacy `timetable_data` JSON store (schema.final.sql L986). Legacy UNIQUE(school_year)
// becomes a plain unique index — the importer upserts by id and the natural-key probe
// keeps re-runs idempotent; there is no soft delete (rows are overwritten per year).

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Teachers;

namespace Pencil2.Infrastructure.Data;

public sealed class TimetableDataRowEntityConfiguration : IEntityTypeConfiguration<TimetableDataRow>
{
    public void Configure(EntityTypeBuilder<TimetableDataRow> builder)
    {
        builder.ToTable("timetable_data");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.SchoolYear).HasColumnName("school_year").IsRequired();
        builder.Property(e => e.DataJson).HasColumnName("data_json").IsRequired();
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");

        // Legacy UNIQUE(school_year): one JSON document per school year.
        builder.HasIndex(e => e.SchoolYear).IsUnique();
    }
}
