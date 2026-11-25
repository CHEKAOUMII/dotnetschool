using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Grades;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;

namespace Pencil2.Infrastructure.Data.Grades;

public sealed class ExamPaperReceiptConfiguration : IEntityTypeConfiguration<ExamPaperReceipt>
{
    public void Configure(EntityTypeBuilder<ExamPaperReceipt> builder)
    {
        string allowedStatuses = string.Join(",", ExamPaperReceiptStatus.All.Select(s => "'" + s + "'"));
        builder.ToTable("exam_paper_receipts", t =>
        {
            t.HasCheckConstraint("CK_exam_paper_receipts_semester", "semester IN ('1','2')");
            t.HasCheckConstraint("CK_exam_paper_receipts_exam_number", "exam_number >= 1 AND exam_number <= 12");
            t.HasCheckConstraint("CK_exam_paper_receipts_status", $"status IN ({allowedStatuses})");
        });

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.SchoolYear).HasColumnName("school_year").IsRequired();
        builder.Property(e => e.CycleCode).HasColumnName("cycle_code").IsRequired();
        builder.Property(e => e.Semester).HasColumnName("semester").IsRequired();
        builder.Property(e => e.Section).HasColumnName("section").IsRequired();
        builder.Property(e => e.LevelCode).HasColumnName("level_code");
        builder.Property(e => e.SubjectCode).HasColumnName("subject_code").IsRequired();
        builder.Property(e => e.SubjectLabel).HasColumnName("subject_label").IsRequired();
        builder.Property(e => e.AssignmentId).HasColumnName("assignment_id").IsRequired();
        builder.Property(e => e.TeacherId).HasColumnName("teacher_id").IsRequired();
        builder.Property(e => e.TeacherNameSnapshot).HasColumnName("teacher_name_snapshot").IsRequired();
        builder.Property(e => e.ExamNumber).HasColumnName("exam_number").IsRequired();
        builder.Property(e => e.ExpectedExamCountAtRecord).HasColumnName("expected_exam_count_at_record").IsRequired();
        builder.Property(e => e.Status).HasColumnName("status").IsRequired();
        builder.Property(e => e.ReceivedAt).HasColumnName("received_at").IsRequired();
        builder.Property(e => e.RecordedByUserId).HasColumnName("recorded_by_user_id").IsRequired();
        builder.Property(e => e.RecordedByUserName).HasColumnName("recorded_by_user_name").IsRequired();
        builder.Property(e => e.CorrectedAt).HasColumnName("corrected_at");
        builder.Property(e => e.CorrectedByUserId).HasColumnName("corrected_by_user_id");
        builder.Property(e => e.CorrectedByUserName).HasColumnName("corrected_by_user_name");
        builder.Property(e => e.CorrectionReason).HasColumnName("correction_reason");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at").IsRequired().IsConcurrencyToken();
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");

        builder.HasIndex(e => new
            {
                e.SchoolYear,
                e.CycleCode,
                e.Semester,
                e.Section,
                e.SubjectCode,
                e.AssignmentId,
                e.ExamNumber,
            })
            .IsUnique()
            .HasFilter("deleted_at IS NULL")
            .HasDatabaseName("ix_exam_paper_receipts_unique_identity");

        builder.HasIndex(e => new { e.SchoolYear, e.CycleCode, e.Semester })
            .HasDatabaseName("ix_exam_paper_receipts_scope");

        builder.HasIndex(e => e.AssignmentId)
            .HasDatabaseName("ix_exam_paper_receipts_assignment_id");

        builder.HasOne<Cycle>().WithMany()
            .HasForeignKey(e => e.CycleCode)
            .HasPrincipalKey(c => c.Code)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<EducationSubject>().WithMany()
            .HasForeignKey(e => e.SubjectCode)
            .HasPrincipalKey(s => s.SubjectCode)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Section>().WithMany()
            .HasForeignKey(e => new { e.Section, e.CycleCode, e.SchoolYear })
            .HasPrincipalKey(s => new { s.SectionCode, s.CycleCode, s.SchoolYear })
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Teacher>().WithMany()
            .HasForeignKey(e => new { e.TeacherId, e.SchoolYear })
            .HasPrincipalKey(t => new { t.Id, t.SchoolYear })
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<TeacherTeachingAssignment>().WithMany()
            .HasForeignKey(e => e.AssignmentId)
            .HasPrincipalKey(a => a.Id)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class ExamPaperReceiptEventConfiguration : IEntityTypeConfiguration<ExamPaperReceiptEvent>
{
    public void Configure(EntityTypeBuilder<ExamPaperReceiptEvent> builder)
    {
        string allowedActions = string.Join(",", ExamPaperReceiptEventActions.All.Select(a => "'" + a + "'"));
        builder.ToTable("exam_paper_receipt_events", t =>
            t.HasCheckConstraint("CK_exam_paper_receipt_events_action", $"action IN ({allowedActions})"));

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.ReceiptId).HasColumnName("receipt_id").IsRequired();
        builder.Property(e => e.SchoolYear).HasColumnName("school_year").IsRequired();
        builder.Property(e => e.CycleCode).HasColumnName("cycle_code").IsRequired();
        builder.Property(e => e.Action).HasColumnName("action").IsRequired();
        builder.Property(e => e.PreviousStatus).HasColumnName("previous_status");
        builder.Property(e => e.NewStatus).HasColumnName("new_status").IsRequired();
        builder.Property(e => e.ActorUserId).HasColumnName("actor_user_id").IsRequired();
        builder.Property(e => e.ActorUserName).HasColumnName("actor_user_name").IsRequired();
        builder.Property(e => e.OccurredAt).HasColumnName("occurred_at").IsRequired();
        builder.Property(e => e.Reason).HasColumnName("reason");

        builder.HasIndex(e => new { e.ReceiptId, e.OccurredAt })
            .HasDatabaseName("ix_exam_paper_receipt_events_receipt_occurred");

        builder.HasIndex(e => new { e.SchoolYear, e.CycleCode })
            .HasDatabaseName("ix_exam_paper_receipt_events_scope");

        builder.HasOne<ExamPaperReceipt>().WithMany()
            .HasForeignKey(e => e.ReceiptId)
            .HasPrincipalKey(r => r.Id)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
    }
}
