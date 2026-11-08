// F15: audit_log table mapping (snake_case columns, lookup indexes).

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Common;

namespace Pencil2.Infrastructure.Audit;

public sealed class AuditEntityConfiguration : IEntityTypeConfiguration<AuditLogEntry>
{
    public void Configure(EntityTypeBuilder<AuditLogEntry> builder)
    {
        builder.ToTable("audit_log");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.UtcAt).HasColumnName("utc_at").IsRequired();
        builder.Property(e => e.ActorUserId).HasColumnName("actor_user_id");
        builder.Property(e => e.Action).HasColumnName("action").HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(e => e.EntityType).HasColumnName("entity_type").HasMaxLength(128).IsRequired();
        builder.Property(e => e.EntityId).HasColumnName("entity_id").HasMaxLength(64).IsRequired();
        builder.Property(e => e.CycleCode).HasColumnName("cycle_code").HasMaxLength(32);
        builder.Property(e => e.BeforeJson).HasColumnName("before_json");
        builder.Property(e => e.AfterJson).HasColumnName("after_json");
        builder.Property(e => e.Reason).HasColumnName("reason").HasMaxLength(512);

        builder.HasIndex(e => new { e.EntityType, e.EntityId });
        builder.HasIndex(e => e.UtcAt);
    }
}
