// Teacher personal-form supplement: one annual aggregate row per teacher plus
// ordered qualification and service-history children. The teacher table stays the
// source of core identity/professional fields; this table only adds missing data.
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Teachers;
namespace Pencil2.Infrastructure.Data;

public sealed class TeacherProfileDetailsEntityConfiguration : IEntityTypeConfiguration<TeacherProfileDetails>
{
    public void Configure(EntityTypeBuilder<TeacherProfileDetails> builder)
    {
        builder.ToTable("teacher_profile_details");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.TeacherId).HasColumnName("teacher_id").IsRequired();
        builder.Property(e => e.SchoolYear).HasColumnName("school_year").IsRequired();
        builder.Property(e => e.Nationality).HasColumnName("nationality");
        builder.Property(e => e.SalaryScale).HasColumnName("salary_scale");
        builder.Property(e => e.InstitutionAppointmentDate).HasColumnName("institution_appointment_date");
        builder.Property(e => e.LastAcademicQualificationType).HasColumnName("last_academic_qualification_type");
        builder.Property(e => e.LastAcademicQualificationTitle).HasColumnName("last_academic_qualification_title");
        builder.Property(e => e.LastAcademicQualificationSpecialty).HasColumnName("last_academic_qualification_specialty");
        builder.Property(e => e.LastAcademicQualificationInstitution).HasColumnName("last_academic_qualification_institution");
        builder.Property(e => e.LastAcademicQualificationYear).HasColumnName("last_academic_qualification_year");        builder.Property(e => e.LastProfessionalQualificationTitle).HasColumnName("last_professional_qualification_title");
        builder.Property(e => e.LastProfessionalQualificationSpecialty).HasColumnName("last_professional_qualification_specialty");
        builder.Property(e => e.LastProfessionalQualificationInstitution).HasColumnName("last_professional_qualification_institution");
        builder.Property(e => e.LastProfessionalQualificationYear).HasColumnName("last_professional_qualification_year");
        builder.Property(e => e.InspectionScore).HasColumnName("inspection_score");
        builder.Property(e => e.InspectionYear).HasColumnName("inspection_year");
        builder.Property(e => e.AdministrativeScore).HasColumnName("administrative_score");
        builder.Property(e => e.ChildrenCount).HasColumnName("children_count");
        builder.Property(e => e.SpouseWorksInMinistry).HasColumnName("spouse_works_in_ministry");
        builder.Property(e => e.SpousePpr).HasColumnName("spouse_ppr");
        builder.Property(e => e.WeeklySupportHours).HasColumnName("weekly_support_hours");
        builder.Property(e => e.WeeklyActivityHours).HasColumnName("weekly_activity_hours");
        builder.Property(e => e.SupportNote).HasColumnName("support_note");
        builder.Property(e => e.ActivityNote).HasColumnName("activity_note");
        builder.Property(e => e.ReferenceWeeklyHours).HasColumnName("reference_weekly_hours");
        builder.Property(e => e.Notes).HasColumnName("notes");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at").IsConcurrencyToken();
        builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");
        builder.HasIndex(e => new { e.TeacherId, e.SchoolYear }).IsUnique().HasFilter("deleted_at IS NULL");
        builder.HasOne<Teacher>().WithMany()
            .HasForeignKey(e => new { e.TeacherId, e.SchoolYear })
            .HasPrincipalKey(t => new { t.Id, t.SchoolYear })
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
    }
}
public sealed class TeacherQualificationEntityConfiguration : IEntityTypeConfiguration<TeacherQualification>
{
    public void Configure(EntityTypeBuilder<TeacherQualification> builder)
    {
        builder.ToTable("teacher_qualifications", t =>
            t.HasCheckConstraint("CK_teacher_qualifications_kind", "kind IN ('academic', 'professional')"));
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.TeacherProfileDetailsId).HasColumnName("teacher_profile_details_id").IsRequired();
        builder.Property(e => e.Kind).HasColumnName("kind").IsRequired();
        builder.Property(e => e.Title).HasColumnName("title");
        builder.Property(e => e.Specialty).HasColumnName("specialty");
        builder.Property(e => e.AwardingInstitution).HasColumnName("awarding_institution");
        builder.Property(e => e.Year).HasColumnName("year");
        builder.Property(e => e.SortOrder).HasColumnName("sort_order").HasDefaultValue(0);
        builder.HasIndex(e => new { e.TeacherProfileDetailsId, e.SortOrder });
        builder.HasOne<TeacherProfileDetails>().WithMany(e => e.Qualifications)
            .HasForeignKey(e => e.TeacherProfileDetailsId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class TeacherPostingRecordEntityConfiguration : IEntityTypeConfiguration<TeacherPostingRecord>
{
    public void Configure(EntityTypeBuilder<TeacherPostingRecord> builder)
    {
        builder.ToTable("teacher_service_history");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        builder.Property(e => e.TeacherProfileDetailsId).HasColumnName("teacher_profile_details_id").IsRequired();
        builder.Property(e => e.Task).HasColumnName("task");
        builder.Property(e => e.Institution).HasColumnName("institution");
        builder.Property(e => e.Locality).HasColumnName("locality");
        builder.Property(e => e.Directorate).HasColumnName("directorate");
        builder.Property(e => e.FromDate).HasColumnName("from_date");
        builder.Property(e => e.ToDate).HasColumnName("to_date");
        builder.Property(e => e.SortOrder).HasColumnName("sort_order").HasDefaultValue(0);
        builder.HasIndex(e => new { e.TeacherProfileDetailsId, e.SortOrder });
        builder.HasOne<TeacherProfileDetails>().WithMany(e => e.ServiceHistory)
            .HasForeignKey(e => e.TeacherProfileDetailsId).OnDelete(DeleteBehavior.Restrict);
    }
}