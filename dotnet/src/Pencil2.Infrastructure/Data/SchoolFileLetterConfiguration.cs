using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;

namespace Pencil2.Infrastructure.Data;

internal sealed class SchoolFileLetterConfiguration : IEntityTypeConfiguration<SchoolFileLetter>
{
    public void Configure(EntityTypeBuilder<SchoolFileLetter> builder)
    {
        string allowedKinds = string.Join(",", SchoolFileLetterIssuanceKindCodes.All.Select(kind => "'" + kind + "'"));
        builder.ToTable("school_file_letters", t =>
        {
            t.HasCheckConstraint(
                "CK_school_file_letters_issuance_kind",
                $"issuance_kind IN ({allowedKinds})");
            t.HasCheckConstraint(
                "CK_school_file_letters_authoritative",
                "is_authoritative IN (0, 1)");
            t.HasCheckConstraint(
                "CK_school_file_letters_no_self_supersede",
                "supersedes_letter_id IS NULL OR supersedes_letter_id <> id");
            t.HasCheckConstraint(
                "CK_school_file_letters_lineage",
                "(issuance_kind = 'initial' AND supersedes_letter_id IS NULL) " +
                "OR (issuance_kind IN ('renewal','correction') AND supersedes_letter_id IS NOT NULL)");
        });
        builder.HasKey(e => e.Id);
        builder.HasAlternateKey(e => new { e.Id, e.TransferId });
        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.TransferId).HasColumnName("transfer_id");
        builder.Property(e => e.BatchId).HasColumnName("batch_id");
        builder.Property(e => e.IssuanceKind).HasColumnName("issuance_kind")
            .HasConversion(
                v => SchoolFileLetterIssuanceKindCodes.ToCode(v),
                v => SchoolFileLetterIssuanceKindCodes.Parse(v))
            .IsRequired();
        builder.Property(e => e.IsAuthoritative).HasColumnName("is_authoritative").IsRequired();
        builder.Property(e => e.SupersedesLetterId).HasColumnName("supersedes_letter_id");
        builder.Property(e => e.Reference).HasColumnName("reference");
        builder.Property(e => e.LetterDate).HasColumnName("letter_date");
        builder.Property(e => e.RecipientSchool).HasColumnName("recipient_school");
        builder.Property(e => e.RecipientDirectorate).HasColumnName("recipient_directorate");
        builder.Property(e => e.RecipientAcademy).HasColumnName("recipient_academy");
        builder.Property(e => e.StudentCode).HasColumnName("student_code");
        builder.Property(e => e.StudentName).HasColumnName("student_name");
        builder.Property(e => e.Section).HasColumnName("section");
        builder.Property(e => e.IncomingRequestReference).HasColumnName("incoming_request_reference");
        builder.Property(e => e.IncomingRequestDate).HasColumnName("incoming_request_date");
        builder.Property(e => e.DispatchReference).HasColumnName("dispatch_reference");
        builder.Property(e => e.DispatchedOn).HasColumnName("dispatched_on");
        builder.Property(e => e.ReceiptReference).HasColumnName("receipt_reference");
        builder.Property(e => e.ReceivedOn).HasColumnName("received_on");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at").IsConcurrencyToken();
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");
        builder.Property(letter => letter.StudentName).IsAuditRedacted();
        builder.Property(letter => letter.StudentCode).IsAuditRedacted();
        builder.HasIndex(letter => new { letter.BatchId, letter.TransferId }).IsUnique();
        builder.HasIndex(letter => letter.TransferId);
        builder.HasIndex(letter => letter.TransferId, "ix_school_file_letters_transfer_authoritative_active")
            .IsUnique()
            .HasFilter("is_authoritative = 1 AND deleted_at IS NULL");
        builder.HasIndex(letter => letter.SupersedesLetterId, "ix_school_file_letters_supersedes_letter_id_active")
            .IsUnique()
            .HasFilter("supersedes_letter_id IS NOT NULL AND deleted_at IS NULL");
        builder.HasOne<StudentTransfer>().WithMany()
            .HasForeignKey(letter => letter.TransferId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<SchoolFileLetter>().WithMany()
            .HasForeignKey(letter => new { letter.SupersedesLetterId, letter.TransferId })
            .HasPrincipalKey(letter => new { letter.Id, letter.TransferId })
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
