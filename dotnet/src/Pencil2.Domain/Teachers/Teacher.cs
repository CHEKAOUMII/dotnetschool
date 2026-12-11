// M6 teacher + cycle-affiliation entities.
// Spec: main/repos/teacher-affiliations.js, main/teachers/identity.js, main/ipc/staff.js.
// Teachers are core records: soft delete + audit go through AuditableEntity/IAudited
// (global filter + AuditSaveChangesInterceptor), never an explicit IsDeleted column.

using Pencil2.Domain.Common;

namespace Pencil2.Domain.Teachers;

public sealed class Teacher : AuditableEntity, IAudited
{
    public string SchoolYear { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string? Ppr { get; set; }
    public string? Subject { get; set; }
    public string? FunctionCode { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }

    // Staff-list columns (§5.2, schema.final.sql `teachers` L926-968).
    // Dates stay TEXT-shaped strings for legacy parity; display only.
    public string? FullNameFr { get; set; }
    public string? Cin { get; set; }
    public string? Gender { get; set; }
    public string? Cadre { get; set; }
    public string? Grade { get; set; }
    public int? Echelon { get; set; }
    public string? FunctionTitle { get; set; }
    public string? SpecialtySubject { get; set; }
    public string? BirthDate { get; set; }
    public string? BirthPlace { get; set; }
    public string? HireDate { get; set; }
    public string? MaritalStatus { get; set; }
    public string? Address { get; set; }
    public string? Source { get; set; }
    public bool IsSurplus { get; set; }
    public string? Position { get; set; }
    public string? Statut { get; set; }
    public string? ScopeType { get; set; }
    public bool IsAssigned { get; set; }
    public bool Active { get; set; } = true;

    /// <summary>
    /// UTC timestamp when this annual teacher record was archived. Independent
    /// of <see cref="AuditableEntity.DeletedAt"/>: archived rows stay out of active
    /// rosters/assignments while keeping historical assignments readable and
    /// preserving the annual non-empty (ppr, school_year) unique identity reservation.
    /// </summary>
    public DateTime? ArchivedAt { get; set; }

    public bool IsArchived => ArchivedAt.HasValue;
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
