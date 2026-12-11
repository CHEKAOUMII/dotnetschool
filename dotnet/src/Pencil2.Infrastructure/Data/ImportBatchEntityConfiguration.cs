// Import-boundary ticket 03: general import-attempt metadata. This is a plain
// table without payload columns; raw evidence retention is a later, separately
// gated wave. The status column is the optimistic concurrency token so a
// terminal outcome can land at most once.

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Importing;
using Pencil2.Domain.Lookups;

namespace Pencil2.Infrastructure.Data;

public sealed class ImportBatchEntityConfiguration : IEntityTypeConfiguration<ImportBatch>
{
    public void Configure(EntityTypeBuilder<ImportBatch> builder)
    {
        builder.ToTable("import_batches", t =>
            t.HasCheckConstraint(
                "CK_import_batches_grade_batch_scope",
                "grade_batch_id IS NULL OR (school_year IS NOT NULL AND cycle_code IS NOT NULL)"));
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.ActorUserId).HasColumnName("actor_user_id").IsRequired();
        builder.Property(e => e.Kind).HasColumnName("kind");
        builder.Property(e => e.SchoolYear).HasColumnName("school_year");
        builder.Property(e => e.CycleCode).HasColumnName("cycle_code");
        builder.Property(e => e.SourceFileName).HasColumnName("source_file_name");
        builder.Property(e => e.SourceSha256).HasColumnName("source_sha256");
        builder.Property(e => e.ExecutorInstanceId).HasColumnName("executor_instance_id").IsRequired();
        builder.Property(e => e.StartedAtUtc).HasColumnName("started_at_utc").IsRequired();
        builder.Property(e => e.FinishedAtUtc).HasColumnName("finished_at_utc");
        builder.Property(e => e.Status).HasColumnName("status")
            .HasConversion<string>()
            .IsRequired()
            .IsConcurrencyToken();
        builder.Property(e => e.CommittedCount).HasColumnName("committed_count").IsRequired();
        builder.Property(e => e.SkippedCount).HasColumnName("skipped_count").IsRequired();
        builder.Property(e => e.RejectedCount).HasColumnName("rejected_count").IsRequired();
        builder.Property(e => e.CountUnit).HasColumnName("count_unit");
        builder.Property(e => e.ErrorCode).HasColumnName("error_code");
        builder.Property(e => e.GradeBatchId).HasColumnName("grade_batch_id");
        builder.Property(e => e.RawCoverage).HasColumnName("raw_coverage").IsRequired();

        builder.HasIndex(e => new { e.SchoolYear, e.CycleCode, e.StartedAtUtc })
            .HasDatabaseName("ix_import_batches_school_year_cycle_code_started_at_utc");
        builder.HasIndex(e => e.GradeBatchId, "ix_import_batches_grade_batch_id_unique")
            .IsUnique()
            .HasFilter("grade_batch_id IS NOT NULL");
        builder.HasOne<Cycle>().WithMany()
            .HasForeignKey(e => e.CycleCode)
            .HasPrincipalKey(c => c.Code)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<GradeImportBatch>().WithMany()
            .HasForeignKey(e => new { e.GradeBatchId, e.SchoolYear, e.CycleCode })
            .HasPrincipalKey(b => new { b.Id, b.SchoolYear, b.CycleCode })
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
