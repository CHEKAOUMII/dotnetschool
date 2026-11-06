// Staff-section rebuild plan §4.1 (0006_TimetableData): interim read-only copy of the
// legacy `timetable_data` JSON store (schema.final.sql L986). Migration 0011 scopes the
// unique key by school year and cycle; there is no soft delete (rows are overwritten
// per cycle).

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
        builder.Property(e => e.CycleCode).HasColumnName("cycle_code").IsRequired();
        builder.Property(e => e.DataJson).HasColumnName("data_json").IsRequired();
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        builder.Property(e => e.Revision).HasColumnName("revision").IsConcurrencyToken().HasDefaultValue(1).IsRequired();
        builder.Property(e => e.GenerationId).HasColumnName("generation_id").IsConcurrencyToken().HasDefaultValue("").IsRequired();
        builder.Property(e => e.PolicyJson).HasColumnName("policy_json");

        builder.HasIndex(e => new { e.SchoolYear, e.CycleCode }).IsUnique();
    }
}
