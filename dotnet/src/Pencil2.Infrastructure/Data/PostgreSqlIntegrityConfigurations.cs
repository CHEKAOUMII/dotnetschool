using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;

namespace Pencil2.Infrastructure.Data;

// SQLite migration 0025 uses an expression index for the same nullable key.
internal sealed class PostgreSqlAssignmentScope : IEntityTypeConfiguration<TeacherTeachingAssignment>
{
    public void Configure(EntityTypeBuilder<TeacherTeachingAssignment> builder) =>
        builder.HasIndex(x => new { x.TeacherId, x.SchoolYear, x.CycleCode, x.LevelCode, x.Section, x.SubjectCode })
            .HasDatabaseName("ix_teacher_teaching_assignments_unique_scope")
            .IsUnique()
            .AreNullsDistinct(false);
}

internal sealed class PostgreSqlGradeKey : IEntityTypeConfiguration<GradeRecord>
{
    public void Configure(EntityTypeBuilder<GradeRecord> builder) =>
        builder.ToTable("grades", table => table.HasCheckConstraint("ck_grades_assessment_key",
            "subject_code IS NULL OR (subject_code ~ '[^[:space:]]' AND assessment IS NOT NULL AND assessment ~ '[^[:space:]]')"));
}

// A unique index (rather than an EF alternate key) keeps student code editable.
// The PostgreSQL migration owns the cascading FKs, including bigint attendance IDs.
internal sealed class PostgreSqlStudentOwner : IEntityTypeConfiguration<Student>
{
    public void Configure(EntityTypeBuilder<Student> builder) =>
        builder.HasIndex(x => new { x.Id, x.SchoolYear, x.CycleCode, x.Code })
            .HasDatabaseName("ux_students_annual_owner")
            .IsUnique();
}

internal sealed class PostgreSqlActiveRuleSet : IEntityTypeConfiguration<RuleSet>
{
    public void Configure(EntityTypeBuilder<RuleSet> builder) =>
        builder.HasIndex(x => x.SchoolYear, "ux_stage_rule_sets_active_year")
            .IsUnique().HasFilter("status = 'active' AND deleted_at IS NULL");
}

internal sealed class PostgreSqlAbsenceDayValues : IEntityTypeConfiguration<AbsenceDay>
{
    internal const string ValidHoursAndType =
        "hours >= 0 AND hours < 'Infinity'::double precision AND absence_type IN ('justified', 'unjustified')";

    public void Configure(EntityTypeBuilder<AbsenceDay> builder) =>
        builder.ToTable("absence_days", table => table.HasCheckConstraint("ck_absence_days_values", ValidHoursAndType));
}

internal sealed class PostgreSqlAbsenceValues : IEntityTypeConfiguration<Absence>
{
    public void Configure(EntityTypeBuilder<Absence> builder) =>
        builder.ToTable("absences", table => table.HasCheckConstraint("ck_absences_values",
            PostgreSqlAbsenceDayValues.ValidHoursAndType + " AND days >= 0 AND days < 'Infinity'::double precision"));
}
