using Pencil2.Domain.Common;

namespace Pencil2.Domain.Absences;

/// <summary>
/// Detailed student absence row for a single calendar day (Phase C).
/// One row per (student_code, absence_date, school_year).
/// Holds slot breakdown for the 11 hour slots (8-9 .. 18-19) or full day flag.
/// </summary>
public sealed class AbsenceDay : ISoftDeletable, ICycleScoped, IAudited
{
    public long Id { get; set; }
    public long? StudentId { get; set; }
    public string StudentCode { get; set; } = string.Empty;
    public DateOnly AbsenceDate { get; set; }
    public bool IsFullDay { get; set; }
    public string Slots { get; set; } = string.Empty;
    public double Hours { get; set; }
    public AbsenceType AbsenceType { get; set; } = AbsenceType.Unjustified;
    public string? Reason { get; set; }
    public string Source { get; set; } = "manual"; // "manual" or "certificate"
    public string SchoolYear { get; set; } = string.Empty;
    public string? CycleCode { get; set; }
    public DateTime? DeletedAt { get; set; }
    public DateTime CreatedAt { get; set; }
}
