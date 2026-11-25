using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Pencil2.Domain.Calendar;

namespace Pencil2.Infrastructure.Data;

public sealed class SchoolYearEntityConfiguration : IEntityTypeConfiguration<SchoolYearRow>
{
    private static readonly ValueConverter<SchoolYearState, string> StateConverter = new(
        v => ToDatabaseState(v),
        v => FromDatabaseState(v));

    public void Configure(EntityTypeBuilder<SchoolYearRow> builder)
    {
        builder.ToTable("school_years");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.SchoolYear).HasColumnName("school_year").IsRequired();
        builder.Property(e => e.State)
            .HasColumnName("state")
            .IsRequired()
            .HasConversion(StateConverter)
            .HasDefaultValue(SchoolYearState.Preparing);
        builder.Property(e => e.StartDate).HasColumnName("start_date").IsRequired();
        builder.Property(e => e.EndDate).HasColumnName("end_date").IsRequired();
        builder.Property(e => e.ClosedAt).HasColumnName("closed_at");
        builder.Property(e => e.ReopenedByUserId).HasColumnName("reopened_by_user_id");
        builder.Property(e => e.ReopenedAt).HasColumnName("reopened_at");
        builder.Property(e => e.ReopenUntil).HasColumnName("reopen_until");
        builder.Property(e => e.ReopenReason).HasColumnName("reopen_reason");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at").IsRequired();
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");

        builder.HasIndex(e => e.SchoolYear)
            .IsUnique()
            .HasFilter("deleted_at IS NULL");
    }

    private static string ToDatabaseState(SchoolYearState state) => state switch
    {
        SchoolYearState.Preparing => "preparing",
        SchoolYearState.Active => "active",
        SchoolYearState.Closed => "closed",
        SchoolYearState.Reopened => "reopened",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Unknown school year state."),
    };

    private static SchoolYearState FromDatabaseState(string state) => state?.Trim().ToLowerInvariant() switch
    {
        "preparing" => SchoolYearState.Preparing,
        "active" => SchoolYearState.Active,
        "closed" => SchoolYearState.Closed,
        "reopened" => SchoolYearState.Reopened,
        _ => throw new InvalidOperationException($"Invalid school year state: '{state}'."),
    };
}
