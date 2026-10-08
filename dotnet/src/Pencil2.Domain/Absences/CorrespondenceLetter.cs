using Pencil2.Domain.Common;

namespace Pencil2.Domain.Absences;

/// <summary>
/// Correspondence letter (in/out). Mirrors Electron <c>correspondence</c>
/// table (student_id, student_code, letter_type, letter_date, total_hours,
/// school_year, cycle_code, printed). Cycle-scoped.
/// </summary>
public sealed class CorrespondenceLetter : ISoftDeletable, ICycleScoped, IAudited
{
    public long Id { get; set; }
    public long? StudentId { get; set; }
    public string? StudentCode { get; set; }
    public string LetterType { get; set; } = string.Empty;
    public DateOnly? LetterDate { get; set; }
    public double TotalHours { get; set; }
    public string SchoolYear { get; set; } = string.Empty;
    public string? CycleCode { get; set; }
    public bool Printed { get; set; }
    public DateTime? DeletedAt { get; set; }
    public DateTime CreatedAt { get; set; }
}
