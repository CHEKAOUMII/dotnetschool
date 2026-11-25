using Pencil2.Domain.Common;

namespace Pencil2.Domain.Absences;

/// <summary>
/// Status of a class lesson slot (تتبع الحصص) on a specific date.
/// Status can be "not_held" (حصة غير منجزة) or "no_absence" (لا يوجد غياب).
/// </summary>
public sealed class ClassSessionStatus : ISoftDeletable, ICycleScoped, IAudited
{
    public const string NotHeld = "not_held";
    public const string NoAbsence = "no_absence";

    public long Id { get; set; }
    public string Section { get; set; } = string.Empty;
    public DateOnly SessionDate { get; set; }
    public string Slot { get; set; } = string.Empty; // e.g. "8-9", "9-10"
    public string Status { get; set; } = string.Empty; // "not_held" | "no_absence"
    public string SchoolYear { get; set; } = string.Empty;
    public string? CycleCode { get; set; }
    public DateTime? DeletedAt { get; set; }
    public DateTime CreatedAt { get; set; }
}
