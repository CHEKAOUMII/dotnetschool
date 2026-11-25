using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Lookups;

namespace Pencil2.Infrastructure.Data;

public sealed class ClassSessionStatusEntityConfiguration : IEntityTypeConfiguration<ClassSessionStatus>
{
    public void Configure(EntityTypeBuilder<ClassSessionStatus> builder)
    {
        builder.ToTable("class_session_status");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.Section).HasColumnName("section").IsRequired();
        builder.Property(e => e.SessionDate).HasColumnName("session_date").IsRequired();
        builder.Property(e => e.Slot).HasColumnName("slot").IsRequired();
        builder.Property(e => e.Status).HasColumnName("status").IsRequired();
        builder.Property(e => e.SchoolYear).HasColumnName("school_year").IsRequired();
        builder.Property(e => e.CycleCode).HasColumnName("cycle_code").IsRequired();
        builder.Property(e => e.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");

        builder.HasIndex(e => new { e.Section, e.SessionDate, e.Slot, e.SchoolYear, e.CycleCode })
            .IsUnique()
            .HasFilter("deleted_at IS NULL");
        builder.HasOne<Cycle>().WithMany()
            .HasForeignKey(e => e.CycleCode)
            .HasPrincipalKey(c => c.Code)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
    }
}
