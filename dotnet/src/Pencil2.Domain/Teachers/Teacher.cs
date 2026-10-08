// M6 teacher + cycle-affiliation entities.
// Spec: main/repos/teacher-affiliations.js, main/teachers/identity.js, main/ipc/staff.js.
// NOTE: should derive from the shared AuditableEntity (data-security-core package)
// once that package lands; timestamps are declared explicitly until then.

namespace Pencil2.Domain.Teachers;

public sealed class Teacher
{
    public int Id { get; set; }
    public string SchoolYear { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string? Ppr { get; set; }
    public string? Subject { get; set; }
    public string? FunctionCode { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? DeletedAt { get; set; }
}

/// <summary>Affiliation row source: ministry-owned (replaced on re-import) vs manual (director-owned).</summary>
public enum AffiliationSource
{
    Ministry,
    Manual
}

/// <summary>One row per (teacher_id, school_year, cycle_code).</summary>
public sealed class TeacherCycleAffiliation
{
    public int Id { get; set; }
    public int TeacherId { get; set; }
    public string SchoolYear { get; set; } = string.Empty;
    public string CycleCode { get; set; } = string.Empty;
    public AffiliationSource Source { get; set; }
    public bool IsActive { get; set; } = true;
    public string? Reason { get; set; }
    public string? Note { get; set; }
}

/// <summary>Teaching-scope classification for ministry function codes.</summary>
public enum TeacherScopeType
{
    TeachingAssignment,
    InstitutionWide
}

public sealed record MinistryFunctionClassification(TeacherScopeType ScopeType, bool NeedsReview);

public static class AffiliationErrors
{
    public const string UnknownCycle = "UNKNOWN_CYCLE";
    public const string CycleNotInInstitution = "CYCLE_NOT_IN_INSTITUTION";
    public const string TeacherNotFound = "TEACHER_NOT_FOUND";
    public const string SchoolYearMismatch = "SCHOOL_YEAR_MISMATCH";
    public const string AffiliationNotFound = "AFFILIATION_NOT_FOUND";
    public const string AffiliationNotManual = "AFFILIATION_NOT_MANUAL";

    public const int ManualNoteMaxLength = 500;
}
