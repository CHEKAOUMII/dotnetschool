using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Absences;

namespace Pencil2.Infrastructure.Data;

public sealed class SchoolHolidayConfiguration : IEntityTypeConfiguration<SchoolHolidayRow>
{
    public void Configure(EntityTypeBuilder<SchoolHolidayRow> builder)
    {
        builder.ToTable("school_holidays");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.SchoolYear).HasColumnName("school_year").IsRequired();
        builder.Property(e => e.HolidayDate).HasColumnName("holiday_date").IsRequired();
        builder.Property(e => e.Label).HasColumnName("label").IsRequired();
        builder.Property(e => e.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at").IsRequired();
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");

        builder.HasIndex(e => new { e.SchoolYear, e.HolidayDate })
            .IsUnique()
            .HasDatabaseName("ix_school_holidays_school_year_holiday_date")
            .HasFilter("deleted_at IS NULL");
    }
}
