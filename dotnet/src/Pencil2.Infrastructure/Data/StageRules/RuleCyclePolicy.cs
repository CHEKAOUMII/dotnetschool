using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;

namespace Pencil2.Infrastructure.Data.StageRules;

public sealed class RuleCyclePolicy : AuditableEntity
{
    public int RuleSetId { get; set; }
    public string CycleCode { get; set; } = string.Empty;
    public string Algorithm { get; set; } = string.Empty;
    public string EffectiveFrom { get; set; } = string.Empty;
    public string EffectiveTo { get; set; } = string.Empty;
    public string SourceKind { get; set; } = string.Empty;
    public string MemoRef { get; set; } = string.Empty;
    public string? SourceNote { get; set; }
    public string GradingJson { get; set; } = string.Empty;
}

internal sealed class RuleCyclePolicyConfiguration : IEntityTypeConfiguration<RuleCyclePolicy>
{
    public void Configure(EntityTypeBuilder<RuleCyclePolicy> builder)
    {
        builder.ToTable("rule_cycle_policies");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(row => row.RuleSetId).HasColumnName("rule_set_id");
        builder.Property(row => row.CycleCode).HasColumnName("cycle_code").IsRequired();
        builder.Property(row => row.Algorithm).HasColumnName("algorithm").IsRequired();
        builder.Property(row => row.EffectiveFrom).HasColumnName("effective_from").IsRequired();
        builder.Property(row => row.EffectiveTo).HasColumnName("effective_to").IsRequired();
        builder.Property(row => row.SourceKind).HasColumnName("source_kind").IsRequired();
        builder.Property(row => row.MemoRef).HasColumnName("memo_ref").IsRequired();
        builder.Property(row => row.SourceNote).HasColumnName("source_note");
        builder.Property(row => row.GradingJson).HasColumnName("grading_json").IsRequired();
        builder.Property(row => row.CreatedAt).HasColumnName("created_at");
        builder.Property(row => row.UpdatedAt).HasColumnName("updated_at");
        builder.Property(row => row.DeletedAt).HasColumnName("deleted_at");
        builder.HasOne<RuleSet>().WithMany().HasForeignKey(row => row.RuleSetId);
        builder.HasOne<Cycle>().WithMany()
            .HasForeignKey(row => row.CycleCode)
            .HasPrincipalKey(c => c.Code)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(row => new { row.RuleSetId, row.CycleCode }).IsUnique()
            .HasFilter("deleted_at IS NULL");
    }
}
