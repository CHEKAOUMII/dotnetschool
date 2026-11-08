// Task 3: rule_change_log mapping. Append-only: no foreign keys at all, so deleting
// a rule set (or a catalog row) never removes or blocks its history. changed_at is
// canonical UTC TEXT via the DbContext DateTime conventions.

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Lookups;

namespace Pencil2.Infrastructure.Data.Lookups;

public sealed class RuleChangeLogEntityConfiguration : IEntityTypeConfiguration<RuleChangeLog>
{
    public void Configure(EntityTypeBuilder<RuleChangeLog> builder)
    {
        string allowedActions = string.Join(",", RuleChangeActions.All.Select(a => "'" + a + "'"));
        builder.ToTable("rule_change_log", t =>
            t.HasCheckConstraint("CK_rule_change_log_action", $"action IN ({allowedActions})"));
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.ChangedAt).HasColumnName("changed_at").IsRequired();
        builder.Property(e => e.ChangedBy).HasColumnName("changed_by").IsRequired();
        builder.Property(e => e.TableName).HasColumnName("table_name").IsRequired();
        builder.Property(e => e.RuleSetId).HasColumnName("rule_set_id");
        builder.Property(e => e.EntityKey).HasColumnName("entity_key").IsRequired();
        builder.Property(e => e.Action).HasColumnName("action").IsRequired();
        builder.Property(e => e.OldValue).HasColumnName("old_value");
        builder.Property(e => e.NewValue).HasColumnName("new_value");
        builder.Property(e => e.Reason).HasColumnName("reason");
        builder.Property(e => e.MemoRef).HasColumnName("memo_ref");
        builder.HasIndex(e => e.ChangedAt);
        builder.HasIndex(e => e.TableName);
        builder.HasIndex(e => e.RuleSetId);
    }
}
