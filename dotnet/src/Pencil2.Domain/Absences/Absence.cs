using Pencil2.Domain.Common;

namespace Pencil2.Domain.Absences;

/// <summary>
/// Student absence row. Mirrors Electron <c>absences</c> table
/// (student_id, student_code, absence_date, month, absence_type, hours,
/// days, reason, school_year, cycle_code) plus soft-delete.
/// Upsert identity: (student_code, month, school_year, absence_type).
/// </summary>
public sealed class Absence : ISoftDeletable, ICycleScoped, IAudited
{
    public long Id { get; set; }
    public long? StudentId { get; set; }
    public string StudentCode { get; set; } = string.Empty;
    public DateOnly? AbsenceDate { get; set; }
    public string Month { get; set; } = string.Empty;
    public AbsenceType AbsenceType { get; set; } = AbsenceType.Unjustified;
    public double Hours { get; set; }
    public double Days { get; set; }
    public string? Reason { get; set; }
    public string SchoolYear { get; set; } = string.Empty;
    public string? CycleCode { get; set; }
    public DateTime? DeletedAt { get; set; }
    public DateTime CreatedAt { get; set; }
}
