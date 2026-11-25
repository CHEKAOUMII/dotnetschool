// Teacher personal-form data: annual details that are not part of the imported
// teacher roster. One aggregate row per (teacher_id, school_year) plus ordered
// qualification and service-history rows. Columns stay nullable so "not recorded"
// remains distinct from false/zero; the printed form never invents values.
using Pencil2.Domain.Common;
namespace Pencil2.Domain.Teachers;

/// <summary>
/// Additional profile data used by the teacher personal form (الورقة الشخصية).
/// The row is scoped to one teacher and one data school year.
/// </summary>
public sealed class TeacherProfileDetails : AuditableEntity, IAudited
{
    public int TeacherId { get; set; }
    public string SchoolYear { get; set; } = string.Empty;
    public string? Nationality { get; set; }
    /// <summary>Salary scale (السلم), distinct from Teacher.Grade (الدرجة).</summary>
    public string? SalaryScale { get; set; }
    /// <summary>Appointment at the institution, distinct from hire date.</summary>
    public string? InstitutionAppointmentDate { get; set; }
    public string? LastAcademicQualificationType { get; set; }
    public string? LastAcademicQualificationTitle { get; set; }
    public string? LastAcademicQualificationSpecialty { get; set; }
    public string? LastAcademicQualificationInstitution { get; set; }
    public string? LastAcademicQualificationYear { get; set; }    public string? LastProfessionalQualificationTitle { get; set; }
    public string? LastProfessionalQualificationSpecialty { get; set; }
    public string? LastProfessionalQualificationInstitution { get; set; }
    public string? LastProfessionalQualificationYear { get; set; }
    public double? InspectionScore { get; set; }
    public string? InspectionYear { get; set; }
    public double? AdministrativeScore { get; set; }
    public int? ChildrenCount { get; set; }
    /// <summary>Tri-state on purpose: null means the answer is not recorded.</summary>
    public bool? SpouseWorksInMinistry { get; set; }
    public string? SpousePpr { get; set; }
    /// <summary>Weekly support hours entered manually; null means not recorded.</summary>
    public double? WeeklySupportHours { get; set; }
    /// <summary>Weekly activity hours entered manually; null means not recorded.</summary>
    public double? WeeklyActivityHours { get; set; }
    public string? SupportNote { get; set; }
    public string? ActivityNote { get; set; }
    public int? ReferenceWeeklyHours { get; set; }
    public string? Notes { get; set; }
    public List<TeacherQualification> Qualifications { get; set; } = [];
    public List<TeacherPostingRecord> ServiceHistory { get; set; } = [];
}
/// <summary>One further academic or professional qualification row.</summary>
public sealed class TeacherQualification
{
    public const string AcademicKind = "academic";
    public const string ProfessionalKind = "professional";
    public int Id { get; set; }
    public int TeacherProfileDetailsId { get; set; }
    /// <summary>Academic or professional (see the constants above).</summary>
    public string Kind { get; set; } = AcademicKind;
    public string? Title { get; set; }
    public string? Specialty { get; set; }
    public string? AwardingInstitution { get; set; }
    public string? Year { get; set; }
    public int SortOrder { get; set; }
}

/// <summary>One service-history row (المهمة، المؤسسة، البلدة، المديرية، من، إلى).</summary>
public sealed class TeacherPostingRecord
{
    public int Id { get; set; }
    public int TeacherProfileDetailsId { get; set; }
    public string? Task { get; set; }
    public string? Institution { get; set; }
    public string? Locality { get; set; }
    public string? Directorate { get; set; }
    public string? FromDate { get; set; }
    public string? ToDate { get; set; }
    public int SortOrder { get; set; }
}
/// <summary>Reference weekly workload selected by the user for the personal form.</summary>
public static class TeacherWorkloadReference
{
    public const int PreparatoryWeeklyHours = 24;
    public const int QualifyingWeeklyHours = 21;
    public static IReadOnlyList<int> Options { get; } = [PreparatoryWeeklyHours, QualifyingWeeklyHours];

    /// <summary>
    /// Default reference for a cycle. Preparatory secondary = 24, qualifying secondary = 21;
    /// other cycles return null so the form asks the user instead of guessing.
    /// </summary>
    public static int? ForCycle(string? cycleCode) => cycleCode?.Trim().ToLowerInvariant() switch
    {
        "secondary_collegial" => PreparatoryWeeklyHours,
        "secondary_qualifiant" => QualifyingWeeklyHours,
        _ => null,
    };

    public static bool IsValid(int? hours) =>
        hours is PreparatoryWeeklyHours or QualifyingWeeklyHours;
}